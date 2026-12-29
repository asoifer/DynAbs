using System;
using System.Collections.Generic;
using DynAbs.Aliasing.CS;
using DynAbs.Tracing;
using Microsoft.CodeAnalysis;

namespace DynAbs;

/// <summary>
/// Skips the calls and loop iterations that can't change anything. A pattern is stable in a state if it was processed from exactly that state and
/// nothing changed meanwhile. The analysis is deterministic, so a unit made only of patterns that are stable in the current state leaves it as it is.
/// To make the states repeat, every call and iteration starts from the join of what its method or loop has received so far.
/// </summary>
class PatternSkipper
{
    public class OpenUnit
    {
        internal int Unit { get; set; }
        internal long ChangesAtStart { get; set; }
        internal int SlicesAtStart { get; init; }
        internal bool NeverStable { get; init; }
        internal bool Audited { get; set; }
        /// <summary>Temporary names greater than this one belong to an iteration of the loop</summary>
        internal int LastNameBeforeLoop { get; init; }
        public bool Skipped { get; internal set; }
    }

    readonly UserConfiguration.PatternSkippingMode mode;
    readonly PatternTraceReceiver trace;
    readonly TraceConsumer traceConsumer;
    readonly ClustersSolver solver;
    readonly SubsumedDependencyGraph dependencyGraph;
    readonly ControlManagement controlManagement;
    readonly Func<int> slicesCount;
    readonly StateVersions versions;

    readonly Dictionary<int, JoinedState> states = new();
    // Patterns and sets of patterns, with the version of the state in which they are stable
    readonly HashSet<(int, long)> stablePatterns = new();
    readonly HashSet<(int, long)> stablePatternSets = new();
    long epoch;

    long audited, violations;

    public PatternSkipper(UserConfiguration.PatternSkippingMode mode, PatternTraceReceiver trace, TraceConsumer traceConsumer, ClustersSolver solver,
        SubsumedDependencyGraph dependencyGraph, ControlManagement controlManagement, Func<int> slicesCount)
    {
        this.mode = mode;
        this.trace = trace;
        this.traceConsumer = traceConsumer;
        this.solver = solver;
        this.dependencyGraph = dependencyGraph;
        this.controlManagement = controlManagement;
        this.slicesCount = slicesCount;
        versions = solver.TrackVersions(dependencyGraph);
    }

    #region Calls
    /// <summary>
    /// Must be called after entering the method and before processing its body
    /// </summary>
    /// <param name="canBeStable">False if the method can access variables of its caller</param>
    /// <param name="typeArguments">Those of the method and its class. They decide which static fields the generic code uses</param>
    /// <returns>Null if the call can't be identified in the trace. If it's skipped, only the exit of the method is left to process</returns>
    public OpenUnit EnterCall(Stmt invocation, bool canBeStable, IDictionary<ITypeSymbol, ITypeSymbol> typeArguments)
    {
        if (!TryGetCurrentUnit(out var unit))
            return null;

        var state = StateOf(unit, typeArguments);
        versions.Commit();
        solver.JoinCall(state);
        state.ControlVertex = JoinVertices(invocation, state.ControlVertex, controlManagement.CallVertex);
        controlManagement.CallVertex = state.ControlVertex;

        var call = new OpenUnit()
        {
            Unit = unit,
            ChangesAtStart = versions.Changes,
            SlicesAtStart = slicesCount(),
            NeverStable = !canBeStable || solver.HasRefParameters || state.HasSeveralTypeArguments
        };
        if (IsStable(unit))
            SkipOrAudit(call);
        return call;
    }

    /// <param name="completed">False if the call ended with an exception</param>
    public void ExitCall(OpenUnit call, bool completed)
    {
        versions.Commit();
        Close(call, completed);
    }
    #endregion

    #region Loops
    /// <summary>
    /// Ends an iteration (null if there isn't one) and starts the next one, after skipping those that can't change anything
    /// </summary>
    /// <param name="completed">False if there is a pending exception</param>
    /// <param name="canBeStable">False if the method can access variables of its caller</param>
    /// <returns>Null if the iteration can't be identified in the trace</returns>
    public OpenUnit NextIteration(OpenUnit previous, bool completed, bool canBeStable, IDictionary<ITypeSymbol, ITypeSymbol> typeArguments)
    {
        if (!TryGetCurrentUnit(out var unit))
            return null;

        var state = StateOf(unit, typeArguments);
        var lastNameBeforeLoop = previous?.LastNameBeforeLoop ?? Globals.TermInternalCounter;
        versions.Commit();
        solver.JoinIteration(state, lastNameBeforeLoop);
        JoinControl(state);
        if (previous != null)
            Close(previous, completed);

        var iteration = new OpenUnit()
        {
            Unit = unit,
            ChangesAtStart = versions.Changes,
            SlicesAtStart = slicesCount(),
            NeverStable = !canBeStable || state.HasSeveralTypeArguments,
            LastNameBeforeLoop = lastNameBeforeLoop
        };
        while (completed && !iteration.Audited && IsStable(iteration.Unit))
        {
            SkipOrAudit(iteration);
            if (!iteration.Audited)
                iteration.Unit = trace.CurrentUnit;
        }
        return iteration;
    }

    void JoinControl(JoinedState state)
    {
        state.ControlVertex = JoinVertices(controlManagement.CurrentMethod, state.ControlVertex, controlManagement.CallVertex);
        controlManagement.CallVertex = state.ControlVertex;

        var vertices = controlManagement.ConditionVertices;
        foreach (var x in vertices)
            state.ControlVertices[x.Key] = JoinVertices(x.Key, state.ControlVertices.GetValueOrDefault(x.Key), x.Value);
        foreach (var x in state.ControlVertices)
            vertices[x.Key] = x.Value;

        if (!controlManagement.HasControlStack(state.ControlStack))
        {
            state.ControlStack = controlManagement.ControlStack;
            versions.MarkChanged();
        }
    }
    #endregion

    /// <summary>
    /// Null, unless it's auditing: then the units that would be skipped are processed, to verify that they don't change anything
    /// </summary>
    public string AuditResult => mode != UserConfiguration.PatternSkippingMode.Audit ? null :
        $"Pattern skipping audit: {audited} calls and iterations could be skipped, and {violations} of them changed something";

    #region Private
    bool TryGetCurrentUnit(out int unit)
    {
        unit = traceConsumer.HasBufferedStatements ? PatternTraceReceiver.NoUnit : trace.CurrentUnit;
        return unit != PatternTraceReceiver.NoUnit;
    }

    JoinedState StateOf(int unit, IDictionary<ITypeSymbol, ITypeSymbol> typeArguments)
    {
        var owner = trace.OwnerOf(unit);
        if (!states.TryGetValue(owner, out var state))
            states[owner] = state = new JoinedState() { TypeArguments = typeArguments };
        else if (!state.HasSeveralTypeArguments && !AreSame(state.TypeArguments, typeArguments))
        {
            state.HasSeveralTypeArguments = true;
            versions.MarkChanged();
        }
        return state;
    }

    static bool AreSame(IDictionary<ITypeSymbol, ITypeSymbol> a, IDictionary<ITypeSymbol, ITypeSymbol> b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a == null || b == null || a.Count != b.Count)
            return false;
        foreach (var x in a)
            if (!b.TryGetValue(x.Key, out var type) || !SymbolEqualityComparer.Default.Equals(x.Value, type))
                return false;
        return true;
    }

    void SkipOrAudit(OpenUnit unit)
    {
        if (mode == UserConfiguration.PatternSkippingMode.Audit)
        {
            unit.Audited = true;
            audited++;
        }
        else
        {
            unit.Skipped = true;
            trace.Skip(unit.Unit);
        }
    }

    void Close(OpenUnit unit, bool completed)
    {
        if (unit.NeverStable || !trace.CanSkip(unit.Unit))
            return;
        if (completed && versions.Changes == unit.ChangesAtStart && slicesCount() == unit.SlicesAtStart)
        {
            ForgetOldVersions();
            stablePatterns.Add((trace.PatternOf(unit.Unit), versions.Current));
        }
        else if (unit.Audited)
            violations++;
    }

    bool IsStable(int unit)
    {
        if (!trace.CanSkip(unit))
            return false;
        ForgetOldVersions();
        var patternSet = (trace.PatternSetOf(unit), versions.Current);
        if (stablePatternSets.Contains(patternSet))
            return true;
        foreach (var pattern in trace.PatternsIn(patternSet.Item1))
            if (!stablePatterns.Contains((pattern, versions.Current)))
                return false;
        stablePatternSets.Add(patternSet);
        return true;
    }

    // No version of a previous epoch can come back
    void ForgetOldVersions()
    {
        if (epoch == versions.Epoch)
            return;
        epoch = versions.Epoch;
        stablePatterns.Clear();
        stablePatternSets.Clear();
    }

    uint JoinVertices(Stmt stmt, uint joined, uint added)
    {
        var result = dependencyGraph.Join(stmt, joined, added);
        if (result != joined)
            versions.MarkChanged();
        return result;
    }
    #endregion
}
