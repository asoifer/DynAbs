using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace DynAbs.Aliasing.CS;

/// <summary>
/// Everything that a method (called from a given place) or a loop has received and returned so far
/// </summary>
class JoinedState
{
    public Dictionary<Field, Dictionary<TypeKind, HashSet<PtgVertex>>> PointsTo { get; } = new();
    public Dictionary<Field, IntSetWithData> LastDefs { get; } = new();

    public uint ControlVertex { get; set; }
    public Dictionary<Stmt, uint> ControlVertices { get; } = new();
    public Stmt[] ControlStack { get; set; }

    public IDictionary<ITypeSymbol, ITypeSymbol> TypeArguments { get; init; }
    /// <summary>The patterns don't include the type arguments, so units with this state can't be skipped</summary>
    public bool HasSeveralTypeArguments { get; set; }

    public bool Returned { get; set; }
    public Dictionary<TypeKind, HashSet<PtgVertex>> ReturnTargets { get; set; }
    public HashSet<uint> ReturnLastDefs { get; } = new();
}
