// Port of Tesseract 5.5.5 src/ccutil/scanutils.h and src/ccutil/scanutils.cpp.
// Only tfscanf and its internal helpers (tvfscanf, streamtoumax, streamtofloat,
// SkipSpace, DigitValue, SetBit, TestBit) are in scanutils.cpp; all of them are
// ported so UNLV box/zone reading and parameter/test formatted scanning match
// upstream byte-for-byte.
using System;
using System.IO;
using System.Text;

namespace Tesseract.CCUtil;

/// <summary>Typed output slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal abstract class ScanArg
{
    private protected ScanArg()
    {
    }

    internal abstract void SetInteger(ulong value);

    internal abstract void SetFloat(double value);

    internal abstract void SetBytes(ReadOnlySpan<byte> bytes);

    /// <summary>Creates an integer output slot (<c>%d</c>, <c>%i</c>, <c>%u</c>, <c>%o</c>, <c>%x</c>, <c>%n</c>).</summary>
    internal static Int32ScanArg Int32(int initial = 0)
    {
        return new Int32ScanArg { Value = initial };
    }

    /// <summary>Creates an unsigned integer output slot.</summary>
    internal static UInt32ScanArg UInt32(uint initial = 0)
    {
        return new UInt32ScanArg { Value = initial };
    }

    /// <summary>Creates a 64-bit signed integer output slot (<c>%lld</c>, <c>%jd</c>).</summary>
    internal static Int64ScanArg Int64(long initial = 0)
    {
        return new Int64ScanArg { Value = initial };
    }

    /// <summary>Creates a 64-bit unsigned integer output slot (<c>%llu</c>, <c>%llx</c>, <c>%p</c>).</summary>
    internal static UInt64ScanArg UInt64(ulong initial = 0)
    {
        return new UInt64ScanArg { Value = initial };
    }

    /// <summary>Creates a 16-bit signed integer output slot (<c>%hd</c>).</summary>
    internal static Int16ScanArg Int16(short initial = 0)
    {
        return new Int16ScanArg { Value = initial };
    }

    /// <summary>Creates an 8-bit unsigned integer output slot (<c>%hhd</c>, <c>%hhu</c>).</summary>
    internal static ByteScanArg Byte(byte initial = 0)
    {
        return new ByteScanArg { Value = initial };
    }

    /// <summary>Creates a single-precision float output slot (<c>%f</c>, <c>%e</c>, <c>%g</c>).</summary>
    internal static SingleScanArg Single(float initial = 0f)
    {
        return new SingleScanArg { Value = initial };
    }

    /// <summary>Creates a double-precision float output slot (<c>%lf</c>, <c>%le</c>, <c>%lg</c>).</summary>
    internal static DoubleScanArg Double(double initial = 0.0)
    {
        return new DoubleScanArg { Value = initial };
    }

    /// <summary>Creates a string/character output slot (<c>%s</c>, <c>%c</c>, <c>%[...]</c>).</summary>
    internal static StringScanArg String(string initial = "")
    {
        return new StringScanArg { Value = initial };
    }
}

/// <summary>32-bit signed integer slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal sealed class Int32ScanArg : ScanArg
{
    internal int Value { get; set; }

    internal override void SetInteger(ulong value)
    {
        Value = unchecked((int)(uint)value);
    }

    internal override void SetFloat(double value)
    {
        throw new InvalidOperationException("Float conversion requires SingleScanArg or DoubleScanArg.");
    }

    internal override void SetBytes(ReadOnlySpan<byte> bytes)
    {
        throw new InvalidOperationException("String conversion requires StringScanArg.");
    }
}

/// <summary>32-bit unsigned integer slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal sealed class UInt32ScanArg : ScanArg
{
    internal uint Value { get; set; }

    internal override void SetInteger(ulong value)
    {
        Value = unchecked((uint)value);
    }

    internal override void SetFloat(double value)
    {
        throw new InvalidOperationException("Float conversion requires SingleScanArg or DoubleScanArg.");
    }

    internal override void SetBytes(ReadOnlySpan<byte> bytes)
    {
        throw new InvalidOperationException("String conversion requires StringScanArg.");
    }
}

/// <summary>64-bit signed integer slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal sealed class Int64ScanArg : ScanArg
{
    internal long Value { get; set; }

    internal override void SetInteger(ulong value)
    {
        Value = unchecked((long)value);
    }

    internal override void SetFloat(double value)
    {
        throw new InvalidOperationException("Float conversion requires SingleScanArg or DoubleScanArg.");
    }

    internal override void SetBytes(ReadOnlySpan<byte> bytes)
    {
        throw new InvalidOperationException("String conversion requires StringScanArg.");
    }
}

/// <summary>64-bit unsigned integer slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal sealed class UInt64ScanArg : ScanArg
{
    internal ulong Value { get; set; }

    internal override void SetInteger(ulong value)
    {
        Value = value;
    }

    internal override void SetFloat(double value)
    {
        throw new InvalidOperationException("Float conversion requires SingleScanArg or DoubleScanArg.");
    }

    internal override void SetBytes(ReadOnlySpan<byte> bytes)
    {
        throw new InvalidOperationException("String conversion requires StringScanArg.");
    }
}

/// <summary>16-bit signed integer slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal sealed class Int16ScanArg : ScanArg
{
    internal short Value { get; set; }

    internal override void SetInteger(ulong value)
    {
        Value = unchecked((short)(ushort)value);
    }

    internal override void SetFloat(double value)
    {
        throw new InvalidOperationException("Float conversion requires SingleScanArg or DoubleScanArg.");
    }

    internal override void SetBytes(ReadOnlySpan<byte> bytes)
    {
        throw new InvalidOperationException("String conversion requires StringScanArg.");
    }
}

/// <summary>8-bit unsigned integer slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal sealed class ByteScanArg : ScanArg
{
    internal byte Value { get; set; }

    internal override void SetInteger(ulong value)
    {
        Value = unchecked((byte)value);
    }

    internal override void SetFloat(double value)
    {
        throw new InvalidOperationException("Float conversion requires SingleScanArg or DoubleScanArg.");
    }

    internal override void SetBytes(ReadOnlySpan<byte> bytes)
    {
        throw new InvalidOperationException("String conversion requires StringScanArg.");
    }
}

/// <summary>Single-precision float slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal sealed class SingleScanArg : ScanArg
{
    internal float Value { get; set; }

    internal override void SetInteger(ulong value)
    {
        throw new InvalidOperationException("Integer conversion requires an integer ScanArg.");
    }

    internal override void SetFloat(double value)
    {
        Value = (float)value;
    }

    internal override void SetBytes(ReadOnlySpan<byte> bytes)
    {
        throw new InvalidOperationException("String conversion requires StringScanArg.");
    }
}

/// <summary>Double-precision float slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal sealed class DoubleScanArg : ScanArg
{
    internal double Value { get; set; }

    internal override void SetInteger(ulong value)
    {
        throw new InvalidOperationException("Integer conversion requires an integer ScanArg.");
    }

    internal override void SetFloat(double value)
    {
        Value = value;
    }

    internal override void SetBytes(ReadOnlySpan<byte> bytes)
    {
        throw new InvalidOperationException("String conversion requires StringScanArg.");
    }
}

/// <summary>Byte/UTF-8 string slot for <c>ScanUtils.Tfscanf</c>.</summary>
internal sealed class StringScanArg : ScanArg
{
    private byte[] rawBytes = Array.Empty<byte>();

    internal string Value { get; set; } = string.Empty;

    internal ReadOnlySpan<byte> RawBytes => rawBytes;

    internal override void SetInteger(ulong value)
    {
        throw new InvalidOperationException("Integer conversion requires an integer ScanArg.");
    }

    internal override void SetFloat(double value)
    {
        throw new InvalidOperationException("Float conversion requires SingleScanArg or DoubleScanArg.");
    }

    internal override void SetBytes(ReadOnlySpan<byte> bytes)
    {
        rawBytes = bytes.ToArray();
        Value = Encoding.UTF8.GetString(rawBytes);
    }
}

/// <summary>Byte cursor with single-byte <c>fgetc</c>/<c>ungetc</c>/<c>ftell</c> semantics matching <c>FILE*</c>.</summary>
internal sealed class ScanInput
{
    private const int NoPushback = -2;
    private readonly Stream? stream;
    private readonly byte[]? buffer;
    private int position;
    private int pushback = NoPushback;

    // Wraps a seekable or sequential Stream.
    internal ScanInput(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        this.stream = stream;
    }

    // Wraps an in-memory byte array.
    internal ScanInput(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        buffer = bytes;
    }

    // Wraps a UTF-8 string.
    internal ScanInput(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        buffer = Encoding.UTF8.GetBytes(text);
    }

    // stdio fgetc: returns 0..255 or -1 (EOF).
    internal int GetByte()
    {
        if (pushback != NoPushback)
        {
            int pushed = pushback;
            pushback = NoPushback;
            position++;
            return pushed;
        }

        if (buffer != null)
        {
            if (position >= buffer.Length)
            {
                return -1;
            }

            return buffer[position++];
        }

        int read = stream!.ReadByte();
        if (read >= 0)
        {
            position++;
        }

        return read;
    }

    // stdio ungetc: ignores EOF (-1), pushes back 1 byte and decrements position.
    internal void UngetByte(int ch)
    {
        if (ch < 0)
        {
            return;
        }

        pushback = ch & 0xFF;
        position--;
    }

    // stdio ftell: logical byte offset accounting for ungetc pushback.
    internal long Tell()
    {
        return position;
    }
}

/// <summary>Locale-independent formatted scanner matching upstream <c>ccutil/scanutils.cpp</c>.</summary>
internal static class ScanUtils
{
    // scanutils.cpp: enum Flags.
    private const int FlSplat = 0x01;
    private const int FlInv = 0x02;
    private const int FlWidth = 0x04;

    // scanutils.cpp: enum Ranks.
    private const int RankChar = -2;
    private const int RankShort = -1;
    private const int RankInt = 0;
    private const int RankLong = 1;
    private const int RankLongLong = 2;
    private const int RankPtr = int.MaxValue;
    private const int MinRank = RankChar;
    private const int MaxRank = RankLongLong;
    private const int IntMaxRank = RankLongLong;
    private const int SizeTRank = RankLong;
    private const int PtrDiffRank = RankLong;

    // scanutils.cpp: enum Bail.
    private enum Bail
    {
        None = 0,
        Eof = 1,
        Err = 2,
    }

    // scanutils.cpp: parser state machine in tvfscanf.
    private enum State
    {
        Normal = 0,
        Flags = 1,
        Width = 2,
        Modifiers = 3,
        MatchInit = 4,
        Match = 5,
        MatchRange = 6,
    }

    // ctype.h: isascii.
    private static bool IsAscii(int ch)
    {
        return (uint)ch <= 0x7Fu;
    }

    // ctype.h: isspace in the "C" locale.
    private static bool IsAsciiSpace(int ch)
    {
        return ch == ' ' || ch == '\t' || ch == '\n' || ch == '\r' || ch == '\v' || ch == '\f';
    }

    // scanutils.cpp: SkipSpace.
    private static int SkipSpace(ScanInput s)
    {
        int p = s.GetByte();
        while (IsAscii(p) && IsAsciiSpace(p))
        {
            p = s.GetByte();
        }

        s.UngetByte(p);
        return p;
    }

    // scanutils.cpp: SetBit.
    private static void SetBit(Span<ulong> bitmap, byte bit)
    {
        bitmap[bit >> 6] |= 1UL << (bit & 63);
    }

    // scanutils.cpp: TestBit.
    private static int TestBit(ReadOnlySpan<ulong> bitmap, byte bit)
    {
        return (int)((bitmap[bit >> 6] >> (bit & 63)) & 1UL);
    }

    // scanutils.cpp: DigitValue.
    private static int DigitValue(int ch, int baseNum)
    {
        if (ch >= '0' && ch <= '9')
        {
            if (baseNum >= 10 || ch <= '7')
            {
                return ch - '0';
            }
        }
        else if (ch >= 'A' && ch <= 'Z' && baseNum == 16)
        {
            return ch - 'A' + 10;
        }
        else if (ch >= 'a' && ch <= 'z' && baseNum == 16)
        {
            return ch - 'a' + 10;
        }

        return -1;
    }

    // scanutils.cpp: streamtoumax.
    // Note: in upstream scanutils.cpp, `base` is NOT set to 10 when `base == 0`
    // and the first digit is '1'..'9'! `DigitValue(c, 0)` returns `c - '0'` for
    // '0'..'7' (since `0 >= 10 || ch <= '7'`), and `v = v * base + d` computes
    // `v = d` on every step, returning the last octal digit before stopping at
    // '8', '9', or non-digit! Preserve `baseNum` unchanged to match upstream 5.5.5.
    internal static ulong StreamToUMax(ScanInput s, int baseNum)
    {
        bool minus = false;
        ulong v = 0;
        int c = s.GetByte();
        while (IsAscii(c) && IsAsciiSpace(c))
        {
            c = s.GetByte();
        }

        if (c == '-' || c == '+')
        {
            minus = c == '-';
            c = s.GetByte();
        }

        if (baseNum == 0)
        {
            if (c == '0')
            {
                c = s.GetByte();
                if (c == 'x' || c == 'X')
                {
                    baseNum = 16;
                    c = s.GetByte();
                }
                else
                {
                    baseNum = 8;
                }
            }
        }
        else if (baseNum == 16)
        {
            if (c == '0')
            {
                c = s.GetByte();
                if (c == 'x' || c == 'X')
                {
                    c = s.GetByte();
                }
            }
        }

        while (c != -1)
        {
            int d = DigitValue(c, baseNum);
            if (d < 0)
            {
                break;
            }

            v = unchecked(v * (ulong)baseNum + (ulong)d);
            c = s.GetByte();
        }

        s.UngetByte(c);
        return minus ? unchecked(0UL - v) : v;
    }

    // scanutils.cpp: streamtofloat.
    internal static double StreamToFloat(ScanInput s)
    {
        bool minus = false;
        ulong v = 0;
        ulong k = 1;
        ulong w = 0;
        int c = s.GetByte();
        while (IsAscii(c) && IsAsciiSpace(c))
        {
            c = s.GetByte();
        }

        if (c == '-' || c == '+')
        {
            minus = c == '-';
            c = s.GetByte();
        }

        while (c != -1)
        {
            int d = DigitValue(c, 10);
            if (d < 0)
            {
                break;
            }

            v = unchecked(v * 10UL + (ulong)d);
            c = s.GetByte();
        }

        if (c == '.')
        {
            c = s.GetByte();
            while (c != -1)
            {
                int d = DigitValue(c, 10);
                if (d < 0)
                {
                    break;
                }

                w = unchecked(w * 10UL + (ulong)d);
                k = unchecked(k * 10UL);
                c = s.GetByte();
            }
        }

        double f = (double)v + (double)w / (double)k;
        if (c == 'e' || c == 'E')
        {
            c = s.GetByte();
            int expsign = 1;
            if (c == '-' || c == '+')
            {
                expsign = (c == '-') ? -1 : 1;
                c = s.GetByte();
            }

            int exponent = 0;
            while (c != -1)
            {
                int d = DigitValue(c, 10);
                if (d < 0)
                {
                    break;
                }

                exponent = unchecked(exponent * 10 + d);
                c = s.GetByte();
            }

            exponent = unchecked(exponent * expsign);
            f *= Pow10Glibc(exponent);
        }

        s.UngetByte(c);
        return minus ? -f : f;
    }

    // glibc libm pow(10.0, exponent) for integer exponents: matches IEEE-754 exact
    // 10^exponent everywhere except exponent 23 and 210, where glibc pow(10.0, n)
    // rounds 1 ULP higher. Using exact decimal parsing + those 2 entries makes
    // StreamToFloat bit-identical on Linux, Windows, and macOS.
    private static double Pow10Glibc(int exponent)
    {
        if (exponent < -324)
        {
            return 0.0;
        }

        if (exponent > 308)
        {
            return double.PositiveInfinity;
        }

        if (exponent == 23)
        {
            return BitConverter.Int64BitsToDouble(0x44B52D02C7E14AF7L);
        }

        if (exponent == 210)
        {
            return BitConverter.Int64BitsToDouble(0x6B88557F31326BBCL);
        }

        return double.Parse(
            "1e" + exponent.ToString(System.Globalization.CultureInfo.InvariantCulture),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture);
    }

    // scanutils.cpp: tfscanf convenience overload for UTF-8 string input.
    internal static int Tfscanf(string input, string format, params ScanArg?[] args)
    {
        return Tfscanf(new ScanInput(input), format, args);
    }

    // scanutils.cpp: tfscanf convenience overload for Stream input.
    internal static int Tfscanf(Stream stream, string format, params ScanArg?[] args)
    {
        return Tfscanf(new ScanInput(stream), format, args);
    }

    // scanutils.cpp: tfscanf / tvfscanf.
    internal static int Tfscanf(ScanInput stream, string format, params ScanArg?[] args)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(args);

        byte[] formatBytes = Encoding.UTF8.GetBytes(format);
        int p = 0;
        int argIndex = 0;
        int rank = RankInt;
        uint width = uint.MaxValue;
        int flags = 0;
        State state = State.Normal;
        Bail bail = Bail.None;
        int converted = 0;
        Span<ulong> matchmap = stackalloc ulong[4];
        int matchinv = 0;
        byte rangeStart = 0;
        ScanArg? sarg = null;
        long startOff = stream.Tell();

        SkipSpace(stream);

        while (p < formatBytes.Length && bail == Bail.None)
        {
            byte chByte = formatBytes[p++];
            char ch = (char)chByte;

            switch (state)
            {
                case State.Normal:
                    if (ch == '%')
                    {
                        state = State.Flags;
                        flags = 0;
                        rank = RankInt;
                        width = uint.MaxValue;
                    }
                    else if (IsAscii(chByte) && IsAsciiSpace(chByte))
                    {
                        SkipSpace(stream);
                    }
                    else
                    {
                        if (stream.GetByte() != chByte)
                        {
                            bail = Bail.Err;
                        }
                    }

                    break;

                case State.Flags:
                    if (ch == '*')
                    {
                        flags |= FlSplat;
                    }
                    else if (ch >= '0' && ch <= '9')
                    {
                        width = (uint)(ch - '0');
                        state = State.Width;
                        flags |= FlWidth;
                    }
                    else
                    {
                        state = State.Modifiers;
                        p--;
                    }

                    break;

                case State.Width:
                    if (ch >= '0' && ch <= '9')
                    {
                        width = unchecked(width * 10u + (uint)(ch - '0'));
                    }
                    else
                    {
                        state = State.Modifiers;
                        p--;
                    }

                    break;

                case State.Modifiers:
                    switch (ch)
                    {
                        case 'h':
                            rank--;
                            break;
                        case 'l':
                            rank++;
                            break;
                        case 'j':
                            rank = IntMaxRank;
                            break;
                        case 'z':
                            rank = SizeTRank;
                            break;
                        case 't':
                            rank = PtrDiffRank;
                            break;
                        case 'L':
                        case 'q':
                            rank = RankLongLong;
                            break;
                        default:
                            state = State.Normal;
                            if (rank < MinRank)
                            {
                                rank = MinRank;
                            }
                            else if (rank > MaxRank)
                            {
                                rank = MaxRank;
                            }

                            switch (ch)
                            {
                                case 'P':
                                case 'p':
                                    rank = RankPtr;
                                    ScanInteger(stream, 0, rank, flags, args, ref argIndex, ref converted, ref bail);
                                    break;

                                case 'i':
                                    ScanInteger(stream, 0, rank, flags, args, ref argIndex, ref converted, ref bail);
                                    break;

                                case 'd':
                                case 'u':
                                    ScanInteger(stream, 10, rank, flags, args, ref argIndex, ref converted, ref bail);
                                    break;

                                case 'o':
                                    ScanInteger(stream, 8, rank, flags, args, ref argIndex, ref converted, ref bail);
                                    break;

                                case 'x':
                                case 'X':
                                    ScanInteger(stream, 16, rank, flags, args, ref argIndex, ref converted, ref bail);
                                    break;

                                case 'n':
                                {
                                    ulong consumed = unchecked((ulong)(stream.Tell() - startOff));
                                    AssignInteger(consumed, rank, flags, args, ref argIndex, ref converted);
                                    break;
                                }

                                case 'f':
                                case 'g':
                                case 'G':
                                case 'e':
                                case 'E':
                                {
                                    int q = SkipSpace(stream);
                                    if (q <= 0)
                                    {
                                        bail = Bail.Eof;
                                        break;
                                    }

                                    double fval = StreamToFloat(stream);
                                    if ((flags & FlSplat) == 0)
                                    {
                                        if (rank == RankInt || rank == RankLong)
                                        {
                                            ScanArg target = NextArg(args, ref argIndex);
                                            if (rank == RankInt)
                                            {
                                                target.SetFloat((float)fval);
                                            }
                                            else
                                            {
                                                target.SetFloat(fval);
                                            }
                                        }

                                        converted++;
                                    }

                                    break;
                                }

                                case 'c':
                                {
                                    uint charCount = (flags & FlWidth) != 0 ? width : 1u;
                                    // Upstream pops va_arg unconditionally for %c before checking FL_SPLAT;
                                    // when suppressed in managed callers no ScanArg is supplied, so only
                                    // consume an argument slot when FL_SPLAT is clear.
                                    ScanArg? target = (flags & FlSplat) == 0 ? NextArg(args, ref argIndex) : null;
                                    using var outBuf = new MemoryStream();
                                    while (charCount > 0)
                                    {
                                        charCount--;
                                        int q = stream.GetByte();
                                        if (q <= 0)
                                        {
                                            bail = Bail.Eof;
                                            break;
                                        }

                                        if ((flags & FlSplat) == 0)
                                        {
                                            outBuf.WriteByte((byte)q);
                                            converted++;
                                        }
                                    }

                                    if (target != null && outBuf.Length > 0)
                                    {
                                        target.SetBytes(outBuf.GetBuffer().AsSpan(0, (int)outBuf.Length));
                                    }

                                    break;
                                }

                                case 's':
                                {
                                    ScanArg? target = (flags & FlSplat) == 0 ? NextArg(args, ref argIndex) : null;
                                    using var outBuf = new MemoryStream();
                                    uint rem = width;
                                    uint length = 0;
                                    while (rem > 0)
                                    {
                                        rem--;
                                        int q = stream.GetByte();
                                        if ((IsAscii(q) && IsAsciiSpace(q)) || q <= 0)
                                        {
                                            stream.UngetByte(q);
                                            break;
                                        }

                                        if ((flags & FlSplat) == 0)
                                        {
                                            outBuf.WriteByte((byte)q);
                                        }

                                        length++;
                                    }

                                    if (length == 0)
                                    {
                                        bail = Bail.Eof;
                                    }
                                    else if ((flags & FlSplat) == 0)
                                    {
                                        target!.SetBytes(outBuf.GetBuffer().AsSpan(0, (int)outBuf.Length));
                                        converted++;
                                    }

                                    break;
                                }

                                case '[':
                                    sarg = (flags & FlSplat) == 0 ? NextArg(args, ref argIndex) : null;
                                    state = State.MatchInit;
                                    matchinv = 0;
                                    matchmap.Clear();
                                    break;

                                case '%':
                                    if (stream.GetByte() != '%')
                                    {
                                        bail = Bail.Err;
                                    }

                                    break;

                                default:
                                    bail = Bail.Err;
                                    break;
                            }

                            break;
                    }

                    break;

                case State.MatchInit:
                    if (ch == '^' && (flags & FlInv) == 0)
                    {
                        matchinv = 1;
                    }
                    else
                    {
                        SetBit(matchmap, chByte);
                        state = State.Match;
                    }

                    break;

                case State.Match:
                    if (ch == ']')
                    {
                        RunBracketMatch(stream, matchmap, matchinv, width, flags, sarg, ref converted, ref bail);
                        // Upstream `goto match_run` jumps into a case label without resetting
                        // `state = ST_NORMAL`; subsequent format characters remain in ST_MATCH!
                    }
                    else if (ch == '-')
                    {
                        // Upstream scanutils.cpp assigns range_start = static_cast<unsigned char>(ch)
                        // where ch is '-' (0x2D), not the preceding character. Preserve exact upstream behavior.
                        rangeStart = chByte;
                        state = State.MatchRange;
                    }
                    else
                    {
                        SetBit(matchmap, chByte);
                    }

                    break;

                case State.MatchRange:
                    if (ch == ']')
                    {
                        SetBit(matchmap, (byte)'-');
                        RunBracketMatch(stream, matchmap, matchinv, width, flags, sarg, ref converted, ref bail);
                        // Upstream `goto match_run` leaves `state == ST_MATCH_RANGE`!
                    }
                    else
                    {
                        for (int i = rangeStart; i < chByte; i++)
                        {
                            SetBit(matchmap, (byte)i);
                        }

                        state = State.Match;
                    }

                    break;
            }
        }

        if (bail == Bail.Eof && converted == 0)
        {
            converted = -1;
        }

        return converted;
    }

    // scanutils.cpp: scan_int + set_integer labels in tvfscanf.
    private static void ScanInteger(
        ScanInput stream,
        int baseNum,
        int rank,
        int flags,
        ScanArg?[] args,
        ref int argIndex,
        ref int converted,
        ref Bail bail)
    {
        int q = SkipSpace(stream);
        if (q <= 0)
        {
            bail = Bail.Eof;
            return;
        }

        ulong val = StreamToUMax(stream, baseNum);
        AssignInteger(val, rank, flags, args, ref argIndex, ref converted);
    }

    // scanutils.cpp: set_integer label in tvfscanf.
    private static void AssignInteger(
        ulong val,
        int rank,
        int flags,
        ScanArg?[] args,
        ref int argIndex,
        ref int converted)
    {
        if ((flags & FlSplat) != 0)
        {
            return;
        }

        converted++;
        ScanArg target = NextArg(args, ref argIndex);
        switch (rank)
        {
            case RankChar:
                target.SetInteger((byte)val);
                break;
            case RankShort:
                target.SetInteger((ushort)val);
                break;
            case RankInt:
                target.SetInteger((uint)val);
                break;
            case RankLong:
            case RankLongLong:
            case RankPtr:
                target.SetInteger(val);
                break;
        }
    }

    // scanutils.cpp: match_run label in tvfscanf.
    private static void RunBracketMatch(
        ScanInput stream,
        ReadOnlySpan<ulong> matchmap,
        int matchinv,
        uint width,
        int flags,
        ScanArg? sarg,
        ref int converted,
        ref Bail bail)
    {
        using var outBuf = new MemoryStream();
        int matched = 0;
        int q = 0;
        // Upstream checks `while (width)` without decrementing width inside match_run.
        while (width != 0)
        {
            q = stream.GetByte();
            byte qc = unchecked((byte)q);
            if (q <= 0 || ((TestBit(matchmap, qc) ^ matchinv) == 0))
            {
                stream.UngetByte(q);
                break;
            }

            if ((flags & FlSplat) == 0)
            {
                outBuf.WriteByte((byte)q);
            }

            matched++;
        }

        if (matched == 0)
        {
            bail = q <= 0 ? Bail.Eof : Bail.Err;
        }
        else if ((flags & FlSplat) == 0)
        {
            sarg!.SetBytes(outBuf.GetBuffer().AsSpan(0, (int)outBuf.Length));
            converted++;
        }
    }

    private static ScanArg NextArg(ScanArg?[] args, ref int argIndex)
    {
        if (argIndex >= args.Length || args[argIndex] == null)
        {
            throw new ArgumentException("Missing ScanArg for conversion specifier.", nameof(args));
        }

        ScanArg arg = args[argIndex]!;
        argIndex++;
        return arg;
    }
}
