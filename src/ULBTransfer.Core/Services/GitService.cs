using ULBTransfer.Core.Models;
using System.Diagnostics;
using System.Text;

namespace ULBTransfer.Core.Services;

public sealed record GitQuickSummary(string RepoRoot, string Branch, int ChangedCount);

public sealed record GitStatusEntry(string Path, char IndexStatus, char WorkTreeStatus)
{
    public string Id => $"{IndexStatus}{WorkTreeStatus}:{Path}";
    public bool IsStaged => IndexStatus != ' ' && IndexStatus != '?';
    public bool IsUntracked => IndexStatus == '?' && WorkTreeStatus == '?';
}

public sealed record GitRepoStatus(string RepoRoot, string Branch, IReadOnlyList<GitStatusEntry> Entries);

/// <summary>
/// Thin wrapper over the `git` CLI found on PATH. Every invocation uses an argument
/// list (<see cref="ProcessStartInfo.ArgumentList"/>) with UseShellExecute = false:
/// no shell is ever involved, so paths/messages can never be command-injected.
/// </summary>
public static class GitService
{
    private const string GitExecutable = "git";

    private sealed record GitResult(int ExitCode, string StdOut, string StdErr);

    private static async Task<GitResult> RunGitAsync(IReadOnlyList<string> args, string workingDirectory, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = GitExecutable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi) ?? throw BackendException.OperationFailed("Impossible de lancer git.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return new GitResult(process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }

    public static async Task<GitQuickSummary?> QuickSummaryAsync(string directoryPath, CancellationToken ct = default)
    {
        var rootRes = await RunGitAsync(new[] { "rev-parse", "--show-toplevel" }, directoryPath, ct).ConfigureAwait(false);
        if (rootRes.ExitCode != 0) return null;
        var root = rootRes.StdOut.Trim();
        if (root.Length == 0) return null;

        var statusRes = await RunGitAsync(new[] { "status", "--porcelain=v1", "-b" }, root, ct).ConfigureAwait(false);
        if (statusRes.ExitCode != 0) return null;
        var parsed = ParsePorcelain(statusRes.StdOut, root);
        return new GitQuickSummary(root, parsed.Branch, parsed.Entries.Count);
    }

    public static async Task<GitRepoStatus> StatusAsync(string directoryPath, CancellationToken ct = default)
    {
        var rootRes = await RunGitAsync(new[] { "rev-parse", "--show-toplevel" }, directoryPath, ct).ConfigureAwait(false);
        if (rootRes.ExitCode != 0)
            throw BackendException.OperationFailed("Ce dossier ne fait pas partie d'un dépôt Git.");
        var root = rootRes.StdOut.Trim();

        var statusRes = await RunGitAsync(new[] { "status", "--porcelain=v1", "-b" }, root, ct).ConfigureAwait(false);
        if (statusRes.ExitCode != 0)
        {
            var err = statusRes.StdErr.Trim();
            throw BackendException.OperationFailed(err.Length > 0 ? err : "git status a échoué.");
        }
        return ParsePorcelain(statusRes.StdOut, root);
    }

    /// <summary>Parses `git status --porcelain=v1 -b` output. Testable.</summary>
    public static GitRepoStatus ParsePorcelain(string stdout, string repoRoot)
    {
        var branch = "HEAD";
        var entries = new List<GitStatusEntry>();

        foreach (var rawLine in stdout.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var rest = line[3..];
                var dots = rest.IndexOf("...", StringComparison.Ordinal);
                if (dots >= 0) branch = rest[..dots];
                else
                {
                    var space = rest.IndexOf(' ');
                    branch = space >= 0 ? rest[..space] : rest;
                }
                continue;
            }
            if (line.Length < 4) continue;
            var indexChar = line[0];
            var workTreeChar = line[1];
            var pathPart = line[3..].Trim('"');
            entries.Add(new GitStatusEntry(pathPart, indexChar, workTreeChar));
        }
        return new GitRepoStatus(repoRoot, branch, entries);
    }

    public static async Task<string> DiffAsync(string repoRoot, string? filePath = null, bool staged = false, CancellationToken ct = default)
    {
        var args = new List<string> { "diff" };
        if (staged) args.Add("--cached");
        if (filePath != null) { args.Add("--"); args.Add(filePath); }
        var res = await RunGitAsync(args, repoRoot, ct).ConfigureAwait(false);
        return res.StdOut.Length > 0 ? res.StdOut : res.StdErr;
    }

    public static Task StageAsync(IReadOnlyList<string> paths, string repoRoot, CancellationToken ct = default) =>
        paths.Count == 0
            ? Task.CompletedTask
            : RunGitMutationAsync(new List<string> { "add", "--" }.Concat(paths).ToList(), repoRoot, ct);

    public static Task StageAllAsync(string repoRoot, CancellationToken ct = default) =>
        RunGitMutationAsync(new List<string> { "add", "-A" }, repoRoot, ct);

    public static Task UnstageAsync(IReadOnlyList<string> paths, string repoRoot, CancellationToken ct = default) =>
        paths.Count == 0
            ? Task.CompletedTask
            : RunGitMutationAsync(new List<string> { "reset", "HEAD", "--" }.Concat(paths).ToList(), repoRoot, ct);

    public static Task<string> CommitAsync(string message, string repoRoot, CancellationToken ct = default)
    {
        var trimmed = message.Trim();
        if (trimmed.Length == 0)
            throw BackendException.OperationFailed("Le message de commit ne peut pas être vide.");
        return RunGitMutationAsync(new List<string> { "commit", "-m", trimmed }, repoRoot, ct);
    }

    public static Task<string> PullAsync(string repoRoot, CancellationToken ct = default) =>
        RunGitMutationAsync(new List<string> { "pull" }, repoRoot, ct);

    public static Task<string> PushAsync(string repoRoot, CancellationToken ct = default) =>
        RunGitMutationAsync(new List<string> { "push" }, repoRoot, ct);

    private static async Task<string> RunGitMutationAsync(List<string> args, string workingDirectory, CancellationToken ct)
    {
        var res = await RunGitAsync(args, workingDirectory, ct).ConfigureAwait(false);
        if (res.ExitCode != 0)
        {
            var err = res.StdErr.Trim();
            var stdout = res.StdOut.Trim();
            throw BackendException.OperationFailed(err.Length > 0 ? err : stdout);
        }
        return res.StdOut.Trim();
    }
}
