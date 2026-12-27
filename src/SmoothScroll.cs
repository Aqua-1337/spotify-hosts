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
            if (window == null || !window.ContainsFocus || window.WindowState == FormWindowState.Minimized) {
                Complete();
                return;
            }
            window.Deactivate += Deactivated;
            window.Resize += Resized;
            clock = new FrameClock(owner,FrameClock.RefreshRate(window),Advance);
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

    sealed class ScrollPage : TabPage
    {
        readonly WheelMotion motion;
        internal ScrollPage(string title) : base(title)
        {
            motion = new WheelMotion(this, y => VerticalScroll.Value = Math.Max(0,Math.Min(y,VerticalScroll.Maximum)));
        }
        protected override void OnScroll(ScrollEventArgs e)
        {
            motion.Stop();
            base.OnScroll(e);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (VerticalScroll.Visible && motion.Scroll(e,-AutoScrollPosition.Y,
                VerticalScroll.Maximum-VerticalScroll.LargeChange+1,Font.Height,ClientSize.Height)) return;
            base.OnMouseWheel(e);
        }
    }

    // RichEdit exposes a pixel position, including for wrapped lines.
    class ScrollText : RichTextBox
    {
        const int GetPosition = 0x400+221, SetPosition = 0x400+222;
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr unused, ref Point position);
        [DllImport("user32.dll")] static extern bool GetScrollRange(IntPtr window, int bar, out int min, out int max);
        readonly WheelMotion motion;

        internal ScrollText()
        {
            Multiline = true; ScrollBars = RichTextBoxScrollBars.ForcedVertical;
            Font = new Font("Consolas",10); BorderStyle = BorderStyle.FixedSingle;
            BackColor = Theme.Background; ForeColor = Theme.Text;
            DetectUrls = false; Dock = DockStyle.Fill; Margin = Padding.Empty;
            motion = new WheelMotion(this,y => {
                var point = new Point(0,y);
                SendMessage(Handle,SetPosition,IntPtr.Zero,ref point);
            });
            TextChanged += (s,e) => motion.Stop();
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
                int min,max;
                var wheel = new MouseEventArgs(MouseButtons.None,0,0,0,(short)(m.WParam.ToInt64() >> 16));
                if (GetScrollRange(Handle,1,out min,out max) &&
                    motion.Scroll(wheel,ScrollY,max-min+1-ClientSize.Height,Font.Height,ClientSize.Height)) return;
            }
            base.WndProc(ref m);
        }
    }
}
