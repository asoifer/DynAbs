using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DynAbs.Tracing
{
    /// <summary>
    /// Discards the loop iterations that would repeat the last processed one. The decision is taken when the condition of the loop is entered,
    /// because only then the previous iteration has been processed completely.
    /// </summary>
    public class LOTraceReceiver : IRewindableTraceReceiver
    {
        class OpenLoop
        {
            public TraceInfo Id;
            // Position in the history of the first event of the current iteration, or null if it isn't known.
            public int? IterationStart;
        }

        readonly StackTraceReceiver traceReceiver;
        readonly Stack<OpenLoop> openLoops = new Stack<OpenLoop>();
        // Events since the current iteration of the outermost loop started, including the discarded ones.
        readonly List<TraceInfo> history = new List<TraceInfo>();

        #region TESTING VALUES
        public long ReceivedCounter { get; private set; }
        public long SkippedCounter { get { return LoopsData.Values.Sum(x => (long)x.Skipped); } }
        // For each iteration we look how many times we're skipping and how many times we're not skipping
        // If not, we want to know if the reason was the trace or the convergence of the PTG
        // If yes, we want to know how many iterations and the trace lenght
        public Dictionary<TraceInfo, LoopData> LoopsData = new Dictionary<TraceInfo, LoopData>();

        public class LoopData
        {
            public int YesCounter = 0;
            public int Skipped = 0;

            public int NoCounter { get { return NoForConvergence + NoForDifferentTrace; } }
            public int NotSkipped { get { return NotSkippedForConvergence + NotSkippedForDifferentTrace; } }

            // The traces are compared only after converging, so these iterations may also have a different trace.
            public int NoForConvergence = 0;
            public int NoForDifferentTrace = 0;
            public int NotSkippedForConvergence = 0;
            public int NotSkippedForDifferentTrace = 0;
        }
        #endregion

        public LOTraceReceiver(string traceInput)
        {
            traceReceiver = new StackTraceReceiver(traceInput);
        }

        public void StartReceivingTrace()
        {
            traceReceiver.StartReceivingTrace();
        }

        public bool TraceReceived(TraceInfo info)
        {
            return traceReceiver.TraceReceived(info);
        }

        public TraceInfo Next()
        {
            var info = traceReceiver.Next();
            if (info != null)
            {
                ReceivedCounter++;
                if (openLoops.Count > 0)
                    history.Add(info);
            }
            return info;
        }

        public void Return(IReadOnlyCollection<TraceInfo> lastEvents)
        {
            traceReceiver.ReturnToBuffer(new Queue<TraceInfo>(lastEvents));
            ReceivedCounter -= lastEvents.Count;
            if (openLoops.Count > 0)
                history.RemoveRange(history.Count - lastEvents.Count, lastEvents.Count);
        }

        public TraceInfo ObserveNext()
        {
            return traceReceiver.ObserveNext();
        }

        public void StopReceiving()
        {
            traceReceiver.StopReceiving();
        }

        #region Loops
        /// <param name="upToDate">False if there are received events that haven't been processed yet</param>
        public void EnterLoop(TraceInfo loop, bool upToDate)
        {
            openLoops.Push(new OpenLoop() { Id = loop, IterationStart = upToDate ? history.Count : (int?)null });
            LoopsData.TryAdd(loop, new LoopData());
        }

        /// <summary>
        /// Starts a new iteration of the innermost loop, after discarding the next ones if the last one converged and they are equal to it.
        /// </summary>
        /// <returns>True if at least one iteration was discarded</returns>
        public bool NextLoopIteration(bool converged, bool upToDate)
        {
            var loop = openLoops.Peek();
            var skipped = false;
            if (upToDate && loop.IterationStart.HasValue)
            {
                if (converged)
                    skipped = SkipRepetitions(loop);
                else
                {
                    LoopsData[loop.Id].NoForConvergence++;
                    LoopsData[loop.Id].NotSkippedForConvergence += history.Count - loop.IterationStart.Value;
                }
            }

            if (openLoops.Count == 1)
                history.Clear();
            loop.IterationStart = upToDate ? history.Count : (int?)null;
            return skipped;
        }

        public void ExitLoop()
        {
            openLoops.Pop();
            if (openLoops.Count == 0)
                history.Clear();
        }

        bool SkipRepetitions(OpenLoop loop)
        {
            var data = LoopsData[loop.Id];
            var iteration = history.GetRange(loop.IterationStart.Value, history.Count - loop.IterationStart.Value);
            var skipped = false;
            while (true)
            {
                var read = new Queue<TraceInfo>();
                var equal = 0;
                while (equal < iteration.Count)
                {
                    var next = traceReceiver.Next();
                    if (next == null)
                        break;
                    read.Enqueue(next);
                    if (!next.Equals(iteration[equal]))
                        break;
                    equal++;
                }

                if (equal < iteration.Count)
                {
                    traceReceiver.ReturnToBuffer(read);
                    data.NoForDifferentTrace++;
                    data.NotSkippedForDifferentTrace += equal;
                    return skipped;
                }

                skipped = true;
                data.YesCounter++;
                data.Skipped += iteration.Count;
                ReceivedCounter += iteration.Count;
                if (openLoops.Count > 1)
                    history.AddRange(iteration);
            }
        }
        #endregion

        Stmt GetStatement(TraceInfo traceInfo)
        {
            var ret = new Stmt() { FileId = traceInfo.FileId, SpanStart = traceInfo.SpanStart, SpanEnd = traceInfo.SpanEnd };
            ret.Line = -1;
            ret.TraceType = traceInfo.TraceType;
            return ret;
        }

        public void PrintValues(string writeToFile)
        {
            var sb = new StringBuilder();
            foreach (var ld in LoopsData)
            {
                // FileName - Line - YesCounter - Skipped - No values - Description
                var stmt = GetStatement(ld.Key);
                sb.AppendLine(string.Format("{0},{1},{2},{3},{4},{5},{6},{7}\r\n{8}", 
                    stmt.FileName, stmt.Line, ld.Value.YesCounter, ld.Value.Skipped, 
                    ld.Value.NoForDifferentTrace, ld.Value.NotSkippedForDifferentTrace, 
                    ld.Value.NoForConvergence, ld.Value.NotSkippedForConvergence,
                    stmt.CSharpSyntaxNode.GetText().ToString().Trim()));
            }
            System.IO.File.WriteAllText(writeToFile, sb.ToString());
        }
    }
}
