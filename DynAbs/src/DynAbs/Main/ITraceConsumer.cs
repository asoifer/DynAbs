using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DynAbs.Tracing;

namespace DynAbs
{
    public interface ITraceConsumer
    {
        Stmt GetNextStatement(bool consume = true);
        void ReturnStatementsToBuffer(Queue<Stmt> stmts);
        Stmt ObserveNextStatement();
        bool HasNext();
        bool SliceCriteriaReached();
        bool SliceCriteriaReached(Stmt stmt);
        bool RemoveCriteria();
        void AppendToStack(Stmt stmt);

        void EnterLoop(Stmt loop);
        /// <summary>
        /// Starts a new iteration of the innermost loop. If the last one converged, it discards the following ones that are equal to it
        /// </summary>
        /// <returns>True if at least one iteration was discarded</returns>
        bool NextLoopIteration(bool converged);
        void ExitLoop();

        Stack<Stmt> Stack { get; }
        int TotalTracedLines { get; }

        ITraceReceiver TraceReceiver { get; }
    }
}
