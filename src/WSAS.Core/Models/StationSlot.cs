using System.Runtime.InteropServices;

namespace WSAS.Core.Models;

[StructLayout(LayoutKind.Sequential)]
internal struct StationSlot(ulong hash, int keyOffset, int keyLength, StationStats stats)
{
    public readonly ulong Hash = hash;
    public readonly int KeyOffset = keyOffset;
    public readonly int KeyLength = keyLength;
    public StationStats Stats = stats;
}
