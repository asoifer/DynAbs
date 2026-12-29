using System.Collections.Generic;
using System.Linq;

namespace DynAbs.Aliasing.CS
{
    partial class ClustersSolver
    {
        StateVersions Versions;
        SubsumedDependencyGraph VersionsDG;

        internal StateVersions TrackVersions(SubsumedDependencyGraph dependencyGraph)
        {
            VersionsDG = dependencyGraph;
            Journal = Versions = new StateVersions(Global, dependencyGraph);
            return Versions;
        }

        internal bool HasRefParameters => LocalStack.Peek().Parameters.Any(x => x.IsOutOrRef);

        /// <summary>
        /// Adds the variables of the current method to the joined state, and replaces them by the result
        /// </summary>
        internal void JoinCall(JoinedState state)
        {
            LocalStack.Peek().JoinedState = state;
            JoinVariables(state);
        }

        internal void JoinIteration(JoinedState state, int lastNameBeforeLoop)
        {
            var scope = LocalStack.Peek();
            // The temporaries of the previous iterations aren't read anymore
            foreach (var variable in scope.PointsTo.Keys.Where(x => TermFactory.FreshNumber(x) > lastNameBeforeLoop).ToList())
                scope.PointsTo.Remove(variable);
            foreach (var variable in scope.LastDefs.Keys.Where(x => TermFactory.FreshNumber(x) > lastNameBeforeLoop).ToList())
                scope.LastDefs.Remove(variable);
            JoinVariables(state);
        }

        void JoinVariables(JoinedState state)
        {
            var scope = LocalStack.Peek();
            foreach (var (variable, targets) in scope.PointsTo)
            {
                if (TermFactory.FreshNumber(variable) > 0)
                    continue;
                if (!state.PointsTo.TryGetValue(variable, out var joined))
                {
                    state.PointsTo[variable] = joined = targets == null ? null : new Dictionary<TypeKind, HashSet<PtgVertex>>();
                    Versions.MarkChanged();
                }
                if (targets == null)
                    continue;
                if (joined == null)
                {
                    state.PointsTo[variable] = joined = new Dictionary<TypeKind, HashSet<PtgVertex>>();
                    Versions.MarkChanged();
                }
                JoinTargets(joined, targets);
            }
            foreach (var (variable, lastDefs) in scope.LastDefs)
            {
                if (TermFactory.FreshNumber(variable) > 0)
                    continue;
                if (!state.LastDefs.TryGetValue(variable, out var joined))
                {
                    state.LastDefs[variable] = joined = new IntSetWithData(new HashSet<uint>(), 0, lastDefs.IsTemporal);
                    Versions.MarkChanged();
                }
                JoinLastDefs(joined.IntSet, lastDefs.IntSet);
            }

            foreach (var (variable, targets) in state.PointsTo)
                scope.PointsTo[variable] = CopyTargets(targets);
            foreach (var (variable, lastDefs) in state.LastDefs)
                scope.LastDefs[variable] = new IntSetWithData(new HashSet<uint>(lastDefs.IntSet), 0, lastDefs.IsTemporal);
        }

        /// <summary>
        /// Adds the returned value to the joined state of the method, and gives the result to the caller
        /// </summary>
        ISet<uint> JoinReturnValue(Scope scope, Term receiver)
        {
            var state = scope.JoinedState;
            var returned = scope.ReturnValue;
            if (returned != null)
            {
                var returnedScope = returned.IsGlobal ? Global : scope;
                if (!state.Returned)
                {
                    state.Returned = true;
                    Versions.MarkChanged();
                }
                if (!returned.IsScalar)
                {
                    if (state.ReturnTargets == null)
                    {
                        state.ReturnTargets = new Dictionary<TypeKind, HashSet<PtgVertex>>();
                        Versions.MarkChanged();
                    }
                    JoinTargets(state.ReturnTargets, aPt(returned, returnedScope) ?? new Dictionary<TypeKind, HashSet<PtgVertex>>());
                }
                JoinLastDefs(state.ReturnLastDefs, LastDef_Get(returned, returnedScope));
            }

            if (receiver == null || !state.Returned)
                return null;
            if (!receiver.IsScalar && state.ReturnTargets != null)
                Assign(receiver, ScopeFor(receiver), CopyTargets(state.ReturnTargets));
            return new HashSet<uint>(state.ReturnLastDefs);
        }

        void JoinTargets(Dictionary<TypeKind, HashSet<PtgVertex>> joined, Dictionary<TypeKind, HashSet<PtgVertex>> added)
        {
            foreach (var (typeKind, vertices) in added)
            {
                if (!joined.TryGetValue(typeKind, out var previous))
                {
                    previous = CSUtils.CreateReferenceComparedPTGHashSet();
                    Versions.MarkChanged();
                }
                var union = CSUtils.CreateReferenceComparedPTGHashSet(previous.Select(x => x.Find()));
                var count = union.Count;
                union.UnionWith(vertices.Select(x => x.Find()));
                if (union.Count != count)
                    Versions.MarkChanged();
                joined[typeKind] = union;
            }
        }

        void JoinLastDefs(ISet<uint> joined, ISet<uint> added)
        {
            var missing = VersionsDG.NotCovered(added, joined);
            if (missing.Count == 0)
                return;
            joined.UnionWith(missing);
            Versions.MarkChanged();
        }

        /// <summary>
        /// Like the union of clusters, without the definitions that add no statement: they would be a change that has no effect
        /// </summary>
        void UnionWithoutCovered(Cluster cluster, Cluster added)
        {
            foreach (var (typeKind, lastDefs) in added.LastDefs.ToList())
            {
                var current = Globals.optimize_types && cluster.IsHavocRegion ? cluster.LastDefs.Single().Value : cluster.LastDefs.GetValueOrDefault(typeKind);
                if (current != null)
                    added.LastDefs[typeKind] = lastDefs.ToDictionary(x => x.Key,
                        x => current.TryGetValue(x.Key, out var covering) ? new HashSet<uint>(VersionsDG.NotCovered(x.Value, covering)) : x.Value);
            }
            if (cluster.Union(added))
                Versions.MarkChanged();
        }

        static Dictionary<TypeKind, HashSet<PtgVertex>> CopyTargets(Dictionary<TypeKind, HashSet<PtgVertex>> targets) =>
            targets?.ToDictionary(x => x.Key, x => CSUtils.CreateReferenceComparedPTGHashSet(x.Value.Select(y => y.Find())));
    }
}
