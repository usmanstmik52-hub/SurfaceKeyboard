[Setup]
AppId={{6F1C2B7A-3D4E-4B8A-9C51-2A7E8D9F0B13}
AppName=Surface Keyboard
AppVersion=1.1.1
DefaultDirName={autopf}\Surface Keyboard
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
AppMutex=SurfaceKeyboard.SingleInstance
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=installer
OutputBaseFilename=SurfaceKeyboard-Setup
SetupIconFile=app.ico
UninstallDisplayIcon={app}\SurfaceKeyboard.exe
Compression=lzma2
SolidCompression=yes

[Files]
Source: "publish\SurfaceKeyboard.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Surface Keyboard"; Filename: "{app}\SurfaceKeyboard.exe"
Name: "{autodesktop}\Surface Keyboard"; Filename: "{app}\SurfaceKeyboard.exe"

[Run]
Filename: "{app}\SurfaceKeyboard.exe"; Description: "Jalankan Surface Keyboard"; Flags: nowait postinstall skipifsilent
