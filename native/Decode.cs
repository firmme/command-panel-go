using System.Buffers;
namespace Panel;

// Keep incomplete UTF-8 suffixes. Some Windows programs (including redirected
// cmd built-ins) emit OEM bytes even when the console code page has changed.
sealed class Decode
{
    [DllImport("kernel32")] static extern int GetOEMCP();
    internal static readonly Encoding Oem = CodePagesEncodingProvider.Instance.GetEncoding(GetOEMCP()) ?? Encoding.UTF8;
    readonly byte[] data = new byte[16388];
    int carry;
    public async IAsyncEnumerable<string> Read(Stream source)
    {
        while (true)
        {
            int n = await source.ReadAsync(data.AsMemory(carry, 16384));
            int len = n + carry;
            int start = 0;
            carry = 0;
            var text = new StringBuilder(len);
            while (start < len)
            {
                int end = Array.IndexOf(data, (byte)10, start, len - start);
                if (end < 0)
                    end = len;
                else
                    end++;
                var status = System.Text.Unicode.Utf8.IsValid(data.AsSpan(start, end - start));
                int cut = end;
                if (!status && end == len && n != 0)
                {
                    int i = end - 1;
                    while (i > start && i > end - 4 && (data[i] & 192) == 128)
                        i--;
                    if (Rune.DecodeFromUtf8(data.AsSpan(i, end - i), out _, out _) == OperationStatus.NeedMoreData
                       && System.Text.Unicode.Utf8.IsValid(data.AsSpan(start, i - start)))
                    {
                        cut = i;
                        status = true;
                    }
                }
                if (!status && end == len && n != 0 && Oem.CodePage != 65001)
                {
                    var decoder = Oem.GetDecoder();
                    int full = Oem.GetCharCount(data, start, end - start);
                    if (decoder.GetCharCount(data, start, end - start, false) < full)
                        cut--;
                }
                text.Append((status ? Encoding.UTF8 : Oem).GetString(data, start, cut - start));
                carry = end - cut;
                start = end;
            }
            if (carry > 0)
                Array.Copy(data, len - carry, data, 0, carry);
            if (text.Length > 0)
                yield return text.ToString();
            if (n == 0)
                break;
        }
    }
}

sealed class ProtectedOutput : Stream
{
    readonly Stream source;
    readonly byte[][] secrets;
    readonly byte[] input;
    int pending;
    bool eof;
    public ProtectedOutput(Stream source, string[] values)
    {
        this.source = source;
        secrets = values.SelectMany(s => new[] { Encoding.UTF8.GetBytes(s), Decode.Oem.GetBytes(s) })
            .Where(b => b.Length > 0 && values.Any(s => Encoding.UTF8.GetString(b) == s || Decode.Oem.GetString(b) == s))
            .OrderByDescending(b => b.Length).ToArray();
        input = new byte[16384 + secrets[0].Length];
    }
    int Filter(Span<byte> dest, out bool needMore)
    {
        int used = 0, written = 0;
        needMore = false;
        while (used < pending && dest.Length - written >= 10)
        {
            var rest = input.AsSpan(used, pending - used);
            int length = 0;
            foreach (var value in secrets)
            {
                if (!eof && rest.Length < value.Length && value.AsSpan().StartsWith(rest))
                {
                    needMore = true;
                    break;
                }
                if (rest.StartsWith(value))
                {
                    length = value.Length;
                    break;
                }
            }
            if (needMore)
                break;
            if (length > 0)
            {
                "[REDACTED]"u8.CopyTo(dest[written..]);
                written += 10;
                used += length;
            }
            else
                dest[written++] = input[used++];
        }
        pending -= used;
        if (used != 0 && pending != 0)
            Array.Copy(input, used, input, 0, pending);
        return written;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> dest, CancellationToken ct = default)
    {
        if (dest.Length < 10)
            throw new ArgumentException("Buffer too small");
        while (true)
        {
            if (pending > 0)
            {
                int n = Filter(dest.Span, out _);
                if (n != 0)
                    return n;
            }
            if (eof)
                return 0;
            int read = await source.ReadAsync(input.AsMemory(pending), ct);
            pending += read;
            eof = read == 0;
        }
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException(); set => throw new NotSupportedException();
    }
    public override void Flush()
    {
    }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
