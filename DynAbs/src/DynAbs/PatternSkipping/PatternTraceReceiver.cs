using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynAbs.Tracing;

namespace DynAbs;

/// <summary>
/// Reads the whole trace in advance and splits it into units: the calls and the loop iterations. The pattern of a unit is what it executes itself,
/// with each inner call replaced by the name of the called method. Constructors and last iterations are part of the unit that contains them.
/// </summary>
class PatternTraceReceiver : ITraceReceiver
{
    public const int NoUnit = -1;

    readonly struct Unit
    {
        /// <summary>Identifies the method and its call site, or the loop. Units with the same owner share the joined state</summary>
        public int Owner { get; init; }
        public int Pattern { get; init; }
        /// <summary>Patterns of the unit and of everything inside it</summary>
        public int PatternSet { get; init; }
        /// <summary>Position after the unit (for an iteration, after the condition that starts the next one), or 0 if it can't be skipped</summary>
        public int End { get; init; }
    }

    enum FrameKind { Call, Constructor, Iteration }

    class Frame
    {
        public FrameKind Kind;
        public int Unit = NoUnit;
        public int Owner;
        public int Loop;
        public int PatternSet;
        public readonly List<int> Events = new List<int>();
    }

    class SequenceComparer : IEqualityComparer<(int Owner, List<int> Events)>
    {
        public bool Equals((int Owner, List<int> Events) a, (int Owner, List<int> Events) b) =>
            a.Owner == b.Owner && a.Events.SequenceEqual(b.Events);

        public int GetHashCode((int Owner, List<int> Events) pattern)
        {
            var hash = new HashCode();
            hash.Add(pattern.Owner);
            foreach (var e in pattern.Events)
                hash.Add(e);
            return hash.ToHashCode();
        }
    }

    readonly List<TraceInfo> distinctEvents = new List<TraceInfo>();
    readonly int[] events;
    readonly int[] unitAt;
    readonly List<Unit> units = new List<Unit>();
    readonly List<int[]> patternSets = new List<int[]>() { Array.Empty<int>() };

    // Only used to build the units
    readonly Dictionary<(FrameKind, int, int), int> owners = new Dictionary<(FrameKind, int, int), int>();
    readonly Dictionary<(int, List<int>), int> patterns = new Dictionary<(int, List<int>), int>(new SequenceComparer());
    readonly Dictionary<string, int> patternSetIds = new Dictionary<string, int>() { { "", 0 } };
    readonly Dictionary<(int, int), int> unions = new Dictionary<(int, int), int>();

    int position;

    public long SkippedCounter { get; private set; }
    public long ReceivedCounter => events.Length;
    public int PatternsCount => patterns.Count;

    public PatternTraceReceiver(string traceInput)
    {
        events = ReadEvents(traceInput);
        unitAt = new int[events.Length];
        Array.Fill(unitAt, NoUnit);
        FindUnits();
    }

    #region ITraceReceiver
    public void StartReceivingTrace() { }

    public bool TraceReceived(TraceInfo info) => false;

    public TraceInfo Next() => position < events.Length ? distinctEvents[events[position++]] : null;

    public TraceInfo ObserveNext() => position < events.Length ? distinctEvents[events[position]] : null;

    public void StopReceiving() { }
    #endregion

    #region Units
    /// <summary>
    /// Returns the unit that starts with the last received event, or <see cref="NoUnit"/>
    /// </summary>
    public int CurrentUnit => unitAt[position - 1];

    public int OwnerOf(int unit) => units[unit].Owner;

    public int PatternOf(int unit) => units[unit].Pattern;

    public int PatternSetOf(int unit) => units[unit].PatternSet;

    public int[] PatternsIn(int patternSet) => patternSets[patternSet];

    public bool CanSkip(int unit) => units[unit].End > 0;

    public void Skip(int unit)
    {
        SkippedCounter += units[unit].End - position;
        position = units[unit].End;
    }
    #endregion

    #region Construction
    int[] ReadEvents(string path)
    {
        var ids = new Dictionary<(int, int, int, int), int>();
        var result = new List<int>();
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#')
                continue;
            var rest = line.AsSpan();
            var key = (NextNumber(ref rest), NextNumber(ref rest), NextNumber(ref rest), NextNumber(ref rest));
            if (!ids.TryGetValue(key, out var id))
            {
                ids[key] = id = distinctEvents.Count;
                distinctEvents.Add(new TraceInfo() { FileId = key.Item1, TraceType = (TraceType)key.Item2, SpanStart = key.Item3, SpanEnd = key.Item4 });
            }
            result.Add(id);
        }
        return result.ToArray();
    }

    static int NextNumber(ref ReadOnlySpan<char> line)
    {
        var comma = line.IndexOf(',');
        var number = int.Parse(comma < 0 ? line : line[..comma]);
        line = comma < 0 ? default : line[(comma + 1)..];
        return number;
    }

    void FindUnits()
    {
        var loops = FindLoops();
        var stack = new List<Frame>() { new Frame() { Kind = FrameKind.Constructor } };
        for (var i = 0; i < events.Length; i++)
        {
            var e = events[i];
            var top = stack[^1];
            switch (distinctEvents[e].TraceType)
            {
                case TraceType.EnterMethod:
                case TraceType.EnterStaticMethod:
                case TraceType.EnterConstructor:
                case TraceType.EnterStaticConstructor:
                {
                    var isCall = distinctEvents[e].TraceType is TraceType.EnterMethod or TraceType.EnterStaticMethod;
                    var callSite = top.Events.Count > 0 ? top.Events[^1] : int.MinValue;
                    var frame = new Frame() { Kind = isCall ? FrameKind.Call : FrameKind.Constructor, Owner = OwnerId(FrameKind.Call, e, callSite) };
                    frame.Events.Add(e);
                    if (isCall)
                    {
                        frame.Unit = AddUnit(i, frame.Owner);
                        top.Events.Add(CallTo(e));
                    }
                    stack.Add(frame);
                    break;
                }
                case TraceType.EnterFinalFinally:
                {
                    while (stack[^1].Kind == FrameKind.Iteration)
                        MergeWithContainer(stack);
                    stack[^1].Events.Add(e);
                    if (stack.Count == 1)
                        break;
                    if (stack[^1].Kind == FrameKind.Constructor)
                        MergeWithContainer(stack);
                    else
                        Close(stack, i + 1);
                    break;
                }
                case TraceType.EnterCondition when loops[e] != 0:
                {
                    if (FindIteration(stack, loops[e], out var index))
                    {
                        while (stack.Count - 1 > index)
                            MergeWithContainer(stack);
                        Close(stack, i + 1);
                    }
                    var owner = stack[^1].Owner;
                    var frame = new Frame() { Kind = FrameKind.Iteration, Loop = loops[e], Owner = owner, Unit = AddUnit(i, OwnerId(FrameKind.Iteration, e, owner)) };
                    frame.Events.Add(e);
                    stack.Add(frame);
                    break;
                }
                case TraceType.ExitLoop:
                case TraceType.ExitLoopByException:
                {
                    if (loops[e] != 0 && FindIteration(stack, loops[e], out var index))
                        while (stack.Count - 1 >= index)
                            MergeWithContainer(stack);
                    stack[^1].Events.Add(e);
                    break;
                }
                default:
                    top.Events.Add(e);
                    break;
            }
        }
    }

    // Negative, to tell the calls from the events
    static int CallTo(int e) => -1 - e;

    /// <summary>
    /// Returns, for each distinct event, 0 or the number of the loop that it starts or ends
    /// </summary>
    int[] FindLoops()
    {
        var loops = new int[distinctEvents.Count];
        var ids = new Dictionary<(int, int, int), int>();
        for (var i = 0; i < loops.Length; i++)
        {
            var info = distinctEvents[i];
            if (info.TraceType is not (TraceType.EnterCondition or TraceType.ExitLoop or TraceType.ExitLoopByException))
                continue;
            var stmt = new Stmt() { FileId = info.FileId, SpanStart = info.SpanStart, SpanEnd = info.SpanEnd, TraceType = info.TraceType, Line = -1 };
            if (!ControlManagement.IsLoopStatement(stmt))
                continue;
            var key = (info.FileId, info.SpanStart, info.SpanEnd);
            if (!ids.TryGetValue(key, out loops[i]))
                ids[key] = loops[i] = ids.Count + 1;
        }
        return loops;
    }

    static bool FindIteration(List<Frame> stack, int loop, out int index)
    {
        for (index = stack.Count - 1; index > 0 && stack[index].Kind == FrameKind.Iteration; index--)
            if (stack[index].Loop == loop)
                return true;
        return false;
    }

    int OwnerId(FrameKind kind, int e, int container)
    {
        if (!owners.TryGetValue((kind, e, container), out var id))
            owners[(kind, e, container)] = id = owners.Count + 1;
        return id;
    }

    int AddUnit(int start, int owner)
    {
        units.Add(new Unit() { Owner = owner, Pattern = NoUnit });
        return unitAt[start] = units.Count - 1;
    }

    void MergeWithContainer(List<Frame> stack)
    {
        var frame = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        stack[^1].Events.AddRange(frame.Events);
        stack[^1].PatternSet = Union(stack[^1].PatternSet, frame.PatternSet);
    }

    void Close(List<Frame> stack, int end)
    {
        var frame = stack[^1];
        stack.RemoveAt(stack.Count - 1);

        var owner = units[frame.Unit].Owner;
        if (!patterns.TryGetValue((owner, frame.Events), out var pattern))
            patterns[(owner, frame.Events)] = pattern = patterns.Count;
        var patternSet = Union(frame.PatternSet, PatternSetId(new[] { pattern }));
        units[frame.Unit] = new Unit() { Owner = owner, Pattern = pattern, PatternSet = patternSet, End = end };
        stack[^1].PatternSet = Union(stack[^1].PatternSet, patternSet);
    }

    int PatternSetId(int[] sortedPatterns)
    {
        var key = string.Join(",", sortedPatterns);
        if (!patternSetIds.TryGetValue(key, out var id))
        {
            patternSetIds[key] = id = patternSets.Count;
            patternSets.Add(sortedPatterns);
        }
        return id;
    }

    int Union(int a, int b)
    {
        if (a == b || b == 0)
            return a;
        if (a == 0)
            return b;
        var key = a < b ? (a, b) : (b, a);
        if (!unions.TryGetValue(key, out var id))
            unions[key] = id = PatternSetId(patternSets[a].Union(patternSets[b]).OrderBy(x => x).ToArray());
        return id;
    }
    #endregion
}
