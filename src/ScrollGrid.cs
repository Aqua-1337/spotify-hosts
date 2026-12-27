using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    class ScrollGrid : DataGridView
    {
        const int WM_SETREDRAW = 0x000B;
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr value, IntPtr unused);

        readonly WheelMotion motion;
        internal readonly ScrollTrack VerticalTrack, HorizontalTrack;
        Panel frame;
        bool arranging;
        int offset;
        bool moving, measuring;
        float[] wideWeights;
        int compactHeight;

        internal ScrollGrid()
        {
            DoubleBuffered = true;
            BorderStyle = BorderStyle.None;
            RowTemplate = new MovingRow();
            motion = new WheelMotion(this, MoveTo);
            // Keep native scrollbars out of the drawing path. WinForms may
            // repaint them independently while the mouse is over a child.
            ScrollBars = ScrollBars.None;
            VerticalTrack = new ScrollTrack(this,motion.Stop,MoveTo);
            HorizontalTrack = new ScrollTrack(this,Finish,x => {
                HorizontalScrollingOffset = x;
                SyncTracks();
            },true);
            SizeChanged += (s,e) => { Finish(); SyncTracks(); };
            VisibleChanged += (s,e) => { Finish(); SyncTracks(); };
            RowsRemoved += (s,e) => { Finish(); SyncTracks(); };
            RowsAdded += (s,e) => SyncTracks();
            RowHeightChanged += (s,e) => SyncTracks();
            ColumnHeadersHeightChanged += (s,e) => SyncTracks();
            ColumnWidthChanged += (s,e) => ArrangeTracks();
            Scroll += (s,e) => { if (!moving) { Finish(); SyncTracks(); } };
        }

        internal Control WithTracks()
        {
            frame = new Panel { Dock = DockStyle.Fill, Margin = Margin };
            Dock = DockStyle.None;
            frame.Controls.AddRange(new Control[] { this, VerticalTrack, HorizontalTrack });
            frame.ClientSizeChanged += (s,e) => ArrangeTracks();
            DpiChangedAfterParent += (s,e) => ArrangeTracks();
            ArrangeTracks();
            return frame;
        }

        int ContentWidth { get { return Columns.GetColumnsWidth(DataGridViewElementStates.Visible); } }
        int PageHeight { get { return Math.Max(1,ClientSize.Height-DataTop); } }
        int ScrollLimit { get { return Math.Max(0,Rows.GetRowsHeight(DataGridViewElementStates.Visible)-PageHeight); } }
        void ArrangeTracks()
        {
            if (arranging || frame == null || frame.IsDisposed || IsDisposed) return;
            arranging = true;
            try {
                int width = Math.Max(0,frame.ClientSize.Width-SystemInformation.VerticalScrollBarWidth);
                int height = frame.ClientSize.Height;
                // Fill columns adjust their widths when the viewport changes.
                if (Width != width) Width = width;
                int bottom = ContentWidth > width ? Math.Min(height,SystemInformation.HorizontalScrollBarHeight) : 0;
                SetBounds(0,0,width,height-bottom);
                VerticalTrack.SetBounds(width,0,frame.ClientSize.Width-width,height);
                HorizontalTrack.SetBounds(0,height-bottom,width,bottom);
                HorizontalTrack.Visible = bottom > 0;
            } finally { arranging = false; }
            SyncTracks();
        }
        void SyncTracks()
        {
            if (arranging || IsDisposed || Disposing || VerticalTrack == null) return;
            VerticalTrack.SetRange(VerticalScrollingOffset-offset,ScrollLimit,PageHeight);
            int frozen = Columns.GetColumnsWidth(DataGridViewElementStates.Visible | DataGridViewElementStates.Frozen);
            HorizontalTrack.SetRange(HorizontalScrollingOffset,ContentWidth-ClientSize.Width,ClientSize.Width-frozen);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (!IsHandleCreated || !ColumnHeadersVisible || measuring || Width == 0 || Columns.Count==0) return;
            int height = Width < 37*Font.Height ? Font.Height : 0;
            if (height == compactHeight) return;
            measuring = true;
            try {
                compactHeight = height;
                // Raising MinimumWidth in fill mode changes the other columns' weights.
                // Restore the user's proportions after leaving a narrow viewport.
                if (wideWeights == null)
                    wideWeights = Columns.Cast<DataGridViewColumn>().Select(c=>c.FillWeight).ToArray();
                foreach (DataGridViewColumn column in Columns) {
                    int minimum = height == 0 ? 5 : Math.Max(3*height,
                        TextRenderer.MeasureText(column.HeaderText,Font).Width + height);
                    if (column.MinimumWidth != minimum) column.MinimumWidth = minimum;
                }
                if (height == 0) {
                    for (int i=0; i<Math.Min(wideWeights.Length,Columns.Count); i++)
                        Columns[i].FillWeight = wideWeights[i];
                    wideWeights = null;
                }
            } finally { measuring = false; }
        }

        void Finish()
        {
            motion.Stop();
            if (offset == 0) return;
            offset = 0;
            SyncTracks();
            InvalidateRows();
        }
        void InvalidateRows()
        {
            int top = DataTop;
            if (ClientSize.Height > top)
                Invalidate(Rectangle.FromLTRB(0,top,ClientSize.Width,ClientSize.Height));
        }
        int DataTop { get { return ColumnHeadersVisible ? ColumnHeadersHeight : 0; } }
        protected override void OnCellValueChanged(DataGridViewCellEventArgs e)
        {
            base.OnCellValueChanged(e);
            // A live result can straddle two native cell rectangles, including
            // the sliver of the preceding row that the grid considers offscreen.
            if (offset != 0 && e.RowIndex >= 0) InvalidateRows();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            // WinForms may adjust the first row while refilling the grid.
            SyncTracks();
            // DataGridView selects rows to paint by their unshifted bounds.
            // A narrow dirty strip can also contain the previous row's tail.
            var clip = e.ClipRectangle;
            if (offset > 0 && clip.Top > DataTop) {
                int extra = Math.Min(offset,clip.Top - DataTop);
                clip.Y -= extra;
                clip.Height += extra;
                using (var expanded = new PaintEventArgs(e.Graphics,clip))
                    base.OnPaint(expanded);
            } else base.OnPaint(e);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            // Keep the row under the pointer when a click interrupts movement.
            int first = FirstDisplayedScrollingRowIndex;
            if (offset > 0 && first > 0 && HitTest(e.X,e.Y).Type == DataGridViewHitTestType.Cell) {
                int y = e.Y-GetRowDisplayRectangle(first,false).Top;
                if (y >= 0 && y % Rows[first].Height < offset)
                    FirstDisplayedScrollingRowIndex = first-1;
            }
            Finish();
            base.OnMouseDown(e);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            Finish();
            base.OnKeyDown(e);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int first = FirstDisplayedScrollingRowIndex;
            if (first < 0 || RowCount <= DisplayedRowCount(false) || (ModifierKeys & Keys.Shift) != 0) {
                base.OnMouseWheel(e); return;
            }
            if (IsCurrentCellInEditMode && !EndEdit()) return;
            int height = Rows[first].Height;
            int count = Math.Max(1,DisplayedRowCount(false));
            motion.Scroll(e,VerticalScrollingOffset-offset,ScrollLimit,height,count*height,height);
        }
        void MoveTo(int position)
        {
            int first = FirstDisplayedScrollingRowIndex;
            if (first < 0) return;
            int height = Rows[first].Height;
            int row = Math.Min(RowCount-1, (position+height-1)/height);
            moving = true;
            try {
                offset = Math.Max(0,row*height-position);
                if (row != first) {
                    // The native grid copies pixels by a whole row before WM_PAINT.
                    // Keep the last frame until the fractional position is ready.
                    IntPtr window = IsHandleCreated && Visible ? Handle : IntPtr.Zero;
                    if (window != IntPtr.Zero) SendMessage(window,WM_SETREDRAW,IntPtr.Zero,IntPtr.Zero);
                    try { FirstDisplayedScrollingRowIndex = row; }
                    finally {
                        if (window != IntPtr.Zero && IsHandleCreated && Handle == window)
                            SendMessage(window,WM_SETREDRAW,new IntPtr(1),IntPtr.Zero);
                    }
                }
                if (FirstDisplayedScrollingRowIndex != row) offset = 0;
                SyncTracks();
                InvalidateRows();
            } finally { moving = false; }
        }

        // The grid scrolls by whole rows. For the intermediate frames paint
        // the tail of the preceding row, leaving headers and scrollbars fixed.
        sealed class MovingRow : DataGridViewRow
        {
            protected override void Paint(Graphics g, Rectangle clip, Rectangle bounds, int index,
                DataGridViewElementStates state, bool first, bool last)
            {
                var grid = (ScrollGrid)DataGridView;
                if (grid.offset != 0) {
                    if (index == grid.FirstDisplayedScrollingRowIndex && index > 0) {
                        var previous = (MovingRow)grid.Rows[index-1];
                        // Only the strip below the header belongs to the preceding
                        // row. The rest of that row lies outside the data area.
                        var strip = Rectangle.Intersect(clip,new Rectangle(bounds.X,bounds.Y,bounds.Width,grid.offset));
                        if (!strip.IsEmpty) {
                            var edge = bounds;
                            edge.Y += grid.offset-edge.Height;
                            previous.PaintEdge(g,strip,edge,index-1);
                        }
                    }
                    bounds.Y += grid.offset;
                }
                base.Paint(g,clip,bounds,index,state,first,last);
            }
            void PaintEdge(Graphics g, Rectangle clip, Rectangle bounds, int index)
            {
                var saved = g.Save();
                try {
                    g.IntersectClip(clip);
                    base.Paint(g,clip,bounds,index,State,true,false);
                } finally { g.Restore(saved); }
            }
        }
    }

    sealed class DomainGrid : ScrollGrid
    {
        internal DomainGrid()
        {
            Dock = DockStyle.Fill;
            AccessibleName = "Домены Spotify";
            RowHeadersVisible = ColumnHeadersVisible = false;
            AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = AllowUserToResizeColumns = false;
            MultiSelect = false;
            ReadOnly = true;
            SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            CellBorderStyle = DataGridViewCellBorderStyle.None;
            BackgroundColor = DefaultCellStyle.BackColor = Theme.Background;
            DefaultCellStyle.ForeColor = DefaultCellStyle.SelectionForeColor = Theme.Text;
            DefaultCellStyle.SelectionBackColor = Color.FromArgb(40,64,55);
            Font = new Font("Consolas",10);
            Columns.Add(new DataGridViewCheckBoxColumn { Name="active",HeaderText="Проверять",Frozen=true });
            Columns.Add(new DataGridViewTextBoxColumn { Name="domain",HeaderText="Домен",
                SortMode=DataGridViewColumnSortMode.NotSortable,AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill });
            Margin = new Padding(0,0,0,Theme.Gap);
            FontChanged += (s,e) => { if (IsHandleCreated) MeasureRows(); };
            HandleCreated += (s,e) => MeasureRows();
        }
        internal IEnumerable<DataGridViewRow> Entries { get { return Rows.Cast<DataGridViewRow>(); } }
        internal static string NameOf(DataGridViewRow row) { return row == null ? null : (string)row.Cells[1].Value; }
        internal IEnumerable<string> Names { get { return Entries.Select(NameOf); } }
        internal string SelectedName { get { return NameOf(CurrentRow); } }
        internal IEnumerable<string> CheckedNames { get { return Entries.Where(r => (bool)r.Cells[0].Value).Select(NameOf); } }

        internal void MeasureRows()
        {
            int h = Font.Height + Math.Max(5,Font.Height/3);
            RowTemplate.Height = h;
            foreach (DataGridViewRow row in Rows) if (row.Height != h) row.Height = h;
            Columns[0].Width = h+4;
            string longest = Names.OrderByDescending(x=>x.Length).FirstOrDefault();
            if (longest != null) Columns[1].MinimumWidth = Math.Max(32,TextRenderer.MeasureText(longest,Font).Width+8);
        }
        internal void AddName(string name, bool active, bool select = false)
        {
            int index = Rows.Add(active,name);
            if (select) {
                MeasureRows();
                CurrentCell = Rows[index].Cells[1];
            }
        }
        internal void Toggle(int index)
        {
            var cell = Rows[index].Cells[0];
            cell.Value = !(bool)cell.Value;
        }
        protected override void OnCellMouseClick(DataGridViewCellMouseEventArgs e)
        {
            base.OnCellMouseClick(e);
            if (e.RowIndex >= 0 && e.Button == MouseButtons.Left) Toggle(e.RowIndex);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space && CurrentRow != null) {
                Toggle(CurrentRow.Index);
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            base.OnKeyDown(e);
        }
    }
}
