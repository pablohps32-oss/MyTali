using System.Net;
using System.Security.Cryptography;
using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

[CollectionDefinition("Disposable updater filesystem", DisableParallelization = true)]
public sealed class DisposableUpdaterFilesystemCollection { }

/// <summary>Uses the production download/staging path only in a fresh hosted CI VM.</summary>
[Collection("Disposable updater filesystem")]
public sealed class UpdateDownloadFilesystemTests
{
    public static bool DisposableWindows => OperatingSystem.IsWindows() &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted";

    [Theory(SkipUnless = nameof(DisposableWindows), Skip = "Requires a fresh disposable GitHub-hosted Windows VM")]
    [Trait("Category", "Integration")]
    [InlineData("reported-size")]
    [InlineData("truncated")]
    [InlineData("overrun")]
    [InlineData("stream-failure")]
    [InlineData("cancel")]
    [InlineData("wrong-hash")]
    [InlineData("invalid-signature")]
    [InlineData("http-failure")]
    public async Task FailedDownloadsNeverReturnAnInstallerAndRemoveTheirPartialFile(string scenario)
    {
        byte[] data = Enumerable.Range(0, 131072).Select(i => (byte)(i % 251)).ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(data));
        var manifest = new SignedUpdateManifest("3.2.3-beta.2", "3.2.2",
            scenario == "wrong-hash" ? new string('0', 64) : hash, data.Length,
            new Uri("https://github.com/pablohps32-oss/MyTali/releases/download/v3.2.3-beta.2/MyTali-Setup-x64.exe"),
            DateTimeOffset.UtcNow.AddDays(1), new string('A', 40), "Synthetic test", true);
        string staging = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectThalita", "updates");
        string[] Snapshot() => Directory.Exists(staging)
            ? Directory.GetFiles(staging, "MyTali-Setup-*.exe").Order(StringComparer.OrdinalIgnoreCase).ToArray() : [];
        string[] before = Snapshot();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var handler = new DownloadHandler(data, scenario);
        using var http = new HttpClient(handler);
        using var client = new SignedUpdateClient(http);
        var progress = new InlineProgress(p => { if (scenario == "cancel") cancellation.Cancel(); });
        Exception? failure = await Record.ExceptionAsync(async () =>
        {
            using var unexpected = await client.DownloadAndVerifyAsync(manifest, new HashSet<string> { "github.com" }, cancellation.Token, progress);
        });
        Assert.NotNull(failure);
        Assert.Equal(1, handler.Calls); // proves failure occurred after staging, not from a setup permission error
        if (scenario == "cancel") Assert.IsAssignableFrom<OperationCanceledException>(failure);
        else if (scenario == "http-failure") Assert.IsAssignableFrom<HttpRequestException>(failure);
        else if (scenario == "stream-failure") Assert.IsAssignableFrom<IOException>(failure);
        else Assert.IsAssignableFrom<InvalidDataException>(failure);
        if (scenario is "wrong-hash" or "invalid-signature")
            Assert.Equal(data.Length, progress.LastBytes); // reached final verification
        Assert.Equal(before, Snapshot());
    }

    private sealed class InlineProgress(Action<UpdateDownloadProgress> action) : IProgress<UpdateDownloadProgress>
    {
        public long LastBytes;
        public void Report(UpdateDownloadProgress value) { LastBytes = value.ReceivedBytes; action(value); }
    }

    private sealed class DownloadHandler(byte[] data, string scenario) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Null(request.Headers.Authorization);
            if (scenario == "http-failure") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            byte[] body = scenario == "truncated" ? data[..65536] : scenario == "overrun" ? [.. data, 1] : data;
            var content = new StreamContent(new FaultStream(body, scenario == "stream-failure"));
            // Explicit Content-Length avoids seekable stream auto-lengths for truncation/overrun.
            content.Headers.ContentLength = scenario == "reported-size" ? data.Length + 1 : data.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class FaultStream(byte[] bytes, bool fail) : Stream
    {
        private int position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (fail && position >= 32768) throw new IOException("Synthetic connection interruption");
            int length = Math.Min(Math.Min(buffer.Length, 32768), bytes.Length - position);
            bytes.AsSpan(position, length).CopyTo(buffer); position += length; return length;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); return ValueTask.FromResult(Read(buffer.Span));
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
