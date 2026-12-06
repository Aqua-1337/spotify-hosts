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
                if (value && worker.Length==0) throw new InvalidOperationException("Сначала установите фоновый помощник.");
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
                if (process.ExitCode != 0) throw new IOException("Установка не завершилась. Подтвердите запрос Windows под текущей учётной записью администратора.");
            }
        }
        public static int InstallElevated(string expectedSid)
        {
            try {
                if (!IsAdmin || Paths.Sid != expectedSid) throw new UnauthorizedAccessException("Установка требует повышения прав текущего пользователя.");
                bool wasInstalled=Installed;
                bool previousStartup=Startup;
                string folder = Path.GetDirectoryName(Paths.InstalledExe);
                if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Каталог установки не должен быть ссылкой.");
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
                        throw new IOException("Файлы установки не должны быть ссылками.");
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
                definition.RegistrationInfo.Description = "Spotify Hosts Tray: запись только разрешённых доменов Spotify. Запускается приложением по запросу.";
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
                shortcut.Description = "Настройки Spotify Hosts и управление приложением в трее";
                shortcut.Save();
                Startup = !wasInstalled || previousStartup;
                InstallLayout.RemoveLegacyFiles(folder);
                Log.Write("Помощник установлен в Program Files; настройка автозапуска сохранена.");
                return 0;
            } catch (Exception e) { Log.Write("Установка: " + e); MessageBox.Show(e.Message, "Spotify Hosts Tray — установка"); return 1; }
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
                    throw new IOException("Каталог резервных копий не должен быть ссылкой.");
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
                    throw new UnauthorizedAccessException("Фоновый помощник должен быть установлен.");
                string requestPath = Paths.UserFile("request.json");
                if (!File.Exists(requestPath) || new FileInfo(requestPath).Length > 16384) throw new IOException("Запрос отсутствует или слишком велик.");
                request = Json.Read<WorkerRequest>(requestPath);
                Guid requestId; DateTime created;
                if (!Guid.TryParse(request.Id, out requestId) || !DateTime.TryParse(request.CreatedUtc, null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out created) ||
                    Math.Abs((DateTime.UtcNow - created.ToUniversalTime()).TotalSeconds) > 120)
                    throw new IOException("Запрос устарел или повреждён.");
                ProtectData();
                string message = HostWriter.Commit(Paths.Hosts, Path.Combine(Paths.ProtectedData, "backups"), request);
                DnsFlushResolverCache();
                Json.Write(Paths.UserFile("reply.json"), new WorkerReply { Id = request.Id, Ok = true, Message = message });
                Log.Write(message);
                return 0;
            } catch (Exception e) {
                Log.Write("Запись hosts: " + e.Message);
                if (request != null) Json.Write(Paths.UserFile("reply.json"), new WorkerReply { Id = request.Id, Ok = false, Message = e.Message });
                return 1;
            }
        }
        public static async Task<string> ChangeHosts(string action, string ip, string[] domains, System.Collections.Generic.Dictionary<string,string> routes = null)
        {
            string worker=InstalledWorkerPath;
            if (worker.Length==0) throw new InvalidOperationException("Нажмите «Установить помощник» в настройках. Это один запрос прав Windows.");
            if (routes != null) {
                var version = new Version(FileVersionInfo.GetVersionInfo(worker).FileVersion);
                if (version < new Version(1,2,0,0)) throw new InvalidOperationException("Обновите помощник: раздельные маршруты требуют версию 1.2.");
            }
            var request = new WorkerRequest { Id = Guid.NewGuid().ToString("D"), Action = action, Ip = ip, Domains = domains,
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
            throw new TimeoutException("Помощник не ответил за 30 секунд. Проверьте Планировщик задач и журнал.");
        }
        public static async Task Uninstall()
        {
            if (!IsAdmin) {
                using (var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--uninstall " + Paths.Sid) {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })) {
                    await Task.Run(() => process.WaitForExit());
                    if (process.ExitCode != 0) throw new IOException("Удаление помощника не завершено.");
                }
                return;
            }
            if (UninstallElevated() != 0) throw new IOException("Удаление помощника не завершено.");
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
