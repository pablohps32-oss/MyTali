using Thalita.UI;
using Xunit;

namespace Thalita.Tests;

public sealed class JournalFileDialogPolicyTests
{
    [Fact]
    public void ResolveInitialDirectoryUsesTheFirstExistingReadableDirectory()
    {
        using var roots = new TestRoots();
        string preferred = Directory.CreateDirectory(Path.Combine(roots.Root, "sessions")).FullName;
        string fallback = Directory.CreateDirectory(Path.Combine(roots.Root, "documents")).FullName;

        Assert.Equal(Path.GetFullPath(preferred), JournalFileDialogPolicy.ResolveInitialDirectory(preferred, fallback));
    }

    [Fact]
    public void ResolveInitialDirectorySkipsMissingOrNonDirectoryCandidates()
    {
        using var roots = new TestRoots();
        string fileCandidate = Path.Combine(roots.Root, "not-a-directory");
        File.WriteAllText(fileCandidate, "fixture");
        string fallback = Directory.CreateDirectory(Path.Combine(roots.Root, "documents")).FullName;

        Assert.Equal(Path.GetFullPath(fallback), JournalFileDialogPolicy.ResolveInitialDirectory(
            Path.Combine(roots.Root, "missing"), fileCandidate, fallback));
    }

    [Fact]
    public void ResolveInitialDirectoryFallsBackToTheApplicationFolder()
    {
        using var roots = new TestRoots();

        Assert.Equal(AppContext.BaseDirectory, JournalFileDialogPolicy.ResolveInitialDirectory(
            Path.Combine(roots.Root, "missing")));
    }

    private sealed class TestRoots : IDisposable
    {
        public string Root { get; }

        public TestRoots()
        {
            string configured = Environment.GetEnvironmentVariable("THALITA_TEST_ROOT") ?? Path.GetTempPath();
            Root = Path.Combine(configured, $"journal-dialog-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch { }
        }
    }
}
