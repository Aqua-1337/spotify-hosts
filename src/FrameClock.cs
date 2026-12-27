using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace SpotifyHostsTray
{
    // One outstanding wakeup, and only for the duration of a scroll gesture.
    sealed class FrameClock : IDisposable
    {
        // Offsets in the fixed-size Windows DEVMODEW structure.
        [StructLayout(LayoutKind.Explicit, Size=220)]
        struct DisplayMode
        {
            [FieldOffset(68)] public ushort Size;
            [FieldOffset(184)] public uint Frequency;
        }
        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string device, int mode, ref DisplayMode settings);

        internal static int RefreshRate(Control window)
        {
            var settings = new DisplayMode { Size = (ushort)Marshal.SizeOf(typeof(DisplayMode)) };
            string device = Screen.FromControl(window).DeviceName;
            if (EnumDisplaySettings(device,-1,ref settings) && settings.Frequency > 1 && settings.Frequency <= 1000)
                return (int)settings.Frequency;
            return 60;
        }

        sealed class Alarm : WaitHandle
        {
            const uint HighResolution = 2, ModifyAndSynchronize = 0x100002;
            [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
            static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr security, string name, uint flags, uint access);
            [DllImport("kernel32.dll")]
            static extern bool SetWaitableTimer(SafeWaitHandle handle, ref long due, int period, IntPtr callback,
                IntPtr state, bool resume);

            internal Alarm() { SafeWaitHandle = CreateWaitableTimerEx(IntPtr.Zero,null,HighResolution,ModifyAndSynchronize); }
            internal bool Schedule(double delay)
            {
                long due = -Math.Max(1L,(long)(delay*10000)); // relative deadline in 100 ns units
                return SetWaitableTimer(SafeWaitHandle,ref due,0,IntPtr.Zero,IntPtr.Zero,false);
            }
        }

        readonly Control owner;
        readonly Action<double> advance;
        readonly double interval;
        readonly Stopwatch watch = new Stopwatch();
        Alarm alarm;
        RegisteredWaitHandle registration;
        System.Windows.Forms.Timer fallback;
        volatile bool disposed;

        internal FrameClock(Control owner, int rate, Action<double> advance)
        {
            this.owner = owner;
            this.advance = advance;
            interval = 1000.0/rate;
            alarm = new Alarm();
            if (!alarm.SafeWaitHandle.IsInvalid)
                registration = ThreadPool.RegisterWaitForSingleObject(alarm,QueueFrame,null,Timeout.Infinite,false);
            watch.Start();
            Schedule();
        }
        void Schedule()
        {
            // Skip missed deadlines rather than queueing work behind a busy UI.
            double delay = interval - watch.Elapsed.TotalMilliseconds % interval;
            if (registration != null && alarm.Schedule(delay)) return;
            // Older Windows builds may not support high-resolution waitable timers.
            ReleaseAlarm();
            fallback = new System.Windows.Forms.Timer { Interval = Math.Max(15,(int)Math.Round(interval)) };
            fallback.Tick += (s,e) => Frame();
            fallback.Start();
        }
        void QueueFrame(object state, bool timedOut)
        {
            if (disposed) return;
            try { owner.BeginInvoke((Action)Frame); }
            catch (InvalidOperationException) { /* The window handle was destroyed. */ }
        }
        void Frame()
        {
            if (disposed) return;
            advance(watch.Elapsed.TotalMilliseconds);
            if (!disposed && alarm != null) Schedule();
        }
        void ReleaseAlarm()
        {
            if (registration != null) { registration.Unregister(null); registration = null; }
            if (alarm != null) { alarm.Dispose(); alarm = null; }
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ReleaseAlarm();
            if (fallback != null) fallback.Dispose();
        }
    }
}
