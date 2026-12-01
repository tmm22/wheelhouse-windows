using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// The studio's preview composite. Each test also writes its previews to
/// <c>$WHEELHOUSE_SNAPSHOT_DIR</c> (default: a temp folder) for looking at.
public class CutoutPreviewTests
{
    static int Distance(SKColor a, SKColor b) =>
        Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    [Fact]
    public Task LayersMatchTheMacPreview() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var logo = CutoutImages.Logo();
        var (model, id) = CutoutFixture.ModelWith(env, logo);
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        session.Feather = 0;
        await session.WhenIdleAsync();
        var keptPixel = RGBAColor.BrandOrange.ToSKColor();

        // After, with removed areas shown: the white background becomes a faint red-tinted ghost
        // over the checkerboard; kept pixels are untouched.
        using (var after = session.RenderPreview()!)
        {
            CutoutFixture.Save(after, "logo-colour-key.png");
            Assert.Equal((600, 400), (after.Width, after.Height));
            Assert.True(Distance(CutoutFixture.Pixel(after, 500, 200), keptPixel) <= 1);
            var ghost = CutoutFixture.Pixel(after, 3, 3); // a light checker square under white
            Assert.True(ghost.Red > ghost.Green + 20 && ghost.Red > ghost.Blue + 20, ghost.ToString());
        }

        // Removed areas hidden: just the checkerboard.
        session.ShowRemoved = false;
        using (var hidden = session.RenderPreview()!)
        {
            CutoutFixture.Save(hidden, "logo-colour-key-hidden.png");
            int cell = CutoutSession.CheckerCell(600, 400);
            Assert.Equal(SKColors.White, CutoutFixture.Pixel(hidden, cell + 1, 1));
            Assert.Equal(new SKColor(219, 219, 219), CutoutFixture.Pixel(hidden, 1, 1));
            Assert.True(Distance(CutoutFixture.Pixel(hidden, 500, 200), keptPixel) <= 1);
        }

        // A chosen backdrop replaces the checkerboard.
        session.Backdrop = CutoutBackdrop.Black;
        using (var black = session.RenderPreview()!)
        {
            CutoutFixture.Save(black, "logo-colour-key-black.png");
            Assert.Equal(SKColors.Black, CutoutFixture.Pixel(black, 3, 3));
            Assert.Equal(SKColors.White, CutoutFixture.Pixel(black, 180, 200)); // the enclosed middle stays
        }

        // Before: the untouched image.
        session.ShowOriginal = true;
        using (var before = session.RenderPreview(300)!)
        {
            CutoutFixture.Save(before, "logo-original.png");
            Assert.Equal((300, 200), (before.Width, before.Height));
            Assert.Equal(SKColors.White, CutoutFixture.Pixel(before, 3, 3));
        }
    });

    [Fact]
    public Task EveryChangeToTheLookRaisesPreviewChanged() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var logo = CutoutImages.Logo(120, 80);
        var (model, id) = CutoutFixture.ModelWith(env, logo);
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        await session.WhenIdleAsync();
        int changes = 0;
        session.PreviewChanged += (_, e) =>
        {
            Assert.Null(e.Region);
            changes++;
        };
        session.ShowOriginal = true;
        session.ShowRemoved = false;
        session.Backdrop = CutoutBackdrop.White;
        session.Backdrop = CutoutBackdrop.White;
        Assert.Equal(3, changes);
    });

    [Fact]
    public Task PhotoSubjectPreview() => UiThread.Run(async () =>
    {
        CutoutFixture.RequireModel();
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo();
        var (model, id) = CutoutFixture.ModelWith(env, photo);
        using var session = new CutoutSession(model, id);
        await session.WhenIdleAsync();
        Assert.Equal(2, session.Subjects.Count);
        using (var both = session.RenderPreview()!)
        {
            CutoutFixture.Save(both, "photo-subjects.png");
            Assert.True(Distance(CutoutFixture.Pixel(both, 216, 330), RGBAColor.BrandOrange.ToSKColor()) <= 2);
        }

        // Leave the panel out by clicking it, and erase a stripe through the disc.
        session.Click(new PointD(592, 318), 10);
        session.Brush = CutoutBrush.Erase;
        session.Paint(new PointD(100, 330), new PointD(340, 330), 12);
        session.FinishStroke();
        await session.WhenIdleAsync();
        using var discOnly = session.RenderPreview()!;
        CutoutFixture.Save(discOnly, "photo-disc-erased-stripe.png");
        var panel = CutoutFixture.Pixel(discOnly, 592, 318);
        Assert.True(panel.Red > panel.Blue, $"the panel is now a red-tinted ghost: {panel}");
        var stripe = CutoutFixture.Pixel(discOnly, 216, 330);
        Assert.True(Distance(stripe, RGBAColor.BrandOrange.ToSKColor()) > 40, stripe.ToString());
    });

    /// Real logos and photos from this computer, when present (written as snapshots only; the
    /// files are never part of the repository).
    [Fact]
    public Task LocalLogoLibraryPreviews() => UiThread.Run(async () =>
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop", "Production Designs", "Logo");
        var files = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.png").Order(StringComparer.Ordinal).Take(3).ToList()
            : [];
        Assert.SkipWhen(files.Count == 0, "The Wheelie Mods logo folder isn't on this computer.");
        using var env = new TestEnvironment();
        if (CutoutFixture.ModelFile is not null) BackgroundRemover.ModelPath = CutoutFixture.ModelFile;
        foreach (var file in files)
        {
            using var image = ImageImport.Decode(File.ReadAllBytes(file))!;
            var (model, id) = CutoutFixture.ModelWith(env, image);
            using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = CutoutFixture.ModelFile is not null });
            await session.WhenIdleAsync();
            using var preview = session.RenderPreview(900)!;
            CutoutFixture.Save(preview, $"local-{Path.GetFileNameWithoutExtension(file)}-{session.Mode}.png");
            Assert.InRange(session.KeptFraction, 0.001, 1);
        }
    });
}
