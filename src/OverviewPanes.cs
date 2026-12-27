using System;
using System.Drawing;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    // The dividers move independently. Store the proportions of the two outer
    // panes in thousandths, so a change in window size or DPI preserves them.
    sealed class OverviewPanes : Panel
    {
        readonly Control table, details, hosts;
        readonly Panel upper, lower;
        readonly Action<int, int> save;
        DividerPreview preview;
        Panel dragged;
        int grabOffset;
        int topShare, bottomShare;
        int Available { get { return Math.Max(0, ClientSize.Height - 2 * GripHeight); } }
        int GripHeight { get { return Math.Max(8, (Font.Height + 1) / 2); } }
        int TableHeight { get { return Font.Height * 4; } }
        int TextHeight { get { return details.Font.Height * 2 + 6; } }
        internal int MinimumContentHeight { get { return TableHeight + 2 * (TextHeight + GripHeight); } }

        internal OverviewPanes(Control table, Control details, Control hosts, Settings settings, Action<int, int> save)
        {
            SuspendLayout();
            this.table = table; this.details = details; this.hosts = hosts; this.save = save;
            topShare = settings.OverviewTop; bottomShare = settings.OverviewBottom;
            upper = Divider(true); lower = Divider(false);
            table.Dock = details.Dock = hosts.Dock = DockStyle.None;
            Controls.AddRange(new Control[] { table, upper, details, lower, hosts });
            Dock = DockStyle.Fill;
            ResumeLayout(true);
        }

        Panel Divider(bool first)
        {
            var bar = new Panel { Cursor = Cursors.SizeNS, BackColor = Theme.Panel,
                AccessibleName = first ? "Высота таблицы серверов" : "Высота панели с записями hosts" };
            bar.Paint += (s, e) => {
                int width = Math.Min(bar.Width, 5 * GripHeight);
                using (var brush = new SolidBrush(bar.BackColor == Theme.Panel ? Theme.Muted : Theme.Green))
                    e.Graphics.FillRectangle(brush, (bar.Width - width) / 2, (bar.Height - 2) / 2, width, Math.Max(2, DeviceDpi / 48));
            };
            bar.MouseEnter += (s, e) => bar.BackColor = Theme.Border;
            bar.MouseLeave += (s, e) => { if (dragged != bar) bar.BackColor = Theme.Panel; };
            bar.MouseDown += (s, e) => {
                if (e.Button != MouseButtons.Left) return;
                grabOffset = e.Y;
                dragged = bar;
                bar.Capture = true;
            };
            bar.MouseMove += (s, e) => {
                if (dragged == bar) PreviewDivider(first,bar.Top + e.Y - grabOffset);
            };
            bar.MouseUp += (s, e) => {
                if (dragged == bar && e.Button == MouseButtons.Left) EndDrag(true);
            };
            bar.MouseCaptureChanged += (s, e) => {
                if (dragged == bar && !bar.Capture) EndDrag(false);
            };
            return bar;
        }

        // Keep one frame of the panes while dragging. Moving the actual child
        // windows on every mouse message leaves strips of the old divider behind.
        sealed class DividerPreview : Control
        {
            readonly Bitmap frame;
            readonly int grip, thickness;
            internal int Position { get; private set; }

            internal DividerPreview(OverviewPanes panes, int position)
            {
                SetStyle(ControlStyles.Opaque | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint, true);
                Cursor = Cursors.SizeNS;
                TabStop = false;
                Bounds = panes.ClientRectangle;
                grip = panes.GripHeight;
                thickness = Math.Max(2,panes.DeviceDpi / 48);
                Position = position;
                frame = new Bitmap(Width, Height);
                panes.DrawToBitmap(frame,ClientRectangle);
            }

            Rectangle Line { get { return new Rectangle(0, Position + (grip-thickness)/2, Width, thickness); } }
            internal void MoveLine(int position)
            {
                if (position == Position) return;
                Invalidate(Line);
                Position = position;
                Invalidate(Line);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var clip = e.ClipRectangle;
                e.Graphics.DrawImage(frame,clip,clip,GraphicsUnit.Pixel);
                using (var brush = new SolidBrush(Theme.Green)) e.Graphics.FillRectangle(brush,Line);
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing && frame != null) frame.Dispose();
                base.Dispose(disposing);
            }
        }

        void PreviewDivider(bool first, int y)
        {
            if (Available < 4 || ClientSize.Width < 1) return;
            int position = ClampDivider(first,y);
            if (preview != null) { preview.MoveLine(position); return; }
            if (position == dragged.Top) return;
            preview = new DividerPreview(this,position);
            Controls.Add(preview);
            preview.BringToFront();
        }

        void EndDrag(bool commit)
        {
            var bar = dragged;
            if (bar == null) return;
            dragged = null;
            bar.Capture = false;
            bar.BackColor = Theme.Panel;
            if (preview == null) return;
            using (var layer = preview) {
                preview = null;
                if (commit && layer.Position != bar.Top) {
                    MoveDivider(bar == upper,layer.Position);
                    SaveSizes();
                }
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            EndDrag(false);
            base.OnSizeChanged(e);
        }

        int MinTable { get { return Math.Min(Available / 2, TableHeight); } }
        int MinText { get { return Math.Min(Available / 4, TextHeight); } }
        internal void SaveSizes() { save(topShare, bottomShare); }

        int ClampDivider(bool first,int y)
        {
            return first ? Math.Max(MinTable,Math.Min(y,Available - hosts.Height - MinText))
                : Math.Min(ClientSize.Height - GripHeight - MinText,Math.Max(y,table.Height + GripHeight + MinText));
        }

        internal void MoveDivider(bool first, int y)
        {
            int space = Available;
            if (space < 4) return;
            int top = table.Height, bottom = hosts.Height;
            if (first) top = ClampDivider(true,y);
            else bottom = ClientSize.Height - ClampDivider(false,y) - GripHeight;
            topShare = (top * 1000 + space / 2) / space;
            bottomShare = (bottom * 1000 + space / 2) / space;
            PerformLayout();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (lower == null) return;
            int space = Available, bar = GripHeight, width = ClientSize.Width;
            int top = Math.Max(MinTable, Math.Min(space - 2 * MinText, (space * topShare + 500) / 1000));
            int bottom = Math.Max(MinText, Math.Min(space - top - MinText, (space * bottomShare + 500) / 1000));
            int middle = space - top - bottom;
            table.SetBounds(0, 0, width, top);
            upper.SetBounds(0, top, width, bar);
            details.SetBounds(0, top + bar, width, middle);
            lower.SetBounds(0, top + bar + middle, width, bar);
            hosts.SetBounds(0, top + 2 * bar + middle, width, bottom);
        }
    }
}
