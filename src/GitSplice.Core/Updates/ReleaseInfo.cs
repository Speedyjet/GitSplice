namespace GitSplice.Core.Updates;

/// <summary>A release version taken from a tag such as "v0.4.3" or "0.3".</summary>
public static class ReleaseVersion
{
    /// <summary>
    /// Reads "v1.2.3", "V1.2", "1.2.3" or "1.2.3-beta" (the suffix is ignored).
    /// Returns null for tags that are not versions, such as "Initial".
    /// </summary>
    public static Version? TryParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];

        var suffixStart = text.IndexOfAny(new[] { '-', '+' });
        if (suffixStart >= 0) text = text[..suffixStart];

        var parts = text.Split('.');
        if (parts.Length is < 2 or > 3) return null;
        var numbers = new int[3];
        for (var partIndex = 0; partIndex < parts.Length; partIndex++)
        {
            var part = parts[partIndex];
            if (part.Length == 0 || !part.All(char.IsAsciiDigit) || !int.TryParse(part, out numbers[partIndex]))
                return null;
        }
        return new Version(numbers[0], numbers[1], numbers[2]);
    }

    /// <summary>Compares only major.minor.build, so 0.4.3 and 0.4.3.0 are the same version.</summary>
    public static bool IsNewer(Version candidate, Version current) =>
        Normalize(candidate).CompareTo(Normalize(current)) > 0;

    private static Version Normalize(Version version) =>
        new(version.Major, Math.Max(version.Minor, 0), Math.Max(version.Build, 0));
}

public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size, string? Sha256);

public sealed record ReleaseInfo(string Tag, Version Version, string PageUrl, string Notes, IReadOnlyList<ReleaseAsset> Assets)
{
    private const string SetupPrefix = "GitSplice-Setup-";

    /// <summary>The Windows installer attached to the release, if there is one.</summary>
    public ReleaseAsset? WindowsSetup =>
        Assets.FirstOrDefault(asset =>
            asset.Name.StartsWith(SetupPrefix, StringComparison.OrdinalIgnoreCase)
            && asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// GitHub reports asset checksums as "sha256:&lt;hex&gt;". Returns the lowercase hex part,
    /// or null when the value is missing or not a SHA-256 digest.
    /// </summary>
    public static string? ParseSha256Digest(string? digest)
    {
        const string prefix = "sha256:";
        if (digest == null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var hex = digest[prefix.Length..].Trim().ToLowerInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : null;
    }
}
