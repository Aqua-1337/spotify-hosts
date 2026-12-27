using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    static class Theme
    {
        public const int Inset = 18;
        public const int Gap = 8;
        public static readonly Color Background = Color.FromArgb(17, 20, 25);
        public static readonly Color Panel = Color.FromArgb(26, 31, 38);
        public static readonly Color Border = Color.FromArgb(49, 58, 68);
        public static readonly Color Text = Color.FromArgb(234, 239, 243);
        public static readonly Color Muted = Color.FromArgb(153, 166, 179);
        public static readonly Color Green = AppIcon.Green;
        public static readonly Color Blue = Color.FromArgb(82, 170, 255);
        public static readonly Color Amber = Color.FromArgb(251, 191, 36);
        public static readonly Color Red = Color.FromArgb(248, 113, 113);
        public static Button Button(string text, bool primary)
        {
            var b = new AppButton { Text = text, AutoSize = true, Height = 36, MinimumSize = new Size(90, 36),
                Margin = new Padding(0, 0, Gap, Gap),
                Padding = new Padding(12, 3, 12, 3), FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Green : Panel, ForeColor = primary ? Background : Text };
            b.FlatAppearance.BorderColor = primary ? Green : Border; return b;
        }
        public static Label Label(string text, float size, Color color)
        {
            return new AlignedLabel { Text = text, ForeColor = color, AutoSize = true, UseMnemonic = false,
                Font = new Font("Segoe UI", size), Margin = new Padding(0, 0, 0, Gap) };
        }
    }

    class TrayContext : ApplicationContext
    {
        public Settings Settings;
        internal readonly UpdateSession Updates = new UpdateSession();
        internal WorkerInfo Worker = WorkerInfo.Missing;
        public bool Installed { get { return Worker.Ready; } }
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
        readonly RegisteredWaitHandle showWait, exitWait;
        readonly Control dispatcher = new Control();
        CheckSession cancellation;
        MainForm form;
        int failures;
        Color iconColor;
        ProbeResult lastResult;
        bool exitRequested;
        string pendingSelection;
        string[] pendingRegions;
        bool pendingMode;
        bool WindowShown { get { return form != null && !form.IsDisposed && form.Visible && form.WindowState != FormWindowState.Minimized; } }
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
            if (!Program.Preview) Worker = Integration.InspectWorker();
            if (Installed && Settings.ResumeAfterHelperInstall(false)) {
                try { Settings.Save(); }
                catch (Exception e) { Log.Write("Не удалось сохранить настройку автопроверок. " + e.Message); }
            }
            if (!Installed && !Program.Preview) NextCheck = DateTime.MaxValue;
            if (!Settings.Enabled) { Status = "Автопроверки на паузе"; NextCheck = DateTime.MaxValue; }
            if (!Program.Preview && File.Exists(Paths.UserFile("last-result.json"))) {
                try {
                    var previous = Json.Read<ProbeResult>(Paths.UserFile("last-result.json"));
                    if (previous.Good && previous.Routes != null && previous.Routes.Count>0) {
                        Results.Add(previous);
                        lastResult = previous;
                        Status = UiText.WithCovers("Последняя проверка", previous);
                        Detail = "При последней проверке API Spotify был доступен.";
                    }
                } catch (Exception e) { Log.Write("Не удалось прочитать результат прошлой проверки. " + e.Message); }
            }
            if (!Program.Preview) {
                try {
                    string current = DomainRouting.ActiveIp(HostsText.ExtractSpotify(HostsText.Read(Paths.Hosts).Text), Settings.LastIp);
                    if (current.Length > 0) Settings.LastIp = current;
                } catch (Exception e) { Log.Write(e.Message); }
            }
            menu = new ContextMenuStrip { BackColor = Theme.Panel, ForeColor = Theme.Text, ShowImageMargin = false };
            checkItem = Add("Проверить сейчас", async () => await Check(true));
            cancelItem = Add("Остановить проверку", Cancel);
            menu.Items.Add(new ToolStripSeparator());
            pauseItem = Add("Приостановить автопроверки", TogglePause);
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
            // A second launch and the installer's shutdown request both signal
            // events. Neither needs to wake the tray once per second for polling.
            showWait = ThreadPool.RegisterWaitForSingleObject(Program.ShowEvent,
                (s,t) => Post(ShowSettings),null,Timeout.Infinite,false);
            exitWait = ThreadPool.RegisterWaitForSingleObject(Program.ExitEvent,
                (s,t) => Post(() => { exitRequested = true; if (!Applying) Quit(); }),null,Timeout.Infinite,false);
            timer = new System.Windows.Forms.Timer();
            timer.Tick += async (s, e) => {
                timer.Stop();
                if (!Program.Preview && DateTime.Now >= nextLogCleanup) MaintainLog();
                if (WindowShown && form.LogOpen) form.RefreshLog(false);
                if (!Program.Preview && Installed && !Busy && Settings.Enabled && DateTime.Now >= NextCheck) await Check(false);
                ScheduleWake();
            };
            Refresh();
            if (show) ShowSettings();
            if (!Program.Preview && Settings.CheckUpdates)
                dispatcher.BeginInvoke((Action)(() => CheckUpdates(false)));
        }
        void Post(Action action)
        {
            try { dispatcher.BeginInvoke((Action)(() => { if (!Exiting) action(); })); }
            catch (InvalidOperationException) { /* The tray has already closed. */ }
        }
        internal void ScheduleWake()
        {
            if (timer == null || Exiting) return;
            if (exitRequested && !Applying) { Post(Quit); return; }
            bool logOpen = WindowShown && form.LogOpen;
            if (Program.Preview && !logOpen) { timer.Stop(); return; }
            DateTime due = Program.Preview ? DateTime.MaxValue : nextLogCleanup;
            if (Installed && Settings.Enabled && !Busy && NextCheck < due) due = NextCheck;
            // Recheck wall time occasionally after sleep or a system clock change.
            timer.Interval = (int)Math.Max(20,Math.Min(logOpen ? 1000 : 300000,(due-DateTime.Now).TotalMilliseconds));
            timer.Start();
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
        internal Color TrayColor
        {
            get {
                if (Busy) return Theme.Blue;
                if (!Settings.Enabled) return Theme.Muted;
                if (HasError || failures > 0) return Theme.Red;
                // The overview also warns about skipped optional API domains.
                // Only missing covers in the active profile turn the tray amber.
                if (lastResult != null && lastResult.CoverGood < lastResult.CoverTotal &&
                    Domains.Covers.Any(name => Settings.SelectedDomains.Contains(name) &&
                        !lastResult.Routes.ContainsKey(name))) return Theme.Amber;
                return Theme.Green;
            }
        }
        public void Refresh()
        {
            if (tray == null) { if (Changed != null) Changed(); return; }
            if (Exiting) return;
            Color color = TrayColor;
            int size = SystemInformation.SmallIconSize.Width;
            if (color != iconColor || tray.Icon == null || tray.Icon.Width != size) {
                var previous = tray.Icon;
                tray.Icon = AppIcon.Tray(color,size);
                if (previous != null) previous.Dispose();
                iconColor = color;
            }
            string tip = "Spotify Hosts · " + Status;
            if (tip.Length > 63) tip = tip.Substring(0,63);
            if (tray.Text != tip) tray.Text = tip;
            if (menu.Visible) UpdateMenu();
            if (WindowShown && Changed != null) Changed();
            ScheduleWake();
        }
        void UpdateMenu()
        {
            checkItem.Enabled = !Busy;
            cancelItem.Enabled = CanCancel;
            pauseItem.Text = Settings.Enabled ? "Приостановить автопроверки" : "Включить автопроверки";
            pauseItem.Enabled = !Applying;
            disableItem.Enabled = restoreItem.Enabled = Installed && !Busy && !Program.Preview;
        }
        public void ShowSettings()
        {
            if (!Program.Preview && form != null && !Busy) {
                bool wasReady = Installed;
                Worker = Integration.InspectWorker();
                if (!wasReady && Installed && Settings.Enabled) NextCheck = DateTime.Now.AddSeconds(2);
            }
            if (form == null || form.IsDisposed) {
                form = new MainForm(this);
                bool minimized = false;
                form.VisibleChanged += (s,e) => ScheduleWake();
                form.SizeChanged += (s,e) => {
                    if (minimized == (form.WindowState == FormWindowState.Minimized)) return;
                    bool restored = minimized && WindowShown;
                    minimized = form.WindowState == FormWindowState.Minimized;
                    if (restored) RefreshWindow(false);
                    else ScheduleWake();
                };
            }
            form.Show(); form.WindowState = FormWindowState.Normal; form.Activate();
            RefreshWindow(true);
        }
        void RefreshWindow(bool resetLog)
        {
            if (!WindowShown || Exiting) return;
            if (pendingRegions != null) { form.SyncRegions(pendingRegions); pendingRegions=null; }
            if (pendingMode) { form.SyncMode(); pendingMode=false; }
            form.RefreshStatus();
            if (pendingSelection != null) { form.SelectServer(pendingSelection); pendingSelection=null; }
            form.RefreshLog(resetLog);
            form.SyncUpdates();
            ScheduleWake();
        }
        internal async void CheckUpdates(bool manual)
        {
            if (Program.Preview || Exiting) return;
            var task = Updates.Run(Settings.CheckUpdates, manual, ct => ReleaseCheck.LatestFor(new Version(Paths.Version), ct));
            if (WindowShown) form.SyncUpdates();
            await task;
            if (!Exiting && WindowShown) form.SyncUpdates();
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
        static string ReadEntries()
        {
            try { return HostsText.ExtractSpotify(HostsText.Read(Paths.Hosts).Text); }
            catch (Exception e) { Log.Write("Не удалось прочитать hosts. " + e.Message); return ""; }
        }

        async Task RefreshRegions(CancellationToken token)
        {
            if (!SpotifyRegions.ShouldRefresh(Settings)) return;
            Status = "Получение списка серверов Spotify";
            Detail = "Обновляем региональные домены для связи с Discord.";
            Refresh();
            string[] names;
            try {
                names = await SpotifyRegions.Fetch(Math.Min(5, Settings.TimeoutSeconds), token);
            } catch (OperationCanceledException) { throw; }
            catch (Exception e) {
                token.ThrowIfCancellationRequested();
                Log.Write("Список серверов Spotify недоступен. Проверим сохранённые домены. " + e.Message);
                return;
            }
            token.ThrowIfCancellationRequested();
            var value = Settings.Copy();
            if (!SpotifyRegions.Merge(value, names)) return;
            // The worker independently reads this approved set from disk before applying routes.
            value.Save();
            var previous = Settings.RegionalDomains;
            Settings = value;
            if (WindowShown) form.SyncRegions(previous);
            else if (form != null && pendingRegions == null) pendingRegions=previous;
            Log.Write("Список региональных серверов Spotify обновлён. " + String.Join(", ", names));
        }
        public void TogglePause()
        {
            if (Applying) return;
            Settings.Enabled = !Settings.Enabled;
            if (!Settings.Enabled) {
                Cancel(); Status = "Автопроверки на паузе";
                Detail = "Записи в hosts остались прежними. Проверку можно запустить вручную."; NextCheck = DateTime.MaxValue;
            } else {
                Status = "Автопроверки включены";
                Detail = Installed ? "Проверка начнётся через несколько секунд." : "Проверьте раздел «Помощник и автозапуск» в настройках.";
                NextCheck = DateTime.Now.AddSeconds(2);
            }
            if (!Program.Preview) Settings.Save();
            if (WindowShown) form.SyncMode(); else pendingMode = form != null;
            Refresh();
        }
        public void Cancel()
        {
            if(CanCancel) cancellation.Cancel(()=>{
                Status="Отмена проверки…"; Detail="Записи в hosts останутся прежними."; Refresh();
            });
        }
        public async Task Check(bool manual)
        {
            if (Busy || Program.Preview) return;
            if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) {
                HasError = true;
                Status = "Нет подключения к сети";
                Detail = "Подключитесь к сети и нажмите «Проверить сейчас». Записи в hosts не изменились.";
                NextCheck = Settings.Enabled ? DateTime.Now.AddMinutes(Settings.IntervalMinutes) : DateTime.MaxValue;
                Refresh(); return;
            }
            Busy = true; Applying = false; Results.Clear();
            var run = new CheckSession(); cancellation=run;
            var token = run.Token;
            HasError = false; HasWarning=false;
            Status = "Идёт проверка серверов";
            Detail = "Программа обновляет список адресов.";
            string activeIp = DomainRouting.ActiveIp(ReadEntries(), Settings.LastIp);
            if (activeIp.Length > 0) UpdateResult(DomainRouting.Pending(activeIp, Settings, "Ожидает проверки"));
            Refresh();
            try {
                await RefreshRegions(token);
                token.ThrowIfCancellationRequested();
                var snapshot = Settings.Copy();
                if (activeIp.Length > 0) snapshot.LastIp = activeIp;
                int roundNumber=0;
                ProbeResult currentRoute=null;
                Func<CancellationToken,Task<List<ProbeResult>>> scan=async ct=>{
                    int round=++roundNumber;
                    string prefix=manual?"":"Попытка "+round+" из "+(snapshot.AutoAttempts==0?"∞":snapshot.AutoAttempts.ToString())+" · ";
                    if(!manual) {
                        Status=prefix+"Проверка текущего подключения";
                        Detail="Проверяем адреса, которые Windows использует сейчас. Они могут отличаться для разных доменов.";
                        if (activeIp.Length > 0) UpdateResult(DomainRouting.Pending(activeIp, snapshot, "Проверка hosts и DNS…"));
                        Refresh();
                        currentRoute=await CurrentRoute.Check(snapshot,ct);
                        ct.ThrowIfCancellationRequested();
                        if (currentRoute.Good && activeIp.Length == 0) snapshot.LastIp=currentRoute.Ip;
                    }
                    string comparison = manual ? "" : currentRoute.Good ?
                        UiText.WithCovers("Текущее подключение работает", currentRoute) + ". " :
                        "Текущее подключение не прошло проверку. ";
                    if (activeIp.Length > 0) UpdateResult(DomainRouting.Pending(activeIp, snapshot, "В очереди на проверку API"));
                    Status = prefix + "Поиск адресов";
                    Detail = comparison + "Собираем адреса из включённых источников.";
                    Refresh();
                    Action<ProbeResult> progress=result=>Dispatch(()=>{
                        if(!Object.ReferenceEquals(cancellation,run) || !run.AcceptsProgress || !Busy || Applying || round!=roundNumber) return;
                        UpdateResult(result);
                        Detail = comparison + (result.CheckingAlternatives ? "Для пропущенных доменов проверяем другие IP." :
                            result.CheckingCovers ? "Проверяем загрузку обложек." :
                            "Результаты появляются по мере ответа серверов.");
                        Status=prefix+(result.CheckingAlternatives ? "Подбор IP для пропущенных доменов" :
                            result.CheckingCovers && result.CoverTotal > 0 ?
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
                    RememberApplied(best);
                    if (best.SkippedDomains.Length > 0)
                        Detail += " Для части доменов не нашлось IP. Список под таблицей.";
                } else if(keepCurrent) {
                    Status=UiText.WithCovers("Текущий маршрут сохранён", currentRoute);
                    var notWritten = DomainRouting.Missing(ReadEntries(),best.Routes.Keys);
                    Detail = notWritten.Length == 0 ? UiText.AfterAttempts(outcome.Attempts)+" не нашлось варианта лучше. Файл hosts не изменился." :
                        "Файл hosts не изменился. В нём нет записей " + UiText.ForDomains(notWritten.Length) +
                        " из найденного маршрута. Чтобы записать их, выберите сервер и нажмите «" +
                        (complete ? "Применить выбранный" : "Применить частично") + "».";
                    HasWarning=currentRoute.CoverGood<currentRoute.CoverTotal;
                    Settings.LastIp=currentRoute.Ip;
                    Settings.LastCoverIps=currentRoute.Routes.Where(x=>Domains.Covers.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
                } else {
                    Status = UiText.WithCovers("Проверка завершена", best);
                    var missing=best.SkippedDomains.Where(x=>Domains.Covers.Contains(x)).ToArray();
                    Detail = missing.Length > 0 ? "Не удалось загрузить обложки с " + String.Join(", ",missing) + ". " : "";
                    Detail += !Installed ? "Для записи в hosts проверьте раздел «Помощник и автозапуск» в настройках." :
                        !complete ? "Файл hosts не изменился. Чтобы использовать найденные адреса, нажмите «Применить частично»." :
                        "Выберите сервер в таблице и нажмите «Применить выбранный».";
                }
                NextCheck = Settings.Enabled ? DateTime.Now.AddMinutes(Settings.IntervalMinutes) : DateTime.MaxValue;
                Log.Write(Status + ". " + Detail + NextCheckNote());
                Settings.Save();
                lastResult = keepCurrent ? currentRoute : best;
                Json.Write(Paths.UserFile("last-result.json"),lastResult);
                if (WindowShown) form.SelectServer(best.Ip); else if (form != null) pendingSelection = best.Ip;
            } catch (OperationCanceledException) {
                Status = Settings.Enabled ? "Проверка остановлена" : "Автопроверки на паузе";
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
                Results.RemoveAll(x => x.PendingStatus != null);
                run.Dispose(); Busy = false; Applying = false;
                if(Object.ReferenceEquals(cancellation,run)) cancellation=null;
                Refresh();
            }
        }
        string NextCheckNote()
        {
            return Settings.Enabled && Installed ? " Следующая проверка в " + NextCheck.ToString("HH:mm") + "." : "";
        }
        void RememberApplied(ProbeResult result)
        {
            lastResult = result;
            failures = 0;
            Settings.LastIp = result.Ip;
            Settings.LastSourceIp = result.Ip;
            Settings.LastSource = result.Source;
            Settings.LastCoverIps = result.Routes.Where(x=>Domains.Covers.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
            Status = UiText.WithCovers("Маршрут применён", result);
            HasWarning = !Probe.IsComplete(result) || result.SkippedDomains.Length > 0;
        }
        public async Task Change(string action, ProbeResult selected)
        {
            if (Busy || Program.Preview) return;
            bool apply = action == "apply";
            var run = new CheckSession();
            cancellation = run;
            Busy = true; Applying = !apply; HasError = HasWarning = false;
            var watch = Stopwatch.StartNew();
            try {
                if (apply) {
                    if (selected == null || !selected.Good || !selected.CoverCheckComplete)
                        throw new InvalidOperationException("Выберите сервер с готовым результатом проверки.");
                    var snapshot = Settings.Copy();
                    if (!new HashSet<string>(snapshot.SelectedDomains).SetEquals(selected.Routes.Keys.Concat(selected.SkippedDomains)))
                        throw new InvalidOperationException("Список доменов изменился. Нажмите «Проверить сейчас».");
                    Status = "Проверка выбранных адресов";
                    Detail = "Сервер " + selected.Ip + ". Проверяем только найденные IP. Файл hosts пока не меняется.";
                    Refresh();
                    var verified = await CurrentRoute.Recheck(selected, snapshot, run.Token);
                    run.Token.ThrowIfCancellationRequested();
                    Log.Write("Проверка выбранных адресов " + selected.Ip + " заняла " + watch.Elapsed.TotalSeconds.ToString("0.0") + " с.");
                    if (!verified.Good || verified.Routes.Count != selected.Routes.Count) {
                        UpdateResult(verified);
                        throw new IOException("Часть адресов не прошла повторную проверку. Файл hosts не изменился. Подробности под таблицей.");
                    }
                    selected = verified;
                }
                run.Token.ThrowIfCancellationRequested();
                Applying = true;
                Status = "Обновление файла hosts…";
                Detail = apply ? "Помощник записывает проверенные адреса Spotify." : "Помощник обновляет записи Spotify.";
                Refresh();
                watch.Restart();
                Detail = await Integration.ChangeHosts(action, apply ? selected.Ip : null,
                    apply ? selected.WorkingDomains : Settings.SelectedDomains, apply ? selected.Routes : null);
                Log.Write("Помощник обновил hosts за " + watch.Elapsed.TotalSeconds.ToString("0.0") + " с.");
                if (apply) {
                    RememberApplied(selected);
                    if (selected.SkippedDomains.Length > 0) Detail += " Пропущено доменов " + selected.SkippedDomains.Length + ".";
                } else {
                    Settings.Enabled = false; Settings.LastIp = ""; NextCheck = DateTime.MaxValue;
                    if (WindowShown) form.SyncMode(); else pendingMode = form != null;
                    Status = action == "disable" ? "Перенаправления выключены" : "Исходные записи восстановлены";
                }
                Settings.Save();
                if (apply) Json.Write(Paths.UserFile("last-result.json"),selected);
            } catch (OperationCanceledException) {
                Status = Settings.Enabled ? "Проверка остановлена" : "Автопроверки на паузе";
                Detail = "Записи в hosts не изменились.";
            } catch (Exception e) {
                HasError = true;
                Status = Applying ? "Не удалось обновить файл hosts" : "Не удалось применить маршрут";
                Detail = e.Message; Log.Write(Detail);
            } finally {
                cancellation = null; run.Dispose();
                Busy = Applying = false; Refresh();
            }
        }
        public void Quit()
        {
            if (Exiting) return;
            if (Applying) { ShowSettings(); return; }
            Exiting = true;
            showWait.Unregister(null); exitWait.Unregister(null);
            Updates.Cancel();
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
        readonly ScrollGrid grid, sourceGrid;
        readonly TextBox domainInput;
        readonly ScrollText resultDetail, hostsPreview, addresses;
        readonly LogView logs;
        readonly CheckBox enabled, autoApply, notifications, startup, directCovers, directApi, alternativeIps, checkUpdates;
        readonly NumericUpDown interval, timeout, attempts, logDays;
        readonly DomainGrid domains;
        readonly Button check, cancel, apply, save, install, off, restore, uninstall, saveDomains;
        readonly Button resetSettings, resetDomains, sourceDefaults, sourceSave, sourceAdd, sourceRemove;
        readonly EditorPage settingsPage, domainsPage, sourcesPage;
        readonly Label domainNote;
        readonly PageDeck tabs;
        readonly LinkLabel updateLink;
        readonly Button checkUpdateNow;
        readonly Label updateState;
        ReleaseCheck update;
        bool loading, changingWorker, workerError;
        readonly System.Windows.Forms.Timer workerNotice = new System.Windows.Forms.Timer { Interval = 3000 };
        readonly Label saveState;
        string workerFeedback;
        bool updatingRows, userNavigated;
        bool readHostsDuringCheck;
        bool draggingWindow, refreshAfterDrag, compactActions;
        bool partialSelection;
        internal string ActiveIp = "";
        readonly Dictionary<string, DataGridViewRow> serverRows = new Dictionary<string, DataGridViewRow>();
        public MainForm(TrayContext context)
        {
            // All layout constants below are logical pixels at 100% (96 DPI).
            // Defer the first scaling pass until the entire control tree exists.
            SuspendLayout();
            app = context;
            Text = "Spotify Hosts " + Paths.Version + (Program.Preview ? " · предпросмотр" : "");
            Icon = AppIcon.Window(DeviceDpi);
            Size = new Size(960, 800); MinimumSize = new Size(900, 740);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Background; ForeColor = Theme.Text; Font = new Font("Segoe UI", 10);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, RowCount = 1, Padding = new Padding(Theme.Inset+22, 12, Theme.Inset+22, 12) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var title = Theme.Label("Spotify Hosts", 24, Theme.Text); title.Font = new Font("Segoe UI Semibold", 24);
            title.Dock = DockStyle.Fill; title.Margin = Padding.Empty; header.Controls.Add(title, 0, 0);
            updateLink = new LinkLabel {
                AutoSize = true, Font = new Font("Segoe UI", 9), ForeColor = Theme.Green,
                LinkColor = Theme.Green, ActiveLinkColor = Theme.Text, VisitedLinkColor = Theme.Green,
                LinkBehavior = LinkBehavior.HoverUnderline, TextAlign = ContentAlignment.MiddleRight,
                Anchor = AnchorStyles.Right, Margin = new Padding(10, 0, 0, 0), TabStop = false
            };
            header.Controls.Add(updateLink, 1, 0);
            // The window caption already shows the name on short displays.
            bool compactHeader = false;
            Action fitHeader = () => {
                bool compact = ClientSize.Height < Font.Height*24;
                compactHeader = compact;
                title.Visible = !compact;
                int pad = compact ? 0 : 12*DeviceDpi/96;
                header.Padding = new Padding(header.Padding.Left,pad,header.Padding.Right,pad);
                if (update != null) SetUpdateCaption(compact);
                header.Visible = !compact || update != null;
            };
            ClientSizeChanged += (s,e) => { if (!draggingWindow && compactHeader != (ClientSize.Height < Font.Height*24)) fitHeader(); };
            ResizeEnd += (s,e) => { if (compactHeader != (ClientSize.Height < Font.Height*24)) fitHeader(); };
            FontChanged += (s,e) => fitHeader();
            updateLink.TextChanged += (s,e) => fitHeader();
            tabs = new PageDeck { Dock = DockStyle.Fill };
            var overview = Page("Обзор"); var options = Page("Настройки"); var routing = Page("Домены и IP");
            var sourcePage=Page("Источники"); var history = Page("Журнал");
            tabs.TabPages.AddRange(new[] { overview, options, routing, sourcePage, history });
            var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22, 0, 22, 18) };
            content.Controls.Add(tabs); content.Controls.Add(tabs.CreateStrip()); Controls.Add(content); Controls.Add(header);

            var home = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(Theme.Inset) };
            home.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int row = 0; row < 4; row++) home.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            home.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            updateLink.LinkClicked += (s,e) => {
                if (update == null || Program.Preview) return;
                try { Process.Start(new ProcessStartInfo(update.Page) { UseShellExecute = true }); }
                catch (Exception) {
                    MessageBox.Show(this, "Не удалось открыть браузер. Страница обновления на GitHub\r\n" + update.Page,
                        "Spotify Hosts", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            status = Theme.Label("", 16, Theme.Green); status.Dock = DockStyle.Fill;
            detail = Theme.Label("", 10, Theme.Muted); detail.Dock = DockStyle.Fill;
            schedule = Theme.Label("", 9, Theme.Muted); schedule.Dock = DockStyle.Fill;
            var actions = ActionBar();
            check = Theme.Button("Проверить сейчас", true); check.Click += async (s, e) => await app.Check(true);
            cancel = Theme.Button("Остановить", false); cancel.Click += (s, e) => app.Cancel();
            apply = Theme.Button("Применить выбранный", false); apply.Click += async (s, e) => await app.Change("apply", Selected());
            actions.Controls.AddRange(new Control[] { check, cancel, apply });
            grid = new ScrollGrid { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false, BackgroundColor = Theme.Background, EnableHeadersVisualStyles = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, GridColor = Theme.Border };
            grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Panel; grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Muted;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            grid.DefaultCellStyle.BackColor = Theme.Background; grid.DefaultCellStyle.ForeColor = Theme.Text;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(40, 64, 55); grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
            grid.Columns.Add("ip", "Сервер"); grid.Columns.Add("source", "Источник"); grid.Columns.Add("state", "Результат"); grid.Columns.Add("time", "Время");
            grid.Columns[0].FillWeight = 80; grid.Columns[1].FillWeight = 130;
            grid.Columns[2].FillWeight = 180; grid.Columns[3].FillWeight = 34;
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            grid.Columns[3].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            grid.CurrentCellChanged += (s, e) => { if (!updatingRows) ShowSelection(); };
            grid.Scroll += (s, e) => { if (!updatingRows) userNavigated = true; };
            grid.CellMouseDown += (s, e) => userNavigated = true;
            grid.KeyDown += (s, e) => userNavigated = true;
            resultDetail = new ScrollText(); resultDetail.ReadOnly = true;
            hostsPreview = new ScrollText(); hostsPreview.ReadOnly = true;
            var panes = new OverviewPanes(grid.WithTracks(), resultDetail.WithTrack(), hostsPreview.WithTrack(), app.Settings, (top, bottom) => {
                if (app.Settings.OverviewTop == top && app.Settings.OverviewBottom == bottom) return;
                app.Settings.OverviewTop = top; app.Settings.OverviewBottom = bottom;
                if (!Program.Preview) {
                    try { app.Settings.Save(); }
                    catch (Exception e) { Log.Write("Не удалось сохранить размеры панелей. " + e.Message); }
                }
            });
            panes.Margin = Padding.Empty;
            home.Controls.Add(status, 0, 0); home.Controls.Add(detail, 0, 1); home.Controls.Add(schedule, 0, 2);
            home.Controls.Add(actions, 0, 3); home.Controls.Add(panes, 0, 4);
            // Only the three panes scroll. Keep the overview anchored even if a
            // transient layout (a DPI change or wrapped status) needs more space.
            overview.AutoScroll = false;
            overview.Controls.Add(home);
            FitOverview(home,actions,panes);

            var settings = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false,
                Margin = Padding.Empty, Padding = new Padding(Theme.Inset) };
            installed = Theme.Label("", 10, Theme.Text);
            workerNotice.Tick += (s,e) => ClearWorkerNotice();
            install = Theme.Button("Установить", false);
            install.Click += async (s,e) => await ChangeWorker(false);
            enabled = CheckBox("Автоматически проверять серверы"); autoApply = CheckBox("Автоматически применять проверенный маршрут");
            startup = CheckBox("Запускать Spotify Hosts при входе в Windows"); notifications = CheckBox("Сообщать, если три проверки подряд не дали результата");
            checkUpdates = CheckBox("Проверять обновления при запуске");
            directCovers = CheckBox("Искать прямые IP для обложек через DNS");
            directApi = CheckBox("Проверять прямые IP для API Spotify через DNS");
            alternativeIps = CheckBox("Подбирать другой IP для каждого пропущенного домена");
            checkUpdateNow = Theme.Button("Проверить обновления", false);
            checkUpdateNow.Click += (s, e) => app.CheckUpdates(true);
            checkUpdates.CheckedChanged += (s, e) => SetUpdatePreference();
            updateState = Theme.Label("", 9, Theme.Muted);
            interval = SettingsRow.Number(15,1440,15);
            timeout = SettingsRow.Number(3,20,1);
            attempts = SettingsRow.Number(0,100,1);
            logDays = SettingsRow.Number(0,365,1);
            var clearLog = Theme.Button("Очистить журнал", false);
            clearLog.MinimumSize = new Size(205,36);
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
            save = Theme.Button("Сохранить настройки", true); save.Click += (s, e) => Save();
            off = Theme.Button("Отключить перенаправления Spotify", false); off.Click += async (s, e) => { await app.Change("disable", null); LoadSettings(); };
            restore = Theme.Button("Вернуть исходные записи Spotify", false); restore.Click += async (s, e) => { await app.Change("restore", null); LoadSettings(); };
            off.MinimumSize = restore.MinimumSize = new Size(288,36);
            uninstall = Theme.Button("Отключить помощника", false);
            uninstall.Click += async (s,e) => await ChangeWorker(true);
            settings.Controls.AddRange(new Control[] {
                SettingsRow.Section("Проверка серверов", true),
                enabled, autoApply, notifications,
                new SettingsRow("Интервал проверок, мин", interval),
                new SettingsRow("Время ожидания ответа, с", timeout),
                new SettingsRow("Попыток за цикл (0 = без ограничений)", attempts),
                SettingsRow.Section("Поиск адресов"),
                directCovers, directApi, alternativeIps,
                SettingsRow.Section("Обновления программы"),
                checkUpdates, new SettingsRow(updateState,checkUpdateNow),
                SettingsRow.Section("Журнал"),
                new SettingsRow("Срок хранения, дней (0 = без автоочистки)", logDays),
                clearLog,
                SettingsRow.Section("Помощник и автозапуск"),
                startup, new SettingsRow(installed, install),
                new SettingsRow("Автозапуск тоже отключится", uninstall),
                SettingsRow.Section("Файл hosts"),
                new SettingsRow("Spotify снова будет использовать DNS", off),
                new SettingsRow("Из первой резервной копии", restore)
            });
            saveState = Theme.Label("",9,Theme.Green);
            resetSettings = Theme.Button("Вернуть по умолчанию",false);
            resetSettings.Click += (s,e) => ConfirmReset(Editor.Settings);
            settingsPage = new EditorPage(options,settings,app.Cancel,save,resetSettings,saveState);

            var routes = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(Theme.Inset), ColumnCount = 2, RowCount = 7 };
            routes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); routes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            routes.RowStyles.Add(new RowStyle(SizeType.AutoSize)); routes.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
            routes.RowStyles.Add(new RowStyle(SizeType.AutoSize)); routes.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            routes.RowStyles.Add(new RowStyle(SizeType.AutoSize)); routes.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            routes.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var presets = ActionBar();
            var recommended = Theme.Button("Основные + обложки", false);
            var coreOnly = Theme.Button("Только основные", false);
            recommended.Click += (s, e) => SelectProfile(true);
            coreOnly.Click += (s, e) => SelectProfile(false);
            saveDomains = Theme.Button("Сохранить домены и IP", true);
            saveDomains.Click += (s, e) => Save(Editor.Domains);
            resetDomains = Theme.Button("Вернуть по умолчанию",false);
            resetDomains.Click += (s,e) => ConfirmReset(Editor.Domains);
            presets.Controls.AddRange(new Control[] { recommended, coreOnly });
            routes.Controls.Add(presets, 0, 0); routes.SetColumnSpan(presets, 2);
            domains = new DomainGrid();
            var domainTable = domains.WithTracks();
            routes.Controls.Add(domainTable, 0, 1); routes.SetColumnSpan(domainTable, 2);
            domainInput = new TextBox { BackColor = Theme.Background, ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas",10) };
            domainInput.Anchor = AnchorStyles.Left; domainInput.AccessibleName = "Свой домен Spotify";
            var addDomain = Theme.Button("Добавить домен", false);
            var removeDomain = Theme.Button("Удалить домен", false);
            removeDomain.Margin = new Padding(0,0,0,Theme.Gap);
            domainInput.Margin = new Padding(0,0,Theme.Gap,Theme.Gap);
            removeDomain.Enabled = false;
            domains.CurrentCellChanged += (s, e) => removeDomain.Enabled = CanRemoveDomain();
            addDomain.Click += (s, e) => AddDomain();
            removeDomain.Click += (s, e) => RemoveDomain();
            domainInput.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddDomain(); }
            };
            var editor = new DomainEditorRow(domainInput,addDomain,removeDomain);
            routes.Controls.Add(editor, 0, 2); routes.SetColumnSpan(editor, 2);
            var example = Theme.Label("Введите поддомен spotify.com, spotifycdn.com или scdn.co без https://, например example.spotify.com.", 9, Theme.Muted);
            routes.Controls.Add(example, 0, 3); routes.SetColumnSpan(example, 2);
            var ipTitle = Theme.Label("Дополнительные IP-адреса серверов\nВведите по одному публичному IPv4 на строку. Программа проверит их вместе с остальными адресами.", 10, Theme.Text);
            ipTitle.Margin = new Padding(0, 4, 0, 2);
            routes.Controls.Add(ipTitle,0,4); routes.SetColumnSpan(ipTitle,2);
            addresses = new ScrollText();
            addresses.Margin = new Padding(0,0,0,Theme.Gap);
            var addressBox=addresses.WithTrack();
            routes.Controls.Add(addressBox,0,5); routes.SetColumnSpan(addressBox,2);
            domainNote = Theme.Label("", 9, Theme.Muted);
            domainNote.Margin = Padding.Empty;
            routes.Controls.Add(domainNote, 0, 6); routes.SetColumnSpan(domainNote, 2);
            domains.CellValueChanged += (s,e) => { if (e.RowIndex >= 0 && e.ColumnIndex == 0) MarkDomainEdit(); };
            addresses.TextChanged += (s,e) => MarkDomainEdit();
            routes.Layout += (s, e) => {
                var heights = routes.GetRowHeights();
                if (heights.Length != 7) return;
                // Reserve usable rows for both lists after the buttons and hints wrap.
                int fixedHeight = routes.Padding.Vertical + heights[0] + heights[2] + heights[3] + heights[4] + heights[6];
                int listHeight = 3 * domains.RowTemplate.Height + domains.Margin.Vertical + SystemInformation.HorizontalScrollBarHeight + 2;
                int ipHeight = 2 * addresses.Font.Height + addresses.Margin.Vertical + 6;
                int minimum = fixedHeight + Math.Max((5 * listHeight + 2) / 3, (5 * ipHeight + 1) / 2);
                if (routes.MinimumSize.Height != minimum) routes.MinimumSize = new Size(0, minimum);
            };
            domainsPage = new EditorPage(routing,routes,app.Cancel,saveDomains,resetDomains);
            var sourceLayout=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new Padding(Theme.Inset),ColumnCount=1,RowCount=3,MinimumSize=new Size(0,320) };
            sourceLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            sourceLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            sourceLayout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            sourceLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var sourceActions=ActionBar();
            sourceAdd=Theme.Button("Добавить",false); sourceRemove=Theme.Button("Удалить",false);
            sourceDefaults=Theme.Button("Вернуть по умолчанию",false); sourceSave=Theme.Button("Сохранить источники",true);
            sourceActions.Controls.AddRange(new Control[]{sourceAdd,sourceRemove});
            sourceGrid=new ScrollGrid { Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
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
            sourceDefaults.Click+=(s,e)=>ConfirmReset(Editor.Sources);
            sourceSave.Click+=(s,e)=>Save(Editor.Sources);
            sourceGrid.Margin = new Padding(0,0,0,Theme.Gap);
            sourceLayout.Controls.Add(sourceActions,0,0); sourceLayout.Controls.Add(sourceGrid.WithTracks(),0,1);
            var sourcesHint = Theme.Label("Обычный DNS даёт прямые IP. Их проверку для API можно включить в настройках.\nДля обложек программа также пробует IP из других источников и адреса, добавленные вручную.",9,Theme.Muted);
            sourcesHint.Margin = Padding.Empty;
            sourceLayout.Controls.Add(sourcesHint,0,2);
            sourcesPage = new EditorPage(sourcePage,sourceLayout,app.Cancel,sourceSave,sourceDefaults);
            logs = new LogView(); history.Padding = new Padding(Theme.Inset); history.Controls.Add(logs.WithTrack());
            tabs.SelectedIndexChanged += (s, e) => { RefreshLog(true); app.ScheduleWake(); };
            tabs.SelectedIndexChanged += (s, e) => {
                if (tabs.SelectedTab != options) {
                    ClearWorkerNotice();
                    saveState.Text = "";
                }
            };
            foreach (var box in settings.Controls.OfType<CheckBox>())
                box.CheckedChanged += (s,e) => saveState.Text = "";
            foreach (var number in new[] { interval, timeout, attempts, logDays })
                number.ValueChanged += (s,e) => saveState.Text = "";
            app.Changed += RefreshStatus; FormClosed += (s, e) => {
                app.Changed -= RefreshStatus; if (Icon != null) Icon.Dispose();
            };
            FormClosing += (s, e) => { if (!app.Exiting) { e.Cancel = true; Hide(); } };
            VisibleChanged += (s,e) => { if (!Visible) ClearWorkerNotice(); };
            Disposed += (s,e) => workerNotice.Dispose();
            LoadSettings();
            if (!Program.Preview && !app.Installed) {
                tabs.SelectedIndex = 1;
                Shown += (s,e) => settingsPage.Reveal(install.Parent);
            }
            RefreshStatus();
            ResumeLayout(true);
            DpiChanged += (s, e) => {
                var previous = Icon;
                Icon = AppIcon.Window(e.DeviceDpiNew);
                previous.Dispose();
                BeginInvoke((Action)FitWorkingArea);
            };
        }

        static TabPage Page(string name) { return new TabPage(name) { BackColor = Theme.Panel, ForeColor = Theme.Text }; }
        void UpdateActionCaption()
        {
            string caption = partialSelection ? "Применить частично" : "Применить выбранный";
            apply.Text = compactActions ? (partialSelection ? "Частично" : "Применить") : caption;
            apply.AccessibleName = caption;
        }

        void FitOverview(TableLayoutPanel home, FlowLayoutPanel actions, OverviewPanes panes)
        {
            var tip = new ToolTip();
            home.Disposed += (s,e) => tip.Dispose();
            bool fitting = false;
            int lastUnit = 0;
            foreach (Button button in actions.Controls) button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Action fit = () => {
                if (fitting || home.ClientSize.Width < 1 || home.ClientSize.Height < 1) return;
                fitting = true;
                home.SuspendLayout();
                try {
                    int width = Math.Max(1,home.ClientSize.Width-home.Padding.Horizontal);
                    int unit = Font.Height;
                    bool narrow = width < unit*29;
                    if (compactActions != narrow || lastUnit != unit) {
                        compactActions = narrow;
                        lastUnit = unit;
                        check.Text = narrow ? "Проверить" : "Проверить сейчас";
                        cancel.Text = narrow ? "Стоп" : "Остановить";
                        UpdateActionCaption();
                        int side = narrow ? unit/5 : unit*2/3;
                        foreach (Button button in actions.Controls) {
                            button.MinimumSize = new Size(narrow ? 0 : unit*5,unit*2);
                            button.Padding = new Padding(side,unit/6,side,unit/6);
                        }
                    }
                    var size = new Size(width,0);
                    int available = home.ClientSize.Height-panes.MinimumContentHeight-actions.GetPreferredSize(size).Height;
                    int titleHeight = status.GetPreferredSize(size).Height + status.Margin.Vertical;
                    int infoHeight = detail.GetPreferredSize(size).Height + detail.Margin.Vertical;
                    int timeHeight = schedule.GetPreferredSize(size).Height + schedule.Margin.Vertical;
                    int pad = titleHeight+infoHeight+timeHeight+home.Padding.Horizontal <= available ? home.Padding.Left : 0;
                    home.Padding = new Padding(home.Padding.Left,pad,home.Padding.Right,pad);
                    available -= titleHeight + 2*pad;
                    bool showInfo = available >= infoHeight;
                    bool showTime = available >= timeHeight + (showInfo ? infoHeight : 0);
                    detail.Visible = showInfo;
                    schedule.Visible = showTime;
                    // Keep both messages available when only the heading fits.
                    string extra = (showInfo ? "" : detail.Text) + (showTime ? "" : "\n" + schedule.Text);
                    tip.SetToolTip(status,extra.Trim());
                } finally {
                    home.ResumeLayout(true);
                    fitting = false;
                }
            };
            foreach (Control item in new Control[]{home,status,detail,schedule}) {
                item.FontChanged += (s,e) => fit();
                item.TextChanged += (s,e) => fit();
            }
            home.ClientSizeChanged += (s,e) => fit();
            home.DpiChangedAfterParent += (s,e) => fit();
            fit();
        }

        static FlowLayoutPanel ActionBar()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true, Margin = Padding.Empty };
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
            return new AppCheckBox { Text = text, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 3, 0, Theme.Gap) };
        }
        ProbeResult Selected() { return grid.CurrentRow == null ? null : grid.CurrentRow.Tag as ProbeResult; }

        async Task ChangeWorker(bool disable)
        {
            if (Program.Preview || app.Busy || app.Worker.State == WorkerState.Newer) return;
            if (disable && (MessageBox.Show(this, "Отключить помощника и автозапуск? Автопроверки остановятся. Записи в hosts останутся на месте.",
                "Spotify Hosts", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes || app.Busy)) return;
            await RunWorkerChange(disable, () => disable ? Integration.Uninstall() : Integration.Install(),
                Integration.InspectWorker, () => Integration.Startup);
        }

        void ShowWorkerState()
        {
            installed.Text = workerFeedback ?? app.Worker.Description;
            installed.ForeColor = workerError ? Theme.Red : app.Installed && !changingWorker ? Theme.Green : Theme.Text;
        }
        void ClearWorkerNotice()
        {
            if (changingWorker || IsDisposed) return;
            workerNotice.Stop();
            workerFeedback = null;
            workerError = false;
            ShowWorkerState();
        }

        // Helper maintenance must never replace the last Spotify result or its warning.
        internal async Task RunWorkerChange(bool disable, Func<Task> run, Func<WorkerInfo> inspect, Func<bool> readStartup)
        {
            var previous = app.Worker.State;
            workerNotice.Stop();
            workerError = false;
            changingWorker = app.Busy = true;
            saveState.Text = "";
            workerFeedback = disable ? "Отключаем помощника…" : "Устанавливаем помощника…";
            app.Refresh();
            try {
                // Even when only the second step failed, reflect what Windows
                // actually changed. A cancelled UAC prompt leaves everything intact.
                string failure = null;
                try { await run(); }
                catch (System.ComponentModel.Win32Exception e) {
                    if (e.NativeErrorCode == 1223) { workerFeedback = "Действие отменено"; return; }
                    failure = e.Message;
                }
                catch (Exception e) { failure = e.Message; }
                if (IsDisposed || app.Exiting) return;
                app.Worker = inspect();
                startup.Checked = readStartup();
                if (disable) {
                    if (app.Worker.State != WorkerState.Missing)
                        throw new IOException(failure ?? "Не удалось подтвердить отключение помощника. Проверьте журнал.");
                    app.Settings.Enabled = false;
                    app.Settings.PausedByHelper = true;
                    app.NextCheck = DateTime.MaxValue;
                    SyncMode();
                    if (!Program.Preview) app.Settings.Save();
                    if (startup.Checked) throw new IOException("Помощник отключён, но автозапуск остался включён. Повторите отключение.");
                    workerFeedback = "Помощник и автозапуск отключены";
                } else {
                    if (failure != null) throw new IOException(failure);
                    if (!app.Installed) throw new IOException("Не удалось настроить помощника. Запустите установщик Spotify Hosts ещё раз.");
                    bool resumed = app.Settings.ResumeAfterHelperInstall(previous == WorkerState.Missing);
                    if (resumed) SyncMode();
                    workerFeedback = previous == WorkerState.Missing ? "Помощник установлен" :
                        previous == WorkerState.Outdated ? "Помощник обновлён" : "Помощник переустановлен";
                    if (app.Settings.Enabled && (previous != WorkerState.Ready || app.NextCheck == DateTime.MaxValue))
                        app.NextCheck = DateTime.Now.AddSeconds(2);
                    if (resumed && !Program.Preview) app.Settings.Save();
                    if (!startup.Checked) throw new IOException("Помощник установлен, но Windows не включила автозапуск. Поставьте галочку и сохраните настройки.");
                }
            } catch (Exception ex) {
                workerError = true;
                workerFeedback = ex.Message;
                if (!Program.Preview) Log.Write("Помощник. " + ex.Message);
            } finally {
                changingWorker = app.Busy = false;
                if (!IsDisposed && !app.Exiting) {
                    if (!workerError) workerNotice.Start();
                    app.Refresh();
                }
            }
        }
        void SetUpdatePreference()
        {
            if (loading || app.Settings.CheckUpdates == checkUpdates.Checked) return;
            var value = app.Settings.Copy();
            value.CheckUpdates = checkUpdates.Checked;
            try {
                if (!Program.Preview) value.Save();
            } catch (Exception error) {
                checkUpdates.Checked = app.Settings.CheckUpdates;
                MessageBox.Show(this, error.Message, "Не удалось сохранить настройку", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            app.Settings = value;
            if (value.CheckUpdates) app.CheckUpdates(false);
            else app.Updates.Cancel();
            SyncUpdates();
        }
        internal void SyncUpdates()
        {
            var session = app.Updates;
            bool show = app.Settings.CheckUpdates || session.ShowManualResult;
            ShowUpdate(show ? session.Available : null);
            checkUpdateNow.Enabled = !Program.Preview && !session.Busy;
            updateState.ForeColor = session.Failed && show ? Theme.Amber : Theme.Muted;
            updateState.Text = session.Busy ? "Проверка версии на GitHub…" :
                !show ? "Автопроверка выключена" :
                session.Failed ? "Не удалось проверить обновления. Попробуйте ещё раз позже." :
                session.Available != null ? "Доступна версия " + session.Available.Number + ". Ссылка на GitHub вверху окна." :
                session.CheckedAt.HasValue ? "Новых версий нет · " + session.CheckedAt.Value.ToString("HH:mm") :
                "Версия " + Paths.Version;
        }
        internal void ShowUpdate(ReleaseCheck latest)
        {
            if (!app.Settings.CheckUpdates && !app.Updates.ShowManualResult) latest = null;
            update = latest;
            SetUpdateCaption(ClientSize.Height < Font.Height*24);
            updateLink.Visible = latest != null;
            updateLink.TabStop = latest != null;
        }
        void SetUpdateCaption(bool compact)
        {
            string text = update == null ? "" : "Доступно обновление" + (compact ? " " : "\n") + update.Number + " · GitHub ↗";
            if (updateLink.Text == text) return;
            updateLink.Text = text;
            updateLink.LinkArea = new LinkArea(0,text.Length);
        }
        internal void ShowLog() { tabs.SelectedIndex = 4; }
        internal bool LogOpen { get { return tabs.SelectedIndex == 4; } }
        protected override void OnResizeBegin(EventArgs e)
        {
            base.OnResizeBegin(e);
            if (draggingWindow) return;
            // Windows tracks the frame. Let the child controls keep their bounds
            // until the interactive move/resize loop ends, including Escape.
            draggingWindow = true;
            SuspendLayout();
            if (LogOpen) logs.BeginDragResize();
        }
        protected override void OnResizeEnd(EventArgs e)
        {
            if (!draggingWindow) { base.OnResizeEnd(e); return; }
            draggingWindow = false;
            try {
                base.OnResizeEnd(e);
                if (refreshAfterDrag) {
                    refreshAfterDrag = false;
                    RefreshStatus();
                }
            } finally {
                ResumeLayout(true);
                logs.EndDragResize();
            }
        }
        internal void RefreshLog(bool reset)
        {
            if (IsDisposed || tabs.SelectedIndex != 4) return;
            if (!Program.Preview) logs.RefreshFrom(Log.Store, reset);
            else if (reset) logs.ShowEntries("В предпросмотре журнал недоступен.", true);
        }
        internal enum Editor { Settings, Domains, Sources }
        void LoadSettings(Editor? scope = null)
        {
            loading = true;
            if (scope == null || scope == Editor.Settings) LoadOptions();
            if (scope == null || scope == Editor.Sources) LoadSources(app.Settings.SourceEntries);
            if (scope == null || scope == Editor.Domains) LoadDomains();
            loading = false;
        }
        void LoadOptions()
        {
            enabled.Checked = app.Settings.Enabled; autoApply.Checked = app.Settings.AutoApply; notifications.Checked = app.Settings.NotifyFailures;
            directCovers.Checked = app.Settings.DirectCovers;
            directApi.Checked = app.Settings.DirectApi;
            alternativeIps.Checked = app.Settings.AlternativeIps;
            checkUpdates.Checked = app.Settings.CheckUpdates;
            SyncUpdates();
            startup.Checked = !Program.Preview && Integration.Startup;
            interval.Value = app.Settings.IntervalMinutes; timeout.Value = app.Settings.TimeoutSeconds; attempts.Value=app.Settings.AutoAttempts;
            logDays.Value = app.Settings.LogDays;
        }
        void LoadDomains()
        {
            addresses.Text = String.Join(Environment.NewLine, app.Settings.ExtraIps);
            domains.Rows.Clear();
            foreach (string name in Domains.Allowed.Concat(app.Settings.RegionalDomains).Concat(app.Settings.CustomDomains))
                domains.AddName(name, app.Settings.SelectedDomains.Contains(name));
            if (domains.IsHandleCreated) domains.MeasureRows();
            domainInput.Clear();
            DomainNote("Оба профиля включают серверы Spotify для Discord. Список обновляется перед проверкой.", Theme.Muted);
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
            resultDetail.ShowText(text);
            apply.Enabled = !app.Busy && app.Installed && selected != null && selected.Good && selected.CoverCheckComplete &&
                selected.Routes.Count > 0 && !Program.Preview;
            partialSelection = selected != null && selected.Good && !Probe.IsComplete(selected);
            UpdateActionCaption();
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
                    foreach (var result in app.Results.OrderByDescending(x => x.Ip == ActiveIp)) {
                        DataGridViewRow row;
                        string summary = UiText.ServerStatus(result);
                        string source = DomainRouting.Source(result, ActiveIp);
                        string elapsed = result.PendingStatus == null ? (result.Milliseconds / 1000.0).ToString("0.0") + " с" : "";
                        if (!serverRows.TryGetValue(result.Ip, out row)) {
                            row = grid.Rows[grid.Rows.Add(result.Ip, source, summary, elapsed)];
                            serverRows.Add(result.Ip, row);
                        } else {
                            if (!Equals(row.Cells[1].Value, source)) row.Cells[1].Value = source;
                            if (!Equals(row.Cells[2].Value, summary)) row.Cells[2].Value = summary;
                            if (!Equals(row.Cells[3].Value, elapsed)) row.Cells[3].Value = elapsed;
                        }
                        row.Tag = result;
                        row.Cells[1].ToolTipText = source;
                        row.Cells[2].Style.ForeColor = result.PendingStatus != null ? Theme.Muted : result.Good ?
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
                if (domains.Names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("Этот домен уже есть в списке.");
                var names = Domains.ValidateCustom(EditedCustomNames().Concat(new[] { name }));
                domains.AddName(names.Last(),true,true);
                MarkDomainEdit();
                domainInput.Clear();
            } catch (InvalidDataException error) {
                DomainNote(error.Message.Replace("\r\n\r\n", " "), Theme.Amber);
            }
            domainInput.Focus();
        }
        internal void RemoveDomain()
        {
            if (CanRemoveDomain()) { domains.Rows.Remove(domains.CurrentRow); domains.MeasureRows(); MarkDomainEdit(); }
        }
        IEnumerable<string> EditedCustomNames()
        {
            return domains.Names.Where(x => !Domains.Contains(x) && !app.Settings.RegionalDomains.Contains(x));
        }
        bool CanRemoveDomain()
        {
            string name = domains.SelectedName;
            return name != null && !Domains.Contains(name) && !app.Settings.RegionalDomains.Contains(name);
        }
        void DomainNote(string text, Color color)
        {
            domainNote.ForeColor = color;
            domainNote.Text = text + "\nУ API и обложек могут быть разные IP. Настройки DNS в Windows не меняются.";
        }
        void MarkDomainEdit()
        {
            if (loading) return;
            bool dirty = !addresses.Lines.SequenceEqual(app.Settings.ExtraIps) ||
                !new HashSet<string>(domains.CheckedNames).SetEquals(app.Settings.SelectedDomains) ||
                !EditedCustomNames().SequenceEqual(app.Settings.CustomDomains);
            if (dirty) DomainNote("Есть несохранённые изменения.",Theme.Amber);
            else DomainNote("Оба профиля включают серверы Spotify для Discord. Список обновляется перед проверкой.",Theme.Muted);
        }
        internal void SelectProfile(bool covers)
        {
            var selected = new HashSet<string>(SpotifyRegions.Profile(domains.Names, covers));
            loading = true;
            try {
                foreach (var row in domains.Entries)
                    row.Cells[0].Value = selected.Contains(DomainGrid.NameOf(row));
            } finally { loading = false; }
            MarkDomainEdit();
        }
        internal void SyncRegions(string[] previous)
        {
            // Update only the resolver-owned names. Keep unsaved checks, manual additions and IP edits.
            var old = new HashSet<string>(previous);
            var fresh = new HashSet<string>(app.Settings.RegionalDomains);
            int top = domains.FirstDisplayedScrollingRowIndex;
            var anchor = top < 0 ? null : domains.Rows[top];
            loading = true;
            domains.SuspendLayout();
            try {
                foreach (var row in domains.Entries.Where(r => old.Contains(DomainGrid.NameOf(r)) && !fresh.Contains(DomainGrid.NameOf(r))).ToArray())
                    domains.Rows.Remove(row);
                foreach (var name in fresh.Except(old))
                    if (!domains.Names.Contains(name)) domains.AddName(name,true);
                domains.MeasureRows();
                if (top >= 0 && domains.RowCount > 0)
                    domains.FirstDisplayedScrollingRowIndex = anchor.Index >= 0 ? anchor.Index : Math.Min(top,domains.RowCount-1);
            } finally { domains.ResumeLayout(); loading = false; }
        }
        void ConfirmReset(Editor scope)
        {
            if (app.Busy || Program.Preview) return;
            string message = scope == Editor.Domains ?
                "Вернуть профиль «Основные + обложки» и стандартный список IP?\r\n\r\nВсе домены и IP, которые вы добавили вручную, будут удалены из списка. Источники сохранятся." :
                scope == Editor.Sources ?
                "Вернуть стандартные источники?\r\n\r\nДобавленные вами источники и изменения в таблице будут удалены. Домены и IP сохранятся." :
                "Вернуть настройки по умолчанию?\r\n\r\nАвтопроверки, применение маршрута и проверка обновлений включатся. Срок хранения журнала вернётся к 7 дням. Домены, IP, источники и автозапуск останутся как есть.";
            if (MessageBox.Show(this, message + "\r\n\r\nИзменения сохранятся сразу.", "Вернуть по умолчанию",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                Save(scope,true);
        }

        internal void Save(Editor scope = Editor.Settings, bool reset = false)
        {
            if (loading || app.Busy) return;
            try {
                var value = app.Settings.Copy();
                var defaults = reset ? new Settings() : null;
                if (scope == Editor.Domains) {
                    if (!reset && !String.IsNullOrWhiteSpace(domainInput.Text)) {
                        AddDomain();
                        if (domainInput.Text.Length > 0) return;
                    }
                    value.CustomDomains = reset ? defaults.CustomDomains : EditedCustomNames().ToArray();
                    value.SelectedDomains = reset ? SpotifyRegions.Profile(value.RegionalDomains) : domains.CheckedNames.ToArray();
                    value.ExtraIps = reset ? defaults.ExtraIps : addresses.Lines;
                } else if (scope == Editor.Settings) {
                    value.Enabled = reset ? defaults.Enabled : enabled.Checked;
                    value.AutoApply = reset ? defaults.AutoApply : autoApply.Checked;
                    value.NotifyFailures = reset ? defaults.NotifyFailures : notifications.Checked;
                    value.DirectCovers = reset ? defaults.DirectCovers : directCovers.Checked;
                    value.DirectApi = reset ? defaults.DirectApi : directApi.Checked;
                    value.AlternativeIps = reset ? defaults.AlternativeIps : alternativeIps.Checked;
                    value.CheckUpdates = reset ? defaults.CheckUpdates : checkUpdates.Checked;
                    value.IntervalMinutes = reset ? defaults.IntervalMinutes : (int)interval.Value;
                    value.TimeoutSeconds = reset ? defaults.TimeoutSeconds : (int)timeout.Value;
                    value.AutoAttempts = reset ? defaults.AutoAttempts : (int)attempts.Value;
                    value.LogDays = reset ? defaults.LogDays : (int)logDays.Value;
                } else if (reset) {
                    value.SourceEntries = defaults.SourceEntries;
                } else {
                    sourceGrid.EndEdit();
                    value.SourceEntries=sourceGrid.Rows.Cast<DataGridViewRow>().Select(row=>new SourceSpec {
                        Id=Convert.ToString(row.Tag),Enabled=Convert.ToBoolean(row.Cells["on"].Value),
                        Name=Convert.ToString(row.Cells["name"].Value),Kind=SourceCatalog.Kind(Convert.ToString(row.Cells["kind"].Value)),
                        Address=Convert.ToString(row.Cells["address"].Value)
                    }).ToList();
                }
                value.Validate();
                if (!Program.Preview) {
                    if (scope == Editor.Settings && !reset && Integration.Startup != startup.Checked) Integration.Startup = startup.Checked;
                    value.Save();
                }
                bool searchChanged = !value.SameSearchSettings(app.Settings);
                bool retentionChanged = app.Settings.LogDays != value.LogDays;
                bool checkNow = value.CheckUpdates && !app.Settings.CheckUpdates;
                app.Settings = value;
                if (reset) LoadSettings(scope);
                if (checkNow) app.CheckUpdates(false);
                if (scope == Editor.Settings) saveState.Text = reset ? "Настройки сброшены" : "Настройки сохранены";
                if (scope == Editor.Domains) addresses.Modified = false;
                if (scope == Editor.Domains) DomainNote(reset ? "Стандартные домены и IP восстановлены." :
                    "Домены и IP сохранены. Записи в hosts обновятся при применении маршрута.",Theme.Green);
                if (retentionChanged) app.MaintainLog();
                if (!searchChanged) { app.Refresh(); return; }
                SourceCatalog.Status.Clear();
                app.NextCheck = value.Enabled ? DateTime.Now.AddSeconds(2) : DateTime.MaxValue;
                app.Status = value.Enabled ? "Настройки сохранены" : "Автопроверки на паузе";
                app.Detail = !value.Enabled ? "Настройки сохранены. Автопроверки выключены." :
                    app.Installed ? "Проверка с новыми настройками начнётся через несколько секунд." : "Проверьте раздел «Помощник и автозапуск».";
                app.Refresh();
            } catch (Exception e) {
                if (scope == Editor.Domains) DomainNote(e.Message, Theme.Amber);
                else MessageBox.Show(e.Message, "Проверьте настройки", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        void RefreshEditorActions()
        {
            bool canStop = app.CanCancel;
            string wait = !app.Busy ? "" : changingWorker ? "Дождитесь завершения настройки помощника." :
                app.Applying ? "Идёт запись в hosts. Дождитесь её завершения." : "Останавливаем проверку…";
            settingsPage.ShowActivity(canStop ? "Пока идёт проверка, недоступны сохранение, автозапуск, помощник и запись в hosts." : wait, canStop);
            domainsPage.ShowActivity(canStop ? "Сохранить или сбросить домены и IP можно после проверки." : wait, canStop);
            sourcesPage.ShowActivity(canStop ? "Изменить источники можно после проверки." : wait, canStop);
        }
        public void RefreshStatus()
        {
            if (IsDisposed) return;
            if (draggingWindow) { refreshAfterDrag = true; return; }
            status.Text = Program.Preview ? "Предпросмотр" : app.Status;
            status.ForeColor = app.HasError ? Theme.Red : app.HasWarning ? Theme.Amber : app.Settings.Enabled ? Theme.Green : Theme.Muted;
            detail.Text = Program.Preview ? "В этом режиме программа не меняет настройки, автозапуск и файл hosts." : app.Detail;
            schedule.Text = (String.IsNullOrEmpty(app.Settings.LastCheck) ? "Проверок ещё не было" : "Последняя проверка " + app.Settings.LastCheck) +
                "     ·     " + (changingWorker ? workerFeedback : app.Applying ? "Обновление hosts" : app.Busy ? "Идёт проверка" : !app.Settings.Enabled ? "Автопроверки на паузе" :
                !app.Installed ? "Автопроверки приостановлены. Проверьте помощника в настройках" : "Следующая проверка в " + app.NextCheck.ToString("HH:mm"));
            ShowWorkerState();
            install.Text = app.Worker.Action;
            install.Enabled = !app.Busy && !Program.Preview && app.Worker.State != WorkerState.Newer;
            save.Enabled = saveDomains.Enabled = sourceSave.Enabled = !app.Busy;
            resetSettings.Enabled = resetDomains.Enabled = sourceDefaults.Enabled = !app.Busy;
            sourceAdd.Enabled = sourceRemove.Enabled = !app.Busy;
            RefreshEditorActions();
            off.Enabled = restore.Enabled = app.Installed && !app.Busy && !Program.Preview;
            uninstall.Enabled = install.Enabled && (app.Worker.State != WorkerState.Missing || startup.Checked);
            startup.Enabled = app.Installed && !app.Busy;
            check.Enabled = !app.Busy && !Program.Preview; cancel.Enabled = app.CanCancel;
            if (sourceGrid.ReadOnly != app.Busy) {
                if (app.Busy && sourceGrid.IsCurrentCellInEditMode) sourceGrid.EndEdit();
                sourceGrid.ReadOnly=app.Busy;
            }
            foreach(DataGridViewRow row in sourceGrid.Rows) {
                string response;
                string answer=!Convert.ToBoolean(row.Cells["on"].Value)?"Отключён":
                    SourceCatalog.Status.TryGetValue(Convert.ToString(row.Tag),out response)?response:"Ещё не проверялся";
                if (!Equals(row.Cells["result"].Value, answer)) row.Cells["result"].Value = answer;
            }
            if (Program.Preview) {
                SyncResults(); hostsPreview.Text = "В режиме предпросмотра программа не открывает файл hosts."; return;
            }
            // Probe progress can fire hundreds of times before the worker writes.
            // Read once at the start and refresh from disk after the operation.
            if (!app.Busy || !readHostsDuringCheck) {
                readHostsDuringCheck = app.Busy;
                try {
                    string entries = HostsText.ExtractSpotify(HostsText.Read(Paths.Hosts).Text);
                    ActiveIp = DomainRouting.ActiveIp(entries, app.Settings.LastIp);
                    hostsPreview.ShowText(DomainRouting.HostsPreview(entries, app.Settings.SelectedDomains));
                } catch (Exception e) { ActiveIp = ""; hostsPreview.Text = e.Message; }
            }
            SyncResults();
        }
    }
}
