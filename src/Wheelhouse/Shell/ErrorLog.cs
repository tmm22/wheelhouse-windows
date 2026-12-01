using System.IO;
using System.Text;

namespace Wheelhouse.Shell;

/// Writes unexpected errors to <c>%LOCALAPPDATA%\Wheelhouse\Logs\errors.log</c> (newest last,
/// trimmed to the last 256 KB), so problems can be diagnosed after the fact.
public static class ErrorLog
{
    static readonly object Gate = new();

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wheelhouse", "Logs");

    public static void Write(string context, Exception error)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var path = Path.Combine(Folder, "errors.log");
                if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024)
                {
                    var text = File.ReadAllText(path);
                    File.WriteAllText(path, text[^(128 * 1024)..]);
                }
                var entry = new StringBuilder()
                    .Append('[').Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")).Append("] ")
                    .AppendLine(context)
                    .AppendLine(error.ToString())
                    .AppendLine();
                File.AppendAllText(path, entry.ToString());
            }
        }
        catch (Exception)
        {
            // Logging must never cause a second failure.
        }
    }
}
