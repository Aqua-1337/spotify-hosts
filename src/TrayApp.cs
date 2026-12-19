using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    static class Theme
    {
        public static readonly Color Background = Color.FromArgb(17, 20, 25);
        public static readonly Color Panel = Color.FromArgb(26, 31, 38);
        public static readonly Color Border = Color.FromArgb(49, 58, 68);
        public static readonly Color Text = Color.FromArgb(234, 239, 243);
        public static readonly Color Muted = Color.FromArgb(153, 166, 179);
        public static readonly Color Green = Color.FromArgb(74, 222, 128);
        public static readonly Color Amber = Color.FromArgb(251, 191, 36);
        public static readonly Color Red = Color.FromArgb(248, 113, 113);
        public static Button Button(string text, bool primary)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 36, MinimumSize = new Size(90, 36),
                Padding = new Padding(12, 3, 12, 3), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                BackColor = primary ? Green : Panel, ForeColor = primary ? Background : Text };
            b.FlatAppearance.BorderColor = primary ? Green : Border; return b;
        }
        public static Label Label(string text, float size, Color color)
        {
            return new Label { Text = text, ForeColor = color, AutoSize = true,
                Font = new Font("Segoe UI", size), Margin = new Padding(0, 0, 0, 10) };
        }
        public static TextBox TextBox(bool multiline)
        {
            return new TextBox { BackColor = Background, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle,
                Multiline = multiline, ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
                Font = new Font("Consolas", 10), Dock = DockStyle.Fill };
        }
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
        public static Icon Icon(Color color)
        {
            using (var bitmap = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bitmap)) {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
                using (var brush = new SolidBrush(Color.FromArgb(24, 29, 35))) g.FillEllipse(brush, 1, 1, 30, 30);
                using (var pen = new Pen(color, 2.5f)) {
                    g.DrawArc(pen, 7, 7, 18, 15, 205, 130);
                    g.DrawArc(pen, 10, 12, 12, 10, 205, 130);
                }
                using (var brush = new SolidBrush(color)) g.FillEllipse(brush, 14, 21, 4, 4);
                IntPtr handle = bitmap.GetHicon();
                try { using (var borrowed = System.Drawing.Icon.FromHandle(handle)) return (Icon)borrowed.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }
    }

    class TrayContext : ApplicationContext
    {
        public Settings Settings;
        public bool Installed;
        public bool Busy;
        public bool Applying;
        public bool Exiting;
        public bool HasError;
        public bool HasWarning;
        public string Status = "Ожидание проверки";
        public string Detail = "Нажмите «Проверить сейчас», чтобы найти рабочие IP для Spotify.";
        public DateTime NextCheck = DateTime.Now.AddSeconds(15);
        public readonly List<ProbeResult> Results = new List<ProbeResult>();
        public event Action Changed;
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu;
        readonly ToolStripMenuItem checkItem, cancelItem, pauseItem, disableItem, restoreItem;
        readonly System.Windows.Forms.Timer timer;
        readonly Control dispatcher = new Control();
        CheckSession cancellation;
        MainForm form;
        int failures;
        int iconState = -1;
        bool exitRequested;
        DateTime nextLogCleanup;
        public bool CanCancel { get { return Busy && !Applying && cancellation!=null && cancellation.AcceptsProgress; } }

        // A view-only context for off-screen layout verification: no tray, timers,
        // installed helper, saved settings or network activity.
        internal TrayContext(Settings previewSettings)
        {
            if (!Program.Preview) throw new InvalidOperationException("Требуется режим предпросмотра.");
            Settings = previewSettings; NextCheck = DateTime.MaxValue;
        }

        public TrayContext(bool show)
        {
            dispatcher.CreateControl();
            Settings = Program.Preview ? new Settings() : Settings.Load();
            MaintainLog();
            Installed = !Program.Preview && Integration.Installed;
            if (!Installed && !Program.Preview) {
                Status = "Помощник ещё не установлен";
                Detail = "Проверять адреса можно уже сейчас. Для записи в hosts установите помощника на вкладке «Настройки».";
                NextCheck = DateTime.MaxValue;
            }
            if (!Settings.Enabled) { Status = "Автообновление на паузе"; NextCheck = DateTime.MaxValue; }
            if (!Program.Preview && File.Exists(Paths.UserFile("last-result.json"))) {
                try {
                    var previous = Json.Read<ProbeResult>(Paths.UserFile("last-result.json"));
                    if (previous.Good && previous.Routes != null && previous.Routes.Count>0) {
                        Results.Add(previous);
                        Detail = UiText.WithCovers("При последней проверке API Spotify был доступен", previous) + ".";
                    }
                } catch (Exception e) { Log.Write("Не удалось прочитать результат прошлой проверки. " + e.Message); }
            }
            if (!Program.Preview && String.IsNullOrEmpty(Settings.LastIp)) {
                try {
                    string line = HostsText.ExtractSpotify(HostsText.Read(Paths.Hosts).Text).Split('\r', '\n').FirstOrDefault();
                    if (line != null && Probe.IsPublicV4(line.Split(' ')[0])) Settings.LastIp = line.Split(' ')[0];
                } catch (Exception e) { Log.Write(e.Message); }
            }
            menu = new ContextMenuStrip { BackColor = Theme.Panel, ForeColor = Theme.Text, ShowImageMargin = false };
            checkItem = Add("Проверить сейчас", async () => await Check(true));
            cancelItem = Add("Остановить проверку", Cancel);
            menu.Items.Add(new ToolStripSeparator());
            pauseItem = Add("Приостановить автообновление", TogglePause);
            disableItem = Add("Отключить перенаправления Spotify", async () => await Change("disable", null));
            restoreItem = Add("Вернуть исходные записи Spotify", async () => await Change("restore", null));
            menu.Items.Add(new ToolStripSeparator());
            Add("Настройки", ShowSettings);
            Add("Открыть журнал", OpenLog);
            menu.Items.Add(new ToolStripSeparator());
            Add("Выход", Quit);
            menu.Opening += (s, e) => UpdateMenu();
            tray = new NotifyIcon { ContextMenuStrip = menu, Visible = true, Text = "Spotify Hosts · ожидание" };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += async (s, e) => {
                if(Program.ExitEvent.WaitOne(0)) exitRequested=true;
                if(exitRequested) { if(!Applying) Quit(); return; }
                if (Program.ShowEvent.WaitOne(0)) ShowSettings();
                if (!Program.Preview && DateTime.Now >= nextLogCleanup) MaintainLog();
                if (form != null && form.Visible) form.RefreshLog(false);
                if (!Program.Preview && Installed && !Busy && Settings.Enabled && DateTime.Now >= NextCheck) await Check(false);
            };
            timer.Start();
            Refresh();
            if (show) ShowSettings();
        }
        ToolStripMenuItem Add(string text, Action action)
        {
            var item = new ToolStripMenuItem(text); item.Click += (s, e) => action(); menu.Items.Add(item); return item;
        }
        void Dispatch(Action action)
        {
            if (dispatcher.IsDisposed || Exiting) return;
            if (dispatcher.InvokeRequired) dispatcher.BeginInvoke(action); else action();
        }
        public void Refresh()
        {
            if (tray == null) { if (Changed != null) Changed(); return; }
            int state = Busy ? 1 : !Settings.Enabled ? 2 : failures > 0 ? 3 : 0;
            if (state != iconState) {
                var previous = tray.Icon;
                tray.Icon = Theme.Icon(state == 0 ? Theme.Green : state == 3 ? Theme.Red : state == 1 ? Theme.Amber : Theme.Muted);
                if (previous != null) previous.Dispose();
                iconState = state;
            }
            tray.Text = ("Spotify Hosts · " + Status).Substring(0, Math.Min(63, ("Spotify Hosts · " + Status).Length));
            UpdateMenu();
            if (Changed != null) Changed();
        }
        void UpdateMenu()
        {
            checkItem.Enabled = !Busy;
            cancelItem.Enabled = CanCancel;
            pauseItem.Text = Settings.Enabled ? "Приостановить автообновление" : "Включить автообновление";
            pauseItem.Enabled = !Applying;
            disableItem.Enabled = restoreItem.Enabled = Installed && !Busy && !Program.Preview;
        }
        public void ShowSettings()
        {
            if (form == null || form.IsDisposed) form = new MainForm(this);
            form.Show(); form.WindowState = FormWindowState.Normal; form.Activate(); form.RefreshStatus();
            form.RefreshLog(true);
        }
        public void OpenLog()
        {
            ShowSettings(); form.ShowLog();
        }
        internal void MaintainLog()
        {
            if (Program.Preview) return;
            var now = DateTime.Now;
            nextLogCleanup = now.AddDays(1);
            try { Log.Store.Prune(now, Settings.LogDays); }
            catch (Exception e) { Log.Write("Не удалось удалить старые события журнала. " + e.Message); }
        }
        internal void UpdateResult(ProbeResult result)
        {
            int index = Results.FindIndex(x => x.Ip == result.Ip);
            if (index < 0) Results.Add(result);
            else Results[index] = result;
        }
        public void TogglePause()
        {
            if (Applying) return;
            Settings.Enabled = !Settings.Enabled;
            if (!Settings.Enabled) {
                Cancel(); Status = "Автообновление на паузе";
                Detail = "Записи в hosts остались прежними. Проверку можно запустить вручную."; NextCheck = DateTime.MaxValue;
            } else {
                Status = "Автообновление включено";
                Detail = Installed ? "Проверка начнётся через несколько секунд." : "Чтобы запустить автоматическую проверку, установите помощника в настройках.";
                NextCheck = DateTime.Now.AddSeconds(2);
            }
            if (!Program.Preview) Settings.Save();
            if (form != null) form.SyncMode();
            Refresh();
        }
        public void Cancel()
        {
            if(CanCancel) cancellation.Cancel(()=>{
                Status="Отмена проверки…"; Detail="Программа завершает запросы к серверам. Записи в hosts останутся прежними."; Refresh();
            });
        }
        public async Task Check(bool manual)
        {
            if (Busy || Program.Preview) return;
            if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) {
                Status = "Нет подключения к сети";
                Detail = "Подключитесь к сети и нажмите «Проверить сейчас». Записи в hosts не изменились.";
                NextCheck = Settings.Enabled ? DateTime.Now.AddMinutes(Settings.IntervalMinutes) : DateTime.MaxValue;
                Refresh(); return;
            }
            Busy = true; Applying = false; Results.Clear();
            var run = new CheckSession(); cancellation=run;
            var token = run.Token;
            var snapshot = Settings.Copy();
            HasError = false; HasWarning=false;
            Status = "Идёт проверка серверов";
            Detail = "Программа обновляет список адресов.";
            Refresh();
            try {
                int roundNumber=0;
                ProbeResult currentRoute=null;
                Func<CancellationToken,Task<List<ProbeResult>>> scan=async ct=>{
                    int round=++roundNumber;
                    string prefix=manual?"":"Попытка "+round+"/"+(snapshot.AutoAttempts==0?"∞":snapshot.AutoAttempts.ToString())+" · ";
                    Status=manual?"Проверка всех адресов":prefix+"проверка текущего подключения";
                    Detail=snapshot.SelectedDomains.Any(x=>Domains.Covers.Contains(x)) ?
                        "Сначала программа проверит доступ к Spotify, затем загрузит тестовые обложки." :
                        "Программа проверит доступ к выбранным доменам Spotify.";
                    Refresh();
                    if(!manual) {
                        currentRoute=await CurrentRoute.Check(snapshot,ct);
                        if(currentRoute.Good) snapshot.LastIp=currentRoute.Ip;
                        ct.ThrowIfCancellationRequested();
                    }
                    Action<ProbeResult> progress=result=>Dispatch(()=>{
                        if(!Object.ReferenceEquals(cancellation,run) || !run.AcceptsProgress || !Busy || Applying || round!=roundNumber) return;
                        UpdateResult(result);
                        Status=prefix+(result.CheckingCovers && result.CoverTotal > 0 ?
                            "Обложки "+result.CoverGood+"/"+result.CoverTotal+
                            (result.CoverCandidates > 0 ? " · проверено IP "+result.CoverAttempts+" из "+result.CoverCandidates : " · поиск адресов") :
                            "Проверка API · "+result.ScanChecked+" из "+result.ScanTotal);
                        if(result.SearchFinished) Log.Write(result.Ip+" · "+result.Detail);
                        Refresh();
                    });
                    return await Probe.Discover(snapshot,progress,ct,manual);
                };
                SearchOutcome outcome;
                if(manual) { outcome=new SearchOutcome { Attempts=1 }; outcome.Results.AddRange(await scan(token)); }
                else outcome=await SearchRounds.Run(scan,(attempt,round,error)=>{
                        var partial=Probe.Best(round,snapshot.LastIp);
                        HasWarning=true;
                        Status="Попытка "+attempt+" завершена · повтор через минуту";
                        Detail=error!=null?error.Message:partial==null?"Пока не удалось подключиться к API Spotify.":
                            UiText.WithCovers("Лучший результат за эту попытку", partial) + ".";
                        Log.Write(Status+". "+Detail);
                        Refresh();
                    },ct=>Task.Delay(60000,ct),snapshot.AutoAttempts,snapshot.LastIp,token);
                token.ThrowIfCancellationRequested();
                Results.Clear(); Results.AddRange(outcome.Results);
                var best=Probe.Best(Results,snapshot.LastIp);
                if(best==null && currentRoute!=null && currentRoute.Good) { best=currentRoute; UpdateResult(currentRoute); }
                Settings.LastCheck = DateTime.Now.ToString("dd.MM.yyyy HH:mm");
                if (best == null) throw new IOException(UiText.AfterAttempts(outcome.Attempts)+" не удалось найти рабочий сервер. Файл hosts не изменился."+
                    (outcome.Error==null?"":" "+outcome.Error.Message));
                if(!manual && snapshot.AutoApply && Settings.Enabled && Installed && CurrentRoute.ShouldReplace(best,currentRoute)) {
                    Status="Повторная проверка перед записью в hosts"; Refresh();
                    best=await CurrentRoute.Recheck(best,snapshot,token);
                    token.ThrowIfCancellationRequested();
                    UpdateResult(best);
                    if(!best.Good) throw new IOException("Сервер не прошёл повторную проверку. Файл hosts не изменился. "+best.Detail);
                }
                failures = 0;
                bool complete=Probe.IsComplete(best);
                bool keepCurrent=!manual && currentRoute!=null && currentRoute.Good && !CurrentRoute.ShouldReplace(best,currentRoute);
                HasWarning=!complete;
                if ((manual?complete:CurrentRoute.ShouldReplace(best,currentRoute)) && snapshot.AutoApply && Settings.Enabled && Installed) {
                    Applying = true; Status = "Запись адресов Spotify в hosts…"; Refresh();
                    Detail = await Integration.ChangeHosts("apply", best.Ip, best.WorkingDomains, best.Routes);
                    Settings.LastIp = best.Ip; Status = UiText.WithCovers("Маршрут применён", best);
                    Settings.LastCoverIps = best.Routes.Where(x=>Domains.Covers.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
                    if (best.SkippedDomains.Length > 0)
                        Detail += " Для части доменов IP подобрать не удалось. Список виден под таблицей.";
                } else if(keepCurrent) {
                    Status=UiText.WithCovers("Текущий маршрут сохранён", currentRoute);
                    Detail=UiText.AfterAttempts(outcome.Attempts)+" не нашлось варианта лучше. Файл hosts не изменился.";
                    HasWarning=currentRoute.CoverGood<currentRoute.CoverTotal;
                    Settings.LastIp=currentRoute.Ip;
                    Settings.LastCoverIps=currentRoute.Routes.Where(x=>Domains.Covers.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
                } else {
                    Status = UiText.WithCovers("Проверка завершена", best);
                    var missing=best.SkippedDomains.Where(x=>Domains.Covers.Contains(x)).ToArray();
                    Detail = missing.Length > 0 ? "Не удалось загрузить обложки с " + String.Join(", ",missing) + ". " : "";
                    Detail += !Installed ? "Чтобы записать адреса в hosts, установите помощника в настройках." :
                        !complete ? "Файл hosts не изменился. Чтобы использовать найденные адреса, нажмите «Применить частично»." :
                        "Выберите сервер в таблице и нажмите «Применить выбранный».";
                }
                NextCheck = Settings.Enabled ? DateTime.Now.AddMinutes(Settings.IntervalMinutes) : DateTime.MaxValue;
                Log.Write(Status + ". " + Detail + NextCheckNote());
                Settings.Save();
                Json.Write(Paths.UserFile("last-result.json"),best);
                if (form != null) form.SelectServer(best.Ip);
            } catch (OperationCanceledException) {
                Status = Settings.Enabled ? "Проверка остановлена" : "Автообновление на паузе";
                HasError=false; HasWarning=false;
                NextCheck = Settings.Enabled ? DateTime.Now.AddMinutes(Settings.IntervalMinutes) : DateTime.MaxValue;
                Detail = "Записи в hosts не изменились.";
            } catch (Exception e) {
                failures++; HasError = true; Status = "Не удалось обновить маршрут"; Detail = e.Message;
                Settings.LastCheck = DateTime.Now.ToString("dd.MM.yyyy HH:mm"); Settings.Save();
                NextCheck = Settings.Enabled ? DateTime.Now.AddMinutes(Settings.IntervalMinutes) : DateTime.MaxValue;
                Log.Write(Detail + NextCheckNote());
                if (Settings.NotifyFailures && failures == 3) {
                    tray.BalloonTipTitle = "Spotify Hosts"; tray.BalloonTipText = "Три проверки подряд завершились с ошибкой. Откройте «Журнал», чтобы узнать причину.";
                    tray.ShowBalloonTip(5000);
                }
            } finally {
                run.Dispose(); Busy = false; Applying = false;
                if(Object.ReferenceEquals(cancellation,run)) cancellation=null;
                Refresh();
            }
        }
        string NextCheckNote()
        {
            return Settings.Enabled && Installed ? " Следующая проверка в " + NextCheck.ToString("HH:mm") + "." : "";
        }
        public async Task Change(string action, ProbeResult selected)
        {
            if (Busy || Program.Preview) return;
            Busy = Applying = true; Status = "Обновление файла hosts…"; Refresh();
            try {
                if (action == "apply") {
                    if (selected == null || !selected.Good) throw new InvalidOperationException("Выберите сервер, прошедший проверку.");
                    selected = await Probe.CheckCandidate(Settings.Copy(), selected.Ip, selected.Source, Probe.Endpoint, CancellationToken.None);
                    if (!selected.Good) throw new IOException(selected.Detail);
                    await CoverRouting.Complete(selected, Settings.Copy(), Results.Select(x=>x.Ip).Distinct().ToArray(), CancellationToken.None);
                }
                Detail = await Integration.ChangeHosts(action, selected == null ? null : selected.Ip,
                    selected == null ? Settings.SelectedDomains : selected.WorkingDomains, selected == null ? null : selected.Routes);
                if (action == "apply") {
                    Settings.LastIp = selected.Ip; Status = UiText.WithCovers("Маршрут применён", selected);
                    Settings.LastCoverIps = selected.Routes.Where(x=>Domains.Covers.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
                }
                else {
                    Settings.Enabled = false; Settings.LastIp = ""; NextCheck = DateTime.MaxValue;
                    if (form != null) form.SyncMode();
                    Status = action == "disable" ? "Перенаправления выключены" : "Исходные записи восстановлены";
                }
                Settings.Save(); Log.Write(Detail);
                if (selected != null) Json.Write(Paths.UserFile("last-result.json"),selected);
                HasError = false;
            } catch (Exception e) { HasError = true; Status = "Не удалось обновить файл hosts"; Detail = e.Message; Log.Write(Detail); }
            finally { Busy = Applying = false; Refresh(); }
        }
        public void Quit()
        {
            if (Applying) { ShowSettings(); return; }
            Exiting = true;
            if (cancellation != null) cancellation.Cancel(null);
            timer.Stop(); timer.Dispose(); tray.Visible = false;
            var icon = tray.Icon; tray.Dispose(); if (icon != null) icon.Dispose();
            if (form != null) form.Close();
            dispatcher.Dispose(); ExitThread();
        }
    }

    class MainForm : Form
    {
        readonly TrayContext app;
        readonly Label status, detail, schedule, installed;
        readonly DataGridView grid, sourceGrid;
        readonly TextBox resultDetail, hostsPreview, addresses, domainInput;
        readonly LogView logs;
        readonly CheckBox enabled, autoApply, notifications, startup, directCovers;
        readonly NumericUpDown interval, timeout, attempts, logDays;
        readonly CheckedListBox domains;
        readonly Button check, cancel, apply, save, install, off, restore, uninstall;
        readonly TabControl tabs;
        bool loading;
        bool updatingRows, userNavigated;
        readonly Dictionary<string, DataGridViewRow> serverRows = new Dictionary<string, DataGridViewRow>();
        public MainForm(TrayContext context)
        {
            // All layout constants below are logical pixels at 100% (96 DPI).
            // Defer the first scaling pass until the entire control tree exists.
            SuspendLayout();
            app = context;
            Text = "Spotify Hosts " + Paths.Version + (Program.Preview ? " · предпросмотр" : "");
            Icon = Theme.Icon(Theme.Green);
            Size = new Size(960, 800); MinimumSize = new Size(900, 740);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Background; ForeColor = Theme.Text; Font = new Font("Segoe UI", 10);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, RowCount = 2, Padding = new Padding(26, 18, 26, 12) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize)); header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var title = Theme.Label("Spotify Hosts", 24, Theme.Text); title.Font = new Font("Segoe UI Semibold", 24);
            title.Dock = DockStyle.Fill; header.Controls.Add(title, 0, 0);
            var subtitle = Theme.Label("Проверка соединения со Spotify и загрузки обложек", 10, Theme.Muted);
            subtitle.Dock = DockStyle.Fill; header.Controls.Add(subtitle, 0, 1); header.SetColumnSpan(subtitle, 2);
            var badge = Theme.Label("●  В ТРЕЕ", 9, Theme.Green);
            badge.Anchor = AnchorStyles.Top | AnchorStyles.Right; badge.Margin = new Padding(12, 12, 0, 0);
            header.Controls.Add(badge, 1, 0);
            tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(20, 9) };
            var overview = Page("Обзор"); var options = Page("Настройки"); var routing = Page("Домены и IP");
            var sourcePage=Page("Источники"); var history = Page("Журнал");
            tabs.TabPages.AddRange(new[] { overview, options, routing, sourcePage, history });
            var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22, 0, 22, 18) };
            content.Controls.Add(tabs); Controls.Add(content); Controls.Add(header);

            var home = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(16) };
            home.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int row = 0; row < 4; row++) home.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            home.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            status = Theme.Label("", 16, Theme.Green); status.Dock = DockStyle.Fill;
            detail = Theme.Label("", 10, Theme.Muted); detail.Dock = DockStyle.Fill;
            schedule = Theme.Label("", 9, Theme.Muted); schedule.Dock = DockStyle.Fill;
            var actions = ActionBar();
            check = Theme.Button("Проверить сейчас", true); check.Click += async (s, e) => await app.Check(true);
            cancel = Theme.Button("Остановить", false); cancel.Click += (s, e) => app.Cancel();
            apply = Theme.Button("Применить выбранный", false); apply.Click += async (s, e) => await app.Change("apply", Selected());
            actions.Controls.AddRange(new Control[] { check, cancel, apply });
            grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false, BackgroundColor = Theme.Background, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, GridColor = Theme.Border };
            grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Panel; grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Muted;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            grid.DefaultCellStyle.BackColor = Theme.Background; grid.DefaultCellStyle.ForeColor = Theme.Text;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(40, 64, 55); grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
            grid.Columns.Add("ip", "Сервер"); grid.Columns.Add("source", "Источник"); grid.Columns.Add("state", "Результат"); grid.Columns.Add("time", "Время");
            grid.Columns[2].FillWeight = 150; grid.Columns[3].FillWeight = 55;
            grid.CurrentCellChanged += (s, e) => { if (!updatingRows) ShowSelection(); };
            grid.Scroll += (s, e) => { if (!updatingRows) userNavigated = true; };
            grid.CellMouseDown += (s, e) => userNavigated = true;
            grid.KeyDown += (s, e) => userNavigated = true;
            resultDetail = Theme.TextBox(true); resultDetail.ReadOnly = true;
            hostsPreview = Theme.TextBox(true); hostsPreview.ReadOnly = true;
            var panes = new OverviewPanes(grid, resultDetail, hostsPreview, app.Settings, (top, bottom) => {
                if (app.Settings.OverviewTop == top && app.Settings.OverviewBottom == bottom) return;
                app.Settings.OverviewTop = top; app.Settings.OverviewBottom = bottom;
                if (!Program.Preview) {
                    try { app.Settings.Save(); }
                    catch (Exception e) { Log.Write("Не удалось сохранить размеры панелей. " + e.Message); }
                }
            });
            home.Controls.Add(status, 0, 0); home.Controls.Add(detail, 0, 1); home.Controls.Add(schedule, 0, 2);
            home.Controls.Add(actions, 0, 3); home.Controls.Add(panes, 0, 4);
            // Measure wrapped labels and the action row at the current DPI. Allow the
            // panes to shrink before scrolling the entire tab on a short screen.
            home.Layout += (s, e) => {
                var heights = home.GetRowHeights();
                if (heights.Length != 5) return;
                int minimum = heights.Take(4).Sum() + home.Padding.Vertical + panes.Margin.Vertical + panes.MinimumContentHeight;
                if (home.MinimumSize.Height != minimum) home.MinimumSize = new Size(0, minimum);
            };
            AddScrollableContent(overview, home);

            var settings = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoScroll = true, Padding = new Padding(20) };
            installed = Theme.Label("", 11, Theme.Text); settings.Controls.Add(installed);
            install = Theme.Button("Установить помощника и включить автозапуск", true);
            install.Click += async (s, e) => {
                install.Enabled = false;
                try {
                    await Integration.Install(); app.Installed = Integration.Installed;
                    startup.Checked = Integration.Startup; app.Status = "Помощник установлен";
                    app.Detail = Integration.Startup?"Программа будет запускаться при входе в Windows.":
                        "Автозапуск остался выключенным.";
                    app.NextCheck = DateTime.Now.AddSeconds(2);
                } catch (System.ComponentModel.Win32Exception ex) { app.Detail = ex.NativeErrorCode == 1223 ? "Установку отменили в окне Windows. Настройки остались прежними." : ex.Message; }
                catch (Exception ex) { app.Detail = ex.Message; }
                finally { app.Refresh(); }
            };
            settings.Controls.Add(install);
            settings.Controls.Add(Theme.Label("Помощник записывает адреса в hosts. При установке Windows запросит права администратора.", 9, Theme.Muted));
            enabled = CheckBox("Автоматически проверять серверы"); autoApply = CheckBox("Автоматически применять проверенный маршрут");
            startup = CheckBox("Запускать Spotify Hosts при входе в Windows"); notifications = CheckBox("Сообщать, если три проверки подряд не дали результата");
            directCovers = CheckBox("Искать прямые IP для обложек через DNS");
            settings.Controls.AddRange(new Control[] { enabled, autoApply, startup, notifications, directCovers });
            settings.Controls.Add(Theme.Label("Между автоматическими попытками проходит минута.\nПри ручном запуске программа один раз проверяет все адреса.",9,Theme.Muted));
            var timing = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 15, 0, 15) };
            interval = new NumericUpDown { Minimum = 15, Maximum = 1440, Increment = 15, Width = 85, BackColor = Theme.Background, ForeColor = Theme.Text };
            timeout = new NumericUpDown { Minimum = 3, Maximum = 20, Width = 65, BackColor = Theme.Background, ForeColor = Theme.Text };
            timing.Controls.AddRange(new Control[] { Theme.Label("Интервал проверок, мин", 10, Theme.Text), interval,
                Theme.Label("   Время ожидания ответа, с", 10, Theme.Text), timeout }); settings.Controls.Add(timing);
            var attemptRow=new FlowLayoutPanel { AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(0,0,0,12) };
            attempts=new NumericUpDown { Minimum=0,Maximum=100,Width=75,BackColor=Theme.Background,ForeColor=Theme.Text };
            attemptRow.Controls.AddRange(new Control[] { Theme.Label("Попыток за цикл (0 снимает ограничение)",10,Theme.Text),attempts });
            settings.Controls.Add(attemptRow);
            var logRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 10) };
            logDays = new NumericUpDown { Minimum = 0, Maximum = 365, Width = 75, BackColor = Theme.Background, ForeColor = Theme.Text,
                AccessibleName = "Сколько дней хранить события журнала", Anchor = AnchorStyles.Left };
            var clearLog = Theme.Button("Очистить журнал", false);
            clearLog.Enabled = !Program.Preview;
            clearLog.Click += (s, e) => {
                if (MessageBox.Show(this, "Удалить все записи журнала? Настройки и резервные копии hosts останутся на месте.",
                    "Очистка журнала", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                try {
                    Log.Store.Clear();
                    logs.RefreshFrom(Log.Store, true);
                    MessageBox.Show(this, "Журнал очищен.", "Spotify Hosts", MessageBoxButtons.OK, MessageBoxIcon.Information);
                } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Не удалось очистить журнал", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            var logLabel = Theme.Label("Хранить записи журнала, дней (0 отключает автоочистку)", 10, Theme.Text);
            logLabel.Anchor = AnchorStyles.Left; logLabel.Margin = Padding.Empty;
            logRow.Controls.AddRange(new Control[] { logLabel, logDays, clearLog });
            settings.Controls.Add(logRow);
            save = Theme.Button("Сохранить настройки", true); save.Click += (s, e) => Save();
            settings.Controls.Add(save);
            settings.Controls.Add(Theme.Label("Отключение убирает перенаправления из hosts. Восстановление возвращает записи Spotify из первой копии.\nОбе команды ставят автопроверки на паузу.", 9, Theme.Muted));
            off = Theme.Button("Отключить перенаправления Spotify", false); off.Click += async (s, e) => { await app.Change("disable", null); LoadSettings(); };
            restore = Theme.Button("Вернуть исходные записи Spotify", false); restore.Click += async (s, e) => { await app.Change("restore", null); LoadSettings(); };
            settings.Controls.Add(off); settings.Controls.Add(restore);
            uninstall = Theme.Button("Отключить помощника и автозапуск", false);
            uninstall.Click += async (s, e) => {
                if (app.Busy || Program.Preview) return;
                app.Settings.Enabled = false; app.NextCheck = DateTime.MaxValue; app.Settings.Save(); SyncMode();
                app.Busy = true; app.Refresh();
                try {
                    await Integration.Uninstall(); app.Installed = Integration.Installed;
                    app.Status = "Помощник и автозапуск отключены";
                    app.Detail = "Записи в hosts и резервные копии остались на месте. Чтобы убрать перенаправления, снова установите помощника и нажмите «Отключить перенаправления Spotify».";
                    startup.Checked = Integration.Startup;
                } catch (Exception ex) { app.Detail = ex.Message; }
                finally { app.Busy = false; app.Refresh(); }
            };
            settings.Controls.Add(uninstall);
            settings.Controls.Add(Theme.Label("После закрытия окна программа работает в трее. Чтобы закрыть её полностью, выберите «Выход» в меню значка у часов.", 9, Theme.Muted));
            settings.SizeChanged += (s, e) => FitSettingsWidth(settings);
            options.Controls.Add(settings);

            var routes = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2, RowCount = 7 };
            routes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); routes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            routes.RowStyles.Add(new RowStyle(SizeType.AutoSize)); routes.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
            routes.RowStyles.Add(new RowStyle(SizeType.AutoSize)); routes.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            routes.RowStyles.Add(new RowStyle(SizeType.AutoSize)); routes.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            routes.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var presets = ActionBar();
            var recommended = Theme.Button("Основные + обложки", true);
            var coreOnly = Theme.Button("Только основные", false);
            recommended.Click += (s, e) => SelectDomains(Domains.Recommended);
            coreOnly.Click += (s, e) => SelectDomains(Domains.Default);
            presets.Controls.AddRange(new Control[] { recommended, coreOnly });
            routes.Controls.Add(presets, 0, 0); routes.SetColumnSpan(presets, 2);
            domains = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, BackColor = Theme.Background, ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 10), IntegralHeight = false, HorizontalScrollbar = true };
            routes.Controls.Add(domains, 0, 1); routes.SetColumnSpan(domains, 2);
            var editor = ActionBar();
            domainInput = Theme.TextBox(false); domainInput.Dock = DockStyle.None;
            domainInput.Anchor = AnchorStyles.Left; domainInput.AccessibleName = "Свой домен Spotify";
            var addDomain = Theme.Button("Добавить домен", false);
            var removeDomain = Theme.Button("Удалить домен", false);
            removeDomain.Enabled = false;
            domains.SelectedIndexChanged += (s, e) => removeDomain.Enabled = domains.SelectedIndex >= Domains.Allowed.Length;
            addDomain.Click += (s, e) => AddDomain();
            removeDomain.Click += (s, e) => RemoveDomain();
            domainInput.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddDomain(); }
            };
            editor.Controls.AddRange(new Control[] { domainInput, addDomain, removeDomain });
            // On narrow screens give the input a full line and wrap the buttons below it.
            editor.Layout += (s, e) => {
                int available = editor.ClientSize.Width - domainInput.Margin.Horizontal;
                if (available < 1) return;
                int besideButtons = available - addDomain.PreferredSize.Width - addDomain.Margin.Horizontal
                    - removeDomain.PreferredSize.Width - removeDomain.Margin.Horizontal;
                int minimum = TextRenderer.MeasureText("example.spotify.com", domainInput.Font).Width + domainInput.Font.Height;
                int width = besideButtons >= minimum ? besideButtons : available;
                if (domainInput.Width != width) domainInput.Width = width;
            };
            routes.Controls.Add(editor, 0, 2); routes.SetColumnSpan(editor, 2);
            var example = Theme.Label("Подойдут поддомены spotify.com, spotifycdn.com и scdn.co. Например, example.spotify.com.", 9, Theme.Muted);
            routes.Controls.Add(example, 0, 3); routes.SetColumnSpan(example, 2);
            var ipTitle = Theme.Label("Дополнительные IP-адреса серверов\nВведите по одному публичному IPv4 на строку. Программа проверит их вместе с остальными адресами.", 10, Theme.Text);
            ipTitle.Margin = new Padding(0, 4, 0, 2);
            routes.Controls.Add(ipTitle,0,4); routes.SetColumnSpan(ipTitle,2);
            addresses = Theme.TextBox(true);
            routes.Controls.Add(addresses,0,5); routes.SetColumnSpan(addresses,2);
            var routeHint = Theme.Label("У Spotify и серверов обложек могут быть разные IP. Настройки DNS в Windows останутся прежними.\nПосле изменений откройте вкладку «Настройки» и нажмите «Сохранить настройки».", 9, Theme.Muted);
            routes.Controls.Add(routeHint, 0, 6); routes.SetColumnSpan(routeHint, 2);
            routes.Layout += (s, e) => {
                var heights = routes.GetRowHeights();
                if (heights.Length != 7) return;
                // Reserve usable rows for both lists after the buttons and hints wrap.
                int fixedHeight = routes.Padding.Vertical + heights[0] + heights[2] + heights[3] + heights[4] + heights[6];
                int listHeight = 3 * domains.ItemHeight + domains.Margin.Vertical + SystemInformation.HorizontalScrollBarHeight + 2;
                int ipHeight = 2 * addresses.Font.Height + addresses.Margin.Vertical + 6;
                int minimum = fixedHeight + Math.Max((5 * listHeight + 2) / 3, (5 * ipHeight + 1) / 2);
                if (routes.MinimumSize.Height != minimum) routes.MinimumSize = new Size(0, minimum);
            };
            AddScrollableContent(routing, routes);
            var sourceLayout=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=1,RowCount=3,MinimumSize=new Size(0,320) };
            sourceLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            sourceLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            sourceLayout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            sourceLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var sourceActions=ActionBar();
            var sourceAdd=Theme.Button("Добавить",false); var sourceRemove=Theme.Button("Удалить",false);
            var sourceDefaults=Theme.Button("Вернуть стандартные",false); var sourceSave=Theme.Button("Сохранить источники",true);
            sourceActions.Controls.AddRange(new Control[]{sourceAdd,sourceRemove,sourceDefaults,sourceSave});
            sourceGrid=new DataGridView { Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
                RowHeadersVisible=false,BackgroundColor=Theme.Background,GridColor=Theme.Border,
                EnableHeadersVisualStyles=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
                MultiSelect=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill };
            sourceGrid.DefaultCellStyle.BackColor=Theme.Background; sourceGrid.DefaultCellStyle.ForeColor=Theme.Text;
            sourceGrid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(40,64,55);
            sourceGrid.DefaultCellStyle.SelectionForeColor=Theme.Text;
            sourceGrid.ColumnHeadersDefaultCellStyle.BackColor=Theme.Panel; sourceGrid.ColumnHeadersDefaultCellStyle.ForeColor=Theme.Text;
            sourceGrid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            sourceGrid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCells;
            sourceGrid.Columns.Add(new DataGridViewCheckBoxColumn { Name="on",HeaderText="Вкл.",FillWeight=30 });
            sourceGrid.Columns.Add(new DataGridViewTextBoxColumn { Name="name",HeaderText="Название",FillWeight=75 });
            var kindColumn=new DataGridViewComboBoxColumn { Name="kind",HeaderText="Тип",FillWeight=95,FlatStyle=FlatStyle.Flat };
            kindColumn.Items.AddRange(SourceCatalog.Labels); sourceGrid.Columns.Add(kindColumn);
            sourceGrid.Columns.Add(new DataGridViewTextBoxColumn { Name="address",HeaderText="Адрес",FillWeight=180 });
            sourceGrid.Columns.Add(new DataGridViewTextBoxColumn { Name="result",HeaderText="Последний ответ",ReadOnly=true,FillWeight=80 });
            sourceGrid.CurrentCellDirtyStateChanged+=(s,e)=>{if(sourceGrid.IsCurrentCellDirty) sourceGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);};
            sourceAdd.Click+=(s,e)=>{if(!app.Busy) AddSourceRow(new SourceSpec { Id=Guid.NewGuid().ToString("N"),Name="Новый источник",Kind="hosts",Address="" });};
            sourceRemove.Click+=(s,e)=>{if(!app.Busy && sourceGrid.CurrentRow!=null) sourceGrid.Rows.Remove(sourceGrid.CurrentRow);};
            sourceDefaults.Click+=(s,e)=>{if(!app.Busy) LoadSources(SourceCatalog.Defaults());};
            sourceSave.Click+=(s,e)=>Save();
            sourceLayout.Controls.Add(sourceActions,0,0); sourceLayout.Controls.Add(sourceGrid,0,1);
            sourceLayout.Controls.Add(Theme.Label("Выберите один тип для каждой строки. Для ссылки на файл hosts подойдёт «Список hosts (HTTPS)».\nОтметьте все нужные источники и нажмите «Сохранить источники».",9,Theme.Muted),0,2);
            AddScrollableContent(sourcePage, sourceLayout);
            logs = new LogView(); history.Padding = new Padding(16); history.Controls.Add(logs);
            tabs.SelectedIndexChanged += (s, e) => RefreshLog(true);
            app.Changed += RefreshStatus; FormClosed += (s, e) => { app.Changed -= RefreshStatus; if (Icon != null) Icon.Dispose(); };
            FormClosing += (s, e) => { if (!app.Exiting) { e.Cancel = true; Hide(); } };
            LoadSettings();
            if (!Program.Preview && !app.Installed) tabs.SelectedIndex = 1;
            RefreshStatus();
            ResumeLayout(true);
            DpiChanged += (s, e) => BeginInvoke((Action)FitWorkingArea);
        }
        static TabPage Page(string name) { return new TabPage(name) { BackColor = Theme.Panel, ForeColor = Theme.Text, AutoScroll = true }; }
        static void AddScrollableContent(TabPage page, Control content)
        {
            page.Controls.Add(content);
            // AutoScrollMinSize is not DPI-scaled by WinForms, unlike MinimumSize.
            // Keep it in sync after every layout, including monitor changes.
            page.Layout += (s, e) => {
                if (page.AutoScrollMinSize != content.MinimumSize) page.AutoScrollMinSize = content.MinimumSize;
            };
            page.AutoScrollMinSize = content.MinimumSize;
        }
        static FlowLayoutPanel ActionBar()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true, Margin = Padding.Empty };
        }
        static void FitSettingsWidth(FlowLayoutPanel panel)
        {
            int width = Math.Max(1, panel.ClientSize.Width - panel.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
            foreach (Control control in panel.Controls) {
                var limit = new Size(Math.Max(1, width - control.Margin.Horizontal), 0);
                if (control.MaximumSize != limit) control.MaximumSize = limit;
            }
        }
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e); FitWorkingArea();
        }
        void FitWorkingArea()
        {
            if (IsDisposed || WindowState != FormWindowState.Normal) return;
            var area = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            Location = new Point(Math.Max(area.Left, Math.Min(Left, area.Right - Width)), Math.Max(area.Top, Math.Min(Top, area.Bottom - Height)));
        }
        static CheckBox CheckBox(string text)
        {
            return new CheckBox { Text = text, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 7, 0, 7) };
        }
        ProbeResult Selected() { return grid.CurrentRow == null ? null : grid.CurrentRow.Tag as ProbeResult; }
        internal void ShowLog() { tabs.SelectedIndex = 4; }
        internal void RefreshLog(bool reset)
        {
            if (IsDisposed || tabs.SelectedIndex != 4) return;
            if (!Program.Preview) logs.RefreshFrom(Log.Store, reset);
            else if (reset) logs.ShowEntries("В предпросмотре журнал недоступен.", true);
        }
        void LoadSettings()
        {
            loading = true;
            enabled.Checked = app.Settings.Enabled; autoApply.Checked = app.Settings.AutoApply; notifications.Checked = app.Settings.NotifyFailures;
            directCovers.Checked = app.Settings.DirectCovers;
            startup.Checked = !Program.Preview && Integration.Startup;
            interval.Value = app.Settings.IntervalMinutes; timeout.Value = app.Settings.TimeoutSeconds; attempts.Value=app.Settings.AutoAttempts;
            logDays.Value = app.Settings.LogDays;
            LoadSources(app.Settings.SourceEntries);
            addresses.Text = String.Join(Environment.NewLine, app.Settings.ExtraIps);
            domains.Items.Clear();
            foreach (string name in Domains.Allowed.Concat(app.Settings.CustomDomains))
                domains.Items.Add(name, app.Settings.SelectedDomains.Contains(name));
            domainInput.Clear();
            loading = false;
        }
        public void SyncMode() { enabled.Checked = app.Settings.Enabled; }
        void AddSourceRow(SourceSpec source)
        {
            int index=sourceGrid.Rows.Add(source.Enabled,source.Name,SourceCatalog.Label(source.Kind),source.Address,"Ещё не проверялся");
            sourceGrid.Rows[index].Tag=source.Id;
        }
        void LoadSources(IEnumerable<SourceSpec> entries)
        {
            sourceGrid.Rows.Clear(); foreach(var source in entries) AddSourceRow(source);
        }
        public void SelectServer(string ip)
        {
            SyncResults();
            DataGridViewRow row;
            if (userNavigated || grid.FirstDisplayedScrollingRowIndex > 0 || !serverRows.TryGetValue(ip, out row)) return;
            grid.CurrentCell = row.Cells[0];
            row.Selected = true;
            ShowSelection();
        }
        void ShowSelection()
        {
            var selected = Selected();
            string text = selected == null ? "" : selected.Detail ?? "";
            if (resultDetail.Text != text) resultDetail.Text = text;
            apply.Enabled = !app.Busy && app.Installed && selected != null && selected.Good && !Program.Preview;
            apply.Text = selected != null && selected.Good && !Probe.IsComplete(selected) ? "Применить частично" : "Применить выбранный";
        }
        void SyncResults()
        {
            // Keep the actual row objects and their order while probes update.
            // A row may receive multiple updates for the same IP during CDN checks.
            updatingRows = true;
            try {
                if (app.Results.Count == 0) {
                    if (grid.Rows.Count > 0) grid.Rows.Clear();
                    serverRows.Clear(); userNavigated = false;
                } else {
                    int first = grid.FirstDisplayedScrollingRowIndex;
                    var anchor = first >= 0 ? grid.Rows[first] : null;
                    var active = new HashSet<string>(app.Results.Select(x => x.Ip));
                    foreach (var key in serverRows.Keys.Where(x => !active.Contains(x)).ToArray()) {
                        grid.Rows.Remove(serverRows[key]);
                        serverRows.Remove(key);
                    }
                    foreach (var result in app.Results) {
                        DataGridViewRow row;
                        string summary = !result.Good ? "Не прошёл проверку" : result.CheckingCovers && result.CoverTotal > 0 ? "API ОК · проверка обложек" :
                            result.CoverTotal > 0 && !result.CoverCheckComplete ? "API ОК · обложки не проверены" :
                            result.CoverTotal > 0 ? "API ОК · обложки " + result.CoverGood + "/" + result.CoverTotal :
                            "API ОК · " + UiText.DomainsChecked(result.WorkingDomains.Length);
                        string elapsed = (result.Milliseconds / 1000.0).ToString("0.0") + " с";
                        if (!serverRows.TryGetValue(result.Ip, out row)) {
                            row = grid.Rows[grid.Rows.Add(result.Ip, result.Source, summary, elapsed)];
                            serverRows.Add(result.Ip, row);
                        } else {
                            if (!Equals(row.Cells[1].Value, result.Source)) row.Cells[1].Value = result.Source;
                            if (!Equals(row.Cells[2].Value, summary)) row.Cells[2].Value = summary;
                            if (!Equals(row.Cells[3].Value, elapsed)) row.Cells[3].Value = elapsed;
                        }
                        row.Tag = result;
                        row.Cells[2].Style.ForeColor = result.Good ?
                            result.SkippedDomains.Length == 0 ? Theme.Green : Theme.Amber : Theme.Red;
                        row.Cells[2].ToolTipText = result.Detail;
                    }
                    if (anchor != null && anchor.Index >= 0 && anchor.Index != grid.FirstDisplayedScrollingRowIndex && grid.Height > grid.ColumnHeadersHeight)
                        grid.FirstDisplayedScrollingRowIndex = anchor.Index;
                }
            } finally { updatingRows = false; }
            ShowSelection();
        }
        internal void AddDomain()
        {
            string name = domainInput.Text.Trim();
            try {
                if (domains.Items.Cast<string>().Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("Этот домен уже есть в списке.");
                var names = Domains.ValidateCustom(domains.Items.Cast<string>().Skip(Domains.Allowed.Length).Concat(new[] { name }));
                domains.SelectedIndex = domains.Items.Add(names.Last(), true);
                domainInput.Clear();
            } catch (InvalidDataException error) {
                MessageBox.Show(this, error.Message, "Не удалось добавить домен", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            domainInput.Focus();
        }
        internal void RemoveDomain()
        {
            if (domains.SelectedIndex >= Domains.Allowed.Length) domains.Items.RemoveAt(domains.SelectedIndex);
        }
        void SelectDomains(string[] selection)
        {
            for (int i = 0; i < domains.Items.Count; i++) domains.SetItemChecked(i, selection.Contains(domains.Items[i].ToString()));
        }
        internal void Save()
        {
            if (loading || app.Busy) return;
            try {
                var value = app.Settings.Copy();
                value.Enabled = enabled.Checked; value.AutoApply = autoApply.Checked; value.NotifyFailures = notifications.Checked;
                value.DirectCovers = directCovers.Checked;
                value.IntervalMinutes = (int)interval.Value; value.TimeoutSeconds = (int)timeout.Value; value.AutoAttempts=(int)attempts.Value;
                value.LogDays = (int)logDays.Value;
                value.CustomDomains = domains.Items.Cast<string>().Skip(Domains.Allowed.Length).ToArray();
                value.SelectedDomains = domains.CheckedItems.Cast<string>().ToArray();
                sourceGrid.EndEdit();
                value.SourceEntries=sourceGrid.Rows.Cast<DataGridViewRow>().Select(row=>new SourceSpec {
                    Id=Convert.ToString(row.Tag),Enabled=Convert.ToBoolean(row.Cells["on"].Value),
                    Name=Convert.ToString(row.Cells["name"].Value),Kind=SourceCatalog.Kind(Convert.ToString(row.Cells["kind"].Value)),
                    Address=Convert.ToString(row.Cells["address"].Value)
                }).ToList();
                value.ExtraIps = addresses.Lines; value.Validate();
                if (!Program.Preview) { Integration.Startup = startup.Checked; value.Save(); }
                bool retentionChanged = app.Settings.LogDays != value.LogDays;
                app.Settings = value;
                if (retentionChanged) app.MaintainLog();
                SourceCatalog.Status.Clear();
                app.NextCheck = value.Enabled ? DateTime.Now.AddSeconds(2) : DateTime.MaxValue;
                app.Status = value.Enabled ? "Настройки сохранены" : "Автообновление на паузе";
                app.Detail = !value.Enabled ? "Настройки сохранены. Автопроверки выключены." :
                    app.Installed ? "Проверка с новыми настройками начнётся через несколько секунд." : "Для автопроверок установите помощника.";
                app.Refresh();
            } catch (Exception e) { MessageBox.Show(e.Message, "Проверьте настройки", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
        public void RefreshStatus()
        {
            if (IsDisposed) return;
            status.Text = Program.Preview ? "Предпросмотр" : app.Status;
            status.ForeColor = app.HasError ? Theme.Red : app.HasWarning ? Theme.Amber : app.Settings.Enabled ? Theme.Green : Theme.Muted;
            detail.Text = Program.Preview ? "В этом режиме программа не меняет настройки, автозапуск и файл hosts." : app.Detail;
            schedule.Text = (String.IsNullOrEmpty(app.Settings.LastCheck) ? "Проверок ещё не было" : "Последняя проверка " + app.Settings.LastCheck) +
                "     ·     " + (app.Applying ? "Обновление hosts" : app.Busy ? "Идёт проверка" : !app.Settings.Enabled ? "Автопроверки на паузе" :
                !app.Installed ? "Автопроверки начнутся после установки помощника" : "Следующая проверка в " + app.NextCheck.ToString("HH:mm"));
            installed.Text = app.Installed ? "● Помощник установлен" : "○ Помощник ещё не установлен";
            install.Text = app.Installed ? "Обновить помощника" : "Установить помощника и включить автозапуск";
            install.Enabled = !app.Busy && !Program.Preview; save.Enabled = !app.Busy;
            off.Enabled = restore.Enabled = uninstall.Enabled = app.Installed && !app.Busy && !Program.Preview;
            startup.Enabled = app.Installed && !app.Busy;
            check.Enabled = !app.Busy && !Program.Preview; cancel.Enabled = app.CanCancel;
            sourceGrid.ReadOnly=app.Busy;
            foreach(DataGridViewRow row in sourceGrid.Rows) {
                string response;
                row.Cells["result"].Value=!Convert.ToBoolean(row.Cells["on"].Value)?"Отключён":
                    SourceCatalog.Status.TryGetValue(Convert.ToString(row.Tag),out response)?response:"Ещё не проверялся";
            }
            SyncResults();
            if (Program.Preview) { hostsPreview.Text = "В режиме предпросмотра программа не открывает файл hosts."; return; }
            try {
                string entries = HostsText.ExtractSpotify(HostsText.Read(Paths.Hosts).Text);
                string text = "Записи Spotify в файле hosts\r\n" + (entries.Length == 0 ? "Перенаправлений нет. Адреса определяет DNS." : entries);
                if (hostsPreview.Text != text) hostsPreview.Text = text;
            } catch (Exception e) { hostsPreview.Text = e.Message; }
        }
    }
}
