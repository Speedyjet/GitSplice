using System.Diagnostics;

namespace GitSplice.Core.Tests;

public static class SearchTests
{
    [Test]
    public static async Task SearchModes_FindTheRightCommits()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("car.cs", "int speed = 100;\n", "Add car");
        await testRepo.CommitFile("car.cs", "int speed = 100;\nint gripLevel = 3;\n", "Tune handling");
        await testRepo.Git("-c", "user.name=Anna Racer", "-c", "user.email=anna@example.com", "commit", "-q", "--allow-empty", "-m", "Empty by Anna");
        await testRepo.CommitFile("car.cs", "int speed = 100;\n", "Remove grip");

        async Task<List<string>> Find(string text, LogSearchMode mode) =>
            (await testRepo.Repo.GetLogAsync(new LogOptions { Search = text, SearchMode = mode })).Select(commit => commit.Subject).ToList();

        Assert.SequenceEqual(new[] { "Tune handling" }, await Find("tune", LogSearchMode.Message), "message, case-insensitive");
        Assert.SequenceEqual(new[] { "Empty by Anna" }, await Find("anna racer", LogSearchMode.Author), "author name");
        Assert.SequenceEqual(new[] { "Empty by Anna" }, await Find("anna@example", LogSearchMode.Author), "author e-mail");
        // -S finds the commits that add or remove the text, not those that merely keep it.
        Assert.SequenceEqual(new[] { "Remove grip", "Tune handling" }, await Find("gripLevel", LogSearchMode.ChangedText), "added and removed");
        // Special characters are plain text, not patterns.
        Assert.SequenceEqual(new[] { "Add car" }, await Find("speed = 100;", LogSearchMode.ChangedText), "literal text");
        Assert.SequenceEqual(Array.Empty<string>(), await Find("[a-z]+", LogSearchMode.Message), "no regex in message search");
    }
}

public static class CompareTests
{
    [Test]
    public static async Task Compare_ListsCommitsOnBothSidesAndFilesFromMergeBase()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("readme.md", "base\n", "Base");
        await testRepo.Git("switch", "-q", "-c", "release");
        await testRepo.CommitFile("engine.cs", "v2\n", "Engine v2");
        await testRepo.CommitFile("ui.cs", "menu\n", "New menu");
        await testRepo.Git("switch", "-q", "main");
        await testRepo.CommitFile("hotfix.cs", "fix\n", "Hotfix on main");

        var comparison = await testRepo.Repo.CompareAsync("main", "release");

        Assert.SequenceEqual(new[] { "New menu", "Engine v2" }, comparison.OnlyInTarget.Select(commit => commit.Subject), "only in release");
        Assert.SequenceEqual(new[] { "Hotfix on main" }, comparison.OnlyInBase.Select(commit => commit.Subject), "only in main");
        // Files are compared from the merge base: the hotfix on main is not reported as "deleted in release".
        Assert.SequenceEqual(new[] { "engine.cs", "ui.cs" }, comparison.Files.Select(file => file.Path).OrderBy(path => path), "files");
        Assert.NotNull(comparison.MergeBase, "merge base");

        var engineDiff = await testRepo.Repo.GetComparisonFileDiffAsync(comparison, comparison.Files.First(file => file.Path == "engine.cs"));
        Assert.NotNull(engineDiff, "engine diff");
    }

    [Test]
    public static async Task Compare_RejectsUnknownRef()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("a.txt", "a\n", "First");
        await Assert.ThrowsAsync<InvalidOperationException>(() => testRepo.Repo.CompareAsync("main", "no-such-branch"));
    }
}

public static class SigningTests
{
    [Test]
    public static void SignatureLetters_AreMapped()
    {
        Assert.Equal(SignatureStatus.Good, CommitSignature.StatusFromLetter("G"));
        Assert.Equal(SignatureStatus.GoodUntrusted, CommitSignature.StatusFromLetter("U"));
        Assert.Equal(SignatureStatus.Bad, CommitSignature.StatusFromLetter("B"));
        Assert.Equal(SignatureStatus.CannotCheck, CommitSignature.StatusFromLetter("E"));
        Assert.Equal(SignatureStatus.None, CommitSignature.StatusFromLetter("N"));
        Assert.Equal(SignatureStatus.None, CommitSignature.StatusFromLetter(""));
        Assert.Equal(SigningFormat.Ssh, SigningSettings.FormatFromConfig("SSH"));
        Assert.Equal(SigningFormat.OpenPgp, SigningSettings.FormatFromConfig(null));
        Assert.Equal("x509", SigningSettings.ConfigValue(SigningFormat.X509));
    }

    [Test]
    public static async Task SshSignedCommit_IsVerified()
    {
        using var testRepo = await TempRepo.CreateAsync();
        var keyPath = Path.Combine(testRepo.Root, "signing_key");
        if (!TryCreateSshKey(keyPath))
        {
            Console.WriteLine("    (skipped: ssh-keygen not found)");
            return;
        }

        await testRepo.CommitFile("a.txt", "unsigned\n", "Unsigned commit");
        var unsigned = await testRepo.Repo.GetSignatureAsync("HEAD");
        Assert.Equal(SignatureStatus.None, unsigned.Status, "unsigned");

        await testRepo.Repo.SetSigningSettingsAsync(new SigningSettings(true, SigningFormat.Ssh, keyPath + ".pub", SetForThisRepositoryOnly: true));
        var settings = await testRepo.Repo.GetSigningSettingsAsync();
        Assert.True(settings.SignCommits, "signing enabled");
        Assert.Equal(SigningFormat.Ssh, settings.Format, "format");
        Assert.True(settings.SetForThisRepositoryOnly, "local override");

        var allowedSigners = Path.Combine(testRepo.Root, "allowed_signers");
        File.WriteAllText(allowedSigners, "test@example.com " + File.ReadAllText(keyPath + ".pub"));
        await testRepo.Git("config", "gpg.ssh.allowedSignersFile", allowedSigners);
        // Use plain ssh-keygen even if the machine's global config points gpg.ssh.program elsewhere.
        await testRepo.Git("config", "gpg.ssh.program", "ssh-keygen");

        await testRepo.CommitFile("a.txt", "signed\n", "Signed commit");
        var signed = await testRepo.Repo.GetSignatureAsync("HEAD");
        Assert.Equal(SignatureStatus.Good, signed.Status, "signed commit verifies");
    }

    private static bool TryCreateSshKey(string keyPath)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("ssh-keygen")
            {
                ArgumentList = { "-q", "-t", "ed25519", "-N", "", "-C", "test@example.com", "-f", keyPath },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            process!.WaitForExit(20000);
            return process.ExitCode == 0 && File.Exists(keyPath + ".pub");
        }
        catch
        {
            return false;
        }
    }
}
