# Test fixtures

`mac/` holds reference output written by the **Mac version's own code** (WheelhouseCore from
`canva-clone-for-mac`), so the Windows port can be checked against it:

| File | What it is |
| --- | --- |
| `everything.wheelhouse` | A design using every element type and style (Mac file format) |
| `everything@1x.png`, `@2x.png`, `-transparent.png` | `Renderer.makeImage` at 1×/2×, and without background |
| `everything.pdf` | `Renderer.makePDF` |
| `everything-outlined.svg`, `everything-text.svg` | `SVGExporter` with text as outlines / as `<text>` |
| `text-metrics.txt` | Core Text line breaks, origins and widths for the three text elements |
| `test-logo.svg` | The SVG imported as the vector element (CSS classes, arc, even-odd, stroke-only path) |
| `frames.wheelhouse` | Every ready-made frame, labelled, each holding the same synthetic photo (sky, hill and sun) |
| `frames-outlines.txt` | The window (clip) and border paths the Mac's `SVGExporter` wrote for each frame in `frames.wheelhouse` |

The text uses Arial, Georgia and Times New Roman, which are installed on both macOS and Windows,
so renders should match closely (glyph rasterisation differs slightly between platforms).
