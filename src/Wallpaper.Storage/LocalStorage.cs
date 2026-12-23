using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Wallpaper.Core;

namespace Wallpaper.Storage;

public sealed class LocalStorage(string directory)
{
    private const int CacheSchemaVersion = 2;
    private static readonly JsonSerializerOptions ConfigJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly JsonSerializerOptions CacheJson = new(JsonSerializerDefaults.Web);

    public string SettingsFile => Path.Combine(directory, "settings.json");
    private string DatabaseFile => Path.Combine(directory, "market-cache.sqlite3");

    public WallpaperSettings ReadSettings() => File.Exists(SettingsFile)
        ? ReadSettings(SettingsFile)
        : new WallpaperSettings();

    public static WallpaperSettings ReadSettings(string file)
    {
        using var input = File.OpenRead(file);
        if (input.Length > 1_000_000)
            throw new InvalidDataException("Settings file is too large.");
        return (JsonSerializer.Deserialize<WallpaperSettings>(input, ConfigJson) ?? throw new InvalidDataException("Settings file is empty.")).Normalize();
    }

    public void WriteSettings(WallpaperSettings settings) => WriteSettings(settings, SettingsFile);

    public static void WriteSettings(WallpaperSettings settings, string destination)
    {
        var temporaryFile = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryFile, JsonSerializer.Serialize(settings, ConfigJson));
            File.Move(temporaryFile, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryFile);
        }
    }

    public MarketCache? ReadCache(IReadOnlyCollection<string>? symbols = null)
    {
        if (!File.Exists(DatabaseFile))
            return null;

        using var connection = OpenCache();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var catalogCommand = Command(connection, transaction, "SELECT payload FROM market_catalog WHERE id = 1");
        var instruments = catalogCommand.ExecuteScalar() is byte[] catalog
            ? JsonSerializer.Deserialize<Instrument[]>(catalog, CacheJson) ?? []
            : [];

        var quotes = new List<Quote>();
        using (var command = SelectSymbols(connection, transaction, "SELECT payload FROM market_quotes", symbols))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (JsonSerializer.Deserialize<Quote>((byte[])reader[0], CacheJson) is { } quote)
                    quotes.Add(quote);
            }
        }

        var points = new Dictionary<string, List<ChartPoint>>(StringComparer.Ordinal);
        using (var command = SelectSymbols(connection, transaction, "SELECT symbol, minute, price FROM market_points", symbols, " ORDER BY symbol, minute"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var symbol = reader.GetString(0);
                if (!points.TryGetValue(symbol, out var series))
                    points[symbol] = series = [];
                series.Add(new ChartPoint(reader.GetInt64(1), decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
            }
        }

        // An unselected security can be re-added after startup. Only read its small
        // retained pre-market observation, not its full price history.
        var preMarketHistory = new Dictionary<string, PreMarketQuote>(StringComparer.Ordinal);
        if (symbols is not null)
        {
            using var command = Command(connection, transaction, """
                SELECT symbol, json_extract(CAST(payload AS TEXT), '$.preMarket') FROM market_quotes
                WHERE json_valid(CAST(payload AS TEXT)) AND json_type(CAST(payload AS TEXT), '$.preMarket') = 'object'
                """);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var symbol = reader.GetString(0);
                if (!symbols.Contains(symbol) && JsonSerializer.Deserialize<PreMarketQuote>(reader.GetString(1), CacheJson) is { } observation)
                    preMarketHistory[symbol] = observation;
            }
        }
        transaction.Commit();
        return instruments.Length == 0 && quotes.Count == 0 && points.Count == 0 && preMarketHistory.Count == 0 ? null :
            new MarketCache(instruments, quotes.ToArray(), points.Select(x => new CachedSeries(x.Key, x.Value.ToArray())).ToArray(),
                preMarketHistory.Count == 0 ? null : preMarketHistory);
    }

    // SQLite runs synchronously on the calling thread. The app calls it on a worker.
    public void WriteCache(MarketCacheChanges changes)
    {
        using var connection = OpenCache();
        using var transaction = connection.BeginTransaction();
        WriteChanges(connection, transaction, changes);
        transaction.Commit();
    }

    private static SqliteCommand SelectSymbols(SqliteConnection connection, SqliteTransaction transaction, string query,
        IReadOnlyCollection<string>? symbols, string suffix = "")
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (symbols is { Count: 0 })
            query += " WHERE 0";
        else if (symbols is not null)
        {
            var names = symbols.Select((symbol, index) =>
            {
                var name = $"$symbol{index}";
                command.Parameters.AddWithValue(name, symbol);
                return name;
            });
            query += $" WHERE symbol IN ({string.Join(", ", names)})";
        }
        command.CommandText = query + suffix;
        return command;
    }

    private static void WriteChanges(SqliteConnection connection, SqliteTransaction transaction, MarketCacheChanges changes)
    {
        if (changes.Instruments is { } instruments)
        {
            using var command = Command(connection, transaction, """
                INSERT INTO market_catalog (id, payload) VALUES (1, $payload)
                ON CONFLICT (id) DO UPDATE SET payload = excluded.payload
                """);
            command.Parameters.AddWithValue("$payload", JsonSerializer.SerializeToUtf8Bytes(instruments, CacheJson));
            command.ExecuteNonQuery();
        }

        if (changes.Quotes.Length != 0)
        {
            using var command = Command(connection, transaction, """
                INSERT INTO market_quotes (symbol, payload) VALUES ($symbol, $payload)
                ON CONFLICT (symbol) DO UPDATE SET payload = excluded.payload
                """);
            var symbol = command.Parameters.Add("$symbol", SqliteType.Text);
            var payload = command.Parameters.Add("$payload", SqliteType.Blob);
            command.Prepare();
            foreach (var quote in changes.Quotes)
            {
                symbol.Value = quote.Symbol;
                payload.Value = JsonSerializer.SerializeToUtf8Bytes(quote, CacheJson);
                command.ExecuteNonQuery();
            }
        }

        if (changes.Series.Length == 0)
            return;
        using var prune = Command(connection, transaction, "DELETE FROM market_points WHERE symbol = $symbol AND minute < $cutoff");
        var pruneSymbol = prune.Parameters.Add("$symbol", SqliteType.Text);
        var cutoff = prune.Parameters.Add("$cutoff", SqliteType.Integer);
        prune.Prepare();
        using var upsert = Command(connection, transaction, """
            INSERT INTO market_points (symbol, minute, price) VALUES ($symbol, $minute, $price)
            ON CONFLICT (symbol, minute) DO UPDATE SET price = excluded.price
            """);
        var pointSymbol = upsert.Parameters.Add("$symbol", SqliteType.Text);
        var minute = upsert.Parameters.Add("$minute", SqliteType.Integer);
        var price = upsert.Parameters.Add("$price", SqliteType.Text);
        upsert.Prepare();
        foreach (var series in changes.Series)
        {
            if (series.KeepFrom is { } keepFrom)
            {
                pruneSymbol.Value = series.Symbol;
                cutoff.Value = keepFrom;
                prune.ExecuteNonQuery();
            }

            pointSymbol.Value = series.Symbol;
            foreach (var point in series.Points)
            {
                minute.Value = point.Time;
                price.Value = point.Price.ToString(CultureInfo.InvariantCulture);
                upsert.ExecuteNonQuery();
            }
        }
    }

    private SqliteConnection OpenCache()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabaseFile,
            DefaultTimeout = 2,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            var version = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (version > CacheSchemaVersion)
                throw new InvalidDataException($"Unsupported market cache version {version}.");
            if (version < CacheSchemaVersion)
                InitializeCache(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void InitializeCache(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        using var schema = Command(connection, transaction, """
            CREATE TABLE IF NOT EXISTS market_catalog (id INTEGER PRIMARY KEY CHECK(id = 1), payload BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS market_quotes (symbol TEXT PRIMARY KEY, payload BLOB NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS market_points (
                symbol TEXT NOT NULL, minute INTEGER NOT NULL, price TEXT NOT NULL, PRIMARY KEY (symbol, minute)
            ) WITHOUT ROWID;
            """);
        schema.ExecuteNonQuery();

        using var legacyExists = Command(connection, transaction,
            "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'market_cache'");
        if (legacyExists.ExecuteScalar() is not null)
        {
            using var legacy = Command(connection, transaction, "SELECT payload FROM market_cache WHERE id = 1");
            if (legacy.ExecuteScalar() is string payload && ReadLegacyCache(payload) is { } cache)
            {
                WriteChanges(connection, transaction, new MarketCacheChanges(cache.Instruments, cache.Quotes ?? [],
                    (cache.Series ?? []).Select(series => new CachedSeriesChanges(series.Symbol, series.Points, null)).ToArray()));
            }
            using var drop = Command(connection, transaction, "DROP TABLE market_cache");
            drop.ExecuteNonQuery();
        }

        using var version = Command(connection, transaction, $"PRAGMA user_version = {CacheSchemaVersion}");
        version.ExecuteNonQuery();
        transaction.Commit();
    }

    private static MarketCache? ReadLegacyCache(string json)
    {
        try { return JsonSerializer.Deserialize<MarketCache>(json, CacheJson); }
        catch (JsonException) { return null; }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }
}
