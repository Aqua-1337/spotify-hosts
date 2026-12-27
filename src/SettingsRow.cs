using System;
using System.Drawing;
using System.Windows.Forms;
using CheckBoxState = System.Windows.Forms.VisualStyles.CheckBoxState;

namespace SpotifyHostsTray
{
    sealed class AppCheckBox : CheckBox
    {
        const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        int CaptionOffset { get { return Font.Height + 2; } }
        public override Size GetPreferredSize(Size proposedSize)
        {
            int limit = MaximumSize.Width > 0 ? MaximumSize.Width : proposedSize.Width;
            int width = limit > 0 ? Math.Max(1,limit-CaptionOffset) : Int32.MaxValue;
            var extent = TextRenderer.MeasureText(Text,Font,new Size(width,Int32.MaxValue),Flags);
            return new Size(extent.Width+CaptionOffset,Math.Max(Font.Height,extent.Height)+2);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // ButtonBase is opaque. Paint the whole background before reusing
            // a buffer that may still contain another checkbox's caption.
            e.Graphics.Clear(BackColor);
            bool hover = ClientRectangle.Contains(PointToClient(MousePosition));
            var state = Checked
                ? (!Enabled ? CheckBoxState.CheckedDisabled : Capture ? CheckBoxState.CheckedPressed :
                   hover ? CheckBoxState.CheckedHot : CheckBoxState.CheckedNormal)
                : (!Enabled ? CheckBoxState.UncheckedDisabled : Capture ? CheckBoxState.UncheckedPressed :
                   hover ? CheckBoxState.UncheckedHot : CheckBoxState.UncheckedNormal);
            var size = CheckBoxRenderer.GetGlyphSize(e.Graphics, state);
            CheckBoxRenderer.DrawCheckBox(e.Graphics, new Point(0,Math.Max(0,(Font.Height-size.Height)/2)), state);
            var box = new Rectangle(CaptionOffset,0,Math.Max(0,Width-CaptionOffset),Height);
            TextRenderer.DrawText(e.Graphics,Text,Font,box,Enabled ? ForeColor : Theme.Muted,Flags);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics,box,ForeColor,BackColor);
        }
    }

    // The default disabled caption is almost black on dark WinForms buttons.
    sealed class AppButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled) { base.OnPaint(e); return; }
            e.Graphics.Clear(Theme.Panel);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Theme.Border, ButtonBorderStyle.Solid);
            var bounds = Rectangle.Inflate(ClientRectangle, -Padding.Left, -Padding.Top);
            TextRenderer.DrawText(e.Graphics, Text, Font, bounds, Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }

    sealed class SettingsRow : Panel
    {
        readonly Control caption, field;

        // Skip UpDownBase's value change. An unhandled wheel message bubbles
        // through the row to the same scrolling panel as the other settings.
        sealed class SettingsNumber : NumericUpDown
        {
            protected override void OnMouseWheel(MouseEventArgs e) { }
        }

        internal SettingsRow(string text, Control input) : this(Theme.Label(text,10,Theme.Text),input) { }
        internal SettingsRow(Control label, Control input)
        {
            SuspendLayout();
            caption = label; field = input;
            Margin = new Padding(0,0,0,Theme.Gap);
            caption.AutoSize = false;
            if (caption is Label) ((Label)caption).TextAlign = ContentAlignment.MiddleLeft;
            if (field is Button) {
                field.AutoSize = false;
                field.MinimumSize = new Size(Math.Max(205,field.MinimumSize.Width),36);
            }
            if (field is NumericUpDown) {
                var number = (NumericUpDown)field;
                number.AccessibleName = caption.Text;
                caption.Click += (s,e) => { number.Focus(); number.Select(0,number.Text.Length); };
            }
            Controls.AddRange(new[] { caption, field });
            caption.TextChanged += (s,e) => PerformLayout();
            field.TextChanged += (s,e) => PerformLayout();
            ResumeLayout(true);
        }

        internal static Label Section(string text, bool first = false)
        {
            return new AlignedLabel { AutoSize = true, Text = text, ForeColor = Theme.Green,
                Font = new Font("Segoe UI Semibold",11), Margin = new Padding(0,first ? 0 : 2*Theme.Gap,0,Theme.Gap) };
        }
        internal static NumericUpDown Number(int min, int max, int step)
        {
            return new SettingsNumber { Minimum = min, Maximum = max, Increment = step,
                Width = 76, TextAlign = HorizontalAlignment.Center, BackColor = Theme.Background,
                ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        }

        int Arrange(int width, bool move)
        {
            if (field == null || width < 2) return Font.Height;
            int gap = Math.Max(Theme.Gap,Font.Height/2);
            int fieldWidth = field.Width;
            if (field is Button)
                fieldWidth = Math.Max(field.MinimumSize.Width,field.GetPreferredSize(Size.Empty).Width);
            fieldWidth = Math.Min(fieldWidth,width);
            bool stacked = caption.Text.Length > 0 && field is Button && width-fieldWidth-gap < 10*Font.Height;
            int textWidth = stacked ? width : Math.Max(1,width-fieldWidth-gap);
            int captionHeight = caption.GetPreferredSize(new Size(textWidth,0)).Height;
            int fieldHeight = field.GetPreferredSize(new Size(fieldWidth,0)).Height;
            int height = stacked ? captionHeight+gap+fieldHeight : Math.Max(captionHeight,fieldHeight);
            if (move) {
                field.SetBounds(0,stacked ? 0 : (height-fieldHeight)/2,fieldWidth,fieldHeight);
                caption.SetBounds(stacked ? 0 : fieldWidth+gap,stacked ? fieldHeight+gap : (height-captionHeight)/2,textWidth,captionHeight);
            }
            return height;
        }
        public override Size GetPreferredSize(Size proposedSize)
        {
            int w = proposedSize.Width > 0 && proposedSize.Width < 100000 ? proposedSize.Width : Width;
            if (MaximumSize.Width > 0) w = MaximumSize.Width;
            return new Size(w, Arrange(w,false));
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int height = Arrange(ClientSize.Width,true);
            if (!AutoSize && height != Height) Height = height;
        }
    }
}
