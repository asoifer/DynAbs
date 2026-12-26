using System.Collections.Generic;
using System.Linq;

namespace DynAbs
{
    /// <summary>
    /// Control dependencies of the current method at a given moment.
    /// </summary>
    public class ControlSnapshot
    {
        readonly Stmt[] controlDependencies;
        readonly Dictionary<Stmt, uint> vertices;

        public ControlSnapshot(IEnumerable<Stmt> controlDependencies, IDictionary<Stmt, uint> vertices)
        {
            this.controlDependencies = controlDependencies.ToArray();
            this.vertices = new Dictionary<Stmt, uint>(vertices);
        }

        public bool SameAs(ControlSnapshot other) =>
            controlDependencies.SequenceEqual(other.controlDependencies) &&
            vertices.Count == other.vertices.Count &&
            vertices.All(x => other.vertices.TryGetValue(x.Key, out var vertex) && vertex == x.Value);
    }
}
