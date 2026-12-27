using System;
using System.Drawing;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    // Measure the input and both actions against the same proposed width.
    // A flow panel would first wrap using the input width from the last frame.
    sealed class DomainEditorRow : Panel
    {
        readonly TextBox input;
        readonly Button add, remove;

        internal DomainEditorRow(TextBox input, Button add, Button remove)
        {
            SuspendLayout();
            this.input = input;
            this.add = add;
            this.remove = remove;
            Dock = DockStyle.Fill;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Margin = Padding.Empty;
            input.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            add.AutoSize = remove.AutoSize = false;
            Controls.AddRange(new Control[] {input,add,remove});
            ResumeLayout(true);
        }

        int Arrange(int width, bool apply)
        {
            int gap = input.Margin.Right;
            var a = add.PreferredSize;
            var b = remove.PreferredSize;
            int minimum = TextRenderer.MeasureText("example.spotify.com",input.Font).Width + input.Font.Height;
            int buttons = a.Width + gap + b.Width;
            int row = Math.Max(a.Height,b.Height);
            bool split = width < minimum + gap + buttons;
            bool stacked = width < buttons;
            int y = split ? input.Height+gap : 0;
            if (apply) {
                input.SetBounds(0,split ? 0 : (row-input.Height)/2,split ? width : width-buttons-gap,input.Height);
                int x = split ? 0 : width-buttons;
                add.SetBounds(x,y,a.Width,a.Height);
                remove.SetBounds(stacked ? 0 : x+a.Width+gap,stacked ? y+row+gap : y,b.Width,b.Height);
            }
            return y+row+gap+(stacked ? row+gap : 0);
        }
        public override Size GetPreferredSize(Size proposed)
        {
            int width = proposed.Width > 0 && proposed.Width < 100000 ? proposed.Width : Width;
            return new Size(width,Arrange(width,false));
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (input != null) Arrange(ClientSize.Width,true);
        }
    }
}
