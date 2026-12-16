using System.Net;
using System.Text;
using GitSplice.Core.GitHub;
using GitSplice.Core.Parsing;

namespace GitSplice.Core.Tests;

public static class SideBySideTests
{
    [Test]
    public static void PairsChangesAndKeepsContextAligned()
    {
        var diff = DiffParser.Parse(
            "diff --git a/f b/f\n--- a/f\n+++ b/f\n@@ -1,4 +1,5 @@\n same\n-old value = 1;\n+new value = 2;\n+extra line\n end\n-gone\n").Single();
        var rows = SideBySide.Build(diff);
        Assert.True(rows[0].IsHunkHeader);
        Assert.Equal("same", rows[1].Left!.Text);
        Assert.Equal("same", rows[1].Right!.Text);
        Assert.Equal("old value = 1;", rows[2].Left!.Text);
        Assert.Equal("new value = 2;", rows[2].Right!.Text);
        Assert.Equal(null, rows[3].Left);
        Assert.Equal("extra line", rows[3].Right!.Text);
        Assert.Equal("end", rows[4].Left!.Text);
        Assert.Equal("gone", rows[5].Left!.Text);
        Assert.Equal(null, rows[5].Right);
        Assert.Equal(2, rows[2].Left!.Number);
        Assert.Equal(2, rows[2].Right!.Number);
    }

    [Test]
    public static void ChangedSpanFindsMiddle()
    {
        var (start, leftLength, rightLength) = SideBySide.ChangedSpan("var x = 10;", "var x = 250;");
        Assert.Equal("var x = ".Length, start);
        Assert.Equal(2, leftLength);
        Assert.Equal(3, rightLength);
    }
}

public static class BlameReflogTests
{
    [Test]
    public static async Task Blame_AttributesLinesToCommits()
    {
        using var testRepo = await TempRepo.CreateAsync();
        var firstCommit = await testRepo.CommitFile("f.txt", "a\nb\n", "first");
        var secondCommit = await testRepo.CommitFile("f.txt", "a\nB2\nc\n", "second");
        var blame = await testRepo.Repo.BlameAsync("f.txt");
        Assert.Equal(3, blame.Count);
        Assert.Equal(firstCommit, blame[0].Sha);
        Assert.Equal(secondCommit, blame[1].Sha);
        Assert.Equal("B2", blame[1].Text);
        Assert.Equal("second", blame[1].Summary);
        Assert.Equal(firstCommit, blame[1].PreviousSha);
        Assert.Equal("Test User", blame[2].Author);

        testRepo.Write("f.txt", "a\nB2\nc\nlocal\n");
        var workingCopyBlame = await testRepo.Repo.BlameAsync("f.txt");
        Assert.True(workingCopyBlame[3].IsUncommitted);

        var oldVersionBlame = await testRepo.Repo.BlameAsync("f.txt", firstCommit);
        Assert.Equal(2, oldVersionBlame.Count);
    }

    [Test]
    public static async Task FileHistory_FollowsRenames()
    {
        using var testRepo = await TempRepo.CreateAsync();
        var firstCommit = await testRepo.CommitFile("old.txt", "content line one\ncontent line two\ncontent line three\n", "create");
        await testRepo.Git("mv", "old.txt", "new.txt");
        await testRepo.Git("commit", "-q", "-m", "rename");
        await testRepo.CommitFile("other.txt", "x", "unrelated");
        await testRepo.CommitFile("new.txt", "content line one\ncontent line two\ncontent line three\nfour\n", "edit");
        var hist = await testRepo.Repo.GetFileHistoryAsync("new.txt");
        Assert.SequenceEqual(new[] { "edit", "rename", "create" }, hist.Select(commit => commit.Subject));
        Assert.Equal("old.txt", await testRepo.Repo.GetPathAtCommitAsync("new.txt", firstCommit));
    }

    [Test]
    public static async Task Reflog_ListsOperationsAndRestores()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("a.txt", "1", "one");
        var secondCommit = await testRepo.CommitFile("a.txt", "2", "two");
        await testRepo.Repo.ResetAsync("HEAD~1", ResetMode.Hard);
        var reflog = await testRepo.Repo.GetReflogAsync();
        Assert.True(reflog.Count >= 3);
        Assert.Equal("reset", reflog[0].Kind);
        Assert.Equal("HEAD@{0}", reflog[0].Selector);
        Assert.Equal(secondCommit, reflog[1].Sha);
        Assert.True(reflog[0].Date.Year >= 2024);
        // restore the "lost" commit
        await testRepo.Repo.CreateBranchAsync("rescued", reflog[1].Sha, checkout: false);
        Assert.Equal("two", (await testRepo.Subjects("rescued"))[0]);
    }
}

public static class GitHubTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, (HttpStatusCode, string)> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public List<string> Bodies { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Bodies.Add(request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct));
            var (code, body) = respond(request);
            return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    [Test]
    public static async Task Client_ListsCreatesAndReportsErrors()
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/repos/o/r/pulls" when request.Method == HttpMethod.Get => (HttpStatusCode.OK,
                """[{"number":7,"title":"Add duel mode","state":"open","draft":false,"html_url":"https://github.com/o/r/pull/7","user":{"login":"oleh"},"head":{"ref":"feature/duel","sha":"abc","repo":{"full_name":"fork/r"}},"base":{"ref":"main","sha":"def","repo":{"full_name":"o/r"}},"created_at":"2026-12-01T10:00:00Z","updated_at":"2026-12-02T10:00:00Z"}]"""),
            "/repos/o/r/pulls" when request.Method == HttpMethod.Post => (HttpStatusCode.Created,
                """{"number":8,"title":"New","state":"open","html_url":"u","head":{"ref":"x"},"base":{"ref":"main"}}"""),
            "/repos/o/r/pulls/9/merge" => (HttpStatusCode.MethodNotAllowed, """{"message":"Pull Request is not mergeable"}"""),
            _ => (HttpStatusCode.NotFound, """{"message":"Not Found"}"""),
        });
        var gitHub = new GitHubClient("tok", handler);
        var repo = new GitHubRepoRef("o", "r", "origin");

        var prs = await gitHub.ListPullRequestsAsync(repo);
        Assert.Equal(1, prs.Count);
        Assert.Equal(7, prs[0].Number);
        Assert.Equal("oleh", prs[0].User!.Login);
        Assert.Equal("feature/duel", prs[0].Head.Ref);
        Assert.True(prs[0].IsFromFork);
        Assert.Equal("Bearer tok", handler.Requests[0].Headers.Authorization!.ToString());

        var created = await gitHub.CreatePullRequestAsync(repo, "New", "x", "main", "body", draft: true);
        Assert.Equal(8, created.Number);
        Assert.Contains("\"draft\":true", handler.Bodies[1]);
        Assert.Contains("\"base\":\"main\"", handler.Bodies[1]);

        try
        {
            await gitHub.MergePullRequestAsync(repo, 9, "squash");
            throw new AssertException("expected failure");
        }
        catch (GitHubException ex)
        {
            Assert.Contains("not mergeable", ex.Message);
        }
    }

    [Test]
    public static async Task CheckoutPullRequest_FromRemoteRefs()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("a.txt", "a", "base");
        // A bare "server" repository that has a refs/pull/5/head ref, like GitHub.
        var server = Path.Combine(testRepo.Root, "server.git");
        await testRepo.Git("clone", "-q", "--bare", testRepo.Dir, server);
        await testRepo.Repo.CreateBranchAsync("contrib", "HEAD", checkout: true);
        var prSha = await testRepo.CommitFile("b.txt", "b", "contribution");
        await testRepo.Git("push", "-q", server, "contrib:refs/pull/5/head");
        await testRepo.Repo.CheckoutAsync("main");
        await testRepo.Repo.DeleteBranchAsync("contrib", force: true);
        await testRepo.Repo.AddRemoteAsync("origin", server);

        await testRepo.Repo.CheckoutPullRequestAsync("origin", 5);
        Assert.Equal("pr/5", await testRepo.Repo.GetCurrentBranchAsync());
        Assert.Equal(prSha, await testRepo.Git("rev-parse", "HEAD"));

        await testRepo.Repo.CheckoutAsync("main");
        var worktreePath = await testRepo.Repo.CheckoutPullRequestInWorktreeAsync("origin", 5, Path.Combine(testRepo.Root, "pr5"));
        Assert.True(File.Exists(Path.Combine(worktreePath, "b.txt")));

        await testRepo.Repo.AddRemoteAsync("gh", "git@github.com:Speedyjet/GitSplice.git");
        var ghRemotes = await testRepo.Repo.GetGitHubRemotesAsync();
        Assert.Equal(1, ghRemotes.Count);
        Assert.Equal("gh", ghRemotes[0].RemoteName);
    }
}
