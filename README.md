<img src="assets/icon.svg" width="64" height="64" alt="">

# Wheelhouse for Windows

The Windows version of **Wheelhouse**, the Wheelie Mods design studio for social posts, product labels, stickers, flyers and engraving plates, built around your own logo library.

It is a native Windows app (WPF on .NET 10, Windows 11 Fluent styling) with the same features as the Mac version, and it opens and saves the same `.wheelhouse` files, so designs move freely between the two.

Everything runs on your PC. Background removal uses an on-device AI model, and no image, font or logo is ever uploaded.

## Installing

1. Open the latest successful run under **Actions ▸ Windows** in this repository and download **Wheelhouse-installers**.
2. Run `Wheelhouse-Setup-…-x64.exe` (most PCs) or `…-arm64.exe` (Arm laptops such as Surface Pro X or Snapdragon PCs).
3. The installer isn't code-signed yet, so Windows SmartScreen may say "Windows protected your PC". Choose **More info ▸ Run anyway**.

It installs for your user account only (no administrator password needed) and makes `.wheelhouse` files open in Wheelhouse.

## Differences from the Mac version

The feature set is the same. Where macOS and Windows do things differently, Wheelhouse follows Windows:

| Mac | Windows |
| --- | --- |
| ⌘ shortcuts | Ctrl shortcuts (Ctrl+Y or Ctrl+Shift+Z to redo) |
| Option-drag to duplicate | Ctrl-drag or Alt-drag |
| Autosave and Versions | Autosave with crash recovery, and **File ▸ Browse Versions…** for earlier saves |
| Apple Vision background removal | On-device ONNX model (BiRefNet/IS-Net) |
| Logo folder `~/Desktop/Production Designs/Logo` | `Desktop\Production Designs\Logo` (changeable in Settings) |
| VoiceOver labels | Narrator / UI Automation names |

Fonts: documents made on a Mac that use Mac-only fonts (such as Helvetica Neue) show with the closest Windows font. Fonts installed on both (Arial, Georgia, Times New Roman, Verdana…) look the same.

## Building

The core library and its tests are cross-platform; the app itself only runs on Windows.

```sh
dotnet test --project tests/Wheelhouse.Core.Tests     # works on Windows, macOS and Linux
dotnet build Wheelhouse.slnx                          # the WPF app also compiles on macOS
```

On Windows:

```powershell
./scripts/fetch-model.ps1                  # downloads the background-removal model into models/
./scripts/ci/publish.ps1                   # self-contained builds in publish/x64 and publish/arm64
publish/x64/Wheelhouse.exe
```

Every push to `main` runs the **Windows** workflow on GitHub's Windows machines: it runs the tests, builds both installers, launches the app in light and dark mode, runs the automated walkthrough and uploads screenshots.

## Project layout

```
src/Wheelhouse.Core/      Model, .wheelhouse format, geometry, SVG import/export, SkiaSharp renderer,
                          text layout, imaging and background removal, logo library (cross-platform)
src/Wheelhouse.Editor/    Editing engine: selection, every operation, undo/redo, documents (cross-platform)
src/Wheelhouse/           The WPF app: windows, menus, canvas, sidebar, inspector, Cut-out Studio, export
tests/                    Unit tests; Fixtures/mac holds reference output from the Mac version
installer/                Inno Setup script
scripts/                  Model download, CI publish and screenshot helpers
```

Design units are CSS pixels (96 per inch), with y pointing down, the same as the Mac version and SVG.
