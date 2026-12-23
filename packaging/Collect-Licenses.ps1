param([string]$Repo, [string]$Destination, [string]$DotNet)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$web = Join-Path $Repo 'src/Wallpaper.Web/node_modules'
foreach ($module in 'react','react-dom','lightweight-charts','scheduler') {
    Copy-Item -LiteralPath (Join-Path $web "$module/LICENSE") -Destination (Join-Path $Destination "$module-LICENSE.txt")
}

$assets = Get-Content -Raw -LiteralPath (Join-Path $Repo 'src/Wallpaper.Settings/obj/project.assets.json') | ConvertFrom-Json
$sdkPackage = ($assets.libraries.PSObject.Properties | Where-Object { $_.Name -like 'Microsoft.Web.WebView2/*' }).Value.path
$packageLocations = $assets.packageFolders.PSObject.Properties.Name | ForEach-Object { Join-Path $_ $sdkPackage }
$sdkDirectory = $packageLocations | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
foreach ($document in 'LICENSE','NOTICE') {
    Copy-Item -LiteralPath (Join-Path $sdkDirectory "$document.txt") -Destination (Join-Path $Destination "WebView2-SDK-$document.txt")
}

$sdkRoot = Split-Path (Get-Command $DotNet -ErrorAction Stop).Source
foreach ($document in 'LICENSE','ThirdPartyNotices') {
    $source = Join-Path $sdkRoot "$document.txt"
    if (Test-Path -LiteralPath $source) {
        Copy-Item -LiteralPath $source -Destination (Join-Path $Destination "dotnet-$document.txt")
    } else {
        $upstreamName = if ($document -eq 'LICENSE') { 'LICENSE.TXT' } else { 'THIRD-PARTY-NOTICES.TXT' }
        Invoke-WebRequest -Uri "https://raw.githubusercontent.com/dotnet/runtime/v10.0.15/$upstreamName" -OutFile (Join-Path $Destination "dotnet-$document.txt")
    }
}

$documents = @{
    'WPF-LICENSE.txt' = 'https://raw.githubusercontent.com/dotnet/wpf/v10.0.15/LICENSE.TXT'
    'WPF-NOTICES.txt' = 'https://raw.githubusercontent.com/dotnet/wpf/v10.0.15/THIRD-PARTY-NOTICES.TXT'
    'WinForms-LICENSE.txt' = 'https://raw.githubusercontent.com/dotnet/winforms/v10.0.15/LICENSE.TXT'
    'WinForms-NOTICES.txt' = 'https://raw.githubusercontent.com/dotnet/winforms/v10.0.15/THIRD-PARTY-NOTICES.TXT'
    'Microsoft.Data.Sqlite-LICENSE.txt' = 'https://raw.githubusercontent.com/dotnet/efcore/v10.0.15/LICENSE.txt'
    'SQLitePCLRaw-LICENSE.txt' = 'https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/main/LICENSE.TXT'
    'SQLitePCLRaw-NOTICE.txt' = 'https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/main/NOTICE.TXT'
    'Serilog-LICENSE.txt' = 'https://raw.githubusercontent.com/serilog/serilog/c00e17fdeb615d36c062569f7342f72c9ece4aa7/LICENSE'
    'Serilog.Sinks.File-LICENSE.txt' = 'https://raw.githubusercontent.com/serilog/serilog-sinks-file/23c732a8658a0df2a5434fe69b0011800b14f0da/LICENSE'
    'lightweight-charts-NOTICE.txt' = 'https://raw.githubusercontent.com/tradingview/lightweight-charts/v5.3.0/NOTICE'
    'fancy-canvas-LICENSE.txt' = 'https://raw.githubusercontent.com/tradingview/fancy-canvas/master/LICENSE'
    'InnoSetup-LICENSE.txt' = 'https://raw.githubusercontent.com/jrsoftware/issrc/is-6_4_3/license.txt'
}
foreach ($name in $documents.Keys) {
    Invoke-WebRequest -Uri $documents[$name] -OutFile (Join-Path $Destination $name) -TimeoutSec 30
}
