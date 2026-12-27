using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    static class Program
    {
        public static bool Preview;
        static Mutex instance;
        public static EventWaitHandle ShowEvent;
        public static EventWaitHandle ExitEvent;
        [STAThread]
        public static int Main(string[] args)
        {
            if(!RuntimeBootstrap.Configured) {
                try { return RuntimeBootstrap.Execute(args); }
                catch(Exception e) {
                    if(args.Length>1 && (args[0]=="--configuration-report" || args[0]=="--installer-state")) File.WriteAllText(args[1],e.ToString());
                    else MessageBox.Show(e.GetBaseException().Message,"Spotify Hosts");
                    return 1;
                }
            }
            if(args.Length>1 && args[0]=="--configuration-report") {
                RuntimeBootstrap.WriteReport(args[1]); return 0;
            }
            if(args.Length>1 && args[0]=="--installer-state") {
                File.WriteAllLines(args[1],new[]{
                    "InteractiveUser="+InstanceControl.InteractiveUser,
                    "Running="+InstanceControl.Running
                }); return 0;
            }
            if(args.Length>0 && args[0]=="--request-exit") { InstanceControl.RequestExit(); return 0; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length > 0 && args[0] == "--install") return Integration.InstallElevated(args.Length > 1 ? args[1] : "");
            if (args.Length > 0 && args[0] == "--install-current-user") {
                if(!Integration.IsAdmin || !InstanceControl.InteractiveUser || !InstallLayout.SamePath(Application.ExecutablePath,Paths.InstalledExe)) return 1;
                return Integration.InstallElevated(Paths.Sid, fromSetup: true);
            }
            if (args.Length > 0 && args[0] == "--uninstall-current-user") {
                if(!Integration.IsAdmin || !InstanceControl.InteractiveUser || !InstallLayout.SamePath(Application.ExecutablePath,Paths.InstalledExe)) return 1;
                return Integration.UninstallElevated(true);
            }
            if(args.Length>0 && args[0]=="--cleanup-legacy-uninstaller") {
                if(!Integration.IsAdmin || !InstanceControl.InteractiveUser || !InstallLayout.SamePath(Application.ExecutablePath,Paths.InstalledExe)) return 1;
                try { InstallLayout.RemoveLegacyUninstaller(Path.GetDirectoryName(Paths.InstalledExe)); return 0; }
                catch(Exception e) { Log.Write("Не удалось удалить старые файлы из папки uninstall. "+e.Message); return 1; }
            }
            if (args.Length > 0 && args[0] == "--worker") return Integration.Worker();
            if (args.Length > 1 && args[0] == "--uninstall") {
                if (Paths.Sid != args[1]) return 1;
                return Integration.UninstallElevated();
            }
            Preview = args.Contains("--preview");
            if (args.Length > 1 && args[0] == "--diagnose") {
                try {
                    var settings = Settings.Load();
                    var found = Probe.Discover(settings,r=>{},CancellationToken.None).GetAwaiter().GetResult();
                    var best = Probe.Best(found,settings.LastIp);
                    if (best == null) throw new IOException("Ни один сервер API Spotify не прошёл проверку.");
                    Json.Write(args[1],best); return 0;
                } catch (Exception e) { File.WriteAllText(args[1]+".error",e.ToString()); return 1; }
            }
            if (args.Length > 2 && args[0] == "--apply-report") {
                try {
                    var report = Json.Read<ProbeResult>(args[1]);
                    if (!report.Good || report.Routes == null || report.Routes.Count == 0) throw new IOException("В отчёте нет адресов, которые прошли проверку.");
                    string message = Integration.ChangeHosts("apply",report.Ip,report.WorkingDomains,report.Routes).GetAwaiter().GetResult();
                    var settings = Settings.Load(); settings.LastIp = report.Ip;
                    settings.LastCoverIps = report.Routes.Where(x=>Domains.Covers.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
                    settings.LastCheck = DateTime.Now.ToString("dd.MM.yyyy HH:mm");
                    Json.Write(Paths.UserFile("last-result.json"),report);
                    settings.Save(); File.WriteAllText(args[2],message); return 0;
                } catch (Exception e) { File.WriteAllText(args[2],e.ToString()); return 1; }
            }
            if (args.Length > 2 && args[0] == "--dns-sources") {
                try {
                    var smart = DnsSources.Smart(args[1], 5, CancellationToken.None).GetAwaiter().GetResult();
                    var direct = DnsSources.Direct(args[1], 5, CancellationToken.None).GetAwaiter().GetResult();
                    File.WriteAllLines(args[2], smart.Concat(direct).Select(x => x.Key + "\t" + x.Value));
                    return 0;
                } catch (Exception e) { File.WriteAllText(args[2], e.ToString()); return 1; }
            }
            if (args.Length > 2 && (args[0] == "--probe" || args[0] == "--probe-all")) {
                try {
                    var settings = new Settings { ExtraIps = new[] { args[1] }, Sources = new string[0], LastIp = "", PublishedLists = false, SmartDns = false };
                    foreach(var source in settings.SourceEntries) source.Enabled=source.Kind=="cdn";
                    if (args[0] == "--probe-all") settings.SelectedDomains = Domains.Allowed.ToArray();
                    settings.Validate();
                    var result = Probe.Discover(settings, x => {}, CancellationToken.None).GetAwaiter().GetResult();
                    File.WriteAllLines(args[2], result.Select(x => x.Ip + "\t" + x.Good + "\t" + x.Milliseconds +
                        "\tworking=" + String.Join(",", x.WorkingDomains) + "\tskipped=" + String.Join(",", x.SkippedDomains) + "\t" + x.Detail));
                    return result.Any(x => x.Good) ? 0 : 2;
                } catch (Exception e) { File.WriteAllText(args[2], e.ToString()); return 1; }
            }
            bool isNew;
            string suffix = Paths.Sid + (Preview ? "-preview" : "");
            instance = new Mutex(true, @"Local\SpotifyHostsTray-" + suffix, out isNew);
            ShowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SpotifyHostsTray-Show-" + suffix);
            ExitEvent = new EventWaitHandle(false,EventResetMode.AutoReset,InstanceControl.ExitEventName+(Preview?"-preview":""));
            if (!isNew) { ShowEvent.Set(); instance.Dispose(); ShowEvent.Dispose(); ExitEvent.Dispose(); return 0; }
            try {
                if (!Preview && InstallLayout.SamePath(Application.ExecutablePath,Paths.InstalledExe))
                    TaskbarIdentity.IdentifyProcess();
                Application.ThreadException += (s, e) => { Log.Write(e.Exception.ToString()); MessageBox.Show(e.Exception.Message, "Spotify Hosts"); };
                Application.Run(new TrayContext(args.Contains("--settings") || Preview ||
                    (!args.Contains("--background") && !Integration.Installed)));
                return 0;
            } catch (Exception e) { Log.Write(e.ToString()); MessageBox.Show(e.Message, "Spotify Hosts"); return 1; }
            finally { instance.ReleaseMutex(); instance.Dispose(); ShowEvent.Dispose(); ExitEvent.Dispose(); }
        }
    }
}
