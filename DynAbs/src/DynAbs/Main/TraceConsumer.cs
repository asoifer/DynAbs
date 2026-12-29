using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DynAbs.Tracing;

namespace DynAbs
{
    public class TraceConsumer : ITraceConsumer
    {
        UserSliceConfiguration _configuration;
        ITraceReceiver _traceReceiver;
        TraceBufferedQueue buffer = new TraceBufferedQueue();
        // Events received by the current search, in order, that haven't been consumed
        readonly List<(Stmt Stmt, TraceInfo Info)> searched = new List<(Stmt, TraceInfo)>();
        Stack<Stmt> _past;
        int _totalTracedLines;
        public Stack<Stmt> Stack { get { return _past; } }
        public int TotalTracedLines { get { return _totalTracedLines; } }
        readonly Stack<Tuple<int, int>> _fileLines;

        public TraceConsumer(UserSliceConfiguration userSliceConfiguration, ITraceReceiver traceReceiver, List<Tuple<int, int>> fileLines)
        {
            _configuration = userSliceConfiguration;
            fileLines.Reverse();
            _fileLines = new Stack<Tuple<int, int>>(fileLines);
            _traceReceiver = traceReceiver;
            _totalTracedLines = 0;
            _past = new Stack<Stmt>();

            var task = Task.Run(() => { _traceReceiver.StartReceivingTrace(); });
            task.ContinueWith(c => Environment.FailFast("Task faulted", c.Exception),
                TaskContinuationOptions.OnlyOnFaulted |
                TaskContinuationOptions.ExecuteSynchronously);
        }

        public TraceConsumer(UserSliceConfiguration userSliceConfiguration, ITraceReceiver traceReceiver)
        {
            _configuration = userSliceConfiguration;
            _traceReceiver = traceReceiver;
            _totalTracedLines = 0;
            _past = new Stack<Stmt>();

            var task = Task.Run(() => { _traceReceiver.StartReceivingTrace(); });
            task.ContinueWith(c => Environment.FailFast("Task faulted", c.Exception),
                TaskContinuationOptions.OnlyOnFaulted |
                TaskContinuationOptions.ExecuteSynchronously);
        }

        /// <summary>
        /// True if there are statements that were received from the trace, but not consumed yet
        /// </summary>
        public bool HasBufferedStatements => buffer.Count > 0;

        public Stmt GetNextStatement(bool consume)
        {
            Stmt returnValue;
            if (buffer.Count > 0)
                returnValue = buffer.Dequeue();
            else
            {
                var info = _traceReceiver.Next();
                returnValue = GetStatement(info);
                if (!consume && info != null)
                    searched.Add((returnValue, info));
            }

            if (consume)
            {
                _totalTracedLines++;
                searched.Clear();
                //#if DEBUG
                _past.Push(returnValue);
                //#endif
            }

            return returnValue;
        }

        public void ReturnStatementsToBuffer(Queue<Stmt> stmts)
        {
            buffer.Enqueue(ReturnToReceiver(stmts));
        }

        /// <summary>
        /// Loops are only skipped when the buffer is empty, so the events that were just received go back to the receiver
        /// </summary>
        /// <returns>The statements that must go to the buffer</returns>
        Queue<Stmt> ReturnToReceiver(Queue<Stmt> stmts)
        {
            var returned = 0;
            if (buffer.Count == 0 && _traceReceiver is IRewindableTraceReceiver receiver)
            {
                var all = stmts.ToArray();
                while (returned < all.Length && returned < searched.Count && ReferenceEquals(all[^(returned + 1)], searched[^(returned + 1)].Stmt))
                    returned++;
                if (returned > 0)
                {
                    receiver.Return(searched.Skip(searched.Count - returned).Select(x => x.Info).ToList());
                    stmts = new Queue<Stmt>(all.Take(all.Length - returned));
                }
            }
            searched.Clear();
            return stmts;
        }

        public Stmt ObserveNextStatement()
        {
            Stmt returnValue;
            if (buffer.Count > 0)
                returnValue = buffer.Peek();
            else
            {
                var info = _traceReceiver.ObserveNext();
                if (info == null)
                    throw new SlicerException(Exceptions.ErrorMessages.TraceConsumer_WithoutNextStatement);
                returnValue = GetStatement(info);
            }
            return returnValue;
        }

        public bool HasNext()
        {
            TraceInfo info = _traceReceiver.ObserveNext();
            return (info != null) || (buffer.Count > 0);
        }
        
        public bool SliceCriteriaReached()
        {
            if (!HasNext())
                return false;

            var currentStatement = ObserveNextStatement();
            if (currentStatement != null &&
                _configuration.User.criteria.mode == UserConfiguration.Criteria.CriteriaMode.AtEndWithCriteria)
                return _fileLines.FirstOrDefault(x => currentStatement.FileId == x.Item1 && currentStatement.Line == x.Item2) != null;
            return (currentStatement != null && _fileLines != null && currentStatement.FileId == _fileLines.Peek().Item1 && currentStatement.Line == _fileLines.Peek().Item2);
        }

        public bool SliceCriteriaReached(Stmt stmt)
        {
            if (stmt != null &&
                _configuration.User.criteria.mode == UserConfiguration.Criteria.CriteriaMode.AtEndWithCriteria)
                return _fileLines.FirstOrDefault(x => stmt.FileId == x.Item1 && stmt.Line == x.Item2) != null;
            return (stmt != null && _fileLines != null && stmt.FileId == _fileLines.Peek().Item1 && stmt.Line == _fileLines.Peek().Item2);
        }

        /// <summary>
        /// Returns true if there are not any criterion
        /// </summary>
        public bool RemoveCriteria()
        {
            _fileLines.Pop();
            return _fileLines.Count == 0;
        }

        public ITraceReceiver TraceReceiver { get { return _traceReceiver; } }

        public void AppendToStack(Stmt stmt)
        {
            Stack.Push(stmt);
        }

        #region Loops
        public void EnterLoop(Stmt loop)
        {
            (_traceReceiver as LOTraceReceiver)?.EnterLoop(new TraceInfo()
            {
                FileId = loop.FileId,
                SpanStart = loop.SpanStart,
                SpanEnd = loop.SpanEnd,
                TraceType = loop.TraceType
            }, buffer.Count == 0);
        }

        public bool NextLoopIteration(bool converged)
        {
            return (_traceReceiver as LOTraceReceiver)?.NextLoopIteration(converged, buffer.Count == 0) == true;
        }

        public void ExitLoop()
        {
            (_traceReceiver as LOTraceReceiver)?.ExitLoop();
        }
        #endregion

        #region Utilities
        Stmt GetStatement(TraceInfo traceInfo)
        {
            if (traceInfo == null)
                return null;
            var ret = new Stmt() { FileId = traceInfo.FileId, SpanStart = traceInfo.SpanStart, SpanEnd = traceInfo.SpanEnd, Counter = traceInfo.Counter };
            ret.Line = -1;
            ret.TraceType = traceInfo.TraceType;
            return ret;
        }
        #endregion
    }
}
