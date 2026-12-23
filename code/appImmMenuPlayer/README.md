# IMM Player (Windows menu shell)

`appImmViewer` plays `.imm` files, but it has no file menu. This small Windows shell adds a minimal menu on top of the existing viewer:

- **File → Open…** (`Ctrl+O`)
- **File → Close playback**
- **File → Exit**
- **Playback → Continue**, also **Space** or **Enter**, when a piece waits at a stop marker
- drag and drop of a `.imm` file
- optional command line: `ImmPlayer.exe path\to\file.imm`

Playback still uses the reference player in `appImmViewer`.

## Build

From PowerShell:

```powershell
cd code\appImmMenuPlayer
.\build.ps1
```

This uses the .NET Framework C# compiler that ships with Windows.

## Run

`ImmPlayer.exe` looks for `appImmViewer_Release.exe` in:

1. `code\appImmMenuPlayer\engine\`
2. `code\appImmMenuPlayer\`
3. `code\appImmViewer\exe\`

Build the native viewer with `code\projects\windows\imm.sln`, or copy a Windows ImmViewer build plus its DLLs into `engine\`. Keep `settings.json` next to `ImmPlayer.exe`.

The generated playback config is written to `settings-play.json` beside the viewer executable.
