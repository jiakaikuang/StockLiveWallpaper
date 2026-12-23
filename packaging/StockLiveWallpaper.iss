#define AppName "Stock Live Wallpaper"
#ifndef AppVersion
  #error Pass /DAppVersion with the version of the application payload.
#endif
#ifndef Payload
  #error Pass /DPayload with the directory containing the executable and notices.
#endif
#ifndef Bootstrapper
  #error Pass /DBootstrapper with the Microsoft Evergreen WebView2 bootstrapper.
#endif
#ifndef ChsMessages
  #error Pass /DChsMessages with the Chinese Simplified Inno Setup message file.
#endif

[Setup]
AppId=StockLiveWallpaper.0EAE68F2-29A7-4059-A895-6B4CF1ABA293
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\StockLiveWallpaper
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DefaultDialogFontName=Segoe UI
UninstallDisplayIcon={app}\StockLiveWallpaper.exe
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
OutputBaseFilename=StockLiveWallpaper-{#AppVersion}-win-x64-Setup
CloseApplications=yes
CloseApplicationsFilter=StockLiveWallpaper.exe

[Languages]
Name: "zhcn"; MessagesFile: "{#ChsMessages}"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
en.WebViewError=The Microsoft Edge WebView2 Runtime installer exited with code %1. Install the Evergreen Runtime and retry.
zhcn.WebViewError=Microsoft Edge WebView2 运行时安装失败（退出代码 %1）。请安装 Evergreen 运行时后重试。

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Bootstrapper}"; DestName: "MicrosoftEdgeWebview2Setup.exe"; Flags: dontcopy

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\StockLiveWallpaper.exe"

[Code]
const
  WebViewKey = 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  LoginKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function HasWebViewIn(const Root: Integer): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(Root, WebViewKey, 'pv', Version) and
            (Version <> '') and (Version <> '0.0.0.0');
end;

function HasWebView: Boolean;
begin
  Result := HasWebViewIn(HKLM32) or HasWebViewIn(HKLM64) or
            HasWebViewIn(HKCU32) or HasWebViewIn(HKCU64);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
begin
  Result := '';
  if HasWebView then exit;
  ExitCode := -1;
  ExtractTemporaryFile('MicrosoftEdgeWebview2Setup.exe');
  if not Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) then
    Result := FmtMessage(CustomMessage('WebViewError'), [IntToStr(ExitCode)])
  else if not HasWebView then
    Result := FmtMessage(CustomMessage('WebViewError'), [IntToStr(ExitCode)]);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Registered: String;
begin
  if (Step = usUninstall) and RegQueryStringValue(HKCU, LoginKey, 'StockLiveWallpaper', Registered) and
      (CompareText(Registered, '"' + ExpandConstant('{app}\StockLiveWallpaper.exe') + '" --tray') = 0) then
    RegDeleteValue(HKCU, LoginKey, 'StockLiveWallpaper');
end;
