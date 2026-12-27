using System;
using System.Drawing;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    // Keep TabControl's page selection, keyboard navigation and focus handling.
    // The native tabs grow when selected, so draw a separate, fixed-size strip.
    sealed class PageDeck : TabControl
    {
        public override Rectangle DisplayRectangle { get { return ClientRectangle; } }

        internal Control CreateStrip()
        {
            var bar = new FlowLayoutPanel {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.Background, Margin = System.Windows.Forms.Padding.Empty, WrapContents = true
            };
            foreach (TabPage page in TabPages) {
                var button = new PageButton { Text = page.Text, Checked = page == (SelectedTab ?? TabPages[0]) };
                button.CheckedChanged += (s,e) => { if (button.Checked) SelectedTab = page; };
                SelectedIndexChanged += (s,e) => button.Checked = page == SelectedTab;
                bar.Controls.Add(button);
            }
            return bar;
        }

        sealed class PageButton : RadioButton
        {
            int labelWidth;
            public PageButton()
            {
                AccessibleRole = AccessibleRole.PageTab;
                Appearance = Appearance.Button;
                AutoSize = true;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                TextAlign = ContentAlignment.MiddleCenter;
                Padding = Padding.Empty;
                Margin = Padding.Empty;
                BackColor = Theme.Background;
                FlatAppearance.CheckedBackColor = Theme.Panel;
                FlatAppearance.MouseOverBackColor = Theme.Panel;
                FlatAppearance.MouseDownBackColor = Theme.Border;
            }
            public override Size GetPreferredSize(Size proposedSize)
            {
                bool compact = Parent != null && Parent.ClientSize.Width < Font.Height*31;
                if (labelWidth == 0)
                    labelWidth = TextRenderer.MeasureText(Text,Font,Size.Empty,
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                return new Size(labelWidth+(compact ? Font.Height/4 : Font.Height*2),
                    compact ? Font.Height*3/2 : Font.Height*2+2);
            }
            protected override void OnFontChanged(EventArgs e) { labelWidth=0; base.OnFontChanged(e); }
            protected override void OnTextChanged(EventArgs e) { labelWidth=0; base.OnTextChanged(e); }
            protected override void OnDpiChangedAfterParent(EventArgs e) { labelWidth=0; base.OnDpiChangedAfterParent(e); }

            protected override void OnCheckedChanged(EventArgs e)
            {
                ForeColor = Checked ? Theme.Green : Theme.Text;
                base.OnCheckedChanged(e);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (!Checked) return;
                int h = Math.Max(2, Font.Height/8);
                using (var brush = new SolidBrush(Theme.Green))
                    e.Graphics.FillRectangle(brush,0,Height-h,Width,h);
            }
        }
    }

    // Standard Label inserts a font-dependent margin even with zero padding.
    sealed class AlignedLabel : Label
    {
        const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
        char initial;
        int bearing;
        Size natural;
        public override Size GetPreferredSize(Size proposedSize)
        {
            int width = proposedSize.Width > 0 ? proposedSize.Width : Int32.MaxValue;
            if (MaximumSize.Width > 0) width = Math.Min(width,MaximumSize.Width);
            if (Text.Length == 0) return new Size(0,Font.Height);
            if (natural.IsEmpty) natural = TextRenderer.MeasureText(Text,Font,new Size(Int32.MaxValue,Int32.MaxValue),Flags);
            return width >= natural.Width ? natural : TextRenderer.MeasureText(Text,Font,new Size(width,Int32.MaxValue),Flags);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            natural = Size.Empty;
            base.OnTextChanged(e);
        }
        protected override void OnFontChanged(EventArgs e)
        {
            natural = Size.Empty;
            initial = '\0';
            base.OnFontChanged(e);
        }
        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            natural = Size.Empty;
            initial = '\0';
            base.OnDpiChangedAfterParent(e);
        }

        // Even with padding disabled the first letter has a side bearing.
        // Measure that single glyph once per font/initial, using the same renderer.
        int Bearing(char letter)
        {
            if (initial == letter) return bearing;
            initial = letter;
            bearing = 0;
            using (var glyph = new Bitmap(Font.Height,Font.Height+2))
            using (var g = Graphics.FromImage(glyph)) {
                g.Clear(Color.Black);
                TextRenderer.DrawText(g,letter.ToString(),Font,Point.Empty,Color.White,Flags);
                for (int x=0; x<glyph.Width/2; x++)
                    for (int y=0; y<glyph.Height; y++)
                        if (glyph.GetPixel(x,y).G >= 64) return bearing = x;
            }
            return bearing;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Text.Length == 0) return;
            var box = ClientRectangle;
            // Leave room for all letters at the start of wrapped lines.
            if (box.Height < Font.Height*2 && Text.IndexOf('\n') < 0) {
                int inset = Bearing(Text[0]);
                box.X -= inset; box.Width += inset;
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, box, ForeColor, Flags);
        }
    }
}
