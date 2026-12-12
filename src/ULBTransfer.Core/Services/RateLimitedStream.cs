using ULBTransfer.Core.Models;
namespace ULBTransfer.Core.Services;

/// <summary>
/// Stream wrapper that throttles throughput to a maximum number of bytes per second
/// using a fixed 1-second sliding window. Used to enforce
/// <see cref="AppPreferences.BandwidthLimitKBps"/> on backends without a built-in
/// rate limiter (SFTP via SSH.NET, WebDAV via HttpClient).
/// </summary>
public sealed class RateLimitedStream : Stream
{
    private readonly Stream _inner;
    private readonly long _maxBytesPerSecond;
    private readonly object _gate = new();
    private long _windowStartTicks;
    private long _windowBytes;

    public RateLimitedStream(Stream inner, long maxBytesPerSecond)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _maxBytesPerSecond = Math.Max(0, maxBytesPerSecond);
        _windowStartTicks = DateTime.UtcNow.Ticks;
    }

    /// <summary>Returns the delay in milliseconds to wait before <paramref name="count"/> bytes may pass, or 0 if they fit in the current window.</summary>
    private int Reserve(long count)
    {
        if (_maxBytesPerSecond <= 0 || count <= 0) return 0;
        lock (_gate)
        {
            long now = DateTime.UtcNow.Ticks;
            if (now - _windowStartTicks >= TimeSpan.TicksPerSecond)
            {
                _windowStartTicks = now;
                _windowBytes = 0;
            }
            if (_windowBytes + count <= _maxBytesPerSecond || count >= _maxBytesPerSecond)
            {
                _windowBytes += count;
                return 0;
            }
            var remaining = TimeSpan.FromSeconds(1) - new TimeSpan(now - _windowStartTicks);
            return (int)Math.Max(1, Math.Ceiling(remaining.TotalMilliseconds));
        }
    }

    private async Task ThrottleAsync(long count, CancellationToken ct)
    {
        while (true)
        {
            int wait = Reserve(count);
            if (wait == 0) return;
            await Task.Delay(wait, ct).ConfigureAwait(false);
        }
    }

    private void ThrottleSync(long count)
    {
        while (true)
        {
            int wait = Reserve(count);
            if (wait == 0) return;
            Thread.Sleep(wait);
        }
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush() => _inner.Flush();

    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = _inner.Read(buffer, offset, count);
        ThrottleSync(n);
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => _inner.SetLength(value);

    public override void Write(byte[] buffer, int offset, int count)
    {
        _inner.Write(buffer, offset, count);
        ThrottleSync(count);
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        int n = await _inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        await ThrottleAsync(n, cancellationToken).ConfigureAwait(false);
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int n = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        await ThrottleAsync(n, cancellationToken).ConfigureAwait(false);
        return n;
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await _inner.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        await ThrottleAsync(count, cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        await ThrottleAsync(buffer.Length, cancellationToken).ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}
