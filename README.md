<img src="assets/icon.svg" width="64" height="64" alt="">

# Wheelhouse for Windows

The Windows version of **Wheelhouse**, the Wheelie Mods design studio for social posts, product labels, stickers, flyers and engraving plates, built around your own logo library.

It is a native Windows app (WPF on .NET 10, Windows 11 Fluent styling) with the same features as the Mac version, and it opens and saves the same `.wheelhouse` files, so designs move freely between the two.

Everything runs on your PC. Background removal uses an on-device AI model, and no image, font or logo is ever uploaded.

## Installing

1. Open **Releases** in this repository (right-hand side of the repository page) and download the installer from the latest release: `Wheelhouse-Setup-…-x64.exe` for most PCs, or `…-arm64.exe` for Arm laptops (Surface Pro X, Snapdragon PCs). Builds of every change are also under **Actions ▸ Windows ▸ Wheelhouse-installers**.
2. Run the installer.
3. The installer isn't code-signed yet, so Windows SmartScreen may say "Windows protected your PC". Choose **More info ▸ Run anyway**.

It installs for your user account only (no administrator password needed), makes `.wheelhouse` files open in Wheelhouse, and adds Wheelhouse to File Explorer's **Open with** menu for SVGs and images (which start a new design) without making it their default app.

HEIC photos (what iPhones take) open once Windows has Microsoft's free **HEIF Image Extensions** from the Microsoft Store (iPhone photos also need **HEVC Video Extensions**); Wheelhouse offers the Store page when it meets one it can't read.

## Differences from the Mac version

The feature set is the same. Where macOS and Windows do things differently, Wheelhouse follows Windows:

| Mac | Windows |
| --- | --- |
| ⌘ shortcuts | Ctrl shortcuts (Ctrl+Y or Ctrl+Shift+Z to redo). Ctrl+Alt shortcuts give way while you type in a text field, so AltGr characters (@, €, { …) type normally |
| ⌘K or Return to crop a photo on the canvas | Ctrl+Shift+X or Enter (double-clicking the photo works on both) |
| Frames panel (⌘3), **Frame ▸ Put Photo in Frame** (⌥⌘P) | Ctrl+3 (Text and Layers move to Ctrl+4 and Ctrl+5) and Ctrl+Alt+P. Drop photos from File Explorer onto a frame. Enter or Ctrl+Shift+X moves and zooms a framed photo (Return or ⌘K on the Mac); + and − zoom it and the arrow keys slide it |
| Text menu: ⇧⌘X strikethrough, ⇧⌘L/C/R/J alignment | Alt+Shift+5 strikethrough and Alt+Shift+L/C/R/J alignment (Ctrl+Shift+X crops and Ctrl+Shift+R rotates). The rest match with Ctrl for ⌘: Ctrl+B/I/U, Ctrl+Shift+K all caps, Ctrl+Shift+> and < size, Ctrl+Alt+. and , letter spacing, Ctrl+Alt+Up/Down line spacing. They work while you type on the canvas too, except the Ctrl+Alt ones (AltGr) |
| Option-drag to duplicate | Alt-drag, or Ctrl-drag once the pointer has moved 8 pixels (Ctrl-click also adds to the selection, so a shaky click doesn't make a copy) |
| Autosave and Versions | Autosave with crash recovery, and **File ▸ Browse Versions…** for earlier saves. Signing out or restarting Windows keeps unsaved designs for the next launch (Windows first offers to go back and save them) |
| Windows reopen when the app starts | The designs that were open reopen when Wheelhouse starts without a file (turn off in Settings) |
| Page Setup | **File ▸ Page Setup…**: paper, orientation, margins and actual size, shrink to fit or fit to page, with a preview. Printing is vector, like the Mac |
| Colour panel magnifier | **Pick colour from screen** in the colour picker (or press I): click anywhere, or move with the arrow keys and press Enter |
| Apple Vision background removal | On-device IS-Net model via ONNX Runtime (see `models/README.md`) |
| Logo folder `~/Desktop/Production Designs/Logo` | `Desktop\Production Designs\Logo` (changeable in Settings) |
| VoiceOver labels | Narrator / UI Automation names |

Fonts: documents made on a Mac that use Mac-only fonts (such as Helvetica Neue) show with the closest Windows font. Fonts installed on both (Arial, Georgia, Times New Roman, Verdana…) look the same. Fonts installed "for this user only" work everywhere too, including the font list and text being edited. New letters frames use Impact, and new frame captions Ink Free, where the Mac's Helvetica Neue Condensed Black and Marker Felt aren't installed; frames made on a Mac keep their fonts.

While you edit text on the canvas, letter spacing, outlines, text effects and gradients are hidden until you finish (Windows' text box can't show them); the lines stay exactly where they print. Curved text is typed straight, centred where it sits, and curves again when you finish, as on the Mac.

## Building

The core library and its tests are cross-platform; the app itself only runs on Windows.

```sh
dotnet test --project tests/Wheelhouse.Core.Tests     # works on Windows and macOS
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
