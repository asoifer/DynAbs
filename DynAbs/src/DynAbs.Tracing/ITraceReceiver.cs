using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DynAbs.Tracing
{
    public interface ITraceReceiver
    {
        void StartReceivingTrace();
        bool TraceReceived(TraceInfo info);
        TraceInfo Next();
        TraceInfo ObserveNext();
        void StopReceiving();
    }

    public interface IRewindableTraceReceiver : ITraceReceiver
    {
        /// <summary>
        /// Gives back the last received events, that will be received again
        /// </summary>
        void Return(IReadOnlyCollection<TraceInfo> lastEvents);
    }
}
