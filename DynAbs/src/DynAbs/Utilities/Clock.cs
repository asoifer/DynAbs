using System;

namespace DynAbs
{
    /// <summary>
    /// Clock for the solvers' internal timers. Reading the time is expensive for operations that run millions of times,
    /// so it returns a fixed value unless someone is going to use the timers.
    /// </summary>
    static class Clock
    {
        public static bool Enabled { get; set; } = Globals.TimeMeasurement;

        public static DateTime Now => Enabled ? DateTime.Now : default;
    }
}
