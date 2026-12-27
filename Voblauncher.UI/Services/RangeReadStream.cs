using System.IO;
namespace Voblauncher.UI.Services;

internal sealed class RangeNotSupportedException(string message) : IOException(message);

// Seekable, bounded-cache view of a release asset. Every request is checked
// against the expected range and total size; credentials stay on the API request.
internal sealed class RangeReadStream(Uri url, string token, long length, Action<long> reportDownloadedBytes) : Stream
{
    private const int BlockSize = 1024 * 1024;
    private long position;
    private long cacheStart = -1;
    private long downloadedBytes;
    private byte[] cache = [];
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => position; set => Seek(value, SeekOrigin.Begin); }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        if (position >= length || buffer.Length == 0) return 0;
        var written = 0;
        while (buffer.Length > 0 && position < length)
        {
            if (cacheStart < 0 || position < cacheStart || position >= cacheStart + cache.Length)
            {
                cacheStart = position / BlockSize * BlockSize;
                var end = Math.Min(length - 1, cacheStart + BlockSize - 1);
                cache = GithubBuildService.FetchRange(url, token, cacheStart, end, length);
                downloadedBytes += cache.Length;
                reportDownloadedBytes(downloadedBytes);
            }
            var within = checked((int)(position - cacheStart));
            var amount = Math.Min(buffer.Length, cache.Length - within);
            cache.AsSpan(within, amount).CopyTo(buffer);
            position += amount; written += amount; buffer = buffer[amount..];
        }
        return written;
    }
    public override long Seek(long offset, SeekOrigin origin)
    {
        var next = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => checked(position + offset), SeekOrigin.End => checked(length + offset), _ => throw new ArgumentOutOfRangeException(nameof(origin)) };
        if (next < 0) throw new IOException("Cannot seek before the archive.");
        position = next;
        return position;
    }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
