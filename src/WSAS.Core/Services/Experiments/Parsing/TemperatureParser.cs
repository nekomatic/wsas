using System.Buffers;
using System.Runtime.CompilerServices;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Core.Services.Experiments.Parsing;

internal sealed class TemperatureParser
{
    // ASCII token bytes for fixed-point temperatures in [-99.9, 99.9].
    private const byte Zero = (byte)'0';
    private const byte Nine = (byte)'9';
    private const byte Dot = (byte)'.';
    private const byte Minus = (byte)'-';
    private const byte CloseBrace = (byte)'}';
    private const byte Comma = (byte)',';
    private const int DecimalBase = 10;

    private readonly record struct ReadContext(
        bool IsFinalBlock,
        long LineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ParseStep<short> ParseTenths(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        long lineNumber)
        => ParseTenthsCore(ref reader, isFinalBlock, lineNumber);

    private static ParseStep<short> ParseTenthsCore(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        long lineNumber)
    {
        var ctx = new ReadContext(isFinalBlock, lineNumber);

        // 1. Consume optional leading '-' sign (returns NeedMoreData if chunk ended before any temperature byte).
        if (!ReadOptionalSign(ref reader, in ctx).TryUnwrap(out bool isNegative, out ParseStep<short> failure))
        {
            return failure;
        }

        // 2. Parse 1- or 2-digit integer part (0..99, disallowing leading zeros like "01.2") and trailing '.'.
        if (!ReadIntegerPartAndDot(ref reader, in ctx).TryUnwrap(out int intPart, out failure))
        {
            return failure;
        }

        // 3. Parse the mandatory single fractional digit (0..9).
        if (!ReadDigit(
                ref reader,
                in ctx,
                eofMessage: "Temperature must end with a single fractional digit.",
                invalidMessage: "Temperature fractional part must be a single ASCII digit.")
                .TryUnwrap(out int frac, out failure))
        {
            return failure;
        }

        // 4. Peek the following byte to ensure the number ends cleanly (rejects multi-decimal "12.34" or "1e2").
        if (!ValidateTerminator(ref reader, in ctx).TryUnwrap(out _, out failure))
        {
            return failure;
        }

        // Convert to signed tenths (-999..999); "-0.0" naturally normalizes to 0.
        int tenths = (intPart * DecimalBase) + frac;
        short signedTenths = (short)(isNegative ? -tenths : tenths);
        return ParseStep<short>.Ok(signedTenths);
    }

    // Peek the first byte to detect an optional leading '-'; advance only when '-' is present.
    private static ParseStep<bool> ReadOptionalSign(ref SequenceReader<byte> reader, in ReadContext ctx)
    {
        if (!reader.TryPeek(out byte firstPeek))
        {
            return ctx.IsFinalBlock
                ? Invalid<bool>(ctx.LineNumber, "Temperature value cannot be empty.")
                : ParseStep<bool>.NeedMoreData();
        }

        if (firstPeek == Minus)
        {
            reader.Advance(1);
            return ParseStep<bool>.Ok(true);
        }

        return ParseStep<bool>.Ok(false);
    }

    // Parse either "d." (0..9) or "dd." (10..99), rejecting leading zeros such as "01.2" or "-00.5".
    private static ParseStep<int> ReadIntegerPartAndDot(ref SequenceReader<byte> reader, in ReadContext ctx)
    {
        if (!ReadDigit(
                ref reader,
                in ctx,
                eofMessage: "Temperature must contain at least one integer digit.",
                invalidMessage: "Temperature must be in [-99.9, 99.9] with ASCII digits.")
                .TryUnwrap(out int d0, out ParseStep<int> failure))
        {
            return failure;
        }

        if (!ReadByte(ref reader, in ctx, "Temperature must include a decimal point and one fractional digit.")
                .TryUnwrap(out byte secondByte, out failure))
        {
            return failure;
        }

        // Single-digit integer part ("d.").
        if (secondByte == Dot)
        {
            return ParseStep<int>.Ok(d0);
        }

        // Two-digit integer part ("dd."): reject leading zero (d0 == 0) or non-digit second byte.
        if (d0 == 0 || !TryDigit(secondByte, out int d1))
        {
            return Invalid<int>(ctx.LineNumber, "Two-digit temperature must not have a leading zero and must contain a decimal point.");
        }

        if (!ReadByte(ref reader, in ctx, "Temperature must include a decimal point.")
                .TryUnwrap(out byte dotByte, out failure))
        {
            return failure;
        }

        // Require '.' immediately after the second integer digit (rejects 3+ digit values like "100.0").
        if (dotByte != Dot)
        {
            return Invalid<int>(ctx.LineNumber, "Temperature must be in [-99.9, 99.9] with a decimal point after 1 or 2 integer digits.");
        }

        return ParseStep<int>.Ok((d0 * DecimalBase) + d1);
    }

    // 1-byte lookahead ensuring no extra digits/exponents follow the single fractional digit;
    // ',' is allowed through so ParseTail reports extra JSON properties as MalformedJson.
    private static ParseStep<Unit> ValidateTerminator(ref SequenceReader<byte> reader, in ReadContext ctx)
    {
        if (!reader.TryPeek(out byte afterTemp))
        {
            return ctx.IsFinalBlock
                ? ParseStep<Unit>.Ok(Unit.Value)
                : ParseStep<Unit>.NeedMoreData();
        }

        if (afterTemp != CloseBrace && afterTemp != Comma)
        {
            return Invalid<Unit>(ctx.LineNumber, "Temperature must have exactly one fractional digit.");
        }

        return ParseStep<Unit>.Ok(Unit.Value);
    }

    private static ParseStep<int> ReadDigit(
        ref SequenceReader<byte> reader,
        in ReadContext ctx,
        string eofMessage,
        string invalidMessage)
    {
        if (!ReadByte(ref reader, in ctx, eofMessage).TryUnwrap(out byte b, out ParseStep<int> failure))
        {
            return failure;
        }

        return TryDigit(b, out int digit)
            ? ParseStep<int>.Ok(digit)
            : Invalid<int>(ctx.LineNumber, invalidMessage);
    }

    // Single choke point for temperature byte reads: maps empty reader to NeedMoreData (mid-stream) or InvalidTemperature (EOF).
    private static ParseStep<byte> ReadByte(ref SequenceReader<byte> reader, in ReadContext ctx, string eofMessage)
    {
        if (!reader.TryRead(out byte b))
        {
            return ctx.IsFinalBlock
                ? Invalid<byte>(ctx.LineNumber, eofMessage)
                : ParseStep<byte>.NeedMoreData();
        }

        return ParseStep<byte>.Ok(b);
    }

    private static ParseStep<TVal> Invalid<TVal>(long lineNumber, string message)
        where TVal : notnull
        => ParseStep<TVal>.Err(PipelineErrorCode.InvalidTemperature, message, lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryDigit(byte b, out int digit)
    {
        if (b < Zero || b > Nine)
        {
            digit = 0;
            return false;
        }

        digit = b - Zero;
        return true;
    }
}
