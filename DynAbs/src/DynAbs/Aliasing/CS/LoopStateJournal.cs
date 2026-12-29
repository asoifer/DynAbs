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
    class LoopStateJournal : WriteJournal
    {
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

        // From the outermost loop to the innermost one.
        readonly List<Iteration> iterations = new List<Iteration>();

        public override bool Active => iterations.Any(x => !x.Changed);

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
        public override void MarkChanged(int birth)
        {
            for (var i = iterations.Count - 1; i >= 0 && birth < iterations[i].FirstNewId; i--)
                iterations[i].Changed = true;
        }

        public override void MarkChanged(Scope scope) => MarkChanged(scope.Birth);
        #endregion

        #region Private
        static bool IsVariable(Location location) => location.Owner is Scope;

        protected override bool MustSave(Location location) =>
            Active && iterations[^1].Predates(location.Birth, IsVariable(location) ? location.Field : null) &&
            !iterations[^1].InitialValues.ContainsKey(location);

        protected override void Save(Location location, object value) => iterations[^1].InitialValues.Add(location, value);

        protected override bool SameDefs(ISet<uint> a, ISet<uint> b) => a.SetEquals(b);
        #endregion
    }
}
