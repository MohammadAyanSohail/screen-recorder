; Built by build.ps1. Installs for the current user only, so no administrator password is needed.
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{6B0B5C1E-3D0C-4E57-9A52-8E2C7D3B7F11}
AppName=Screen Recorder
AppVersion={#AppVersion}
AppPublisher=Screen Recorder contributors
DefaultDirName={localappdata}\Programs\Screen Recorder
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Older Windows versions cannot hide the notes from the recording.
MinVersion=10.0.19041
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
AppMutex=ScreenRec.SingleInstance
SetupIconFile=..\src\app.ico
UninstallDisplayIcon={app}\ScreenRecorder.exe
UninstallDisplayName=Screen Recorder
WizardStyle=modern
Compression=lzma2/normal
LZMANumBlockThreads=4
SolidCompression=no
OutputDir=..\dist
OutputBaseFilename=ScreenRecorderSetup

[Messages]
SelectTasksLabel2=Choose where you would like to find Screen Recorder, then click Next.

[Tasks]
Name: "desktop"; Description: "Add an icon to the desktop"; GroupDescription: "Shortcuts:"
Name: "taskbar"; Description: "Add to the taskbar (Windows needs one right-click from you, we will show you)"; GroupDescription: "Shortcuts:"

[Files]
Source: "..\dist\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\Screen Recorder"; Filename: "{app}\ScreenRecorder.exe"
Name: "{userdesktop}\Screen Recorder"; Filename: "{app}\ScreenRecorder.exe"; Tasks: desktop

[Run]
Filename: "{app}\ScreenRecorder.exe"; Parameters: "--pin-tip"; Description: "Open Screen Recorder and finish adding it to the taskbar"; Flags: nowait postinstall skipifsilent; Tasks: taskbar
Filename: "{app}\ScreenRecorder.exe"; Description: "Open Screen Recorder"; Flags: nowait postinstall skipifsilent; Tasks: not taskbar
