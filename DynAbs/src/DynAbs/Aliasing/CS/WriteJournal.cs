using System;
using System.Collections.Generic;
using System.Linq;

namespace DynAbs.Aliasing.CS
{
    /// <summary>
    /// Keeps the value that the locations of the memory model had before being written, to know later whether they have it again
    /// </summary>
    abstract class WriteJournal
    {
        protected enum LocationKind { VariableTargets, VariableLastDefs, FieldTargets, FieldLastDefs, WholeCluster }

        protected readonly struct Location : IEquatable<Location>
        {
            public readonly LocationKind Kind;
            public readonly object Owner;
            public readonly TypeKind TypeKind;
            public readonly Field Field;

            public Location(LocationKind kind, object owner, TypeKind typeKind, Field field)
            {
                Kind = kind;
                Owner = owner;
                TypeKind = typeKind;
                Field = field;
            }

            public int Birth => Owner is Scope scope ? scope.Birth : ((Cluster)Owner).Birth;

            public bool Equals(Location other) =>
                Kind == other.Kind && ReferenceEquals(Owner, other.Owner) && Field == other.Field && TypeKind == other.TypeKind;

            public override bool Equals(object obj) => obj is Location other && Equals(other);

            public override int GetHashCode() =>
                HashCode.Combine(Kind, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Owner), Field?.GetHashCode() ?? 0);
        }

        class ClusterContent
        {
            public Dictionary<TypeKind, Dictionary<Field, HashSet<uint>>> LastDefs;
            public Dictionary<TypeKind, Dictionary<Field, Dictionary<TypeKind, HashSet<PtgVertex>>>> Targets;
            public int TypeKinds;

            public ClusterContent(Cluster cluster)
            {
                LastDefs = cluster.LastDefs.ToDictionary(x => x.Key, x => x.Value.ToDictionary(y => y.Key, y => new HashSet<uint>(y.Value)));
                Targets = cluster.Targets.ToDictionary(x => x.Key, x => x.Value.ToDictionary(y => y.Key, y => Copy(y.Value)));
                TypeKinds = cluster.TypeKinds.Count;
            }

            public bool SameAs(Cluster cluster, Func<ISet<uint>, ISet<uint>, bool> sameDefs) =>
                TypeKinds == cluster.TypeKinds.Count &&
                Same(LastDefs, cluster.LastDefs, (x, y) => Same(x, y, (a, b) => sameDefs(a, b))) &&
                Same(Targets, cluster.Targets, (x, y) => Same(x, y, SameTargets));
        }

        static readonly object Absent = new object();

        public abstract bool Active { get; }

        #region Writes
        /// <summary>
        /// Registers a change that no later write can undo, on something that exists since the given vertex id.
        /// </summary>
        public abstract void MarkChanged(int birth);

        /// <summary>
        /// Registers a change that no later write can undo, on something that only the given method uses.
        /// </summary>
        public abstract void MarkChanged(Scope scope);

        public void BeforeTargetsWrite(Scope scope, Field variable, Dictionary<TypeKind, HashSet<PtgVertex>> newValue)
        {
            var location = new Location(LocationKind.VariableTargets, scope, null, variable);
            if (!MustSave(location))
                return;
            var exists = scope.PointsTo.TryGetValue(variable, out var current);
            if (!exists || newValue == null || !SameTargets(current, newValue))
                Save(location, exists ? Copy(current) : Absent);
        }

        public void BeforeLastDefsWrite(Scope scope, Field variable, ISet<uint> newValue)
        {
            var location = new Location(LocationKind.VariableLastDefs, scope, null, variable);
            if (!MustSave(location))
                return;
            var exists = scope.LastDefs.TryGetValue(variable, out var current);
            if (!exists || !current.IntSet.SetEquals(newValue))
                Save(location, exists ? new HashSet<uint>(current.IntSet) : Absent);
        }

        public void BeforeTargetsWrite(Cluster cluster, TypeKind typeKind, Field field)
        {
            var location = new Location(LocationKind.FieldTargets, cluster, typeKind, field);
            if (MustSave(location))
                Save(location, TryGet(cluster.Targets, typeKind, field, out var current) ? Copy(current) : Absent);
        }

        public void BeforeLastDefsWrite(Cluster cluster, TypeKind typeKind, Field field)
        {
            var location = new Location(LocationKind.FieldLastDefs, cluster, typeKind, field);
            if (MustSave(location))
                Save(location, TryGet(cluster.LastDefs, typeKind, field, out var current) ? new HashSet<uint>(current) : Absent);
        }

        public void BeforeWrite(Cluster cluster)
        {
            var location = new Location(LocationKind.WholeCluster, cluster, null, null);
            if (MustSave(location))
                Save(location, new ClusterContent(cluster));
        }
        #endregion

        #region Private
        protected abstract bool MustSave(Location location);

        protected abstract void Save(Location location, object value);

        protected abstract bool SameDefs(ISet<uint> a, ISet<uint> b);

        protected bool HasValue(Location location, object value)
        {
            var scope = location.Owner as Scope;
            var cluster = location.Owner as Cluster;
            switch (location.Kind)
            {
                case LocationKind.VariableTargets:
                    return scope.PointsTo.TryGetValue(location.Field, out var variableTargets) ?
                        value != Absent && SameTargets((Dictionary<TypeKind, HashSet<PtgVertex>>)value, variableTargets) : value == Absent;
                case LocationKind.VariableLastDefs:
                    return scope.LastDefs.TryGetValue(location.Field, out var variableLastDefs) ?
                        value != Absent && SameDefs(variableLastDefs.IntSet, (HashSet<uint>)value) : value == Absent;
                case LocationKind.FieldTargets:
                    return TryGet(cluster.Targets, location.TypeKind, location.Field, out var fieldTargets) ?
                        value != Absent && SameTargets((Dictionary<TypeKind, HashSet<PtgVertex>>)value, fieldTargets) : value == Absent;
                case LocationKind.FieldLastDefs:
                    return TryGet(cluster.LastDefs, location.TypeKind, location.Field, out var fieldLastDefs) ?
                        value != Absent && SameDefs(fieldLastDefs, (HashSet<uint>)value) : value == Absent;
                default:
                    return ((ClusterContent)value).SameAs(cluster, SameDefs);
            }
        }

        protected static object CurrentValue(Location location)
        {
            var scope = location.Owner as Scope;
            var cluster = location.Owner as Cluster;
            switch (location.Kind)
            {
                case LocationKind.VariableTargets:
                    return scope.PointsTo.TryGetValue(location.Field, out var variableTargets) ? Copy(variableTargets) : Absent;
                case LocationKind.VariableLastDefs:
                    return scope.LastDefs.TryGetValue(location.Field, out var variableLastDefs) ? new HashSet<uint>(variableLastDefs.IntSet) : Absent;
                case LocationKind.FieldTargets:
                    return TryGet(cluster.Targets, location.TypeKind, location.Field, out var fieldTargets) ? Copy(fieldTargets) : Absent;
                case LocationKind.FieldLastDefs:
                    return TryGet(cluster.LastDefs, location.TypeKind, location.Field, out var fieldLastDefs) ? new HashSet<uint>(fieldLastDefs) : Absent;
                default:
                    return new ClusterContent(cluster);
            }
        }

        static bool TryGet<T>(Dictionary<TypeKind, Dictionary<Field, T>> values, TypeKind typeKind, Field field, out T value)
        {
            value = default;
            return values.TryGetValue(typeKind, out var fields) && fields.TryGetValue(field, out value);
        }

        static Dictionary<TypeKind, HashSet<PtgVertex>> Copy(Dictionary<TypeKind, HashSet<PtgVertex>> targets) =>
            targets?.ToDictionary(x => x.Key, x => CSUtils.CreateReferenceComparedPTGHashSet(x.Value));

        static bool SameTargets(Dictionary<TypeKind, HashSet<PtgVertex>> a, Dictionary<TypeKind, HashSet<PtgVertex>> b)
        {
            if (a == null || b == null)
                return a == b;
            return Same(a, b, (x, y) => CSUtils.CreateReferenceComparedPTGHashSet(x.Select(v => v.Find())).SetEquals(y.Select(v => v.Find())));
        }

        static bool Same<K, V>(Dictionary<K, V> a, Dictionary<K, V> b, Func<V, V, bool> sameValue) =>
            a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var value) && sameValue(x.Value, value));
        #endregion
    }
}
