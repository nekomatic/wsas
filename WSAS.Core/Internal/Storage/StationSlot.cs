using System.Runtime.InteropServices;
using WSAS.Core.Internal.Math;

namespace WSAS.Core.Internal.Storage;

[StructLayout(LayoutKind.Sequential)]
internal struct StationSlot
{
    public readonly ulong Hash;
    public readonly int KeyOffset;
    public readonly int KeyLength;
    public StationStats Stats;

    public StationSlot(ulong hash, int keyOffset, int keyLength, StationStats stats)
    {
        Hash = hash;
        KeyOffset = keyOffset;
        KeyLength = keyLength;
        Stats = stats;
    }
}
