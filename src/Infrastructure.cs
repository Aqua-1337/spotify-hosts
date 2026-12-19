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
        public static string InstalledWorkerPath
        {
            get {
                try {
                    dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                    scheduler.Connect();
                    dynamic task = scheduler.GetFolder("\\").GetTask(Paths.WorkerTask);
                    string path=(string)task.Definition.Actions.Item(1).Path;
                    return InstallLayout.IsWorkerPath(path,InstallDirectory) && File.Exists(path)?Path.GetFullPath(path):"";
                } catch { return ""; }
            }
        }
        public static bool Installed { get { return InstalledWorkerPath.Length>0; } }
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
                string worker=InstalledWorkerPath;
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
        public static int InstallElevated(string expectedSid)
        {
            try {
                if (!IsAdmin || Paths.Sid != expectedSid) throw new UnauthorizedAccessException("Запустите установку с правами администратора из той же учётной записи Windows.");
                bool wasInstalled=Installed;
                bool previousStartup=Startup;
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
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic shortcut = shell.CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Spotify Hosts.lnk"));
                shortcut.TargetPath = Paths.InstalledExe;
                shortcut.Arguments = "--settings";
                shortcut.WorkingDirectory = folder;
                shortcut.Description = "Открыть Spotify Hosts";
                shortcut.Save();
                Startup = !wasInstalled || previousStartup;
                InstallLayout.RemoveLegacyFiles(folder);
                Log.Write("Помощник установлен в Program Files. Настройки автозапуска сохранены.");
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
                    selectedCustom = saved.CustomDomains.Intersect(saved.SelectedDomains).ToArray();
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
            if (worker.Length==0) throw new InvalidOperationException("Откройте «Настройки» и нажмите «Установить помощника и включить автозапуск». Подтвердите запрос Windows.");
            if (routes != null) {
                var version = new Version(FileVersionInfo.GetVersionInfo(worker).FileVersion);
                if (version < new Version(1,5,0,0) && routes.Keys.Any(x => !Domains.Contains(x)))
                    throw new InvalidOperationException("Чтобы использовать свои домены, откройте «Настройки» и нажмите «Обновить помощника». Нужна версия 1.5.0 или новее.");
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
            if (!IsAdmin) {
                using (var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--uninstall " + Paths.Sid) {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })) {
                    await Task.Run(() => process.WaitForExit());
                    if (process.ExitCode != 0) throw new IOException("Не удалось отключить помощника. Повторите попытку с правами администратора.");
                }
                return;
            }
            if (UninstallElevated() != 0) throw new IOException("Не удалось отключить помощника. Повторите попытку с правами администратора.");
        }
        public static int UninstallElevated()
        {
            if (!IsAdmin) return 1;
            Startup = false;
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            scheduler.Connect();
            try { scheduler.GetFolder("\\").DeleteTask(Paths.WorkerTask, 0); } catch { }
            string shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Spotify Hosts.lnk");
            if (File.Exists(shortcutPath)) File.Delete(shortcutPath);
            // Keep executable and backups: no self-deleting script, no loss of rollback data.
            return 0;
        }
    }
}
