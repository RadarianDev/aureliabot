using Xunit;

namespace AureliaBot.Tests;

public class BuildInfoTests : IDisposable
{
    private const string Commit = "4b1003609931397070672b28287c0a64c37f6803";
    private readonly string _root = Directory.CreateTempSubdirectory("aurelia-git-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void WriteGitFile(string relative, string text)
    {
        var path = Path.Combine(_root, ".git", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void ReadsTheBranchCommit_FromALooseRef()
    {
        WriteGitFile("HEAD", "ref: refs/heads/main\n");
        WriteGitFile("refs/heads/main", Commit + "\n");
        Assert.Equal(new GitCheckout(Commit, "main"), BuildInfo.ReadCheckout(_root));
    }

    [Fact]
    public void ReadsTheBranchCommit_FromPackedRefs()
    {
        WriteGitFile("HEAD", "ref: refs/heads/main\n");
        WriteGitFile("packed-refs", $"# pack-refs with: peeled fully-peeled sorted\n{Commit} refs/heads/main\n");
        Assert.Equal(new GitCheckout(Commit, "main"), BuildInfo.ReadCheckout(_root));
    }

    [Fact]
    public void ReadsADetachedHead()
    {
        WriteGitFile("HEAD", Commit + "\n");
        Assert.Equal(new GitCheckout(Commit, null), BuildInfo.ReadCheckout(_root));
    }

    [Fact]
    public void IsNull_OutsideACheckout() => Assert.Null(BuildInfo.ReadCheckout(_root));

    [Fact]
    public void TheBuildRecordsItsCommit() => Assert.NotNull(BuildInfo.Commit);
}
