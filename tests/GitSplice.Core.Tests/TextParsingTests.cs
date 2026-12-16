using GitSplice.Core.GitHub;
using GitSplice.Core.Parsing;

namespace GitSplice.Core.Tests;

public static class TextParsingTests
{
    [Test]
    public static void GitHubRemoteUrls_Recognized()
    {
        var cases = new (string Url, string ExpectedFullName)[]
        {
            ("https://github.com/Speedyjet/GitSplice.git", "Speedyjet/GitSplice"),
            ("https://github.com/Speedyjet/GitSplice", "Speedyjet/GitSplice"),
            ("https://github.com/Speedyjet/GitSplice/", "Speedyjet/GitSplice"),
            ("http://github.com/a/b.git", "a/b"),
            ("https://oleh@github.com/a/b.git", "a/b"),
            ("https://oleh:token@github.com/a/b", "a/b"),
            ("https://GitHub.com/a/b.GIT", "a/b"),
            ("https://www.github.com/a/b", "a/b"),
            ("git@github.com:Speedyjet/GitSplice.git", "Speedyjet/GitSplice"),
            ("git@github.com:Speedyjet/GitSplice", "Speedyjet/GitSplice"),
            ("ssh://git@github.com/a/b.git", "a/b"),
            ("ssh://git@github.com:22/a/b.git", "a/b"),
            ("  https://github.com/a/b.git  ", "a/b"),
            ("https://github.com/Speedyjet/R.I.S.K.99", "Speedyjet/R.I.S.K.99"),
            ("https://github.com/my-org/my_repo.name", "my-org/my_repo.name"),
        };
        foreach (var (url, expected) in cases)
        {
            var parsed = GitHubRepoRef.TryParse(url, "origin");
            Assert.NotNull(parsed, $"should recognize {url}");
            Assert.Equal(expected, parsed!.FullName, url);
            Assert.Equal("origin", parsed.RemoteName);
        }
    }

    [Test]
    public static void NonGitHubRemoteUrls_Rejected()
    {
        var urls = new[]
        {
            "https://gitlab.com/a/b.git",
            "https://github.com.evil.example/a/b",
            "https://notgithub.com/a/b",
            "git@gitlab.com:a/b.git",
            "https://github.com/onlyowner",
            "https://github.com/a/b/tree/main",
            "https://github.com/",
            "git@github.com:",
            "ftp://github.com/a/b",
            "C:\\repos\\server.git",
            "/srv/git/project.git",
            "../remote.git",
            "",
        };
        foreach (var url in urls)
            Assert.Equal(null, GitHubRepoRef.TryParse(url, "origin"), $"should reject '{url}'");
    }

    [Test]
    public static void HunkHeaders()
    {
        Assert.True(TextParsing.TryParseHunkHeader("@@ -12,3 +14,5 @@ class Engine", out var oldRange, out var newRange));
        Assert.Equal(new TextParsing.LineRange(12, 3), oldRange);
        Assert.Equal(new TextParsing.LineRange(14, 5), newRange);

        Assert.True(TextParsing.TryParseHunkHeader("@@ -1 +1 @@", out oldRange, out newRange));
        Assert.Equal(new TextParsing.LineRange(1, 1), oldRange);
        Assert.Equal(new TextParsing.LineRange(1, 1), newRange);

        Assert.True(TextParsing.TryParseHunkHeader("@@ -0,0 +1,3 @@", out oldRange, out newRange));
        Assert.Equal(new TextParsing.LineRange(0, 0), oldRange);
        Assert.Equal(new TextParsing.LineRange(1, 3), newRange);

        Assert.True(TextParsing.TryParseHunkHeader("@@ -5,2 +4,0 @@ text with @@ inside", out oldRange, out newRange));
        Assert.Equal(new TextParsing.LineRange(4, 0), newRange);

        foreach (var invalidHeader in new[] { "@@ -a,1 +1 @@", "@@ +1 -1 @@", "@@ -1,2,3 +1 @@", "@@ -1 +1", "diff --git a/x b/x", "@@@ -1 -1 +1 @@@", "@@ -1,-2 +1 @@" })
            Assert.False(TextParsing.TryParseHunkHeader(invalidHeader, out _, out _), invalidHeader);
    }

    [Test]
    public static void DiffGitHeaders()
    {
        Assert.True(TextParsing.TryParseDiffGitHeader("diff --git a/src/a.cs b/src/a.cs", out var oldPath, out var newPath));
        Assert.Equal("src/a.cs", oldPath);
        Assert.Equal("src/a.cs", newPath);

        Assert.True(TextParsing.TryParseDiffGitHeader("diff --git a/old name.txt b/new name.txt", out oldPath, out newPath));
        Assert.Equal("old name.txt", oldPath);
        Assert.Equal("new name.txt", newPath);

        // A path that itself contains " b/" is still split correctly when both sides match.
        Assert.True(TextParsing.TryParseDiffGitHeader("diff --git a/x b/y.txt b/x b/y.txt", out oldPath, out newPath));
        Assert.Equal("x b/y.txt", oldPath);
        Assert.Equal("x b/y.txt", newPath);

        Assert.True(TextParsing.TryParseDiffGitHeader("diff --git a/f b/f\r", out oldPath, out _));
        Assert.Equal("f", oldPath);
        Assert.False(TextParsing.TryParseDiffGitHeader("diff --cc conflicted.txt", out _, out _));
    }

    [Test]
    public static void TrackingCounts()
    {
        Assert.Equal(2, TextParsing.NumberAfter("ahead 2", "ahead"));
        Assert.Equal(null, TextParsing.NumberAfter("ahead 2", "behind"));
        Assert.Equal(1, TextParsing.NumberAfter("ahead 2, behind 1", "behind"));
        Assert.Equal(15, TextParsing.NumberAfter("ahead 15, behind 3", "ahead"));
        Assert.Equal(null, TextParsing.NumberAfter("gone", "ahead"));
        Assert.Equal(null, TextParsing.NumberAfter("ahead x", "ahead"));
    }

    [Test]
    public static void ReflogSelectors()
    {
        Assert.Equal(3L, TextParsing.NumberInSelector("stash@{3}"));
        Assert.Equal(1733961234L, TextParsing.NumberInSelector("HEAD@{1733961234}"));
        Assert.Equal(null, TextParsing.NumberInSelector("HEAD"));
        Assert.Equal(null, TextParsing.NumberInSelector("HEAD@{}"));
        Assert.Equal(null, TextParsing.NumberInSelector("HEAD@{now}"));
        Assert.Equal("refs/heads/main", TextParsing.SelectorRefName("refs/heads/main@{2}"));
        Assert.Equal("HEAD", TextParsing.SelectorRefName("HEAD"));
    }

    [Test]
    public static void GitVersions()
    {
        Assert.Equal(new Version(2, 45, 1), TextParsing.ParseGitVersion("git version 2.45.1.windows.1"));
        Assert.Equal(new Version(2, 43, 0), TextParsing.ParseGitVersion("git version 2.43.0\n"));
        Assert.Equal(new Version(2, 39, 5), TextParsing.ParseGitVersion("git version 2.39.5 (Apple Git-154)"));
        Assert.Equal(new Version(2, 50, 0), TextParsing.ParseGitVersion("git version 2.50"));
        Assert.Equal(new Version(0, 0), TextParsing.ParseGitVersion("command not found"));
    }

    [Test]
    public static void RealGitVersion_IsDetected()
    {
        var version = new GitRunner().GetVersionAsync().GetAwaiter().GetResult();
        Assert.True(version >= new Version(2, 30), $"git {version}");
    }
}
