using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SpotifyHostsTray;

// No windows are shown. A private form receives DPI-change messages; on a
// fixed-DPI CI monitor, explicitly assigned fonts are rendered at the target
// pixel size to model the child-window DPI notifications normally sent by Windows.
static class LayoutTests
{
    sealed class TestForm : MainForm
    {
        public TestForm(TrayContext context) : base(context) { }
        public void LoadOffScreen() { base.OnLoad(EventArgs.Empty); }
    }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, ref Rect rect);
    [DllImport("user32.dll")] static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
    static int checks;
    static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        checks++;
    }
    static T Field<T>(MainForm form, string name) where T : Control
    {
        return (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
    }
    static IEnumerable<Control> Tree(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
            foreach (var descendant in Tree(child)) yield return descendant;
    }
    static void LayoutTree(Control root)
    {
        root.PerformLayout();
        foreach (Control child in root.Controls) LayoutTree(child);
        root.PerformLayout();
    }
    static void Settle(MainForm form)
    {
        foreach (var control in Tree(form).ToArray()) { IntPtr handle = control.Handle; }
        for (int pass = 0; pass < 4; pass++) LayoutTree(form);
    }
    static void CheckLabel(Label label, string scenario)
    {
        int required = label.GetPreferredSize(new Size(label.Width, 0)).Height;
        Assert(label.Height >= required, scenario + ": text clipped: " + label.Text + " (" + label.Height + " < " + required + ")");
    }
    static void CheckButtons(Control root, string scenario)
    {
        foreach (var button in Tree(root).OfType<Button>()) {
            var preferred = button.GetPreferredSize(new Size(button.Width, 0));
            Assert(button.Height >= preferred.Height, scenario + ": button text clipped: " + button.Text);
            var scroll = button.Parent as ScrollableControl;
            if (scroll != null && scroll.AutoScroll) continue; // Reachable by scrolling, not clipped by an action row.
            var available = button.Parent.ClientRectangle;
            Assert(button.Top >= available.Top && button.Bottom <= available.Bottom,
                scenario + ": button cropped by its panel: " + button.Text + " bounds=" + button.Bounds + " panel=" + available);
        }
    }
    static void Verify(MainForm form, string scenario)
    {
        var tabs = Field<TabControl>(form, "tabs");
        for (int page = 0; page < tabs.TabPages.Count; page++) {
            tabs.SelectedIndex = page; Settle(form);
            var current = tabs.SelectedTab;
            foreach (var label in Tree(current).OfType<Label>()) CheckLabel(label, scenario + " / " + current.Text);
            CheckButtons(current, scenario + " / " + current.Text);
            foreach (var grid in Tree(current).OfType<DataGridView>()) {
                Assert(grid.ColumnHeadersHeight >= grid.Font.Height + 4, scenario + ": grid headers clipped (height=" + grid.ColumnHeadersHeight + ", font=" + grid.Font.Height + ", header font=" + grid.ColumnHeadersDefaultCellStyle.Font + ")");
                foreach (DataGridViewRow row in grid.Rows)
                    Assert(row.Height >= grid.Font.Height + 4, scenario + ": grid row clipped");
            }
        }
        tabs.SelectedIndex = 0; Settle(form);
        var header = form.Controls.Cast<Control>().Single(c => c.Dock == DockStyle.Top);
        foreach (var label in Tree(header).OfType<Label>()) CheckLabel(label, scenario + " / header");
        var headerLabels = Tree(header).OfType<Label>().ToArray();
        for (int i = 0; i < headerLabels.Length; i++)
            for (int j = i + 1; j < headerLabels.Length; j++)
                Assert(!headerLabels[i].Bounds.IntersectsWith(headerLabels[j].Bounds), scenario + ": header labels overlap");
        Assert(Field<DataGridView>(form, "grid").Height > 0, scenario + ": result table disappeared");
    }
    [STAThread] public static int Main(string[] args)
    {
        if (!RuntimeBootstrap.Configured) return RuntimeBootstrap.Execute(args);
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        Program.Preview = true;
        try {
            using (var context = new TrayContext(new Settings()))
            using (var form = new TestForm(context)) {
                context.Exiting = true;
                IntPtr handle = form.Handle;
                Assert(AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), new IntPtr(-4)), "PerMonitorV2 enabled through SpotifyHosts.config");
                Settle(form);
                int initialDpi = form.DeviceDpi;
                var fonts = Tree(form).Where(c => c != form && TypeDescriptor.GetProperties(c)["Font"].ShouldSerializeValue(c))
                    .ToDictionary(c => c, c => (Font)c.Font.Clone());
                var grid = Field<DataGridView>(form, "grid");
                grid.Rows.Add("217.60.179.6", "Smart DNS", "API OK · covers 3/3", "7.0 s");
                try {
                    foreach (int dpi in new[] { 96, 120, 144, 192, 240, 96, 192, 96 }) {
                        var rect = new Rect { Right = 960 * dpi / 96, Bottom = 800 * dpi / 96 };
                        SendMessage(handle, 0x02E0, new IntPtr((dpi << 16) | dpi), ref rect);
                        // The test desktop itself remains at its original DPI.
                        foreach (var item in fonts) {
                            var previous = item.Key.Font;
                            item.Key.Font = new Font(item.Value.FontFamily, item.Value.Size * dpi / initialDpi, item.Value.Style);
                            if (!fonts.Values.Contains(previous)) previous.Dispose();
                        }
                        Assert(form.DeviceDpi == dpi, "Window processed DPI change to " + dpi);
                        form.Size = new Size(960 * dpi / 96, 800 * dpi / 96);
                        Verify(form, dpi + " DPI");
                        Field<Label>(form, "status").Text = "Текущий маршрут сохранён · обложки 2/3";
                        Field<Label>(form, "detail").Text = "Все доступные адреса проверены. Не найден маршрут: i.scdn.co. Текущие записи hosts сохранены; следующая проверка выполняется через заданный интервал.";
                        Verify(form, dpi + " DPI / long status");
                        if (args.Length == 2 && args[0] == "--snapshots") {
                            Directory.CreateDirectory(args[1]);
                            using (var bitmap = new Bitmap(form.Width, form.Height)) {
                                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                                bitmap.Save(Path.Combine(args[1], "layout-" + dpi + ".png"));
                            }
                        }
                        if (dpi == 96 || dpi == 192) {
                            form.MinimumSize = Size.Empty;
                            form.ClientSize = new Size(900 * dpi / 96, 540 * dpi / 96);
                            Verify(form, dpi + " DPI / short viewport");
                            var overview = Field<TabControl>(form, "tabs").TabPages[0];
                            Assert(overview.AutoScroll && overview.AutoScrollMinSize.Height >= 480 * dpi / 96,
                                dpi + " DPI: overview remains scrollable on a short screen (minimum=" + overview.AutoScrollMinSize + ", content=" + overview.Controls[0].MinimumSize + ")");
                        }
                        form.LoadOffScreen();
                        var workArea = Screen.FromControl(form).WorkingArea;
                        Assert(workArea.Contains(form.Bounds), dpi + " DPI: window fits the working area");
                    }
                } finally { foreach (var font in fonts.Values) font.Dispose(); }
            }
            Console.WriteLine("All " + checks + " layout checks passed (100%, 125%, 150%, 200%, 250% and repeated DPI changes; no visible windows).");
            return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
