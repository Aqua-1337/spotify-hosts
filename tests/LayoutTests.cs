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
            foreach (var box in Tree(current).OfType<CheckBox>())
                Assert(box.Height >= box.GetPreferredSize(new Size(box.Width, 0)).Height, scenario + ": checkbox cropped: " + box.Text);
            foreach (var number in Tree(current).OfType<NumericUpDown>())
                Assert(number.Height >= number.Font.Height && number.Bottom <= number.Parent.ClientSize.Height,
                    scenario + ": numeric field cropped: " + number.AccessibleName);
            if (page == 2) {
                var input = Field<TextBox>(form, "domainInput");
                var addresses = Field<TextBox>(form, "addresses");
                var domains = Field<CheckedListBox>(form, "domains");
                Assert(input.Height >= input.Font.Height && input.Width >= TextRenderer.MeasureText("example.spotify.com", input.Font).Width,
                    scenario + ": domain name field too small " + input.Size);
                Assert(addresses.Height >= 2 * addresses.Font.Height && domains.Height >= 2 * domains.ItemHeight,
                    scenario + ": domain or IP list cropped");
                var hint = Tree(current).OfType<Label>().Single(x => x.Text.Contains("Настройки DNS"));
                Assert(hint.Bottom <= hint.Parent.ClientSize.Height, scenario + ": save hint exceeds its container");
                if (current.ClientSize.Height >= 400 * form.DeviceDpi / 96)
                    Assert(hint.Parent.Bottom <= current.ClientSize.Height, scenario + ": save hint unnecessarily scrolls off screen");
            }
            if (page == 4) {
                var journal = Field<LogView>(form, "logs");
                Assert(journal.Height >= 2 * journal.Font.Height && journal.Width > 0, scenario + ": log view cropped");
            }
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
        var sections = Tree(form).OfType<OverviewPanes>().Single();
        var details = Field<TextBox>(form, "resultDetail");
        var hosts = Field<TextBox>(form, "hostsPreview");
        Assert(details.Height >= 2 * details.Font.Height && hosts.Height >= 2 * hosts.Font.Height &&
            Field<DataGridView>(form, "grid").Bottom < details.Top && details.Bottom < hosts.Top && hosts.Bottom == sections.ClientSize.Height,
            scenario + ": overview panes have usable heights without overlap");
    }
    static void VerifyInteraction(TrayContext context, TestForm form)
    {
        var grid = Field<DataGridView>(form, "grid");
        var sections = Tree(form).OfType<OverviewPanes>().Single();
        var details = Field<TextBox>(form, "resultDetail");
        var hosts = Field<TextBox>(form, "hostsPreview");
        int before = grid.Height, bottom = hosts.Height;
        sections.MoveDivider(true, before - 40);
        Assert(grid.Height < before && hosts.Height == bottom, "Upper divider leaves the bottom pane in place");
        int top = grid.Height;
        sections.MoveDivider(false, details.Bottom - 25);
        Assert(grid.Height == top && hosts.Height > bottom, "Lower divider leaves the first pane in place");
        sections.SaveSizes();
        Assert(context.Settings.OverviewTop < 620 && context.Settings.OverviewBottom > 220, "Completing a drag stores the two outer pane sizes");
        using (var restored = new OverviewPanes(new Panel(), new TextBox { Multiline = true }, new TextBox { Multiline = true },
            context.Settings.Copy(), (a, b) => { })) {
            restored.Size = sections.Size;
            Assert(Math.Abs(restored.Controls[0].Height - top) <= 1 && Math.Abs(restored.Controls[4].Height - hosts.Height) <= 1,
                "Saved pane proportions are restored on reopening");
        }
        sections.MoveDivider(false, 0);
        sections.MoveDivider(true, sections.Height);
        Assert(details.Height >= 2 * details.Font.Height && grid.Height > grid.ColumnHeadersHeight, "Divider limits protect all panes");

        context.Busy = true;
        for (int i = 1; i <= 48; i++) context.UpdateResult(new ProbeResult {
            Ip = "192.0.2." + i, Source = "Test", Detail = "Result " + i
        });
        form.RefreshStatus();
        grid.CurrentCell = grid.Rows[24].Cells[1];
        grid.FirstDisplayedScrollingRowIndex = 22;
        var selected = grid.CurrentRow;
        int position = grid.FirstDisplayedScrollingRowIndex;
        Assert(position > 0, "Test grid is scrolled");
        context.UpdateResult(new ProbeResult { Ip = "192.0.2.49", Detail = "New" });
        form.RefreshStatus();
        Assert(grid.Rows.Count == 49 && grid.FirstDisplayedScrollingRowIndex == position && grid.CurrentRow == selected,
            "Appending a result keeps the viewport and selection");
        context.UpdateResult(new ProbeResult { Ip = "192.0.2.25", Detail = "Updated", Good = true, Milliseconds = 1300 });
        form.RefreshStatus();
        Assert(grid.CurrentRow == selected && details.Text == "Updated" && grid.FirstDisplayedScrollingRowIndex == position,
            "Updating the selected IP keeps its row and refreshes the details");
        context.Results.Reverse();
        context.Busy = false;
        form.SelectServer("192.0.2.1");
        form.RefreshStatus();
        Assert(grid.CurrentRow == selected && grid.FirstDisplayedScrollingRowIndex == position, "The final best result respects navigation");
        context.Results.Clear(); form.RefreshStatus();
        Assert(grid.Rows.Count == 0 && details.Text == "", "Clearing the scan clears the detail pane");

        var tabs = Field<TabControl>(form, "tabs");
        tabs.SelectedIndex = 2;
        var list = Field<CheckedListBox>(form, "domains");
        var input = Field<TextBox>(form, "domainInput");
        input.Text = " Example.Spotify.COM ";
        form.AddDomain();
        Assert((string)list.SelectedItem == "example.spotify.com" && list.GetItemChecked(list.SelectedIndex), "Adding a custom domain checks it");
        Assert(context.Settings.CustomDomains.Length == 0, "Editing the list alone does not save it");
        Field<TextBox>(form, "addresses").Text = "217.60.179.6";
        Field<NumericUpDown>(form, "logDays").Value = 12;
        form.Save();
        Assert(context.Settings.LogDays == 12 && context.Settings.ExtraIps.Length == 1 &&
            context.Settings.SelectedDomains.Contains("example.spotify.com"), "Save commits domain, IP and retention changes together");
        list.SetItemChecked(list.SelectedIndex, false); form.Save();
        Assert(context.Settings.CustomDomains.Length == 1 && !context.Settings.SelectedDomains.Contains("example.spotify.com"),
            "An unchecked domain stays in the list");
        form.RemoveDomain(); form.Save();
        Assert(context.Settings.CustomDomains.Length == 0, "Deleting a custom domain persists");
        list.SelectedIndex = 0; form.RemoveDomain();
        Assert(list.Items.Count == Domains.Allowed.Length, "Built-in domains cannot be deleted");

        form.ShowLog();
        var view = Field<LogView>(form, "logs");
        string events = String.Join("\r\n", Enumerable.Range(1, 120).Select(i => "Event " + i));
        view.ShowEntries(events, true);
        Assert(view.FirstLine == 0, "Log opens at the latest event");
        view.Select(events.IndexOf("Event 90", StringComparison.Ordinal), 8);
        view.ScrollToLine(72);
        int line = view.FirstLine;
        view.ShowEntries("new\r\n" + events, false);
        Assert(line > 0 && view.FirstLine == line + 1 && view.SelectedText == "Event 90",
            "Prepending an event preserves the older text being read (before=" + line + ", after=" + view.FirstLine +
            ", selection=" + view.SelectedText + ", size=" + view.Size + ")");
        view.ShowEntries(events, true);
        Assert(view.FirstLine == 0, "Opening the log again returns to the top");
        tabs.SelectedIndex = 0;
    }
    static void Snapshot(MainForm form, string directory, string name)
    {
        Directory.CreateDirectory(directory);
        using (var bitmap = new Bitmap(form.Width, form.Height)) {
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(Path.Combine(directory, name + ".png"));
        }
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
                Settle(form);
                VerifyInteraction(context, form);
                Console.WriteLine("Interaction checks passed.");
            }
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
                grid.Rows.Add("192.0.2.1", "Пример", "API ОК · обложки 2/3", "7,0 с");
                try {
                    foreach (int dpi in new[] { 96, 120, 144, 192, 240, 96, 192, 96 }) {
                        Console.WriteLine("Layout at " + dpi + " DPI");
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
                        Field<Label>(form, "detail").Text = "Не удалось загрузить обложки с i.scdn.co. Файл hosts не изменился. Чтобы использовать найденные адреса, нажмите «Применить частично».";
                        Verify(form, dpi + " DPI / long status");
                        if (args.Length == 2 && args[0] == "--snapshots") {
                            Snapshot(form, args[1], "layout-" + dpi);
                            if (dpi == 96 || dpi == 240) {
                                var tabs = Field<TabControl>(form, "tabs");
                                string suffix = dpi == 96 ? "" : "-" + dpi;
                                tabs.SelectedIndex = 2; Settle(form); Snapshot(form, args[1], "domains" + suffix);
                                tabs.SelectedIndex = 1; Settle(form); Snapshot(form, args[1], "settings" + suffix);
                                tabs.SelectedIndex = 3; Settle(form); Snapshot(form, args[1], "sources" + suffix);
                                tabs.SelectedIndex = 0; Settle(form);
                            }
                        }
                        if (dpi == 96 || dpi == 192 || dpi == 240) {
                            form.MinimumSize = Size.Empty;
                            form.ClientSize = dpi == 240 ? new Size(1920, 1000) : new Size(900 * dpi / 96, 540 * dpi / 96);
                            Verify(form, dpi + " DPI / short viewport");
                            var overview = Field<TabControl>(form, "tabs").TabPages[0];
                            var content = overview.Controls[0];
                            var panes = Tree(overview).OfType<OverviewPanes>().Single();
                            Assert(overview.AutoScroll && overview.AutoScrollMinSize == content.MinimumSize &&
                                panes.Height >= panes.MinimumContentHeight && panes.Bottom <= overview.DisplayRectangle.Height,
                                dpi + " DPI: all panels reachable on a short screen (minimum=" + overview.AutoScrollMinSize +
                                ", content=" + content.MinimumSize + ", pane height=" + panes.Height + ")");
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
