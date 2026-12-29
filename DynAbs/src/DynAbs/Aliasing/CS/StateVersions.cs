using System;
using System.Collections.Generic;
using System.Linq;

namespace DynAbs.Aliasing.CS
{
    /// <summary>
    /// Gives a version to each state of the memory model: two moments have the same version only if nothing is different between them.
    /// A version is the last change that can't be undone (they start a new epoch) plus the value of the locations that changed since then, so a field
    /// that alternates between a few values goes back to versions already seen.
    /// Local variables aren't included: they are part of the joined states.
    /// </summary>
    class StateVersions : WriteJournal
    {
        // A location with more values than these in an epoch probably won't repeat them
        const int MaxValues = 8;

        class KnownValues
        {
            public int Id;
            // The first one is the value at the start of the epoch
            public List<object> Values;
        }

        readonly Scope global;
        readonly SubsumedDependencyGraph dependencyGraph;

        // Value of each location before its first write since the last commit
        readonly Dictionary<Location, object> pending = new();

        readonly Dictionary<Location, KnownValues> known = new();
        // For each location that doesn't have the value of the start of the epoch, the position of its value
        readonly SortedDictionary<int, int> current = new();
        readonly Dictionary<string, long> versions = new();
        long lastVersion;

        public long Current { get; private set; }
        public long Epoch { get; private set; }
        /// <summary>Unlike the version, it never goes back</summary>
        public long Changes { get; private set; }

        public StateVersions(Scope global, SubsumedDependencyGraph dependencyGraph)
        {
            this.global = global;
            this.dependencyGraph = dependencyGraph;
            versions[""] = Current;
        }

        public void MarkChanged()
        {
            Changes++;
            Epoch++;
            Current = ++lastVersion;
            known.Clear();
            current.Clear();
            versions.Clear();
            versions[""] = Current;
        }

        /// <summary>
        /// Updates the version with the writes done since the last call
        /// </summary>
        public void Commit()
        {
            var changed = pending.Where(x => !HasValue(x.Key, x.Value)).ToList();
            pending.Clear();
            if (changed.Count == 0)
                return;

            if (!changed.All(x => TryRegister(x.Key, x.Value)))
            {
                MarkChanged();
                return;
            }

            Changes++;
            var state = string.Join(",", current.Select(x => x.Key + ":" + x.Value));
            if (!versions.TryGetValue(state, out var version))
                versions[state] = version = ++lastVersion;
            Current = version;
        }

        bool TryRegister(Location location, object previous)
        {
            if (location.Kind == LocationKind.WholeCluster)
                return false;
            if (!known.TryGetValue(location, out var values))
                known[location] = values = new KnownValues() { Id = known.Count, Values = new List<object>() { previous } };

            var index = values.Values.FindIndex(x => HasValue(location, x));
            if (index < 0)
            {
                if (values.Values.Count == MaxValues)
                    return false;
                index = values.Values.Count;
                values.Values.Add(CurrentValue(location));
            }

            if (index == 0)
                current.Remove(values.Id);
            else
                current[values.Id] = index;
            return true;
        }

        #region WriteJournal
        public override bool Active => true;

        public override void MarkChanged(int birth) => MarkChanged();

        public override void MarkChanged(Scope scope) { }

        // Reading a static property leaves a global temporary with a new name that nobody reads again
        protected override bool MustSave(Location location) =>
            (location.Owner is not Scope || ReferenceEquals(location.Owner, global) && TermFactory.FreshNumber(location.Field) == 0) &&
            !pending.ContainsKey(location);

        protected override void Save(Location location, object value) => pending.Add(location, value);

        // A slice only depends on the statements reached
        protected override bool SameDefs(ISet<uint> a, ISet<uint> b) => dependencyGraph.ReachSame(a, b);
        #endregion
    }
}
