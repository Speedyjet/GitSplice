using System.Text.Json;

namespace GitSplice.App.Services;

public sealed class AppSettings
{
    public List<string> RecentRepositories { get; set; } = new();
    public string? LastRepository { get; set; }
    public string? GitPath { get; set; }
    public bool PullRebase { get; set; } = true;
    public bool DarkTheme { get; set; } = true;
    public bool RebaseAutostash { get; set; } = true;
    public bool RebaseUpdateRefs { get; set; } = true;
    public int LogLimit { get; set; } = 3000;
    public bool DiffSideBySide { get; set; }
    public double UiScale { get; set; } = 1.0;
    public bool DiffWholeFile { get; set; }
    /// <summary>GitHub token, encrypted with Windows DPAPI for the current user (plain base64 elsewhere).</summary>
    public string? GitHubTokenProtected { get; set; }
    public bool CheckForUpdates { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    /// <summary>A version the user chose to skip; it is not offered again.</summary>
    public string? SkippedVersion { get; set; }
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 880;

    private static string FilePath
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitSplice");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "settings.json");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            // Outside Windows the GitHub token is not encrypted (no DPAPI), so keep the file private to the user.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { }
    }

    public void AddRecent(string path)
    {
        RecentRepositories.RemoveAll(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase));
        RecentRepositories.Insert(0, path);
        if (RecentRepositories.Count > 15) RecentRepositories.RemoveRange(15, RecentRepositories.Count - 15);
        LastRepository = path;
        Save();
    }
}
