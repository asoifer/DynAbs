using System;
using System.Collections.Generic;
using System.Linq;

namespace DynAbs.Aliasing.CS
{
    /// <summary>
    /// Tells whether a loop iteration left the memory model as it found it. Every open loop keeps the value each location had before its first write
    /// in the current iteration, and the iteration converged if all of them have that value again. Locations created during the iteration are ignored:
    /// they are unreachable unless an older location, which is compared, refers to them.
    /// </summary>
    class LoopStateJournal
    {
        enum LocationKind { VariableTargets, VariableLastDefs, FieldTargets, FieldLastDefs, WholeCluster }

        readonly struct Location : IEquatable<Location>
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

        class Iteration
        {
            public int FirstNewId;
            public int LastFreshName;
            public bool Changed;
            public readonly Dictionary<Location, object> InitialValues = new Dictionary<Location, object>();

            public void Start()
            {
                FirstNewId = Globals.NextPtgVertexID;
                LastFreshName = Globals.TermInternalCounter;
                Changed = false;
                InitialValues.Clear();
            }

            public bool Predates(int birth, Field variable) => birth < FirstNewId && TermFactory.FreshNumber(variable) <= LastFreshName;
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

            public bool SameAs(Cluster cluster) =>
                TypeKinds == cluster.TypeKinds.Count &&
                Same(LastDefs, cluster.LastDefs, (x, y) => Same(x, y, (a, b) => a.SetEquals(b))) &&
                Same(Targets, cluster.Targets, (x, y) => Same(x, y, SameTargets));
        }

        static readonly object Absent = new object();

        // From the outermost loop to the innermost one.
        readonly List<Iteration> iterations = new List<Iteration>();

        public bool Active => iterations.Any(x => !x.Changed);

        #region Loops
        public void EnterLoop()
        {
            var iteration = new Iteration();
            iteration.Start();
            iterations.Add(iteration);
        }

        public void NextIteration()
        {
            HandOverToOuterLoop();
            iterations[^1].Start();
        }

        public void ExitLoop()
        {
            HandOverToOuterLoop();
            iterations.RemoveAt(iterations.Count - 1);
        }

        public bool Converged()
        {
            if (iterations.Count == 0)
                return false;
            var iteration = iterations[^1];
            if (!iteration.Changed && !iteration.InitialValues.All(x => HasValue(x.Key, x.Value)))
                iteration.Changed = true;
            return !iteration.Changed;
        }

        void HandOverToOuterLoop()
        {
            if (iterations.Count < 2 || iterations.Take(iterations.Count - 1).All(x => x.Changed))
                return;

            var outer = iterations[^2];
            foreach (var initial in iterations[^1].InitialValues)
                if (outer.Predates(initial.Key.Birth, IsVariable(initial.Key) ? initial.Key.Field : null))
                    outer.InitialValues.TryAdd(initial.Key, initial.Value);
        }
        #endregion

        #region Writes
        /// <summary>
        /// Registers a change that no later write can undo, on something that exists since the given vertex id.
        /// </summary>
        public void MarkChanged(int birth)
        {
            for (var i = iterations.Count - 1; i >= 0 && birth < iterations[i].FirstNewId; i--)
                iterations[i].Changed = true;
        }

        public void BeforeTargetsWrite(Scope scope, Field variable, Dictionary<TypeKind, HashSet<PtgVertex>> newValue)
        {
            var location = new Location(LocationKind.VariableTargets, scope, null, variable);
            if (!MustSave(location))
                return;
            var exists = scope.PointsTo.TryGetValue(variable, out var current);
            if (!exists || newValue == null || !SameTargets(current, newValue))
                iterations[^1].InitialValues.Add(location, exists ? Copy(current) : Absent);
        }

        public void BeforeLastDefsWrite(Scope scope, Field variable, ISet<uint> newValue)
        {
            var location = new Location(LocationKind.VariableLastDefs, scope, null, variable);
            if (!MustSave(location))
                return;
            var exists = scope.LastDefs.TryGetValue(variable, out var current);
            if (!exists || !current.IntSet.SetEquals(newValue))
                iterations[^1].InitialValues.Add(location, exists ? new HashSet<uint>(current.IntSet) : Absent);
        }

        public void BeforeTargetsWrite(Cluster cluster, TypeKind typeKind, Field field)
        {
            var location = new Location(LocationKind.FieldTargets, cluster, typeKind, field);
            if (MustSave(location))
                iterations[^1].InitialValues.Add(location, TryGet(cluster.Targets, typeKind, field, out var current) ? Copy(current) : Absent);
        }

        public void BeforeLastDefsWrite(Cluster cluster, TypeKind typeKind, Field field)
        {
            var location = new Location(LocationKind.FieldLastDefs, cluster, typeKind, field);
            if (MustSave(location))
                iterations[^1].InitialValues.Add(location, TryGet(cluster.LastDefs, typeKind, field, out var current) ? new HashSet<uint>(current) : Absent);
        }

        public void BeforeWrite(Cluster cluster)
        {
            var location = new Location(LocationKind.WholeCluster, cluster, null, null);
            if (MustSave(location))
                iterations[^1].InitialValues.Add(location, new ClusterContent(cluster));
        }
        #endregion

        #region Private
        static bool IsVariable(Location location) => location.Owner is Scope;

        bool MustSave(Location location) =>
            Active && iterations[^1].Predates(location.Birth, IsVariable(location) ? location.Field : null) &&
            !iterations[^1].InitialValues.ContainsKey(location);

        static bool HasValue(Location location, object value)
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
                        value != Absent && variableLastDefs.IntSet.SetEquals((HashSet<uint>)value) : value == Absent;
                case LocationKind.FieldTargets:
                    return TryGet(cluster.Targets, location.TypeKind, location.Field, out var fieldTargets) ?
                        value != Absent && SameTargets((Dictionary<TypeKind, HashSet<PtgVertex>>)value, fieldTargets) : value == Absent;
                case LocationKind.FieldLastDefs:
                    return TryGet(cluster.LastDefs, location.TypeKind, location.Field, out var fieldLastDefs) ?
                        value != Absent && fieldLastDefs.SetEquals((HashSet<uint>)value) : value == Absent;
                default:
                    return ((ClusterContent)value).SameAs(cluster);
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
