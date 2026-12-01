using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// One saved state of a document.
public sealed record DocumentVersion(string FilePath, DateTimeOffset SavedAt, long Length)
{
    public byte[] ReadData() => File.ReadAllBytes(FilePath);
    public Design Load() => Design.Decode(ReadData());
}

/// The Windows counterpart of the Mac's Versions: a copy of the document is kept every time it is
/// saved, in <c>%LOCALAPPDATA%\Wheelhouse\Versions\&lt;hash of the file's path&gt;\</c>, so earlier
/// states can be browsed, restored or opened as copies. Saves that change nothing add no version;
/// the oldest versions are dropped beyond <see cref="MaxCount"/> or <see cref="MaxAge"/> (the newest
/// is always kept).
public sealed class VersionStore
{
    const string TimestampFormat = "yyyyMMdd'T'HHmmssfffffff'Z'";
    readonly TimeProvider _time;

    public VersionStore(string directory, int maxCount = 50, TimeSpan? maxAge = null, TimeProvider? time = null)
    {
        Directory = directory;
        MaxCount = Math.Max(1, maxCount);
        MaxAge = maxAge ?? TimeSpan.FromDays(90);
        _time = time ?? TimeProvider.System;
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wheelhouse", "Versions");

    public string Directory { get; }
    public int MaxCount { get; }
    public TimeSpan MaxAge { get; }

    /// The folder holding the versions of <paramref name="documentPath"/>.
    public string DirectoryFor(string documentPath)
    {
        var full = Path.GetFullPath(documentPath);
        if (OperatingSystem.IsWindows()) full = full.ToUpperInvariant(); // paths are case-insensitive there
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(full));
        return Path.Combine(Directory, Convert.ToHexStringLower(hash.AsSpan(0, 16)));
    }

    /// Keeps <paramref name="data"/> as the newest version of <paramref name="documentPath"/>.
    /// Returns null (and stores nothing) when it is identical to the newest version.
    public DocumentVersion? AddSnapshot(string documentPath, byte[] data)
    {
        var folder = DirectoryFor(documentPath);
        var existing = Versions(documentPath);
        if (existing.Count > 0 && existing[0].Length == data.LongLength && existing[0].ReadData().AsSpan().SequenceEqual(data)) return null;
        System.IO.Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "source.txt"), Path.GetFullPath(documentPath));
        var savedAt = _time.GetUtcNow();
        if (existing.Count > 0 && savedAt <= existing[0].SavedAt) savedAt = existing[0].SavedAt.AddTicks(1);
        var path = Path.Combine(folder, savedAt.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture) + DesignDocument.FileExtension);
        AtomicFile.Write(path, data);
        Prune(documentPath);
        return new DocumentVersion(path, savedAt, data.LongLength);
    }

    /// The versions of <paramref name="documentPath"/>, newest first.
    public IReadOnlyList<DocumentVersion> Versions(string documentPath)
    {
        var folder = DirectoryFor(documentPath);
        if (!System.IO.Directory.Exists(folder)) return [];
        var versions = new List<DocumentVersion>();
        foreach (var file in System.IO.Directory.EnumerateFiles(folder, "*" + DesignDocument.FileExtension))
        {
            if (!DateTimeOffset.TryParseExact(Path.GetFileNameWithoutExtension(file), TimestampFormat, CultureInfo.InvariantCulture,
                                              DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var savedAt))
            {
                continue;
            }
            versions.Add(new DocumentVersion(file, savedAt, new FileInfo(file).Length));
        }
        return versions.OrderByDescending(v => v.SavedAt).ToList();
    }

    /// Moves the versions of <paramref name="oldPath"/> to <paramref name="newPath"/> (the file was
    /// renamed or moved), joining any versions already kept for the new path.
    public void Move(string oldPath, string newPath)
    {
        var from = DirectoryFor(oldPath);
        var to = DirectoryFor(newPath);
        if (string.Equals(from, to, StringComparison.Ordinal) || !System.IO.Directory.Exists(from)) return;
        if (!System.IO.Directory.Exists(to))
        {
            System.IO.Directory.Move(from, to);
        }
        else
        {
            foreach (var file in System.IO.Directory.EnumerateFiles(from, "*" + DesignDocument.FileExtension))
            {
                var target = Path.Combine(to, Path.GetFileName(file));
                if (!File.Exists(target)) File.Move(file, target);
            }
            System.IO.Directory.Delete(from, recursive: true);
        }
        File.WriteAllText(Path.Combine(to, "source.txt"), Path.GetFullPath(newPath));
        Prune(newPath);
    }

    /// Drops versions beyond the count and age limits (never the newest).
    public void Prune(string documentPath)
    {
        var versions = Versions(documentPath);
        var cutoff = _time.GetUtcNow() - MaxAge;
        for (int i = 1; i < versions.Count; i++)
        {
            if (i >= MaxCount || versions[i].SavedAt < cutoff) File.Delete(versions[i].FilePath);
        }
    }
}
