using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using GitSplice.Core.Updates;

namespace GitSplice.App.Services;

/// <summary>How this copy of GitSplice was installed; decides how an update is applied.</summary>
public enum InstallKind
{
    /// <summary>Run from a folder the installer did not create (portable zip, dotnet run).</summary>
    Portable,
    CurrentUser,
    AllUsers,
}

/// <summary>Checks GitHub releases for a newer version and installs it with the NSIS installer.</summary>
public static class UpdateService
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/Speedyjet/GitSplice/releases/latest";
    private const string InstallScopeFileName = "install-scope.txt";

    private static readonly HttpClient Http = CreateHttpClient();

    public static Version CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0);

    public static InstallKind DetectInstallKind()
    {
        if (!OperatingSystem.IsWindows()) return InstallKind.Portable;
        var scopeFile = Path.Combine(AppContext.BaseDirectory, InstallScopeFileName);
        if (!File.Exists(scopeFile)) return InstallKind.Portable;
        try
        {
            var scope = File.ReadAllText(scopeFile).Trim();
            return scope.Equals("allusers", StringComparison.OrdinalIgnoreCase) ? InstallKind.AllUsers : InstallKind.CurrentUser;
        }
        catch
        {
            return InstallKind.Portable;
        }
    }

    /// <summary>Returns the latest release when it is newer than this build, otherwise null.</summary>
    public static async Task<ReleaseInfo?> FindNewerReleaseAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Http.GetAsync(LatestReleaseUrl, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var release = ReadRelease(document.RootElement);
        return release != null && ReleaseVersion.IsNewer(release.Version, CurrentVersion) ? release : null;
    }

    private static ReleaseInfo? ReadRelease(JsonElement root)
    {
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        var version = ReleaseVersion.TryParseTag(tag);
        if (tag == null || version == null) return null;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.GetBoolean()) return null;

        var assets = new List<ReleaseAsset>();
        if (root.TryGetProperty("assets", out var assetArray))
        {
            foreach (var asset in assetArray.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                var url = asset.GetProperty("browser_download_url").GetString() ?? "";
                var size = asset.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : 0;
                var digest = asset.TryGetProperty("digest", out var digestElement) && digestElement.ValueKind == JsonValueKind.String
                    ? digestElement.GetString()
                    : null;
                assets.Add(new ReleaseAsset(name, url, size, ReleaseInfo.ParseSha256Digest(digest)));
            }
        }

        var pageUrl = root.TryGetProperty("html_url", out var page) ? page.GetString() ?? "" : "";
        var notes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() ?? "" : "";
        return new ReleaseInfo(tag, version, pageUrl, notes, assets);
    }

    /// <summary>
    /// Downloads the installer, checks its SHA-256 against the value GitHub publishes for the asset,
    /// and starts a silent install that reopens GitSplice when it is done. The caller must then exit
    /// so the installer can replace GitSplice.exe.
    /// </summary>
    public static async Task StartInstallAsync(ReleaseInfo release, InstallKind installKind, IProgress<double>? progress,
        CancellationToken cancellationToken = default)
    {
        var setup = release.WindowsSetup ?? throw new InvalidOperationException("This release has no Windows installer attached.");
        if (installKind == InstallKind.Portable) throw new InvalidOperationException("A portable copy cannot be updated in place.");

        var downloadFolder = Path.Combine(Path.GetTempPath(), "GitSplice-update");
        Directory.CreateDirectory(downloadFolder);
        var setupPath = Path.Combine(downloadFolder, Path.GetFileName(setup.Name));

        using (var response = await Http.GetAsync(setup.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            var totalBytes = response.Content.Headers.ContentLength ?? setup.Size;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = File.Create(setupPath);
            var buffer = new byte[81920];
            long copiedBytes = 0;
            int readBytes;
            while ((readBytes = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, readBytes), cancellationToken);
                copiedBytes += readBytes;
                if (totalBytes > 0) progress?.Report((double)copiedBytes / totalBytes);
            }
        }

        if (setup.Sha256 != null)
        {
            string actualHash;
            await using (var file = File.OpenRead(setupPath))
                actualHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
            if (actualHash != setup.Sha256)
            {
                File.Delete(setupPath);
                throw new InvalidOperationException(
                    $"The downloaded installer does not match the checksum published on GitHub.\nExpected {setup.Sha256}\nGot      {actualHash}");
            }
        }

        var scopeSwitch = installKind == InstallKind.AllUsers ? "/ALLUSERS" : "/CURRENTUSER";
        var installFolder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Process.Start(new ProcessStartInfo(setupPath)
        {
            // /D= must be the last argument and must not be quoted (NSIS rule).
            Arguments = $"/S {scopeSwitch} /RELAUNCH /D={installFolder}",
            UseShellExecute = true,
        });
    }

    public static void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GitSplice", CurrentVersion.ToString(3)));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
