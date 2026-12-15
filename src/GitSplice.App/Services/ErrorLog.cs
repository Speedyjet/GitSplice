using System.Diagnostics;
using System.Text;

namespace GitSplice.App.Services;

/// <summary>Appends errors (and failed git commands) to %LOCALAPPDATA%\GitSplice\logs\gitsplice.log.</summary>
public static class ErrorLog
{
    private static readonly object Gate = new();

    public static string Folder
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitSplice", "logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string FilePath => Path.Combine(Folder, "gitsplice.log");

    public static void Write(string context, string details)
    {
        try
        {
            lock (Gate)
            {
                var path = FilePath;
                // Keep the log small: start over above 2 MB (the previous file is kept as .old).
                if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
                    File.Move(path, path + ".old", overwrite: true);
                var sb = new StringBuilder();
                sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("] ")
                  .Append("v").Append(typeof(ErrorLog).Assembly.GetName().Version?.ToString(3)).Append(' ')
                  .Append(context).Append('\n')
                  .Append(details.TrimEnd()).Append("\n\n");
                File.AppendAllText(path, sb.ToString());
            }
        }
        catch { /* logging must never throw */ }
    }

    public static void Write(string context, Exception ex) => Write(context, ex.ToString());

    public static void OpenFolder()
    {
        try { Process.Start(new ProcessStartInfo(Folder) { UseShellExecute = true }); } catch { }
    }
}
