using System.Runtime.InteropServices;

namespace WSAS.Core.Models;

[StructLayout(LayoutKind.Sequential)]
internal struct StationSlot(ulong hash, int keyOffset, int keyLength, StationStats stats)
{
    internal readonly ulong Hash = hash;
    internal readonly int KeyOffset = keyOffset;
    internal readonly int KeyLength = keyLength;
    internal StationStats Stats = stats;
}
