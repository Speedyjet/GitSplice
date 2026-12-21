namespace GitSplice.Core.Tests;

public static class BisectTests
{
    [Test]
    public static async Task Bisect_FindsTheFirstBadCommit()
    {
        using var testRepo = await TempRepo.CreateAsync();
        var shas = new List<string>();
        for (var lapNumber = 1; lapNumber <= 10; lapNumber++)
        {
            // Lap 7 breaks the build: from then on the file says "broken".
            var state = lapNumber >= 7 ? "broken" : "ok";
            shas.Add(await testRepo.CommitFile("status.txt", $"lap {lapNumber}: {state}\n", $"Lap {lapNumber}"));
        }
        var repository = testRepo.Repo;
        Assert.False((await repository.GetBisectStateAsync()).IsActive, "not active before start");

        await repository.BisectStartAsync("HEAD", shas[0]);
        var bisect = await repository.GetBisectStateAsync();
        Assert.True(bisect.IsActive, "active");
        Assert.Equal(9, bisect.CandidatesLeft, "laps 2..10 are candidates");

        var answers = 0;
        while (!bisect.IsFinished)
        {
            Assert.True(answers++ < 10, "bisect should finish in a few steps");
            var broken = testRepo.Read("status.txt").Contains("broken");
            await repository.BisectMarkAsync(broken ? BisectMark.Bad : BisectMark.Good);
            bisect = await repository.GetBisectStateAsync();
        }
        Assert.Equal(shas[6], bisect.FirstBadSha, "lap 7 is the first bad commit");
        Assert.True(answers <= 4, $"binary search, took {answers} answers");

        await repository.BisectResetAsync();
        Assert.False((await repository.GetBisectStateAsync()).IsActive, "inactive after reset");
        Assert.Equal("main", await repository.GetCurrentBranchAsync(), "back on main");
    }

    [Test]
    public static async Task Bisect_SkippedCommitsAreNotCandidates()
    {
        using var testRepo = await TempRepo.CreateAsync();
        var good = await testRepo.CommitFile("a.txt", "0\n", "Start");
        for (var number = 1; number <= 6; number++) await testRepo.CommitFile("a.txt", $"{number}\n", $"Step {number}");
        await testRepo.Repo.BisectStartAsync("HEAD", good);
        var before = await testRepo.Repo.GetBisectStateAsync();
        await testRepo.Repo.BisectMarkAsync(BisectMark.Skip);
        var after = await testRepo.Repo.GetBisectStateAsync();
        Assert.Equal(before.CandidatesLeft - 1, after.CandidatesLeft, "skip removes one candidate");
        Assert.Equal(1, after.SkippedShas.Count, "one skipped");
        await testRepo.Repo.BisectResetAsync();
    }

    [Test]
    public static async Task Bisect_OnlySkippedLeft_IsReportedNotThrown()
    {
        using var testRepo = await TempRepo.CreateAsync();
        var good = await testRepo.CommitFile("a.txt", "1\n", "One");
        await testRepo.CommitFile("a.txt", "2\n", "Two");
        await testRepo.CommitFile("a.txt", "3\n", "Three");
        await testRepo.Repo.BisectStartAsync("HEAD", good);
        await testRepo.Repo.BisectMarkAsync(BisectMark.Skip);
        var state = await testRepo.Repo.GetBisectStateAsync();
        Assert.True(state.OnlySkippedCommitsLeft, "only skipped commits left");
        Assert.False(state.IsFinished, "no single first bad commit");
        await testRepo.Repo.BisectResetAsync();
    }
}
