param(
    [Parameter(Mandatory)][string]$BuildDirectory,
    [Parameter(Mandatory)][string]$Destination,
    [switch]$WithInstaller
)
$ErrorActionPreference = 'Stop'
$repo = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$project = [xml](Get-Content -Raw -LiteralPath (Join-Path $repo 'src/Wallpaper.Settings/Wallpaper.Settings.csproj'))
$version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$build = (Resolve-Path -LiteralPath $BuildDirectory).Path
$target = (New-Item -ItemType Directory -Force -Path $Destination).FullName
$prefix = "StockLiveWallpaper-$version"
$artifacts = @("$prefix.exe","$prefix-win-x64-Portable.zip")
if ($WithInstaller) { $artifacts += "$prefix-win-x64-Setup.exe" }
foreach ($name in $artifacts) {
    $file = Get-Item -LiteralPath (Join-Path $build $name)
    if ($file.Extension -eq '.exe' -and $file.VersionInfo.ProductVersion.Trim() -ne $version) { throw "Version mismatch in $name" }
    if ($build -ne $target) { Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $target $name) -Force }
}

function Get-ProjectSource([string]$Directory) {
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($item.PSIsContainer) {
            if ($item.Name -notin @('bin','obj','dist','node_modules','artifacts','data','webview2','TestResults') -and
                -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { Get-ProjectSource $item.FullName }
        } elseif ($item.Extension -in @('.cs','.csproj','.xaml','.ts','.tsx','.css','.html','.mjs','.ps1','.iss','.manifest','.ico') -or
                  $item.Name -in @('package.json','package-lock.json','tsconfig.json')) { $item }
    }
}

$docs = foreach ($name in 'README.md','ARCHITECTURE.md','KNOWN_ISSUES.md','CHANGELOG.md','THIRD_PARTY_NOTICES.md') {
    Get-Item -LiteralPath (Join-Path $repo $name) -ErrorAction Stop
}
$sources = @($docs) + @(Get-Item -LiteralPath (Join-Path $repo '.gitignore'),(Join-Path $repo 'global.json'),(Join-Path $repo 'StockLiveWallpaper.slnx'))
foreach ($folder in @('src','packaging','tests','tools')) { $sources += @(Get-ProjectSource (Join-Path $repo $folder)) }
$sourceArchive = "$prefix-Source.zip"
$temp = Join-Path $target ('.source-' + [guid]::NewGuid().ToString('N') + '.zip')
try {
    $archive = [IO.Compression.ZipFile]::Open($temp,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $sources) {
            $entry = [IO.Path]::GetRelativePath($repo,$file.FullName).Replace('\','/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,$entry)
        }
    } finally { $archive.Dispose() }
    [IO.File]::Move($temp,(Join-Path $target $sourceArchive),$true)
} finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp } }
foreach ($file in $docs) { Copy-Item -LiteralPath $file.FullName -Destination $target -Force }
$alias = Join-Path $target 'StockLiveWallpaper.exe'
Copy-Item -LiteralPath (Join-Path $target "$prefix.exe") -Destination $alias -Force
$manifest = foreach ($name in ($artifacts + @($sourceArchive,'StockLiveWallpaper.exe'))) {
    (Get-FileHash -LiteralPath (Join-Path $target $name)).Hash.ToLowerInvariant() + '  ' + $name
}
$manifest | Set-Content -LiteralPath (Join-Path $target "SHA256SUMS-$version.txt") -Encoding ascii
$manifest | Set-Content -LiteralPath (Join-Path $target 'SHA256SUMS.txt') -Encoding ascii
