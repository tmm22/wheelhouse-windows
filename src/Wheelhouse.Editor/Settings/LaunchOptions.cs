namespace Wheelhouse.Editor;

/// Light or dark appearance forced from the command line (otherwise Windows' setting is followed).
public enum ThemeOverride { Light, Dark }

/// What Wheelhouse was started with:
/// <c>Wheelhouse.exe [files…] [--new] [--snapshot-dir &lt;dir&gt;] [--theme dark|light]</c>.
/// Files are designs to open, or SVGs/images to start new designs from. <c>--snapshot-dir</c> and
/// <c>--theme</c> are for the automated UI walkthrough; <c>--new</c> is the Jump List's New Design task.
public sealed record LaunchOptions
{
    public static LaunchOptions Empty { get; } = new();

    /// Full paths of the files to open.
    public IReadOnlyList<string> Files { get; init; } = [];
    /// Open a new, empty design window.
    public bool NewDesign { get; init; }
    /// Folder for the automated walkthrough's screenshots.
    public string? SnapshotDirectory { get; init; }
    public ThemeOverride? Theme { get; init; }

    /// Parses command-line arguments. Relative paths are resolved against <paramref name="workingDirectory"/>;
    /// unknown options are ignored.
    public static LaunchOptions Parse(IReadOnlyList<string> args, string? workingDirectory = null)
    {
        var baseDirectory = workingDirectory ?? Environment.CurrentDirectory;
        var files = new List<string>();
        bool newDesign = false;
        string? snapshots = null;
        ThemeOverride? theme = null;
        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "--new":
                    newDesign = true;
                    break;
                case "--snapshot-dir" when i + 1 < args.Count:
                    snapshots = Path.GetFullPath(args[++i], baseDirectory);
                    break;
                case "--theme" when i + 1 < args.Count:
                    theme = args[++i].ToLowerInvariant() switch
                    {
                        "dark" => ThemeOverride.Dark,
                        "light" => ThemeOverride.Light,
                        _ => theme,
                    };
                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 0) break;
                    files.Add(Path.GetFullPath(arg.Trim('"'), baseDirectory));
                    break;
            }
        }
        return new LaunchOptions { Files = files, NewDesign = newDesign, SnapshotDirectory = snapshots, Theme = theme };
    }

    /// The options as arguments again (used to hand a launch over to the running instance).
    public IReadOnlyList<string> ToArguments()
    {
        var args = new List<string>(Files);
        if (NewDesign) args.Add("--new");
        if (SnapshotDirectory is { } dir) args.AddRange(["--snapshot-dir", dir]);
        if (Theme is { } t) args.AddRange(["--theme", t == ThemeOverride.Dark ? "dark" : "light"]);
        return args;
    }
}
