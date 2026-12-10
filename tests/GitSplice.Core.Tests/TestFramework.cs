using System.Reflection;
using GitSplice.Core;

namespace GitSplice.Core.Tests;

/// <summary>Marks a test method. A tiny dependency-free runner so tests run anywhere `dotnet run` works.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute { }

public sealed class AssertException(string message) : Exception(message);

public static class Assert
{
    public static void True(bool cond, string? msg = null) { if (!cond) throw new AssertException(msg ?? "Expected true"); }
    public static void False(bool cond, string? msg = null) { if (cond) throw new AssertException(msg ?? "Expected false"); }
    public static void Equal<T>(T expected, T actual, string? msg = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertException($"{msg}{(msg != null ? ": " : "")}expected <{expected}> but was <{actual}>");
    }
    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string? msg = null)
    {
        var e = expected.ToList(); var a = actual.ToList();
        if (!e.SequenceEqual(a))
            throw new AssertException($"{msg}{(msg != null ? ": " : "")}expected [{string.Join(", ", e)}] but was [{string.Join(", ", a)}]");
    }
    public static void Contains(string needle, string hay)
    {
        if (!hay.Contains(needle)) throw new AssertException($"Expected to find <{needle}> in <{hay}>");
    }
    public static void NotNull(object? o, string? msg = null) { if (o == null) throw new AssertException(msg ?? "Expected non-null"); }
    public static async Task ThrowsAsync<T>(Func<Task> f) where T : Exception
    {
        try { await f(); }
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
        var t = new TempRepo(root);
        t.Repo = await Repository.InitAsync(dir, "main", t.Runner);
        await t.Git("config", "user.name", "Test User");
        await t.Git("config", "user.email", "test@example.com");
        await t.Git("config", "commit.gpgsign", "false");
        await t.Git("config", "core.autocrlf", "false");
        return t;
    }

    public string Dir => Repo.WorkTree;

    public async Task<string> Git(params string[] args)
    {
        var r = await Runner.RunAsync(Dir, args, new GitCallOptions { Quiet = true });
        if (!r.Success) throw new GitException(r);
        return r.StdOut.Trim();
    }

    public void Write(string rel, string content)
    {
        var p = Path.Combine(Dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
    }

    public string Read(string rel) => File.ReadAllText(Path.Combine(Dir, rel));

    public async Task<string> CommitFile(string rel, string content, string message)
    {
        Write(rel, content);
        await Git("add", "--", rel);
        await Git("commit", "-q", "-m", message);
        return await Git("rev-parse", "HEAD");
    }

    public async Task<List<string>> Subjects(string rev = "HEAD")
        => (await Git("log", "--format=%s", rev)).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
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
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
            .Where(m => filter == null || $"{m.DeclaringType!.Name}.{m.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.DeclaringType!.Name).ThenBy(m => m.Name)
            .ToList();

        int passed = 0, failed = 0;
        foreach (var m in tests)
        {
            var name = $"{m.DeclaringType!.Name}.{m.Name}";
            try
            {
                var result = m.Invoke(null, null);
                if (result is Task task) await task;
                passed++;
                Console.WriteLine($"  PASS  {name}");
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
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
