using GitSplice.Core.Updates;

namespace GitSplice.Core.Tests;

public static class UpdateTests
{
    [Test]
    public static void ReleaseTags_AreReadAsVersions()
    {
        var cases = new (string Tag, string? Expected)[]
        {
            ("v0.4.3", "0.4.3"),
            ("0.4.3", "0.4.3"),
            ("V1.2", "1.2.0"),
            ("0.3", "0.3.0"),
            ("v2.0.0-beta.1", "2.0.0"),
            ("v1.0.0+build7", "1.0.0"),
            (" v0.5.0 ", "0.5.0"),
            ("Initial", null),
            ("", null),
            ("v", null),
            ("1", null),
            ("1.2.3.4", null),
            ("1..2", null),
            ("v1.x", null),
            ("１.２.３", null), // full-width digits are not version digits
        };
        foreach (var (tag, expected) in cases)
        {
            var parsed = ReleaseVersion.TryParseTag(tag);
            Assert.Equal(expected, parsed?.ToString(3), $"tag '{tag}'");
        }
    }

    [Test]
    public static void NewerVersion_IsDetected()
    {
        Assert.True(ReleaseVersion.IsNewer(new Version(0, 5, 0), new Version(0, 4, 3)), "0.5.0 > 0.4.3");
        Assert.True(ReleaseVersion.IsNewer(new Version(0, 4, 10), new Version(0, 4, 9)), "0.4.10 > 0.4.9");
        Assert.True(ReleaseVersion.IsNewer(new Version(1, 0, 0), new Version(0, 99, 99)), "1.0.0 > 0.99.99");
        Assert.False(ReleaseVersion.IsNewer(new Version(0, 4, 3), new Version(0, 4, 3, 0)), "same version with a revision");
        Assert.False(ReleaseVersion.IsNewer(new Version(0, 4, 2), new Version(0, 4, 3)), "older");
        Assert.False(ReleaseVersion.IsNewer(new Version(0, 3), new Version(0, 3, 0)), "0.3 == 0.3.0");
    }

    [Test]
    public static void Sha256Digest_IsParsed()
    {
        var hex = new string('a', 64);
        Assert.Equal(hex, ReleaseInfo.ParseSha256Digest("sha256:" + hex), "plain");
        Assert.Equal(hex, ReleaseInfo.ParseSha256Digest("SHA256:" + hex.ToUpperInvariant()), "upper case");
        Assert.Equal(null, ReleaseInfo.ParseSha256Digest(null), "missing");
        Assert.Equal(null, ReleaseInfo.ParseSha256Digest("sha1:" + new string('a', 40)), "other algorithm");
        Assert.Equal(null, ReleaseInfo.ParseSha256Digest("sha256:abc"), "too short");
        Assert.Equal(null, ReleaseInfo.ParseSha256Digest("sha256:" + new string('z', 64)), "not hex");
    }

    [Test]
    public static void WindowsSetup_IsPickedFromAssets()
    {
        var release = new ReleaseInfo("v0.5.0", new Version(0, 5, 0), "https://example.invalid", "", new[]
        {
            new ReleaseAsset("GitSplice-0.5.0-win-x64-portable.zip", "u1", 1, null),
            new ReleaseAsset("GitSplice-Setup-0.5.0.exe", "u2", 2, null),
        });
        Assert.Equal("u2", release.WindowsSetup?.DownloadUrl, "setup asset");
        var withoutSetup = release with { Assets = new[] { new ReleaseAsset("notes.txt", "u3", 3, null) } };
        Assert.Equal(null, withoutSetup.WindowsSetup, "no setup asset");
    }
}
