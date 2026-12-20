using System.Text;

namespace LogLens.Services.Input;

// Opens a log as text. UTF-8 (the usual case) reads exactly as before; UTF-16 without a byte-order mark
// (some Windows tools) and files that aren't valid UTF-8 (older ANSI logs) are detected from the first bytes.
public static class TextDecoding
{
    private const int SniffBytes = 64 * 1024;
    private const int BufferSize = 4 * 1024 * 1024;

    public static StreamReader OpenText(Stream stream)
    {
        var head = new byte[SniffBytes];
        int read = 0, n;
        while (read < head.Length && (n = stream.Read(head, read, head.Length - read)) > 0) read += n;

        var encoding = Detect(head, read);
        var combined = new PrefixedStream(head, read, stream);
        // A byte-order mark, when present, still wins
        return new StreamReader(combined, encoding, detectEncodingFromByteOrderMarks: true, bufferSize: BufferSize);
    }

    public static Encoding Detect(byte[] b, int length)
    {
        if (length >= 2 && (b[0] == 0xFF && b[1] == 0xFE || b[0] == 0xFE && b[1] == 0xFF)) return Encoding.UTF8; // mark decides
        if (length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8;

        // UTF-16 text: about half the bytes are zero, on odd positions (little-endian) or even ones (big-endian)
        int sample = Math.Min(length, 4096) & ~1;
        if (sample >= 8)
        {
            int zeroEven = 0, zeroOdd = 0;
            for (int i = 0; i < sample; i += 2)
            {
                if (b[i] == 0) zeroEven++;
                if (b[i + 1] == 0) zeroOdd++;
            }
            int pairs = sample / 2;
            if (zeroOdd > pairs * 0.3 && zeroEven < pairs * 0.05) return Encoding.Unicode;
            if (zeroEven > pairs * 0.3 && zeroOdd < pairs * 0.05) return Encoding.BigEndianUnicode;
        }

        return IsValidUtf8(b, length) ? Encoding.UTF8 : Encoding.Latin1;
    }

    private static bool IsValidUtf8(byte[] b, int length)
    {
        // Don't judge a character cut off at the end of the sniffed bytes
        int end = length;
        for (int back = 1; back <= 3 && end - back >= 0; back++)
        {
            byte c = b[end - back];
            if ((c & 0xC0) == 0x80) continue;
            if ((c & 0xC0) == 0xC0) end -= back;
            break;
        }
        try
        {
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(b, 0, end);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    public static IEnumerable<string> Lines(StreamReader reader)
    {
        string? line;
        while ((line = reader.ReadLine()) != null)
            yield return line.TrimEnd('\r');
    }
}
