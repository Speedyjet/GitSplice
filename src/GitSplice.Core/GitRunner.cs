using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace GitSplice.Core;

/// <summary>Result of a single git invocation.</summary>
public sealed record GitResult(int ExitCode, string StdOut, string StdErr, string CommandLine, string WorkingDirectory, TimeSpan Duration)
{
    public bool Success => ExitCode == 0;

    /// <summary>Best human-readable message for errors: stderr, otherwise stdout.</summary>
    public string Message
    {
        get
        {
            var err = StdErr.Trim();
            return err.Length > 0 ? err : StdOut.Trim();
        }
    }
}

public sealed class GitException : Exception
{
    public GitResult Result { get; }

    public GitException(GitResult result)
        : base(string.IsNullOrWhiteSpace(result.Message)
            ? $"git exited with code {result.ExitCode}: {result.CommandLine}"
            : result.Message)
    {
        Result = result;
    }
}

/// <summary>Options for a single git call.</summary>
public sealed class GitCallOptions
{
    public string? StdIn { get; init; }
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }
    /// <summary>Exit codes besides 0 that are not treated as failure (e.g. 1 for diff --no-index).</summary>
    public IReadOnlyCollection<int>? AcceptedExitCodes { get; init; }
    /// <summary>Do not report this call to the command log (used for noisy background polling).</summary>
    public bool Quiet { get; init; }
}

/// <summary>Runs the git command line tool. All repository operations go through this class.</summary>
public sealed class GitRunner
{
    /// <summary>Raised after every non-quiet git invocation (used by the UI output log).</summary>
    public static event Action<GitResult>? CommandExecuted;

    public string GitExecutable { get; }

    public GitRunner(string? gitExecutable = null)
    {
        GitExecutable = string.IsNullOrWhiteSpace(gitExecutable) ? FindGit() : gitExecutable!;
    }

    public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    /// <summary>Locates git on PATH or in the default Git for Windows install locations.</summary>
    public static string FindGit()
    {
        var exe = IsWindows ? "git.exe" : "git";
        var path = System.Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }

        if (IsWindows)
        {
            var roots = new[]
            {
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles),
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Programs"),
            };
            foreach (var root in roots.Where(r => !string.IsNullOrEmpty(r)))
            {
                var candidate = Path.Combine(root, "Git", "cmd", "git.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }

        return exe;
    }

    public Task<GitResult> RunAsync(string workingDirectory, IEnumerable<string> args, CancellationToken ct = default)
        => RunAsync(workingDirectory, args, null, ct);

    public async Task<GitResult> RunAsync(string workingDirectory, IEnumerable<string> args, GitCallOptions? options, CancellationToken ct = default)
    {
        options ??= new GitCallOptions();
        var argList = new List<string>
        {
            // Stable, machine-readable output regardless of user config.
            "-c", "core.quotepath=false",
            "-c", "color.ui=false",
            "-c", "i18n.logOutputEncoding=UTF-8",
        };
        argList.AddRange(args);

        var psi = new ProcessStartInfo
        {
            FileName = GitExecutable,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in argList) psi.ArgumentList.Add(a);

        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["GIT_PAGER"] = "cat";
        psi.Environment["LC_ALL"] = "C";
        psi.Environment["LANGUAGE"] = "en";
        // Never let git block on an interactive editor unless the caller provides one.
        psi.Environment["GIT_EDITOR"] = "true";
        if (options.Environment != null)
        {
            foreach (var (k, v) in options.Environment)
            {
                if (v == null) psi.Environment.Remove(k);
                else psi.Environment[k] = v;
            }
        }

        var sw = Stopwatch.StartNew();
        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Could not start git ('{GitExecutable}'). Install Git for Windows or set the git path in settings. {ex.Message}", ex);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        try
        {
            if (options.StdIn != null)
                await process.StandardInput.WriteAsync(options.StdIn.AsMemory(), ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // git exited before consuming stdin; the exit code tells the story.
        }
        finally
        {
            try { process.StandardInput.Close(); } catch (IOException) { }
        }

        using (ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } }))
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        sw.Stop();

        var exit = process.ExitCode;
        if (exit != 0 && options.AcceptedExitCodes?.Contains(exit) == true) exit = 0;

        var result = new GitResult(exit, stdout, stderr, FormatCommandLine(args), workingDirectory, sw.Elapsed);
        if (!options.Quiet) CommandExecuted?.Invoke(result);
        return result;
    }

    private static string FormatCommandLine(IEnumerable<string> args)
    {
        var sb = new StringBuilder("git");
        foreach (var a in args)
        {
            sb.Append(' ');
            if (a.Length == 0 || a.Any(c => char.IsWhiteSpace(c) || c == '"'))
                sb.Append('"').Append(a.Replace("\"", "\\\"")).Append('"');
            else
                sb.Append(a);
        }
        var s = sb.ToString();
        return s.Length > 400 ? s[..400] + "…" : s;
    }

    /// <summary>Returns the installed git version, e.g. (2, 45, 1).</summary>
    public async Task<Version> GetVersionAsync()
    {
        var r = await RunAsync(System.Environment.CurrentDirectory, new[] { "--version" }, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        return ParseVersion(r.StdOut);
    }

    internal static Version ParseVersion(string text)
    {
        // "git version 2.45.1.windows.1"
        var m = System.Text.RegularExpressions.Regex.Match(text, @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return new Version(0, 0);
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }
}
