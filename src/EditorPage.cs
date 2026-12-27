using System;
using System.Drawing;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    // The scrollbar runs beside both the editor and its fixed action bar.
    sealed class EditorPage : Panel
    {
        readonly Control body;
        readonly Panel viewport;
        readonly VScrollBar bar;
        readonly WheelMotion motion;
        readonly FlowLayoutPanel footer;
        readonly Control[] actions;
        readonly Button stop;
        readonly Label notice;
        bool canStop;
        bool arranging;

        internal EditorPage(TabPage page, Control editor, Action cancel, params Control[] actions)
        {
            SuspendLayout();
            this.actions = actions;
            page.AutoScroll = false;
            Dock = DockStyle.Fill;
            body = editor;
            body.Dock = DockStyle.None;
            viewport = new Panel { Dock = DockStyle.Fill };
            viewport.Controls.Add(body);
            footer = new FlowLayoutPanel {
                Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(Theme.Inset,14,0,6), WrapContents = true
            };
            footer.Paint += (s,e) => {
                using (var border = new Pen(Theme.Border)) e.Graphics.DrawLine(border,0,0,footer.Width,0);
            };
            foreach (var action in actions) {
                if (action is Label) action.Anchor = AnchorStyles.Left;
                if (action is Button) ((Button)action).AutoSizeMode = AutoSizeMode.GrowAndShrink;
                footer.Controls.Add(action);
            }
            stop = Theme.Button("Остановить проверку",true);
            stop.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            stop.Visible = false;
            stop.Enabled = false;
            stop.Click += (s,e) => cancel();
            notice = Theme.Label("",9,Theme.Muted);
            notice.Anchor = AnchorStyles.Left;
            notice.Visible = false;
            footer.Controls.AddRange(new Control[]{stop,notice});
            string save = actions[0].Text, reset = actions[1].Text;
            int lastWidth = 0, lastHeight = 0;
            Action fitActions = () => {
                var window = FindForm();
                int dpi = window == null ? DeviceDpi : window.DeviceDpi;
                bool compact = footer.ClientSize.Width < 465*dpi/96;
                int width = (compact ? 128 : 205)*dpi/96, height = 36*dpi/96;
                if (width != lastWidth || height != lastHeight) {
                    lastWidth = width; lastHeight = height;
                    actions[0].Text = compact ? "Сохранить" : save;
                    actions[1].Text = compact ? "Сбросить" : reset;
                    stop.Text = compact ? "Остановить" : "Остановить проверку";
                    actions[0].MinimumSize = actions[1].MinimumSize = stop.MinimumSize = new Size(width,height);
                }
                FitNotice();
            };
            footer.SizeChanged += (s,e) => fitActions();
            footer.FontChanged += (s,e) => fitActions();
            DpiChangedAfterParent += (s,e) => fitActions();
            bar = new VScrollBar { Dock = DockStyle.Right, TabStop = false, SmallChange = Font.Height };
            motion = new WheelMotion(this, ScrollTo);
            bar.Scroll += (s,e) => motion.Stop();
            bar.ValueChanged += (s,e) => body.Top = -bar.Value;
            Controls.Add(viewport);
            Controls.Add(footer);
            Controls.Add(bar);
            viewport.SizeChanged += (s,e) => Arrange();
            body.Layout += (s,e) => Arrange();
            body.MouseWheel += (s,e) => ScrollWheel(e);
            foreach (Control child in body.Controls)
                child.Enter += (s,e) => Reveal(child);
            page.Controls.Add(this);
            ResumeLayout(true);
        }

        void FitNotice()
        {
            int width = footer.ClientSize.Width - footer.Padding.Horizontal - footer.Padding.Left;
            if (canStop) width -= stop.PreferredSize.Width + stop.Margin.Horizontal;
            notice.MaximumSize = new Size(Math.Max(1,width),0);
        }

        internal void ShowActivity(string message, bool cancellable)
        {
            if (message == notice.Text && canStop == cancellable) return;
            footer.SuspendLayout();
            try {
                canStop = cancellable;
                foreach (var action in actions) action.Visible = message.Length == 0;
                stop.Visible = stop.Enabled = canStop;
                notice.Text = message;
                notice.Visible = message.Length > 0;
                FitNotice();
            } finally { footer.ResumeLayout(true); }
        }

        internal int Limit { get { return Math.Max(0,body.Height-viewport.ClientSize.Height); } }
        internal void ScrollTo(int y)
        {
            bar.Value = Math.Max(0,Math.Min(Limit,y));
            body.Top = -bar.Value;
        }
        internal void Reveal(Control child)
        {
            motion.Stop();
            if (child.Top < bar.Value) ScrollTo(child.Top);
            else if (child.Bottom > bar.Value+viewport.Height) ScrollTo(child.Bottom-viewport.Height);
        }
        void ScrollWheel(MouseEventArgs e)
        {
            motion.Scroll(e,bar.Value,Limit,Font.Height,viewport.Height);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (motion != null) ScrollWheel(e);
        }
        void Arrange()
        {
            if (arranging || viewport.Width < 1 || viewport.Height < 1) return;
            arranging = true;
            try {
                int width = viewport.ClientSize.Width;
                SizeBody(width);
                bar.Visible = Limit > 0;
                // Showing or hiding the scrollbar can change the space for wrapped captions.
                if (width != viewport.ClientSize.Width) SizeBody(viewport.ClientSize.Width);
                if (bar.Maximum != body.Height-1) bar.Maximum = body.Height-1;
                if (bar.LargeChange != viewport.Height) bar.LargeChange = viewport.Height;
                if (bar.SmallChange != Font.Height) bar.SmallChange = Font.Height;
                if (bar.Value > Limit || body.Top != -bar.Value) ScrollTo(bar.Value);
            } finally { arranging = false; }
        }
        void SizeBody(int available)
        {
            // Size the whole editor in one pass. Each individual constraint
            // change would otherwise lay out the entire list of settings.
            body.SuspendLayout();
            try {
                var fields = body as FlowLayoutPanel;
                int height = body.MinimumSize.Height;
                if (fields != null) {
                    // All fields are left-aligned. Beyond the reading width only
                    // the empty space on the right needs to grow.
                    available = Math.Min(available,40*Font.Height+fields.Padding.Horizontal);
                    int width = available-fields.Padding.Horizontal;
                    height = fields.Padding.Vertical;
                    foreach (Control c in fields.Controls) {
                        var limit = new Size(Math.Max(1,width-c.Margin.Horizontal),0);
                        if (c is SettingsRow) c.Width = limit.Width;
                        else if (c.MaximumSize != limit) c.MaximumSize = limit;
                        height += c.Height+c.Margin.Vertical;
                    }
                }
                body.Size = new Size(available,Math.Max(viewport.Height,height));
            } finally { body.ResumeLayout(true); }
        }
    }
}
