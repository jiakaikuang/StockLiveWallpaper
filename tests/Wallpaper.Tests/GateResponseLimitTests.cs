using System.Text.Json;
using Wallpaper.Providers.Gate;

namespace Wallpaper.Tests;

public sealed class GateResponseLimitTests
{
    [Fact]
    public async Task ExactSizeJsonIsAcceptedWhenReadInChunks()
    {
        var payload = """{"data":[1,2,3]}"""u8.ToArray();
        using var source = new ChunkedStream(payload);
        using var stream = new GateMarketDataProvider.LimitedReadStream(source, payload.Length);
        using var json = await JsonDocument.ParseAsync(stream);
        Assert.Equal(3, json.RootElement.GetProperty("data").GetArrayLength());
    }

    [Fact]
    public async Task OversizeBodyIsRejectedAfterOneExtraByteEvenWhenJsonIsValid()
    {
        using var source = new ChunkedStream("[1]      "u8.ToArray());
        using var stream = new GateMarketDataProvider.LimitedReadStream(source, 3);
        await Assert.ThrowsAsync<HttpRequestException>(() => JsonDocument.ParseAsync(stream));
        Assert.Equal(4, source.Position);
    }

    [Fact]
    public async Task CancelledRequestStopsTheUnderlyingRead()
    {
        using var source = new ChunkedStream("[1]"u8.ToArray());
        using var stream = new GateMarketDataProvider.LimitedReadStream(source, 10);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            JsonDocument.ParseAsync(stream, cancellationToken: new CancellationToken(canceled: true)));
        Assert.Equal(0, source.Position);
    }

    private sealed class ChunkedStream(byte[] body) : MemoryStream(body)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 2)], cancellationToken);
    }
}
