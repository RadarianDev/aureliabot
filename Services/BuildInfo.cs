using System.Diagnostics;
using System.Reflection;

public sealed record GitCheckout(string Commit, string? Branch);

public static class BuildInfo
{
    public static string? Commit { get; } = typeof(BuildInfo).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        .Split('+') is [_, var revision, ..] && revision.Length > 0 ? revision : null;

    public static DateTimeOffset StartedAt { get; } = new(Process.GetCurrentProcess().StartTime);

    public static GitCheckout? ReadCheckout(string root)
    {
        var git = Path.Combine(root, ".git");
        var headFile = Path.Combine(git, "HEAD");
        if (!File.Exists(headFile)) return null;

        var head = File.ReadAllText(headFile).Trim();
        if (!head.StartsWith("ref: ")) return new GitCheckout(head, null);

        var reference = head["ref: ".Length..];
        var branch = reference.StartsWith("refs/heads/") ? reference["refs/heads/".Length..] : reference;
        var looseRef = Path.Combine(git, reference);
        if (File.Exists(looseRef)) return new GitCheckout(File.ReadAllText(looseRef).Trim(), branch);

        var packed = Path.Combine(git, "packed-refs");
        if (!File.Exists(packed)) return null;
        var commit = File.ReadLines(packed)
            .Select(line => line.Split(' '))
            .FirstOrDefault(parts => parts.Length == 2 && parts[1] == reference)?[0];
        return commit is null ? null : new GitCheckout(commit, branch);
    }

    public static string Short(string commit) => commit.Length > 7 ? commit[..7] : commit;
}
