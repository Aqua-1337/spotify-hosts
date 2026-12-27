using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    // One short movement per gesture. Consecutive wheel events update the same
    // destination, so a fast wheel never leaves a queue of animations behind.
    sealed class WheelMotion
    {
        readonly Control owner;
        FrameClock clock;
        Form window;
        bool active;
        readonly Action<int> move;
        int origin, target, previous;
        double lastFrame, originTime;
        int duration;
        double remainder;

        internal WheelMotion(Control owner, Action<int> scroll)
        {
            this.owner = owner;
            move = scroll;
            owner.VisibleChanged += (s,e) => Stop();
            owner.SizeChanged += (s,e) => Stop();
            owner.MouseDown += (s,e) => Stop();
            owner.KeyDown += (s,e) => Stop();
            owner.HandleDestroyed += (s,e) => Stop();
            owner.Disposed += (s,e) => Stop();
        }

        void Start()
        {
            active = true;
            lastFrame = 0;
            if (!owner.Visible || !owner.IsHandleCreated) return;
            window = owner.FindForm();
            if (window == null || window.WindowState == FormWindowState.Minimized) {
                Complete();
                return;
            }
            window.Deactivate += Deactivated;
            window.Resize += Resized;
            // Windows can deliver wheel input to a background window. Requesting
            // activation for that input can flash the taskbar button.
            int rate = FrameClock.RefreshRate(window);
            clock = new FrameClock(owner,window.ContainsFocus ? rate : Math.Min(rate,60),Advance);
        }
        void Deactivated(object sender, EventArgs e) { Complete(); }
        void Resized(object sender, EventArgs e)
        {
            if (window != null && window.WindowState == FormWindowState.Minimized) Complete();
        }
        void Complete()
        {
            Stop();
            if (previous != target) move(target);
        }
        internal void Stop()
        {
            active = false;
            if (clock != null) { clock.Dispose(); clock = null; }
            if (window != null) {
                window.Deactivate -= Deactivated;
                window.Resize -= Resized;
                window = null;
            }
            remainder = 0;
        }
        internal bool Scroll(MouseEventArgs e, int position, int maximum, int line, int page, int step = 1)
        {
            int lines = SystemInformation.MouseWheelScrollLines;
            if (maximum <= 0 || lines == 0 || e.Delta == 0) return false;
            if ((position <= 0 && e.Delta > 0) || (position >= maximum && e.Delta < 0)) {
                Stop();
                return false;
            }
            int distance = lines < 0 ? page : Math.Min(page, lines*line);
            double delta = -e.Delta / 120.0 * Math.Max(step,distance);
            bool running = active;
            bool reverse = running && (target-position)*delta < 0;
            if (delta*remainder < 0) remainder = 0;
            delta += remainder;
            int change = (int)(delta/step)*step;
            remainder = delta-change;
            if (change != 0) {
                if (!running || position != previous || reverse) target = (position+step/2)/step*step;
                int next = Math.Max(0,Math.Min(maximum,target+change));
                if (next != target || !running) {
                    target = next;
                    origin = previous = position;
                    // Events can arrive in batches just before a frame. Keep one
                    // clock for the gesture and retarget from the last painted frame.
                    originTime = running ? lastFrame : 0;
                    duration = running ? 100 : 150;
                    if (!running) Start();
                }
            }
            var wheel = e as HandledMouseEventArgs;
            if (wheel != null) wheel.Handled = true;
            return true;
        }
        internal void Advance(double elapsed)
        {
            if (!active) return;
            lastFrame = elapsed;
            double left = Math.Max(0,1-(elapsed-originTime)/(double)duration);
            int next = target + (int)Math.Round((origin-target)*left*left);
            if (next == target) Stop();
            if (previous == next) return;
            previous = next;
            move(next);
        }
    }

    // RichEdit exposes a pixel position, including for wrapped lines.
    class ScrollText : RichTextBox
    {
        const int GetPosition = 0x400+221, SetPosition = 0x400+222;
        const int SetMargins = 0x00D3, BothMargins = 3;
        const int VerticalBar = -5, Unavailable = 1;
        [StructLayout(LayoutKind.Sequential)]
        struct BarInfo
        {
            public int Size, Left, Top, Right, Bottom, Button, ThumbTop, ThumbBottom, Reserved;
            public int State, Up, Above, Thumb, Below, Down;
        }
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr unused, ref Point position);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr flags, IntPtr value);
        [DllImport("user32.dll")] static extern bool GetScrollBarInfo(IntPtr window,int id,ref BarInfo info);
        [DllImport("user32.dll")] static extern bool GetScrollRange(IntPtr window, int bar, out int min, out int max);
        readonly WheelMotion motion;
        readonly ScrollTrack track;

        internal ScrollText()
        {
            Multiline = true; ScrollBars = RichTextBoxScrollBars.ForcedVertical;
            Font = new Font("Consolas",10); BorderStyle = BorderStyle.None;
            BackColor = Theme.Background; ForeColor = Theme.Text;
            DetectUrls = false; Dock = DockStyle.Fill; Margin = Padding.Empty;
            motion = new WheelMotion(this,ScrollTo);
            track = new ScrollTrack(this,motion.Stop,ScrollTo);
            TextChanged += (s,e) => { motion.Stop(); SyncTrack(); };
            VScroll += (s,e) => SyncTrack();
            ClientSizeChanged += (s,e) => SyncTrack();
            HandleCreated += (s,e) => SetTextMargins();
            DpiChangedAfterParent += (s,e) => SetTextMargins();
            FontChanged += (s,e) => SetTextMargins();
        }
        internal Control WithTrack() { return ScrollTrack.Frame(this,track); }
        void ScrollTo(int y)
        {
            var point = new Point(0,y);
            SendMessage(Handle,SetPosition,IntPtr.Zero,ref point);
            SyncTrack();
        }
        int ScrollLimit()
        {
            int min,max;
            if (!GetScrollRange(Handle,1,out min,out max)) return 0;
            int limit=max-min+1-ClientSize.Height;
            if (limit<=0) return 0;
            // RichEdit keeps its last range when a shorter text disables scrolling.
            var info = new BarInfo { Size=Marshal.SizeOf(typeof(BarInfo)) };
            return GetScrollBarInfo(Handle,VerticalBar,ref info) && (info.State & Unavailable)!=0 ? 0 : limit;
        }
        void SyncTrack()
        {
            if (IsHandleCreated && track!=null)
                track.SetRange(ScrollY,ScrollLimit(),ClientSize.Height);
        }
        void SetTextMargins()
        {
            // RichEdit draws its scrollbar inside the border. Pad the text only
            // so the scrollbar and its hit area line up with the grids.
            if (!IsHandleCreated) return;
            int inset = LogicalToDeviceUnits(6);
            SendMessage(Handle,SetMargins,new IntPtr(BothMargins),new IntPtr(inset | (inset << 16)));
            SyncTrack();
        }
        internal int ScrollY {
            get {
                var position = Point.Empty;
                SendMessage(Handle,GetPosition,IntPtr.Zero,ref position);
                return position.Y;
            }
        }
        internal void ShowText(string value)
        {
            string normalized = value.Replace("\r\n","\n");
            if (Text != normalized) Text = normalized;
        }
        protected override void WndProc(ref Message m)
        {
            if (motion != null && m.Msg == 0x115) motion.Stop(); // WM_VSCROLL
            if (motion != null && m.Msg == 0x20A) {
                var wheel = new MouseEventArgs(MouseButtons.None,0,0,0,(short)(m.WParam.ToInt64() >> 16));
                if (motion.Scroll(wheel,ScrollY,ScrollLimit(),Font.Height,ClientSize.Height)) return;
            }
            base.WndProc(ref m);
            if (m.Msg==0x115 || m.Msg==0xB6 || m.Msg==0x000C) SyncTrack();
        }
    }
}
