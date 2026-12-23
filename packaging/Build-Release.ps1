param(
    [string]$DotNet = 'dotnet',
    [string]$Iscc,
    [string]$WebView2Bootstrapper,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
$web = Join-Path $repo 'src/Wallpaper.Web'
$appProject = Join-Path $repo 'src/Wallpaper.Settings/Wallpaper.Settings.csproj'
$version = ([xml](Get-Content -Raw -LiteralPath $appProject)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$stage = Join-Path $output ('.build-' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $stage 'publish'
$extras = Join-Path $stage 'build-inputs'
New-Item -ItemType Directory -Force -Path $publish,$extras | Out-Null

function Run-Checked {
    param([string]$Executable, [string[]]$Arguments)
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Executable returned $LASTEXITCODE" }
}

Push-Location $web
try {
    Run-Checked 'npm.cmd' @('ci', '--no-audit', '--no-fund')
    Run-Checked 'npm.cmd' @('run', 'build')
} finally { Pop-Location }

$payload = Join-Path $stage 'payload'
New-Item -ItemType Directory -Force -Path $payload | Out-Null
Copy-Item -LiteralPath (Join-Path $repo 'THIRD_PARTY_NOTICES.md') -Destination $payload

Push-Location $repo
try {
    Run-Checked $DotNet @('restore','src/Wallpaper.Settings','-r','win-x64')
    $licenses = Join-Path $payload 'licenses'
    & (Join-Path $PSScriptRoot 'Collect-Licenses.ps1') -Repo $repo -Destination $licenses -DotNet $DotNet
    Copy-Item -LiteralPath (Join-Path $repo 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $licenses 'Third-party-notices.md')
    $webStaging = Join-Path $extras 'site'
    New-Item -ItemType Directory -Force -Path $webStaging | Out-Null
    Copy-Item -Path (Join-Path $web 'dist/*') -Destination $webStaging -Recurse -Force
    Copy-Item -LiteralPath $licenses -Destination $webStaging -Recurse -Force
    $assets = Join-Path $extras 'web-assets.zip'
    Compress-Archive -Path (Join-Path $webStaging '*') -DestinationPath $assets -Force
    Run-Checked $DotNet @('publish','src/Wallpaper.Settings','-c','Release','-r','win-x64','--self-contained','true',
        '-o',$publish,'-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=false','-p:DebugType=none','-p:DebugSymbols=false',"-p:WebAssetArchive=$assets")
} finally { Pop-Location }

$exe = Join-Path $publish 'StockLiveWallpaper.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'StockLiveWallpaper.exe is missing.' }
Copy-Item -LiteralPath $exe -Destination $payload
Copy-Item -LiteralPath $exe -Destination (Join-Path $output "StockLiveWallpaper-$version.exe")

$portable = Join-Path $stage 'portable'
New-Item -ItemType Directory -Force -Path $portable | Out-Null
Copy-Item -Path (Join-Path $payload '*') -Destination $portable -Recurse -Force
Set-Content -LiteralPath (Join-Path $portable 'portable.flag') -Value 'Use the data directory next to the executable.' -Encoding ascii
tar.exe -a -cf (Join-Path $output "StockLiveWallpaper-$version-win-x64-Portable.zip") -C $portable .
if ($LASTEXITCODE -ne 0) { throw 'Portable archive could not be created.' }

if ($Iscc) {
    if (-not $WebView2Bootstrapper) {
        $WebView2Bootstrapper = Join-Path $extras 'MicrosoftEdgeWebview2Setup.exe'
        Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $WebView2Bootstrapper
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $WebView2Bootstrapper
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|, )CN=Microsoft Corporation(,|$)') {
        throw 'The WebView2 bootstrapper requires a valid Microsoft signature.'
    }
    $messages = Join-Path $extras 'ChineseSimplified.isl'
    Invoke-WebRequest -Uri 'https://raw.githubusercontent.com/jrsoftware/issrc/is-6_4_3/Files/Languages/Unofficial/ChineseSimplified.isl' -OutFile $messages
    Run-Checked $Iscc @("/DAppVersion=$version", "/DPayload=$payload", "/DBootstrapper=$WebView2Bootstrapper", "/DChsMessages=$messages", "/O$output", (Join-Path $PSScriptRoot 'StockLiveWallpaper.iss'))
}

& (Join-Path $PSScriptRoot 'Export-Release.ps1') -BuildDirectory $output -Destination $output -WithInstaller:([bool]$Iscc)
$stagePath = (Resolve-Path -LiteralPath $stage).Path
if ((Split-Path -Parent $stagePath) -ne (Resolve-Path -LiteralPath $output).Path -or
    (Split-Path -Leaf $stagePath) -notmatch '^\.build-[a-f0-9]{32}$') { throw 'Unexpected staging location.' }
Remove-Item -LiteralPath $stagePath -Recurse -Force
Write-Output $output
