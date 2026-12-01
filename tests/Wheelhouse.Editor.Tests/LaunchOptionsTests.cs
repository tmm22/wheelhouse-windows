using Xunit;

namespace Wheelhouse.Editor.Tests;

public class LaunchOptionsTests
{
    [Fact]
    public void FilesAndOptionsAreRecognised()
    {
        var cwd = Path.Combine(Path.GetTempPath(), "launch");
        var options = LaunchOptions.Parse(["Poster.wheelhouse", "--snapshot-dir", "shots", "--theme", "DARK", "--new", "--unknown", "/abs/logo.svg"], cwd);
        Assert.Equal([Path.Combine(cwd, "Poster.wheelhouse"), Path.GetFullPath("/abs/logo.svg", cwd)], options.Files);
        Assert.Equal(Path.Combine(cwd, "shots"), options.SnapshotDirectory);
        Assert.Equal(ThemeOverride.Dark, options.Theme);
        Assert.True(options.NewDesign);
    }

    [Fact]
    public void MissingValuesAreIgnored()
    {
        var options = LaunchOptions.Parse(["--theme", "sepia", "--snapshot-dir"]);
        Assert.Null(options.Theme);
        Assert.Null(options.SnapshotDirectory);
        Assert.Empty(options.Files);
        Assert.False(options.NewDesign);
    }

    [Fact]
    public void OptionsSurviveTheHandOverToTheRunningCopy()
    {
        // Fully qualified on every platform ("/work" isn't on Windows).
        var work = Path.Combine(Path.GetTempPath(), "work");
        var elsewhere = Path.Combine(Path.GetTempPath(), "elsewhere");
        var options = LaunchOptions.Parse(["a.wheelhouse", "--theme", "light", "--new"], work);
        var again = LaunchOptions.Parse(options.ToArguments(), elsewhere);
        Assert.Equal(options.Files, again.Files);
        Assert.Equal(options.Theme, again.Theme);
        Assert.True(again.NewDesign);
    }
}
