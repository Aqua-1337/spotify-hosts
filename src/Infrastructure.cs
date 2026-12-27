using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SpotifyHostsTray
{
    static class Integration
    {
        public static bool IsAdmin
        {
            get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        }
        static string InstallDirectory { get { return Path.GetDirectoryName(Paths.InstalledExe); } }
        const int TaskNotFound = unchecked((int)0x80070002);
        static object TaskFolder()
        {
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            scheduler.Connect();
            return scheduler.GetFolder("\\");
        }

        // The COM binder can translate ERROR_FILE_NOT_FOUND to FileNotFoundException.
        // Only a failed lookup of this task means the helper is absent.
        static object FindWorker(object folder)
        {
            try { return ((dynamic)folder).GetTask(Paths.WorkerTask); }
            catch (Exception error) {
                if (error.HResult == TaskNotFound) return null;
                throw;
            }
        }
        public static string InstalledWorkerPath
        {
            get {
                try {
                    dynamic task = FindWorker(TaskFolder());
                    if ((object)task == null) return "";
                    string path=(string)task.Definition.Actions.Item(1).Path;
                    return InstallLayout.IsWorkerPath(path,InstallDirectory) && File.Exists(path)?Path.GetFullPath(path):"";
                } catch { return ""; }
            }
        }
        public static bool Installed { get { return InstalledWorkerPath.Length>0; } }
        internal static WorkerInfo InspectWorker()
        {
            try { return InspectWorker(TaskFolder()); }
            catch { return WorkerInfo.Repair; }
        }
        internal static WorkerInfo InspectWorker(object folder)
        {
            try {
                dynamic task = FindWorker(folder);
                if ((object)task == null) return WorkerInfo.Missing;
                dynamic definition = task.Definition;
                dynamic action = definition.Actions.Item(1);
                string path = (string)action.Path;
                if (!InstallLayout.IsWorkerPath(path,InstallDirectory) || !File.Exists(path)) return WorkerInfo.Repair;
                Version installed;
                if (!Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out installed)) return WorkerInfo.Repair;
                bool configured = (bool)task.Enabled && (bool)definition.Settings.AllowDemandStart &&
                    (int)definition.Actions.Count == 1 && (string)action.Arguments == "--worker" &&
                    (int)definition.Principal.RunLevel == 1 && InstallLayout.SamePath(path,Paths.InstalledExe) &&
                    File.Exists(InstallLayout.ConfigurationFor(path));
                return WorkerInfo.Compare(installed, typeof(Integration).Assembly.GetName().Version, configured);
            } catch { return WorkerInfo.Repair; }
        }
        public static bool Startup
        {
            get {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) {
                    string value = key == null ? "" : Convert.ToString(key.GetValue("SpotifyHostsTray", ""));
                    return new[]{Paths.InstalledExe,Path.Combine(InstallDirectory,InstallLayout.LegacyExecutableName)}
                        .Any(path=>String.Equals(value,"\""+path+"\" --background",StringComparison.OrdinalIgnoreCase));
                }
            }
            set {
                string worker=value ? InstalledWorkerPath : "";
                if (value && worker.Length==0) throw new InvalidOperationException("Сначала установите помощника на вкладке «Настройки».");
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) {
                    if (value) key.SetValue("SpotifyHostsTray", "\"" + worker + "\" --background");
                    else key.DeleteValue("SpotifyHostsTray", false);
                }
            }
        }
        public static async Task Install()
        {
            var start = new ProcessStartInfo(Application.ExecutablePath, "--install " + Paths.Sid) {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var process = Process.Start(start)) {
                await Task.Run(() => process.WaitForExit());
                if (process.ExitCode != 0) throw new IOException("Не удалось установить помощника. Войдите в Windows под учётной записью администратора и подтвердите установку.");
            }
        }
        internal static bool StartupAfterInstall(bool fromSetup, bool wasInstalled, bool previousStartup)
        {
            // Only an in-place application update preserves a manual opt-out.
            return !fromSetup || !wasInstalled || previousStartup;
        }
        public static int InstallElevated(string expectedSid, bool fromSetup = false)
        {
            try {
                if (!IsAdmin || Paths.Sid != expectedSid) throw new UnauthorizedAccessException("Запустите установку с правами администратора из той же учётной записи Windows.");
                bool enableStartup = StartupAfterInstall(fromSetup, Installed, Startup);
                string folder = Path.GetDirectoryName(Paths.InstalledExe);
                if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Папка установки оказалась ссылкой. Установка остановлена.");
                Directory.CreateDirectory(folder);
                // Never register an elevated task pointing into the user-writable project/downloads folder.
                var acl = new DirectorySecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
                AddAccess(acl, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
                AddAccess(acl, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
                AddAccess(acl, new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute);
                Directory.SetAccessControl(folder, acl);
                foreach (string destination in InstallLayout.PayloadPaths(folder))
                    if (File.Exists(destination) && (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Один из файлов программы заменён ссылкой. Установка остановлена.");
                InstallLayout.CopyPayload(Application.ExecutablePath,folder);
                foreach (string destination in InstallLayout.PayloadPaths(folder)) {
                    if (!File.Exists(destination)) continue;
                    var fileAcl = new FileSecurity(); fileAcl.SetAccessRuleProtection(true, false);
                    fileAcl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
                    fileAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
                    fileAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
                    fileAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                    File.SetAccessControl(destination, fileAcl);
                }
                ProtectData();
                dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                scheduler.Connect();
                dynamic definition = scheduler.NewTask(0);
                definition.RegistrationInfo.Description = "По запросу Spotify Hosts обновляет в файле hosts записи доменов Spotify.";
                definition.Principal.UserId = Paths.Sid;
                definition.Principal.LogonType = 3; // InteractiveToken: no stored password, no SYSTEM account.
                definition.Principal.RunLevel = 1;
                definition.Settings.Enabled = true;
                definition.Settings.AllowDemandStart = true;
                definition.Settings.DisallowStartIfOnBatteries = false;
                definition.Settings.StopIfGoingOnBatteries = false;
                definition.Settings.ExecutionTimeLimit = "PT1M";
                definition.Settings.MultipleInstances = 2;
                dynamic action = definition.Actions.Create(0);
                action.Path = Paths.InstalledExe; action.Arguments = "--worker";
                action.WorkingDirectory = folder;
                scheduler.GetFolder("\\").RegisterTaskDefinition(Paths.WorkerTask, definition, 6, Paths.Sid, null, 3, null);
                TaskbarIdentity.SaveShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    "Spotify Hosts.lnk"), Paths.InstalledExe);
                InstallLayout.RemoveLegacyFiles(folder);
                if (enableStartup) Startup = true;
                Log.Write(enableStartup ? "Помощник установлен. Автозапуск включён." :
                    "Помощник обновлён. Автозапуск остался выключенным.");
                return 0;
            } catch (Exception e) { Log.Write("Ошибка установки помощника. " + e); MessageBox.Show(e.Message, "Установка Spotify Hosts"); return 1; }
        }
        static void AddAccess(DirectorySecurity acl, SecurityIdentifier sid, FileSystemRights rights)
        {
            acl.AddAccessRule(new FileSystemAccessRule(sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        }
        static void ProtectData()
        {
            // Protect the parent too, so an unelevated process cannot rename/replace the backup directory.
            string root = Path.GetDirectoryName(Paths.ProtectedData);
            foreach (string path in new[] { root, Paths.ProtectedData, Path.Combine(Paths.ProtectedData, "backups") }) {
                if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Папка резервных копий оказалась ссылкой. Запись отменена.");
                Directory.CreateDirectory(path);
                var acl = new DirectorySecurity(); acl.SetAccessRuleProtection(true, false);
                acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
                AddAccess(acl, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
                AddAccess(acl, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
                AddAccess(acl, path == root ? new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null) :
                    new SecurityIdentifier(Paths.Sid), FileSystemRights.ReadAndExecute);
                Directory.SetAccessControl(path, acl);
            }
        }
        [DllImport("dnsapi.dll", SetLastError = true)] static extern bool DnsFlushResolverCache();
        public static int Worker()
        {
            WorkerRequest request = null;
            try {
                if (!IsAdmin || !String.Equals(Application.ExecutablePath, Paths.InstalledExe, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException("Установите помощника через настройки Spotify Hosts и повторите попытку.");
                string requestPath = Paths.UserFile("request.json");
                if (!File.Exists(requestPath) || new FileInfo(requestPath).Length > 16384) throw new IOException("Помощник не нашёл файл запроса или его размер превышает 16 КБ. Повторите действие.");
                request = Json.Read<WorkerRequest>(requestPath);
                Guid requestId; DateTime created;
                if (!Guid.TryParse(request.Id, out requestId) || !DateTime.TryParse(request.CreatedUtc, null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out created) ||
                    Math.Abs((DateTime.UtcNow - created.ToUniversalTime()).TotalSeconds) > 120)
                    throw new IOException("Помощник получил устаревший или повреждённый запрос. Повторите действие.");
                string[] selectedCustom = null;
                if (request.Action == "apply" && request.Routes != null && request.Routes.Keys.Any(x => !Domains.Contains(x))) {
                    var saved = Json.Read<Settings>(Paths.UserFile("settings.json"));
                    saved.Validate();
                    selectedCustom = saved.CustomDomains.Concat(saved.RegionalDomains).Intersect(saved.SelectedDomains).ToArray();
                }
                ProtectData();
                string message = HostWriter.Commit(Paths.Hosts, Path.Combine(Paths.ProtectedData, "backups"), request, selectedCustom);
                DnsFlushResolverCache();
                Json.Write(Paths.UserFile("reply.json"), new WorkerReply { Id = request.Id, Ok = true, Message = message });
                Log.Write(message);
                return 0;
            } catch (Exception e) {
                Log.Write("Не удалось обновить файл hosts. " + e.Message);
                if (request != null) Json.Write(Paths.UserFile("reply.json"), new WorkerReply { Id = request.Id, Ok = false, Message = e.Message });
                return 1;
            }
        }
        public static async Task<string> ChangeHosts(string action, string ip, string[] domains, System.Collections.Generic.Dictionary<string,string> routes = null)
        {
            string worker=InstalledWorkerPath;
            if (worker.Length==0) throw new InvalidOperationException("Установите помощника на вкладке «Настройки» и подтвердите запрос Windows.");
            if (routes != null) {
                var version = new Version(FileVersionInfo.GetVersionInfo(worker).FileVersion);
                if (version < new Version(1,5,0,0) && routes.Keys.Any(x => !Domains.Contains(x)))
                    throw new InvalidOperationException("Для своих доменов нужен помощник версии 1.5.0 или новее. Обновите его на вкладке «Настройки».");
                if (version < new Version(1,2,0,0)) throw new InvalidOperationException("Чтобы использовать разные IP для доменов Spotify, обновите помощника в настройках. Нужна версия 1.2 или новее.");
            }
            var request = new WorkerRequest { Id = Guid.NewGuid().ToString("D"), Action = action, Ip = ip, Domains = routes == null ? domains : null,
                Routes = routes, CreatedUtc = DateTime.UtcNow.ToString("o"), ExpectedHash = HostWriter.Hash(File.ReadAllBytes(Paths.Hosts)) };
            Json.Write(Paths.UserFile("request.json"), request);
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            scheduler.Connect();
            scheduler.GetFolder("\\").GetTask(Paths.WorkerTask).Run(null);
            for (int i = 0; i < 150; i++) {
                await Task.Delay(200);
                try {
                    var reply = Json.Read<WorkerReply>(Paths.UserFile("reply.json"));
                    if (reply.Id != request.Id) continue;
                    if (!reply.Ok) throw new InvalidOperationException(reply.Message);
                    return reply.Message;
                } catch (IOException) { } // A writer may still have the result open.
            }
            throw new TimeoutException("Помощник не ответил за 30 секунд. Проверьте журнал Spotify Hosts и задание SpotifyHostsTray-Worker в планировщике Windows.");
        }
        public static async Task Uninstall()
        {
            int code;
            if (!IsAdmin) {
                using (var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--uninstall " + Paths.Sid) {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })) {
                    await Task.Run(() => process.WaitForExit());
                    code = process.ExitCode;
                }
            } else code = UninstallElevated();
            if (code == 2) throw new IOException("Не удалось удалить задание помощника. Автозапуск не изменён. Подробности в журнале.");
            if (code == 3) throw new IOException("Помощник отключён. Не удалось выключить автозапуск. Повторите отключение.");
            if (code != 0) throw new IOException("Не удалось отключить помощника. Подтвердите запрос Windows в своей учётной записи.");
        }
        internal static void RemoveWorkerTask(object folder)
        {
            if (FindWorker(folder) == null) return;
            try { ((dynamic)folder).DeleteTask(Paths.WorkerTask, 0); }
            catch (Exception error) {
                if (error.HResult != TaskNotFound) throw;
            }
            if (FindWorker(folder) != null) throw new IOException("Задание помощника осталось в планировщике Windows.");
        }
        public static int UninstallElevated(bool removeShortcut = false)
        {
            if (!IsAdmin) return 1;
            try { RemoveWorkerTask(TaskFolder()); }
            catch (Exception e) { Log.Write("Не удалось удалить задание помощника. " + e); return 2; }
            try { Startup = false; }
            catch (Exception e) { Log.Write("Не удалось выключить автозапуск. " + e); return 3; }
            if (removeShortcut) {
                try {
                    File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Spotify Hosts.lnk"));
                } catch (Exception e) { Log.Write("Не удалось удалить ярлык из меню «Пуск». " + e.Message); return 4; }
            }
            Log.Write("Помощник и автозапуск отключены.");
            return 0;
        }
    }
}
