# Background-removal model

The Mac version finds subjects with Apple's Vision framework. Windows has no equivalent, so
Wheelhouse runs a salient-object model on the CPU with ONNX Runtime instead. Everything still
happens on the computer; nothing is uploaded.

| | |
| --- | --- |
| File | `isnet-general-use.onnx` |
| Model | ISNet, "general use" weights ([DIS, Qin et al. 2022](https://github.com/xuebinqin/DIS)) |
| Licence | Apache-2.0 (commercial use allowed) |
| Download | <https://github.com/danielgatis/rembg/releases/download/v0.0.0/isnet-general-use.onnx> |
| Size | 178,648,008 bytes |
| SHA-256 | `60920e99c45464f2ba57bee2ad08c919a52bbf852739e96947fbb4358c0d964a` |

The `.onnx` file is not committed (it's git-ignored). Fetch it with:

```sh
scripts/fetch-model.sh                      # macOS / Linux, into ./models
scripts/fetch-model.sh path/to/folder       # anywhere else
```

```powershell
scripts\fetch-model.ps1                     # Windows / CI, into .\models
scripts\fetch-model.ps1 -Destination out\models
```

Both scripts skip the download when the file is already there and refuse a file whose SHA-256
doesn't match.

## How the app finds it

`BackgroundRemover` loads `SaliencyModel.DefaultPath`, which is
`<folder of the app>\models\isnet-general-use.onnx` (`AppContext.BaseDirectory`), unless
`BackgroundRemover.ModelPath` names another file. The Windows app copies the model into its
output, for example:

```xml
<None Include="..\..\models\isnet-general-use.onnx" Link="models\isnet-general-use.onnx"
      CopyToOutputDirectory="PreserveNewest" Condition="Exists('..\..\models\isnet-general-use.onnx')" />
```

If the file is missing, subject detection throws `BackgroundRemovalException` with
`BackgroundRemovalError.ModelUnavailable` (Colour Key and the brushes keep working), and
`BackgroundRemover.IsModelAvailable` is false. The model tests in
`tests/Wheelhouse.Core.Tests/BackgroundRemovalTests.cs` find it in this folder (or through
`WHEELHOUSE_MODEL_PATH`) and are skipped when it isn't there.

## Why ISNet

Two commercially licensable models were measured on the development Mac (Apple M1, 8 GB,
ONNX Runtime 1.32, CPU execution provider, 1024 × 1024 input). BRIA's RMBG models were not
considered: their licence is non-commercial.

| Model (rembg release file) | Licence | Size | Load | Inference, 1024² | Peak memory |
| --- | --- | --- | --- | --- | --- |
| BiRefNet general "lite" (`BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx`) | MIT | 224 MB | 0.8–1.3 s | **13–41 s** (13–14 s at best with the memory arena off; 15–20 s on photos) | 7.3–13 GB (the 8 GB Mac swaps) |
| ISNet general use (`isnet-general-use.onnx`) | Apache-2.0 | 179 MB | 0.2–1.3 s | **1.15–1.6 s** | about 1.1 GB for the whole process, including a decoded 12-megapixel photo |

BiRefNet-lite (published as `birefnet-general-lite` in rembg, whose file is the swin-tiny one
above) gives slightly cleaner, more confident masks, but it is more than twice the ~6 s budget at
best and needs more memory than many PCs have, so ISNet is the default. With ISNet, complete
subject detection — decode, model, splitting into subjects and full-resolution masks — takes
1.2–2 s for 1–12 megapixel photos and about 2.8 s for a 36-megapixel image on the same Mac.

Quality was checked by eye on local photos (people, a car, a beach wheelchair, a room, a small
part on a speckled bench) and on the Wheelie Mods logo PNGs: subjects are cut out cleanly, with
soft edges that stay smooth when the 1024² prediction is scaled up to 12 megapixels. Images with
no subject (landscapes, flat colours, gradients) are reported as "no clear subject".

## Pre- and post-processing

Matches the model's training, plus a few steps that make the result behave like Vision's:

1. **Input.** Photos are stretched to 1024 × 1024 (as ISNet was trained). Artwork — a mostly
   transparent border, or a border that is almost all one colour — is instead letterboxed into
   the square with an 8 % margin of that background, so lettering that touches the image edge
   isn't mistaken for background. Transparent areas are filled with white behind dark or
   colourful artwork and black behind light artwork. Pixels are scaled to 0…1, centred with
   mean 0.5 and standard deviation 1, and passed as planar RGB.
2. **Output.** The first output (`output_image`, 1 × 1 × 1024 × 1024) is already a probability
   (the export includes the sigmoid), so it is only clamped to 0…1 — no min–max stretching, which
   would turn an empty prediction into a false subject.
3. **Subjects.** Vision reports separate subject instances that Cut-out Studio lets the user
   pick. The prediction is resampled to a grid matching the image's aspect ratio (longest side up
   to 1024). Areas above 50 % are solid parts; parts less than 3 % of the image apart are grouped
   (letters of a word stay one subject), parts smaller than 0.15 % of the image (or 1 % of the
   largest part) are dropped as specks, and at most eight subjects are kept, largest first
   (extra parts join their nearest subject). Every soft pixel belongs to its nearest subject, so
   each subject keeps its anti-aliased edge; faint areas more than 2 % of the image away from any
   solid part fade out instead of leaving ghosts. The grid of subject numbers is the label map
   used for clicking subjects.
4. **Full resolution.** The prediction and each subject's share of it are resized to the image's
   size with a Catmull-Rom filter (smooth, no blockiness), and pixels that are already fully
   transparent in the image are cleared.
