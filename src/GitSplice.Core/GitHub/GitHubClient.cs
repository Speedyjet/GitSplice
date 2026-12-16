using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GitSplice.Core.GitHub;

public sealed record GitHubRepoRef(string Owner, string Name, string RemoteName)
{
    public string FullName => $"{Owner}/{Name}";
    public string HtmlUrl => $"https://github.com/{Owner}/{Name}";

    /// <summary>
    /// Recognizes the three ways a GitHub remote is written:
    ///   https://github.com/owner/repo(.git)   (optionally with user@ and a trailing slash)
    ///   ssh://git@github.com[:port]/owner/repo(.git)
    ///   git@github.com:owner/repo(.git)       (scp-like syntax used by "Clone with SSH")
    /// Returns null for anything else (other hosts, missing owner or repository).
    /// </summary>
    public static GitHubRepoRef? TryParse(string remoteUrl, string remoteName)
    {
        var path = GetPathOnGitHub(remoteUrl.Trim());
        if (path == null) return null;

        var segments = path.Trim('/').Split('/');
        if (segments.Length != 2) return null;

        var owner = segments[0];
        var repositoryName = segments[1];
        if (repositoryName.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            repositoryName = repositoryName[..^".git".Length];

        if (owner.Length == 0 || repositoryName.Length == 0) return null;
        return new GitHubRepoRef(owner, repositoryName, remoteName);
    }

    /// <summary>"owner/repo.git" part of a GitHub URL, or null when the URL does not point to github.com.</summary>
    private static string? GetPathOnGitHub(string remoteUrl)
    {
        const string scpStylePrefix = "git@github.com:";
        if (remoteUrl.StartsWith(scpStylePrefix, StringComparison.OrdinalIgnoreCase))
            return remoteUrl[scpStylePrefix.Length..];

        if (!Uri.TryCreate(remoteUrl, UriKind.Absolute, out var uri)) return null;
        var isSupportedScheme = uri.Scheme is "https" or "http" or "ssh";
        var isGitHub = uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                       || uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase);
        return isSupportedScheme && isGitHub ? Uri.UnescapeDataString(uri.AbsolutePath) : null;
    }

}

public sealed class GitHubUser
{
    [JsonPropertyName("login")] public string Login { get; set; } = "";
}

public sealed class GitHubBranchRef
{
    [JsonPropertyName("ref")] public string Ref { get; set; } = "";
    [JsonPropertyName("sha")] public string Sha { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("repo")] public GitHubRepoInfo? Repo { get; set; }
}

public sealed class GitHubRepoInfo
{
    [JsonPropertyName("full_name")] public string FullName { get; set; } = "";
    [JsonPropertyName("default_branch")] public string DefaultBranch { get; set; } = "main";
    [JsonPropertyName("private")] public bool Private { get; set; }
}

public sealed class PullRequest
{
    [JsonPropertyName("number")] public int Number { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("body")] public string? Body { get; set; }
    [JsonPropertyName("state")] public string State { get; set; } = "";
    [JsonPropertyName("draft")] public bool Draft { get; set; }
    [JsonPropertyName("merged")] public bool Merged { get; set; }
    [JsonPropertyName("mergeable")] public bool? Mergeable { get; set; }
    [JsonPropertyName("mergeable_state")] public string? MergeableState { get; set; }
    [JsonPropertyName("html_url")] public string HtmlUrl { get; set; } = "";
    [JsonPropertyName("user")] public GitHubUser? User { get; set; }
    [JsonPropertyName("head")] public GitHubBranchRef Head { get; set; } = new();
    [JsonPropertyName("base")] public GitHubBranchRef Base { get; set; } = new();
    [JsonPropertyName("created_at")] public DateTimeOffset CreatedAt { get; set; }
    [JsonPropertyName("updated_at")] public DateTimeOffset UpdatedAt { get; set; }
    [JsonPropertyName("comments")] public int Comments { get; set; }
    [JsonPropertyName("review_comments")] public int ReviewComments { get; set; }
    [JsonPropertyName("commits")] public int Commits { get; set; }
    [JsonPropertyName("additions")] public int Additions { get; set; }
    [JsonPropertyName("deletions")] public int Deletions { get; set; }
    [JsonPropertyName("changed_files")] public int ChangedFiles { get; set; }

    public bool IsFromFork => Head.Repo != null && Base.Repo != null && Head.Repo.FullName != Base.Repo.FullName;
}

public sealed class PullRequestFile
{
    [JsonPropertyName("filename")] public string FileName { get; set; } = "";
    [JsonPropertyName("previous_filename")] public string? PreviousFileName { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("additions")] public int Additions { get; set; }
    [JsonPropertyName("deletions")] public int Deletions { get; set; }
    [JsonPropertyName("patch")] public string? Patch { get; set; }
}

public sealed class PullRequestComment
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("user")] public GitHubUser? User { get; set; }
    [JsonPropertyName("body")] public string Body { get; set; } = "";
    [JsonPropertyName("created_at")] public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Set for review (code) comments.</summary>
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("line")] public int? Line { get; set; }
    [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
}

public sealed class GitHubException : Exception
{
    public HttpStatusCode Status { get; }
    public GitHubException(HttpStatusCode status, string message) : base(message) { Status = status; }
}

/// <summary>Minimal GitHub REST client for pull requests.</summary>
public sealed class GitHubClient
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public GitHubClient(string? token, HttpMessageHandler? handler = null, string baseUrl = "https://api.github.com/")
    {
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(baseUrl);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GitSplice/0.3");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrWhiteSpace(token))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    public bool HasToken => _http.DefaultRequestHeaders.Authorization != null;

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body != null) request.Content = JsonContent.Create(body);
        using var resp = await _http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string errorMessage = text;
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("message", out var error)) errorMessage = error.GetString() ?? text;
                if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array)
                    errorMessage += " " + string.Join("; ", errs.EnumerateArray().Select(e =>
                        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var messageElement) ? messageElement.GetString() : e.ToString()));
            }
            catch (JsonException) { }
            var hint = resp.StatusCode switch
            {
                HttpStatusCode.Unauthorized => " (sign-in failed: check the GitHub token in Settings)",
                HttpStatusCode.NotFound when !HasToken => " (private repository? sign in to GitHub first)",
                HttpStatusCode.Forbidden => " (no permission, or API rate limit reached)",
                _ => "",
            };
            throw new GitHubException(resp.StatusCode, $"GitHub {(int)resp.StatusCode}: {errorMessage}{hint}");
        }
        if (typeof(T) == typeof(string)) return (T)(object)text;
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }

    public Task<GitHubUser> GetCurrentUserAsync() => SendAsync<GitHubUser>(HttpMethod.Get, "user");

    public Task<GitHubRepoInfo> GetRepositoryAsync(GitHubRepoRef gitHubRepo) => SendAsync<GitHubRepoInfo>(HttpMethod.Get, $"repos/{gitHubRepo.FullName}");

    public Task<List<PullRequest>> ListPullRequestsAsync(GitHubRepoRef gitHubRepo, string state = "open")
        => SendAsync<List<PullRequest>>(HttpMethod.Get, $"repos/{gitHubRepo.FullName}/pulls?state={state}&per_page=50&sort=updated&direction=desc");

    public Task<PullRequest> GetPullRequestAsync(GitHubRepoRef gitHubRepo, int number)
        => SendAsync<PullRequest>(HttpMethod.Get, $"repos/{gitHubRepo.FullName}/pulls/{number}");

    public Task<List<PullRequestFile>> GetPullRequestFilesAsync(GitHubRepoRef gitHubRepo, int number)
        => SendAsync<List<PullRequestFile>>(HttpMethod.Get, $"repos/{gitHubRepo.FullName}/pulls/{number}/files?per_page=100");

    public async Task<List<PullRequestComment>> GetAllCommentsAsync(GitHubRepoRef gitHubRepo, int number)
    {
        var issue = await SendAsync<List<PullRequestComment>>(HttpMethod.Get, $"repos/{gitHubRepo.FullName}/issues/{number}/comments?per_page=100").ConfigureAwait(false);
        var review = await SendAsync<List<PullRequestComment>>(HttpMethod.Get, $"repos/{gitHubRepo.FullName}/pulls/{number}/comments?per_page=100").ConfigureAwait(false);
        return issue.Concat(review).OrderBy(comment => comment.CreatedAt).ToList();
    }

    public Task<PullRequestComment> AddCommentAsync(GitHubRepoRef gitHubRepo, int number, string body)
        => SendAsync<PullRequestComment>(HttpMethod.Post, $"repos/{gitHubRepo.FullName}/issues/{number}/comments", new { body });

    public Task<PullRequest> CreatePullRequestAsync(GitHubRepoRef gitHubRepo, string title, string head, string @base, string? body, bool draft)
        => SendAsync<PullRequest>(HttpMethod.Post, $"repos/{gitHubRepo.FullName}/pulls", new { title, head, @base, body, draft });

    /// <summary>method: merge, squash or rebase.</summary>
    public Task<string> MergePullRequestAsync(GitHubRepoRef gitHubRepo, int number, string method, string? commitTitle = null)
        => SendAsync<string>(HttpMethod.Put, $"repos/{gitHubRepo.FullName}/pulls/{number}/merge",
            commitTitle == null ? new { merge_method = method } : new { merge_method = method, commit_title = commitTitle });

    public Task<string> ClosePullRequestAsync(GitHubRepoRef gitHubRepo, int number)
        => SendAsync<string>(HttpMethod.Patch, $"repos/{gitHubRepo.FullName}/pulls/{number}", new { state = "closed" });
}

public static class GitHubAuth
{
    /// <summary>
    /// Gets a token for github.com from git's credential helper (Git Credential Manager stores the
    /// OAuth token from your normal git sign-in), so no separate login is needed.
    /// </summary>
    public static async Task<string?> GetTokenFromGitAsync(GitRunner runner, string workDir, bool allowPrompt)
    {
        var env = new Dictionary<string, string?>();
        if (!allowPrompt)
        {
            env["GCM_INTERACTIVE"] = "never";
            env["GIT_TERMINAL_PROMPT"] = "0";
        }
        var result = await runner.RunAsync(workDir, new[] { "credential", "fill" }, new GitCallOptions
        {
            StdIn = "protocol=https\nhost=github.com\n\n",
            Environment = env,
            Quiet = true,
        }).ConfigureAwait(false);
        if (!result.Success) return null;
        foreach (var line in result.StdOut.Replace("\r", "").Split('\n'))
            if (line.StartsWith("password=")) return line[9..];
        return null;
    }
}
