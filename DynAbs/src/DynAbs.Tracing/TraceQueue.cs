using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using DynAbs.Tracing;

namespace DynAbs.Tracing
{
    class TraceQueue
    {
        Queue<TraceInfo> queue;
        // Only the consumer uses it, so it can read many events after taking the lock once
        Queue<TraceInfo> taken = new Queue<TraceInfo>();

        public bool IsAddingComplete { get; set; }

        public TraceQueue(Queue<TraceInfo> queue)
        {
            this.queue = queue ?? new Queue<TraceInfo>();
        }

        internal TraceInfo Take()
        {
            if (!FillTaken())
                return null;
            return taken.Dequeue() ?? throw new Exception("Info cannot be null");
        }

        internal void Add(TraceInfo trace)
        {
            lock (this)
            {
                queue.Enqueue(trace);
                if (queue.Count == 1)
                    Monitor.Pulse(this);
            }
        }

        internal TraceInfo Peek()
        {
            return FillTaken() ? taken.Peek() : null;
        }

        /// <summary>
        /// Waits for events if there are none left to consume. Returns false when the trace has ended.
        /// </summary>
        bool FillTaken()
        {
            if (taken.Count == 0)
            {
                lock (this)
                {
                    while (!IsAddingComplete && queue.Count == 0)
                        Monitor.Wait(this, 1000);
                    (queue, taken) = (taken, queue);
                }
            }
            return taken.Count > 0;
        }
    }
}
