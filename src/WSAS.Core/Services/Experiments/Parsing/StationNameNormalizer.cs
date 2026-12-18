using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Core.Services.Experiments.Parsing;

internal sealed class StationNameNormalizer
{
    // JSON string and escape control bytes (RFC 8259).
    private const byte Quote = (byte)'"';
    private const byte Backslash = (byte)'\\';
    private const byte Slash = (byte)'/';
    private const byte LineFeed = (byte)'\n';
    private const byte CarriageReturn = (byte)'\r';
    private const byte EscapeB = (byte)'b';
    private const byte EscapeF = (byte)'f';
    private const byte EscapeN = (byte)'n';
    private const byte EscapeR = (byte)'r';
    private const byte EscapeT = (byte)'t';
    private const byte EscapeU = (byte)'u';
    private const byte MinUnescapedJsonByte = 0x20;
    private const byte AsciiLimit = 0x80;

    // Word-internal apostrophes that do not reset Camel Case capitalization (e.g., "St. John's").
    private const int AsciiApostrophe = '\'';
    private const int RightSingleQuote = '\u2019';

    // ASCII hex digit bounds and bit-layout constants for \uXXXX JSON escapes.
    private const byte Digit0 = (byte)'0';
    private const byte Digit9 = (byte)'9';
    private const byte HexLowerA = (byte)'a';
    private const byte HexLowerF = (byte)'f';
    private const byte HexUpperA = (byte)'A';
    private const byte HexUpperF = (byte)'F';
    private const int HexDigitsPerUnicodeEscape = 4;
    private const int HexNibbleBits = 4;
    private const int HexLetterOffset = 10;

    // RFC 3629 valid multi-byte UTF-8 lead-byte ranges (0xC0-0xC1 and 0xF5-0xFF are never valid UTF-8).
    private const int MaxUtf8SequenceBytes = 4;
    private const byte Utf8TwoByteMin = 0xC2;
    private const byte Utf8TwoByteMax = 0xDF;
    private const byte Utf8ThreeByteMin = 0xE0;
    private const byte Utf8ThreeByteMax = 0xEF;
    private const byte Utf8FourByteMin = 0xF0;
    private const byte Utf8FourByteMax = 0xF4;

    private readonly record struct ReadContext(
        bool IsFinalBlock,
        long LineNumber,
        long RecordStartConsumed,
        long MaxConsumed,
        int MaxLineBytes);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ParseStep<int> ParseAndNormalize(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        scoped Span<char> destinationChars,
        long lineNumber,
        long recordStartConsumed,
        int maxLineBytes)
        => ParseAndNormalizeCore(ref reader, isFinalBlock, destinationChars, lineNumber, recordStartConsumed, maxLineBytes);

    private static ParseStep<int> ParseAndNormalizeCore(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        scoped Span<char> destinationChars,
        long lineNumber,
        long recordStartConsumed,
        int maxLineBytes)
    {
        // Caller must provide enough UTF-16 capacity for the worst-case 100-byte UTF-8 station name.
        if (destinationChars.Length < PipelineConstants.MaxStationNameChars)
        {
            return ParseStep<int>.Err(
                PipelineErrorCode.InternalInvariantViolation,
                $"Destination buffer must hold at least {PipelineConstants.MaxStationNameChars} chars.",
                lineNumber);
        }

        var ctx = new ReadContext(isFinalBlock, lineNumber, recordStartConsumed, recordStartConsumed + maxLineBytes, maxLineBytes);
        int decodedUtf8Bytes = 0;
        int charCount = 0;
        bool startOfWord = true;

        while (true)
        {
            // Read the next raw byte while enforcing MaxLineBytes and chunk-boundary NeedMoreData/EOF semantics.
            if (!ReadByte(ref reader, in ctx, PipelineErrorCode.MalformedJson, "Unterminated 'stationName' string.")
                    .TryUnwrap(out byte b, out ParseStep<int> failure))
            {
                return failure;
            }

            // Unescaped '"' ends the station name; enforce the minimum 1-byte decoded length and return charCount.
            if (b == Quote)
            {
                return decodedUtf8Bytes < PipelineConstants.MinStationNameBytes
                    ? Invalid<int>(lineNumber, "Station name cannot be empty.")
                    : ParseStep<int>.Ok(charCount);
            }

            // RFC 8259 forbids unescaped control characters (0x00..0x1F) inside JSON strings.
            if (b < MinUnescapedJsonByte)
            {
                return ParseStep<int>.Err(
                    PipelineErrorCode.MalformedJson,
                    "Unescaped control character is not allowed inside 'stationName'.",
                    lineNumber);
            }

            // Decode the next Unicode scalar value from ASCII, a JSON escape sequence, or a multi-byte UTF-8 sequence.
            if (!ReadNextRune(b, ref reader, in ctx).TryUnwrap(out Rune rune, out failure))
            {
                return failure;
            }

            // Fail fast if the decoded UTF-8 station name exceeds the 100-byte domain limit.
            // Error-path-only lookahead: if the physical line also exceeds MaxLineBytes, prioritize LineTooLong (413).
            decodedUtf8Bytes += rune.Utf8SequenceLength;
            if (decodedUtf8Bytes > PipelineConstants.MaxStationNameBytes)
            {
                return ClassifyOversizedStationName(in reader, in ctx);
            }

            rune = NormalizeRune(rune, ref startOfWord);

            // Guard destinationChars before encoding UTF-16 code units (1 char for BMP, 2 chars for supplementary planes).
            if (charCount + rune.Utf16SequenceLength > destinationChars.Length)
            {
                return ParseStep<int>.Err(
                    PipelineErrorCode.InternalInvariantViolation,
                    "Normalized station name exceeds destination char buffer capacity.",
                    lineNumber);
            }

            charCount += rune.EncodeToUtf16(destinationChars.Slice(charCount));
        }
    }

    // Error-path-only lookahead (zero cost on valid lines): if the full physical line exceeds MaxLineBytes,
    // report LineTooLong (413) instead of InvalidStationName (400).
    private static ParseStep<int> ClassifyOversizedStationName(in SequenceReader<byte> currentReader, in ReadContext ctx)
    {
        SequenceReader<byte> peek = currentReader;
        byte lastByte = 0;

        while (peek.TryRead(out byte next))
        {
            if (next == LineFeed)
            {
                long physicalLineLength = (peek.Consumed - 1) - ctx.RecordStartConsumed;
                if (lastByte == CarriageReturn && physicalLineLength > 0)
                {
                    physicalLineLength--;
                }

                return physicalLineLength > ctx.MaxLineBytes
                    ? ParseStep<int>.Err(
                        PipelineErrorCode.LineTooLong,
                        $"Line exceeds maximum permitted length of {ctx.MaxLineBytes} bytes.",
                        ctx.LineNumber)
                    : Invalid<int>(
                        ctx.LineNumber,
                        $"Decoded station name exceeds maximum length of {PipelineConstants.MaxStationNameBytes} UTF-8 bytes.");
            }

            if (peek.Consumed - ctx.RecordStartConsumed > ctx.MaxLineBytes + 1)
            {
                return ParseStep<int>.Err(
                    PipelineErrorCode.LineTooLong,
                    $"Line exceeds maximum permitted length of {ctx.MaxLineBytes} bytes.",
                    ctx.LineNumber);
            }

            lastByte = next;
        }

        if (!ctx.IsFinalBlock)
        {
            return ParseStep<int>.NeedMoreData();
        }

        long eofLineLength = peek.Consumed - ctx.RecordStartConsumed;
        if (lastByte == CarriageReturn && eofLineLength > 0)
        {
            eofLineLength--;
        }

        return eofLineLength > ctx.MaxLineBytes
            ? ParseStep<int>.Err(
                PipelineErrorCode.LineTooLong,
                $"Line exceeds maximum permitted length of {ctx.MaxLineBytes} bytes.",
                ctx.LineNumber)
            : Invalid<int>(
                ctx.LineNumber,
                $"Decoded station name exceeds maximum length of {PipelineConstants.MaxStationNameBytes} UTF-8 bytes.");
    }

    // Dispatch the leading byte to JSON escape decoding, direct ASCII, or multi-byte UTF-8 decoding.
    private static ParseStep<Rune> ReadNextRune(byte firstByte, ref SequenceReader<byte> reader, in ReadContext ctx)
        => firstByte switch
        {
            Backslash => ReadJsonEscapeRune(ref reader, in ctx),
            < AsciiLimit => ParseStep<Rune>.Ok(new Rune(firstByte)),
            _ => ReadMultiByteUtf8Rune(firstByte, ref reader, in ctx)
        };

    // Apply Camel Case: uppercase the first letter of each word and lowercase remaining letters.
    // Spaces and punctuation start a new word; ASCII/Unicode apostrophes stay inside the word ("St. John's").
    private static Rune NormalizeRune(Rune rune, ref bool startOfWord)
    {
        if (Rune.IsLetter(rune))
        {
            rune = startOfWord ? Rune.ToUpperInvariant(rune) : Rune.ToLowerInvariant(rune);
            startOfWord = false;
        }
        else if (rune.Value != AsciiApostrophe && rune.Value != RightSingleQuote)
        {
            startOfWord = true;
        }

        return rune;
    }

    // Decode RFC 8259 single-character JSON escapes or delegate \uXXXX Unicode escapes.
    private static ParseStep<Rune> ReadJsonEscapeRune(ref SequenceReader<byte> reader, in ReadContext ctx)
    {
        // Read the escape specifier immediately following '\'.
        if (!ReadByte(ref reader, in ctx, PipelineErrorCode.MalformedJson, "Unterminated escape sequence in 'stationName'.")
                .TryUnwrap(out byte esc, out ParseStep<Rune> failure))
        {
            return failure;
        }

        return esc switch
        {
            Quote => ParseStep<Rune>.Ok(new Rune('"')),
            Backslash => ParseStep<Rune>.Ok(new Rune('\\')),
            Slash => ParseStep<Rune>.Ok(new Rune('/')),
            EscapeB => ParseStep<Rune>.Ok(new Rune('\b')),
            EscapeF => ParseStep<Rune>.Ok(new Rune('\f')),
            EscapeN => ParseStep<Rune>.Ok(new Rune('\n')),
            EscapeR => ParseStep<Rune>.Ok(new Rune('\r')),
            EscapeT => ParseStep<Rune>.Ok(new Rune('\t')),
            EscapeU => ReadUnicodeEscapeRune(ref reader, in ctx),
            _ => Invalid<Rune>(ctx.LineNumber, "Invalid JSON escape sequence in 'stationName'.")
        };
    }

    // Decode a \uXXXX escape: BMP scalar directly, high surrogate paired with a following \uXXXX low surrogate,
    // or reject a lone low surrogate.
    private static ParseStep<Rune> ReadUnicodeEscapeRune(ref SequenceReader<byte> reader, in ReadContext ctx)
    {
        // Parse the 4 hex digits of the leading UTF-16 code unit.
        if (!ReadHex4(ref reader, in ctx).TryUnwrap(out ushort codeUnit, out ParseStep<Rune> failure))
        {
            return failure;
        }

        // High surrogate (0xD800..0xDBFF) requires a paired trailing \uXXXX low surrogate.
        if (char.IsHighSurrogate((char)codeUnit))
        {
            return ReadLowSurrogateRune((char)codeUnit, ref reader, in ctx);
        }

        // Unpaired low surrogate (0xDC00..0xDFFF) is not a valid Unicode scalar value.
        if (char.IsLowSurrogate((char)codeUnit))
        {
            return Invalid<Rune>(ctx.LineNumber, "Unexpected lone low surrogate in 'stationName'.");
        }

        return ParseStep<Rune>.Ok(new Rune(codeUnit));
    }

    // JSON encodes non-BMP characters (e.g., emoji) as a UTF-16 surrogate pair: \uD800..\uDBFF followed by \uDC00..\uDFFF.
    private static ParseStep<Rune> ReadLowSurrogateRune(char highSurrogate, ref SequenceReader<byte> reader, in ReadContext ctx)
    {
        // High surrogate must be immediately followed by the '\' starting the low-surrogate escape.
        if (!ExpectByte(ref reader, in ctx, Backslash, "Incomplete surrogate pair in 'stationName'.", "High surrogate must be followed by low surrogate escape.")
                .TryUnwrap(out _, out ParseStep<Rune> failure))
        {
            return failure;
        }

        // The low-surrogate escape must specifically be a '\uXXXX' Unicode escape.
        if (!ExpectByte(ref reader, in ctx, EscapeU, "Incomplete surrogate pair in 'stationName'.", "High surrogate must be followed by '\\uXXXX' low surrogate.")
                .TryUnwrap(out _, out failure))
        {
            return failure;
        }

        // Read the 4 hex digits forming the trailing 16-bit code unit.
        if (!ReadHex4(ref reader, in ctx).TryUnwrap(out ushort lowSurrogate, out failure))
        {
            return failure;
        }

        // Verify the trailing code unit falls in the UTF-16 low-surrogate range (0xDC00..0xDFFF) before combining into a Rune.
        if (!char.IsLowSurrogate((char)lowSurrogate))
        {
            return Invalid<Rune>(ctx.LineNumber, "Invalid low surrogate in 'stationName'.");
        }

        return ParseStep<Rune>.Ok(new Rune(highSurrogate, (char)lowSurrogate));
    }

    // Accumulate 4 ASCII hexadecimal digits into a 16-bit UTF-16 code unit.
    private static ParseStep<ushort> ReadHex4(ref SequenceReader<byte> reader, in ReadContext ctx)
    {
        ushort value = 0;
        for (int j = 0; j < HexDigitsPerUnicodeEscape; j++)
        {
            // Read the next hex character byte (or return NeedMoreData/Error if chunk/stream ended early).
            if (!ReadByte(ref reader, in ctx, PipelineErrorCode.InvalidStationName, "Truncated '\\uXXXX' escape in 'stationName'.").TryUnwrap(out byte c, out ParseStep<ushort> failure))
                return failure;

            // Convert ASCII 0-9 / a-f / A-F to its 4-bit nibble value (0..15).
            if (!TryParseHexDigit(c, out int digit))
                return Invalid<ushort>(ctx.LineNumber, "Invalid hex digit in '\\uXXXX' escape.");

            value = (ushort)((value << HexNibbleBits) | digit);
        }

        return ParseStep<ushort>.Ok(value);
    }

    // Map ASCII hex byte to 0..15, returning -1 (false) for any non-hex character.
    private static bool TryParseHexDigit(byte c, out int digit)
    {
        digit = c switch
        {
            >= Digit0 and <= Digit9 => c - Digit0,
            >= HexLowerA and <= HexLowerF => c - HexLowerA + HexLetterOffset,
            >= HexUpperA and <= HexUpperF => c - HexUpperA + HexLetterOffset,
            _ => -1
        };

        return digit >= 0;
    }

    // Determine sequence length from the RFC 3629 UTF-8 lead byte, read continuation bytes,
    // and let Rune.DecodeFromUtf8 validate continuation masks, overlong encodings, and excluded surrogate ranges.
    private static ParseStep<Rune> ReadMultiByteUtf8Rune(byte leadByte, ref SequenceReader<byte> reader, in ReadContext ctx)
    {
        int expectedLength = leadByte switch
        {
            >= Utf8TwoByteMin and <= Utf8TwoByteMax => 2,
            >= Utf8ThreeByteMin and <= Utf8ThreeByteMax => 3,
            >= Utf8FourByteMin and <= Utf8FourByteMax => 4,
            _ => 0
        };

        // Fail fast if the lead byte is a stray continuation byte (0x80..0xBF) or invalid UTF-8 range (0xC0..0xC1, 0xF5..0xFF).
        if (expectedLength == 0)
        {
            return Invalid<Rune>(ctx.LineNumber, "Station name contains invalid UTF-8 lead byte.");
        }

        Span<byte> utf8Bytes = stackalloc byte[MaxUtf8SequenceBytes];
        utf8Bytes[0] = leadByte;

        for (int i = 1; i < expectedLength; i++)
        {
            // Read each trailing UTF-8 continuation byte (returns NeedMoreData if the multi-byte character spans a chunk boundary).
            if (!ReadByte(ref reader, in ctx, PipelineErrorCode.InvalidStationName, "Truncated multi-byte UTF-8 sequence in 'stationName'.")
                    .TryUnwrap(out byte continuation, out ParseStep<Rune> failure))
            {
                return failure;
            }

            utf8Bytes[i] = continuation;
        }

        // Decode and strictly validate the full UTF-8 sequence (rejects bad continuation bits, overlong encodings, and U+D800..U+DFFF).
        OperationStatus status = Rune.DecodeFromUtf8(utf8Bytes.Slice(0, expectedLength), out Rune rune, out int consumed);
        if (status != OperationStatus.Done || consumed != expectedLength)
        {
            return Invalid<Rune>(ctx.LineNumber, "Station name contains invalid UTF-8 bytes.");
        }

        return ParseStep<Rune>.Ok(rune);
    }

    // Read one byte and verify it equals expectedByte, distinguishing truncation (NeedMoreData/EOF) from mismatch.
    private static ParseStep<Unit> ExpectByte(
        ref SequenceReader<byte> reader,
        in ReadContext ctx,
        byte expectedByte,
        string eofMessage,
        string mismatchMessage)
    {
        if (!ReadByte(ref reader, in ctx, PipelineErrorCode.InvalidStationName, eofMessage)
                .TryUnwrap(out byte actual, out ParseStep<Unit> failure))
        {
            return failure;
        }

        return actual == expectedByte
            ? ParseStep<Unit>.Ok(Unit.Value)
            : Invalid<Unit>(ctx.LineNumber, mismatchMessage);
    }

    // Single choke point for all byte reads: enforces NeedMoreData vs. EOF and MaxLineBytes consistently.
    private static ParseStep<byte> ReadByte(
        ref SequenceReader<byte> reader,
        in ReadContext ctx,
        PipelineErrorCode eofErrorCode,
        string eofMessage)
    {
        // Return NeedMoreData mid-stream so the caller retains partial bytes; fail with eofErrorCode at EOF.
        if (!reader.TryRead(out byte b))
        {
            return ctx.IsFinalBlock
                ? ParseStep<byte>.Err(eofErrorCode, eofMessage, ctx.LineNumber)
                : ParseStep<byte>.NeedMoreData();
        }

        // Fail fast as soon as total bytes consumed for this record exceed MaxLineBytes.
        if (reader.Consumed > ctx.MaxConsumed)
        {
            return ParseStep<byte>.Err(
                PipelineErrorCode.LineTooLong,
                $"Line exceeds maximum permitted length of {ctx.MaxLineBytes} bytes.",
                ctx.LineNumber);
        }

        return ParseStep<byte>.Ok(b);
    }

    private static ParseStep<TVal> Invalid<TVal>(long lineNumber, string message)
        where TVal : notnull
        => ParseStep<TVal>.Err(PipelineErrorCode.InvalidStationName, message, lineNumber);
}
