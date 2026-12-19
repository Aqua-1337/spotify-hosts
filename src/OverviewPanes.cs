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
            var bar = new Panel { Cursor = Cursors.HSplit, BackColor = Theme.Panel,
                AccessibleName = first ? "Высота таблицы серверов" : "Высота панели с записями hosts" };
            int offset = 0;
            bool dragging = false;
            bar.Paint += (s, e) => {
                int width = Math.Min(bar.Width, 5 * GripHeight);
                using (var brush = new SolidBrush(bar.BackColor == Theme.Panel ? Theme.Muted : Theme.Green))
                    e.Graphics.FillRectangle(brush, (bar.Width - width) / 2, (bar.Height - 2) / 2, width, Math.Max(2, DeviceDpi / 48));
            };
            bar.MouseEnter += (s, e) => bar.BackColor = Theme.Border;
            bar.MouseLeave += (s, e) => { if (!dragging) bar.BackColor = Theme.Panel; };
            bar.MouseDown += (s, e) => {
                if (e.Button != MouseButtons.Left) return;
                offset = e.Y; dragging = true; bar.Capture = true;
            };
            bar.MouseMove += (s, e) => {
                if (dragging) MoveDivider(first, bar.Top + e.Y - offset);
            };
            bar.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) bar.Capture = false; };
            bar.MouseCaptureChanged += (s, e) => {
                if (!dragging || bar.Capture) return;
                dragging = false; bar.BackColor = Theme.Panel;
                SaveSizes();
            };
            return bar;
        }

        int MinTable { get { return Math.Min(Available / 2, TableHeight); } }
        int MinText { get { return Math.Min(Available / 4, TextHeight); } }
        internal void SaveSizes() { save(topShare, bottomShare); }

        internal void MoveDivider(bool first, int y)
        {
            int space = Available;
            if (space < 4) return;
            int top = table.Height, bottom = hosts.Height;
            if (first) top = Math.Max(MinTable, Math.Min(y, space - bottom - MinText));
            else bottom = Math.Max(MinText, Math.Min(ClientSize.Height - y - GripHeight, space - top - MinText));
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
