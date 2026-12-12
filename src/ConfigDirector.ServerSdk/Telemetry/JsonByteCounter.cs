using System.Buffers;

namespace ConfigDirector.Telemetry;

internal sealed class JsonByteCounter : IBufferWriter<byte>, IDisposable
{
    private const int SmallestScratchBytes = 256;
    private const int UnicodeEscapeBytes = 6;
    private const int UnicodeEscapeHexDigits = 4;
    private const int SurrogatePairBytes = 4;

    private byte[] _scratch = [];
    private bool _afterBackslash;
    private int _hexDigitsLeft;
    private int _escapedCodeUnit;

    internal long SdkServerByteCount { get; private set; }

    public void Advance(int count)
    {
        SdkServerByteCount += count;
        var unread = _scratch.AsSpan(0, count);
        while (!unread.IsEmpty)
        {
            var nextEscapeByte = _afterBackslash || _hexDigitsLeft > 0 ? 0 : unread.IndexOf((byte)'\\');
            if (nextEscapeByte < 0)
            {
                return;
            }

            ReadEscapeByte(unread[nextEscapeByte]);
            unread = unread.Slice(nextEscapeByte + 1);
        }
    }

    public Memory<byte> GetMemory(int sizeHint = 0) => ScratchOfAtLeast(sizeHint);

    public Span<byte> GetSpan(int sizeHint = 0) => ScratchOfAtLeast(sizeHint);

    public void Dispose() => ReturnScratch();

    private void ReadEscapeByte(byte escapeByte)
    {
        if (_hexDigitsLeft > 0)
        {
            _escapedCodeUnit = (_escapedCodeUnit << 4) | HexDigitValueOf(escapeByte);
            _hexDigitsLeft--;
            if (_hexDigitsLeft == 0)
            {
                SdkServerByteCount += SdkServerByteCountOf(_escapedCodeUnit) - UnicodeEscapeBytes;
            }
        }
        else if (_afterBackslash)
        {
            _afterBackslash = false;
            if (escapeByte == (byte)'u')
            {
                _hexDigitsLeft = UnicodeEscapeHexDigits;
                _escapedCodeUnit = 0;
            }
        }
        else
        {
            _afterBackslash = true;
        }
    }

    private static int HexDigitValueOf(byte hexDigit) =>
        hexDigit <= (byte)'9' ? hexDigit - '0' : (hexDigit | 0x20) - 'a' + 10;

    private static int SdkServerByteCountOf(int escapedCodeUnit) =>
        escapedCodeUnit switch
        {
            < 0x20 => UnicodeEscapeBytes,
            < 0x80 => 1,
            < 0x800 => 2,
            >= 0xD800 and <= 0xDBFF => SurrogatePairBytes,
            >= 0xDC00 and <= 0xDFFF => 0,
            _ => 3,
        };

    private byte[] ScratchOfAtLeast(int sizeHint)
    {
        var bytesNeeded = Math.Max(sizeHint, SmallestScratchBytes);
        if (_scratch.Length < bytesNeeded)
        {
            ReturnScratch();
            _scratch = ArrayPool<byte>.Shared.Rent(bytesNeeded);
        }

        return _scratch;
    }

    private void ReturnScratch()
    {
        if (_scratch.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_scratch);
            _scratch = [];
        }
    }
}
