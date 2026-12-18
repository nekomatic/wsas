namespace WSAS.Core.Services.Experiments;

internal readonly record struct ByteSlice(int Start, int Length)
{
    public ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> source) => source.Slice(Start, Length);
}