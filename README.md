# Screen Recorder

Record your screen and your voice on Windows, with speaker's notes that only you can see.

- Your notes and the pause/stop controls **never appear in the video**. Whatever is behind them does, with no black rectangles.
- Move, resize, fade and auto-scroll the notes while you record.
- Everything stays on your PC: no account, no uploads.

## Install

1. Download **ScreenRecorderSetup.exe** from the [latest release](https://github.com/MohammadAyanSohail/screen-recorder/releases/latest).
2. Open it, choose whether you want a desktop icon and a taskbar icon, and click Next. Nothing else needs to be installed.

Windows may say "Windows protected your PC", because the installer is not signed with a paid certificate.
Click **More info**, then **Run anyway**.

Windows does not let installers pin to the taskbar by themselves, so for that option the app shows you the one right-click it takes.

Needs 64-bit Windows 11, or Windows 10 version 2004 or newer.

## Use

1. Say something and check that the green bar moves.
2. Type or paste your notes in the notes window, or open a text file.
3. Press **Start recording**. Recording begins after a 3-second countdown.
4. Press **Stop** on the small control bar. The MP4 is saved in `Videos\Screen Recordings`, unless you change the folder.

| While recording | Shortcut |
|---|---|
| Pause / resume | Ctrl+Shift+F9 |
| Stop | Ctrl+Shift+F10 |
| Show / hide notes | Ctrl+Shift+F11 |

- To edit your notes, pause first.
- The mouse pointer is left out of the video while it is over the notes or controls.
- It records your microphone, not the sound playing on the PC.
- If the PC crashes while recording, the video is rescued the next time you open the app.
- Notes and settings are kept in `%LocalAppData%\ScreenRecorder`. Uninstalling leaves them and your recordings in place.

## Build it yourself

With the [.NET 8 SDK](https://dotnet.microsoft.com/download) or newer installed, run this in the project folder:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

It downloads ffmpeg and Inno Setup, checks them, and creates `dist\ScreenRecorderSetup.exe`.

Before changing how windows are hidden, read the comment in [src/Privacy.cs](src/Privacy.cs). Windows 10 has a bug that brings
back black rectangles if it is done differently.

## Licence

[MIT](LICENSE). The installer also contains ffmpeg (GPL) and .NET (MIT); see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
