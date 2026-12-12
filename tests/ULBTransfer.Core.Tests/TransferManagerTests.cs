using ULBTransfer.Core.Models;
using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class TransferManagerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ulb-tm-" + Guid.NewGuid().ToString("N"));

    public TransferManagerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeBackend : IFileBackend
    {
        public Dictionary<string, byte[]> Files { get; } = new();
        public string? RemoteChecksum { get; set; }
        public ConnectionProfile Profile { get; } = new()
        {
            Id = Guid.NewGuid(), Host = "fake.local", Port = 22, Username = "u", Protocol = TransferProtocol.Sftp
        };
        public PaneEndpoint Endpoint => new PaneEndpoint.RemoteEndpoint(Profile);
        public string DefaultDirectory => "/";

        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<IReadOnlyList<FileItem>> ListDirectoryAsync(string path, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FileItem>>(Array.Empty<FileItem>());
        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteItemAsync(string path, bool isDirectory, CancellationToken ct = default) => Task.CompletedTask;
        public Task RenameItemAsync(string oldPath, string newPath, CancellationToken ct = default) => Task.CompletedTask;
        public Task ChangePermissionsAsync(string path, int posixMode, CancellationToken ct = default) => Task.CompletedTask;

        public Task DownloadFileAsync(string remotePath, string localPath, long expectedSize, bool resume,
            DateTime? remoteModificationDate, CancellationToken ct, IProgress<TransferProgress>? progress = null)
        {
            var data = Files[remotePath];
            File.WriteAllBytes(localPath, data);
            progress?.Report(new TransferProgress(data.Length, data.Length));
            return Task.CompletedTask;
        }

        public Task UploadFileAsync(string localPath, string remotePath, bool resume,
            DateTime? sourceModificationDate, CancellationToken ct, IProgress<TransferProgress>? progress = null)
        {
            Files[remotePath] = File.ReadAllBytes(localPath);
            progress?.Report(new TransferProgress(Files[remotePath].Length, Files[remotePath].Length));
            return Task.CompletedTask;
        }

        public Task<string?> GetRemoteChecksumAsync(string path, CancellationToken ct = default) =>
            Task.FromResult(RemoteChecksum);
    }

    private static async Task WaitTerminalAsync(TransferManager tm, int timeoutMs = 15000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (tm.Tasks.Count > 0 && tm.Tasks.All(t => t.Status.IsTerminal)) return;
            await Task.Delay(50);
        }
        throw new TimeoutException("Transfer did not reach a terminal state in time.");
    }

    [Fact]
    public async Task Download_RemoteToLocal_CompletesAndPreservesDate()
    {
        var cm = new ConnectionManager();
        var fake = new FakeBackend();
        var mod = new DateTime(2026, 3, 14, 10, 0, 0, DateTimeKind.Utc);
        fake.Files["/docs/rapport.pdf"] = new byte[] { 1, 2, 3, 4, 5 };
        cm.RegisterBackendForTesting(fake);
        var tm = new TransferManager(cm);

        var item = new FileItem
        {
            Name = "rapport.pdf", Path = "/docs/rapport.pdf", Size = 5, ModificationDate = mod
        };
        tm.Enqueue(new[] { item }, fake.Endpoint, PaneEndpoint.Local, _dir);

        await WaitTerminalAsync(tm);
        var task = tm.Tasks.Single();
        Assert.True(task.Status is TransferStatus.Completed, $"status = {task.Status}");
        var local = Path.Combine(_dir, "rapport.pdf");
        Assert.True(File.Exists(local));
        Assert.Equal(5, new FileInfo(local).Length);
        // PreserveModificationDates defaults to true → date should be preserved
        var written = File.GetLastWriteTimeUtc(local);
        Assert.True(Math.Abs((written - mod).TotalSeconds) < 2, $"date not preserved: {written:o} vs {mod:o}");
    }

    [Fact]
    public async Task Enqueue_SelfCopy_IsSkipped()
    {
        var cm = new ConnectionManager();
        var fake = new FakeBackend();
        cm.RegisterBackendForTesting(fake);
        var tm = new TransferManager(cm);

        var item = new FileItem { Name = "a.txt", Path = "/a.txt", Size = 1 };
        tm.Enqueue(new[] { item }, fake.Endpoint, fake.Endpoint, "/");
        await Task.Delay(300);
        Assert.Empty(tm.Tasks);
    }

    [Fact]
    public async Task Enqueue_KeepBoth_RenamesToAvoidCollision()
    {
        var cm = new ConnectionManager();
        var fake = new FakeBackend();
        fake.Files["/a.txt"] = new byte[] { 42 };
        cm.RegisterBackendForTesting(fake);
        var tm = new TransferManager(cm);

        var item = new FileItem { Name = "a.txt", Path = "/a.txt", Size = 1 };
        var existing = new[] { new FileItem { Name = "a.txt", Path = Path.Combine(_dir, "a.txt"), Size = 9 } };
        tm.Enqueue(new[] { item }, fake.Endpoint, PaneEndpoint.Local, _dir, move: false,
            existingDestinationItems: existing, conflictResolution: ConflictResolution.KeepBoth);

        await WaitTerminalAsync(tm);
        var task = tm.Tasks.Single();
        Assert.True(task.Status is TransferStatus.Completed, $"status = {task.Status}");
        Assert.NotEqual("a.txt", task.FileName); // renamed to keep both
        Assert.True(File.Exists(Path.Combine(_dir, task.FileName)));
    }

    [Fact]
    public async Task Enqueue_UnsafeEntryName_IsRejected()
    {
        var cm = new ConnectionManager();
        var fake = new FakeBackend();
        fake.Files["/../../evil.txt"] = new byte[] { 1 };
        cm.RegisterBackendForTesting(fake);
        var tm = new TransferManager(cm);

        var item = new FileItem { Name = "../evil.txt", Path = "/../../evil.txt", Size = 1 };
        tm.Enqueue(new[] { item }, fake.Endpoint, PaneEndpoint.Local, _dir);
        await Task.Delay(200);
        Assert.Empty(tm.Tasks);
    }
}
