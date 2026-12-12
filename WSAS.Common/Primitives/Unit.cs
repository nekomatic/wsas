using System.Diagnostics;

namespace WSAS.Common.Primitives;

/// <summary>
/// Zero-allocation value type representing a void/empty success payload.
/// </summary>
[DebuggerNonUserCode]
[DebuggerStepThrough]
public readonly struct Unit : IEquatable<Unit>
{
    public static readonly Unit Value = default;

    public bool Equals(Unit other) => true;

    public override bool Equals(object? obj) => obj is Unit;

    public override int GetHashCode() => 0;

    public override string ToString() => "()";

    public static bool operator ==(Unit left, Unit right) => true;

    public static bool operator !=(Unit left, Unit right) => false;
}
