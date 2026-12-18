using System.Buffers;
using System.Text;
using WSAS.Common.Primitives;

namespace WSAS.Core.Services.Experiments;

internal static class ExperimentalStationNameNormalizer
{
    public static Result<PipelineError, int> DecodeAndNormalize(
        ReadOnlySpan<byte> rawStationUtf8,
        bool isEscaped,
        Span<char> destinationChars,
        long lineNumber)
    {
        if (destinationChars.Length < PipelineConstants.MaxStationNameChars)
        {
            return PipelineResult.InvalidStationName<int>(
                $"Destination buffer must hold at least {PipelineConstants.MaxStationNameChars} chars.",
                lineNumber);
        }

        if (rawStationUtf8.IsEmpty)
        {
            return PipelineResult.InvalidStationName<int>("Station name cannot be empty.", lineNumber);
        }

        Span<byte> unescapedScratch = stackalloc byte[PipelineConstants.MaxStationNameBytes];
        scoped ReadOnlySpan<byte> utf8Bytes;

        if (isEscaped)
        {
            if (!TryUnescapeJsonUtf8(rawStationUtf8, unescapedScratch, out int unescapedLen))
            {
                return PipelineResult.InvalidStationName<int>(
                    $"Station name contains an invalid JSON escape sequence or exceeds {PipelineConstants.MaxStationNameBytes} UTF-8 bytes.",
                    lineNumber);
            }

            if (unescapedLen < PipelineConstants.MinStationNameBytes || unescapedLen > PipelineConstants.MaxStationNameBytes)
            {
                return PipelineResult.InvalidStationName<int>(
                    $"Decoded station name must be between {PipelineConstants.MinStationNameBytes} and {PipelineConstants.MaxStationNameBytes} UTF-8 bytes.",
                    lineNumber);
            }

            utf8Bytes = unescapedScratch.Slice(0, unescapedLen);
        }
        else
        {
            if (rawStationUtf8.Length < PipelineConstants.MinStationNameBytes || rawStationUtf8.Length > PipelineConstants.MaxStationNameBytes)
            {
                return PipelineResult.InvalidStationName<int>(
                    $"Station name must be between {PipelineConstants.MinStationNameBytes} and {PipelineConstants.MaxStationNameBytes} UTF-8 bytes.",
                    lineNumber);
            }

            utf8Bytes = rawStationUtf8;
        }

        int charCount = 0;
        bool startOfWord = true;
        int i = 0;

        while (i < utf8Bytes.Length)
        {
            OperationStatus status = Rune.DecodeFromUtf8(utf8Bytes.Slice(i), out Rune rune, out int bytesConsumed);
            if (status != OperationStatus.Done)
            {
                return PipelineResult.InvalidStationName<int>("Station name contains invalid UTF-8 bytes.", lineNumber);
            }

            i += bytesConsumed;

            if (Rune.IsLetter(rune))
            {
                rune = startOfWord
                    ? Rune.ToUpperInvariant(rune)
                    : Rune.ToLowerInvariant(rune);

                startOfWord = false;
            }
            else if (rune.Value != '\'' && rune.Value != '\u2019')
            {
                // Spaces and punctuation start a new word; apostrophes keep "'s" lowercase.
                startOfWord = true;
            }

            if (charCount + rune.Utf16SequenceLength > destinationChars.Length)
            {
                return PipelineResult.InvalidStationName<int>(
                    "Normalized station name exceeds destination char buffer capacity.",
                    lineNumber);
            }

            charCount += rune.EncodeToUtf16(destinationChars.Slice(charCount));
        }

        return PipelineResult.Ok(charCount);
    }

    private static bool TryUnescapeJsonUtf8(
        ReadOnlySpan<byte> rawEscaped,
        Span<byte> destination,
        out int bytesWritten)
    {
        bytesWritten = 0;
        int i = 0;

        while (i < rawEscaped.Length)
        {
            byte b = rawEscaped[i];

            if (b < 0x20)
            {
                return false;
            }

            if (b == (byte)'\\')
            {
                i++;
                if (i >= rawEscaped.Length)
                {
                    return false;
                }

                byte esc = rawEscaped[i++];
                byte? simple = esc switch
                {
                    (byte)'"' => (byte)'"',
                    (byte)'\\' => (byte)'\\',
                    (byte)'/' => (byte)'/',
                    (byte)'b' => (byte)'\b',
                    (byte)'f' => (byte)'\f',
                    (byte)'n' => (byte)'\n',
                    (byte)'r' => (byte)'\r',
                    (byte)'t' => (byte)'\t',
                    _ => null
                };

                if (simple is byte singleByte)
                {
                    if (bytesWritten >= destination.Length)
                    {
                        return false;
                    }

                    destination[bytesWritten++] = singleByte;
                    continue;
                }

                if (esc != (byte)'u' || i + 4 > rawEscaped.Length)
                {
                    return false;
                }

                if (!TryParseHex4(rawEscaped.Slice(i, 4), out ushort codeUnit))
                {
                    return false;
                }

                i += 4;

                Rune rune;
                if (char.IsHighSurrogate((char)codeUnit))
                {
                    if (i + 6 > rawEscaped.Length || rawEscaped[i] != (byte)'\\' || rawEscaped[i + 1] != (byte)'u')
                    {
                        return false;
                    }

                    if (!TryParseHex4(rawEscaped.Slice(i + 2, 4), out ushort lowSurrogate) ||
                        !char.IsLowSurrogate((char)lowSurrogate))
                    {
                        return false;
                    }

                    i += 6;
                    rune = new Rune((char)codeUnit, (char)lowSurrogate);
                }
                else if (char.IsLowSurrogate((char)codeUnit))
                {
                    return false;
                }
                else
                {
                    rune = new Rune(codeUnit);
                }

                if (bytesWritten + rune.Utf8SequenceLength > destination.Length)
                {
                    return false;
                }

                bytesWritten += rune.EncodeToUtf8(destination.Slice(bytesWritten));
                continue;
            }

            if (b < 0x80)
            {
                if (bytesWritten >= destination.Length)
                {
                    return false;
                }

                destination[bytesWritten++] = b;
                i++;
                continue;
            }

            OperationStatus status = Rune.DecodeFromUtf8(rawEscaped.Slice(i), out _, out int consumed);
            if (status != OperationStatus.Done || bytesWritten + consumed > destination.Length)
            {
                return false;
            }

            rawEscaped.Slice(i, consumed).CopyTo(destination.Slice(bytesWritten));
            bytesWritten += consumed;
            i += consumed;
        }

        return true;
    }

    private static bool TryParseHex4(ReadOnlySpan<byte> hex, out ushort value)
    {
        value = 0;
        for (int j = 0; j < 4; j++)
        {
            byte c = hex[j];
            int digit = c switch
            {
                >= (byte)'0' and <= (byte)'9' => c - '0',
                >= (byte)'a' and <= (byte)'f' => c - 'a' + 10,
                >= (byte)'A' and <= (byte)'F' => c - 'A' + 10,
                _ => -1
            };

            if (digit < 0)
            {
                return false;
            }

            value = (ushort)((value << 4) | digit);
        }

        return true;
    }
}
