using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    // Each track owns its drawing area, separate from native scrollbar windows.
    sealed class ScrollTrack : Control
    {
        readonly Control owner;
        readonly Action<int> move;
        readonly Action stop;
        readonly bool horizontal;
        int limit, page, position, grab;
        bool dragging, hover;

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

        internal ScrollTrack(Control owner, Action stop, Action<int> move, bool horizontal = false)
        {
            this.owner = owner;
            this.stop = stop;
            this.move = move;
            this.horizontal = horizontal;
            SetStyle(ControlStyles.Selectable,false);
            SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.ResizeRedraw |
                ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer,true);
            TabStop = false;
            AccessibleRole = AccessibleRole.ScrollBar;
            Margin = Padding.Empty;
        }

        internal int Value { get { return position; } }
        internal bool Horizontal { get { return horizontal; } }

        // Clip the system scrollbar outside the viewport. RichEdit can paint
        // its non-client buttons even when another control overlaps them.
        internal static Panel Frame(Control content,ScrollTrack track)
        {
            var frame = new Panel { Dock = DockStyle.Fill, Margin = content.Margin };
            var viewport = new Panel();
            content.Dock = DockStyle.None;
            viewport.Controls.Add(content);
            frame.Controls.Add(viewport);
            frame.Controls.Add(track);
            bool aligning = false;
            Action align = () => {
                if (aligning) return;
                aligning = true;
                try {
                    int width = Math.Max(0,frame.ClientSize.Width-SystemInformation.VerticalScrollBarWidth);
                    int height = frame.ClientSize.Height;
                    viewport.SetBounds(0,0,width,height);
                    // A RichEdit handle may be recreated during a DPI change.
                    // Its non-client width must never move the visible track.
                    int nativeWidth = content.Width-content.ClientSize.Width;
                    content.SetBounds(0,0,width+nativeWidth,height);
                    track.SetBounds(width,0,frame.ClientSize.Width-width,height);
                } finally { aligning = false; }
            };
            frame.DpiChangedAfterParent += (s,e) => align();
            frame.ClientSizeChanged += (s,e) => align();
            content.ClientSizeChanged += (s,e) => align();
            content.HandleCreated += (s,e) => align();
            align();
            return frame;
        }

        internal void SetRange(int value,int maximum,int visible)
        {
            maximum = Math.Max(0,maximum);
            value = Math.Max(0,Math.Min(maximum,value));
            visible = Math.Max(1,visible);
            if (position == value && limit == maximum && page == visible) return;
            position = value;
            limit = maximum;
            page = visible;
            if (limit == 0 && dragging) { dragging = false; Capture = false; }
            Invalidate();
        }

        int Length { get { return horizontal ? Width : Height; } }
        int Thickness { get { return horizontal ? Height : Width; } }
        int Inset { get { return Math.Min(Length/6,LogicalToDeviceUnits(3)); } }
        int TrackLength { get { return Length-2*Inset; } }
        int ThumbSize {
            get {
                int length = TrackLength;
                if (limit==0 || length<2) return length;
                int min = Math.Min(Thickness,length/2);
                return Math.Min(length-1,Math.Max(min,(int)Math.Round(length*(double)page/(page+limit))));
            }
        }
        internal Rectangle Thumb {
            get {
                if (limit==0 || Length<2 || Thickness==0) return Rectangle.Empty;
                int size=ThumbSize;
                int start=Inset+(int)Math.Round(position*(double)(TrackLength-size)/limit);
                return horizontal ? new Rectangle(start,0,size,Height) : new Rectangle(0,start,Width,size);
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(SystemColors.Control);
            var thumb = Thumb;
            if (thumb.IsEmpty) return;
            int width = Math.Min(Thickness,LogicalToDeviceUnits(3));
            int inset = (Thickness-width)/2;
            if (horizontal) { thumb.Y=inset; thumb.Height=width; }
            else { thumb.X=inset; thumb.Width=width; }
            e.Graphics.FillRectangle(hover || dragging ? SystemBrushes.ControlDarkDark : SystemBrushes.GrayText,thumb);
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover=true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover=false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || limit == 0) return;
            stop();
            int point=horizontal ? e.X : e.Y;
            var thumb=Thumb;
            int start=horizontal ? thumb.Left : thumb.Top;
            if (thumb.Contains(e.Location)) {
                grab=point-start;
                dragging=true;
                Capture=true;
                Invalidate();
            } else move(Math.Max(0,Math.Min(limit,position+(point<start ? -page : page))));
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            int travel=TrackLength-ThumbSize;
            if (travel<=0) return;
            int pixel=Math.Max(0,Math.Min(travel,(horizontal ? e.X : e.Y)-Inset-grab));
            int value=(int)Math.Round(pixel*(double)limit/travel);
            if (position!=value) move(value);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) Capture=false;
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && dragging) { dragging=false; Invalidate(); }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x20A && owner != null && owner.IsHandleCreated) {
                m.Result=SendMessage(owner.Handle,m.Msg,m.WParam,m.LParam);
                return;
            }
            base.WndProc(ref m);
        }
    }
}
