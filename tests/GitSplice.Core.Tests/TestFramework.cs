using System.Reflection;
using GitSplice.Core;

namespace GitSplice.Core.Tests;

/// <summary>Marks a test method. A tiny dependency-free runner so tests run anywhere `dotnet run` works.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute { }

public sealed class AssertException(string message) : Exception(message);

public static class Assert
{
    public static void True(bool condition, string? message = null) { if (!condition) throw new AssertException(message ?? "Expected true"); }
    public static void False(bool condition, string? message = null) { if (condition) throw new AssertException(message ?? "Expected false"); }
    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertException($"{message}{(message != null ? ": " : "")}expected <{expected}> but was <{actual}>");
    }
    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string? message = null)
    {
        var expectedList = expected.ToList(); var actualList = actual.ToList();
        if (!expectedList.SequenceEqual(actualList))
            throw new AssertException($"{message}{(message != null ? ": " : "")}expected [{string.Join(", ", expectedList)}] but was [{string.Join(", ", actualList)}]");
    }
    public static void Contains(string needle, string haystack)
    {
        if (!haystack.Contains(needle)) throw new AssertException($"Expected to find <{needle}> in <{haystack}>");
    }
    public static void NotNull(object? value, string? message = null) { if (value == null) throw new AssertException(message ?? "Expected non-null"); }
    public static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new AssertException($"Expected {typeof(T).Name}");
    }
}

/// <summary>Creates throwaway repositories in a temp folder.</summary>
public sealed class TempRepo : IDisposable
{
    public string Root { get; }
    public Repository Repo { get; private set; } = null!;
    public GitRunner Runner { get; } = new();

    private TempRepo(string root) { Root = root; }

    public static async Task<TempRepo> CreateAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "gitsplice-tests", Guid.NewGuid().ToString("N")[..10]);
        var dir = Path.Combine(root, "repo");
        Directory.CreateDirectory(dir);
        var testRepo = new TempRepo(root);
        testRepo.Repo = await Repository.InitAsync(dir, "main", testRepo.Runner);
        await testRepo.Git("config", "user.name", "Test User");
        await testRepo.Git("config", "user.email", "test@example.com");
        await testRepo.Git("config", "commit.gpgsign", "false");
        await testRepo.Git("config", "core.autocrlf", "false");
        return testRepo;
    }

    public string Dir => Repo.WorkTree;

    public async Task<string> Git(params string[] args)
    {
        var result = await Runner.RunAsync(Dir, args, new GitCallOptions { Quiet = true });
        if (!result.Success) throw new GitException(result);
        return result.StdOut.Trim();
    }

    public void Write(string relativePath, string content)
    {
        var fullPath = Path.Combine(Dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    public string Read(string relativePath) => File.ReadAllText(Path.Combine(Dir, relativePath));

    public async Task<string> CommitFile(string relativePath, string content, string message)
    {
        Write(relativePath, content);
        await Git("add", "--", relativePath);
        await Git("commit", "-q", "-m", message);
        return await Git("rev-parse", "HEAD");
    }

    public async Task<List<string>> Subjects(string revision = "HEAD")
        => (await Git("log", "--format=%s", revision)).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Root, true);
        }
        catch { }
    }
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var filter = args.FirstOrDefault();
        var tests = typeof(Program).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(method => method.GetCustomAttribute<TestAttribute>() != null)
            .Where(method => filter == null || $"{method.DeclaringType!.Name}.{method.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(method => method.DeclaringType!.Name).ThenBy(method => method.Name)
            .ToList();

        int passed = 0, failed = 0;
        foreach (var method in tests)
        {
            var name = $"{method.DeclaringType!.Name}.{method.Name}";
            try
            {
                var result = method.Invoke(null, null);
                if (result is Task task) await task;
                passed++;
                Console.WriteLine($"  PASS  {name}");
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException invocationError && invocationError.InnerException != null ? invocationError.InnerException : ex;
                failed++;
                Console.WriteLine($"  FAIL  {name}\n        {inner.GetType().Name}: {inner.Message.Replace("\n", "\n        ")}");
                if (inner is not AssertException)
                    Console.WriteLine("        " + inner.StackTrace?.Split('\n').FirstOrDefault()?.Trim());
            }
        }
        Console.WriteLine($"\n{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}
