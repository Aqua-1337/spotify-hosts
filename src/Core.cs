using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.AccessControl;
using System.Security.Authentication;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    static class Paths
    {
        public static readonly string Version = typeof(Paths).Assembly.GetName().Version.ToString(3);
        public static readonly string UserAgent = "SpotifyHostsTray/" + Version;
        public static readonly string UserData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpotifyHostsTray");
        public static readonly string InstalledExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Spotify Hosts Tray", InstallLayout.ExecutableName);
        public static readonly string Sid = WindowsIdentity.GetCurrent().User.Value;
        public static readonly string WorkerTask = "SpotifyHostsTray-Worker-" + Sid;
        public static readonly string StartupTask = "SpotifyHostsTray-Startup-" + Sid;
        public static readonly string ProtectedData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpotifyHostsTray", Sid);
        public static readonly string Hosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
        public static string UserFile(string name) { Directory.CreateDirectory(UserData); return Path.Combine(UserData, name); }
    }

    static class Json
    {
        public static T Read<T>(string path) where T : new()
        {
            if (!File.Exists(path)) return new T();
            using (var stream = File.OpenRead(path))
                return (T)new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).ReadObject(stream);
        }
        public static void Write<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).WriteObject(stream, value);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            } finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    static class Domains
    {
        public static readonly string[] Covers = { "i.scdn.co", "image-cdn-ak.spotifycdn.com", "image-cdn-fa.spotifycdn.com" };
        public static readonly string[] Default = {
            "gew1-spclient.spotify.com", "spclient.wg.spotify.com", "api.spotify.com",
            "api-partner.spotify.com", "gew1-dealer.spotify.com"
        };
        // Exact names only. No wildcard or unrelated hosts can be edited by the worker.
        public static readonly string[] Allowed = Default.Concat(new[] {
            "login5.spotify.com", "login.app.spotify.com", "accounts.spotify.com",
            "appresolve.spotify.com", "apresolve.spotify.com", "ap-gew1.spotify.com",
            "xpui.app.spotify.com", "aet.spotify.com", "open.spotify.com", "www.spotify.com",
            "spotify.com", "spotifycdn.com", "encore.scdn.co", "accounts.scdn.co",
            "www-growth.scdn.co", "www.scdn.co", "i.scdn.co", "dealer.spotify.com",
            "image-cdn-ak.spotifycdn.com", "image-cdn-fa.spotifycdn.com"
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        public static bool Contains(string domain) { return Allowed.Contains(domain, StringComparer.OrdinalIgnoreCase); }
        public const int MaxCustom = 32;
        static readonly Regex SpotifyName = new Regex(
            @"\A(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+(?:spotify\.com|spotifycdn\.com|scdn\.co)\z",
            RegexOptions.CultureInvariant);
        public static bool IsCustomName(string name)
        {
            return !String.IsNullOrEmpty(name) && name.Length <= 253 && name.All(c => c < 128) &&
                !Contains(name) && SpotifyName.IsMatch(name.ToLowerInvariant());
        }
        public static string[] ValidateCustom(IEnumerable<string> names, bool includeRegions = false)
        {
            var items = (names ?? Enumerable.Empty<string>()).ToArray();
            if (items.Length > MaxCustom && (!includeRegions || items.Length > MaxCustom + SpotifyRegions.MaxNames ||
                items.Count(x => !SpotifyRegions.IsRegional(x)) > MaxCustom))
                throw new InvalidDataException("Можно добавить до 32 своих доменов.");
            foreach (string name in items)
                if (!IsCustomName(name)) throw new InvalidDataException(UiText.InvalidDomain(name));
            if (items.Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Length)
                throw new InvalidDataException("Этот домен уже есть в списке.");
            return items.Select(x => x.ToLowerInvariant()).ToArray();
        }
        public static bool IsCore(string domain) { return Default.Contains(domain, StringComparer.OrdinalIgnoreCase); }
        // Additional Spotify services are included in both presets. Only Default is mandatory.
        public static readonly string[] Basic = Default.Concat(new[] {
            "login5.spotify.com", "accounts.spotify.com", "apresolve.spotify.com", "dealer.spotify.com"
        }).ToArray();
        public static string[] Recommended { get { return Basic.Concat(Covers).ToArray(); } }
    }

    [DataContract]
    public class Settings
    {
        const int DefaultAttempts = 1;
        [DataMember] public bool Enabled = true;
        [DataMember(EmitDefaultValue=false)] internal bool PausedByHelper;
        [DataMember] public bool AutoApply = true;
        [DataMember] public bool NotifyFailures = true;
        [DataMember] public int Schema = 6;
        [DataMember] public bool PublishedLists = true;
        [DataMember] public bool SmartDns = true;
        [DataMember] public bool DirectCovers = true;
        [DataMember] public bool DirectApi;
        [DataMember] public bool AlternativeIps;
        [DataMember] public bool CheckUpdates = true;
        [DataMember] public string LastSource = "";
        [DataMember] public string LastSourceIp = "";
        [DataMember] public Dictionary<string,string> LastCoverIps = new Dictionary<string,string>();
        [DataMember] public List<SourceSpec> SourceEntries = SourceCatalog.Defaults();
        [DataMember] public int IntervalMinutes = 180;
        [DataMember] public int AutoAttempts = DefaultAttempts;
        [DataMember] public int TimeoutSeconds = 7;
        [DataMember] public int LogDays = 7;
        [DataMember] public int OverviewTop = 620;
        [DataMember] public int OverviewBottom = 220;
        [DataMember] public string[] CustomDomains = new string[0];
        [DataMember] public string[] RegionalDomains = new string[0];
        [DataMember] public string[] SelectedDomains = Domains.Recommended;
        [DataMember] public string[] Sources = { "eu.geohide.ru", "us.geohide.ru", "geohide.ru" };
        // Candidates, not trusted or permanently working servers; all are checked before use.
        [DataMember] public string[] ExtraIps = { "217.60.179.6", "217.144.190.216" };
        [DataMember] public string LastIp = "";
        [DataMember] public string LastCheck = "";
        [OnDeserializing] void SetMissingDefaults(StreamingContext context)
        {
            AutoAttempts = DefaultAttempts; LogDays = 7; OverviewTop = 620; OverviewBottom = 220;
            CheckUpdates = true;
            CustomDomains = new string[0];
            RegionalDomains = new string[0];
        }
        public void Validate()
        {
            if (Schema < 2) { PublishedLists = true; Schema = 2; }
            if (Schema < 3) {
                SmartDns = true; DirectCovers = true;
                var oldProfile = Domains.Default.Concat(new[] { "i.scdn.co", "image-cdn-ak.spotifycdn.com" });
                if (SelectedDomains != null && new HashSet<string>(SelectedDomains).SetEquals(oldProfile))
                    SelectedDomains = Domains.Recommended;
                Schema = 3;
            }
            if (Schema<4 || SourceEntries==null) {
                SourceEntries=SourceCatalog.Defaults();
                foreach(var source in SourceEntries) {
                    if(source.Kind=="hosts") source.Enabled=PublishedLists;
                    if(source.Kind=="smart") source.Enabled=SmartDns;
                }
                SourceEntries.RemoveAll(x=>x.Kind=="dns");
                foreach(string name in Sources??new string[0]) SourceEntries.Add(new SourceSpec {
                    Id=Guid.NewGuid().ToString("N"),Name=name.StartsWith("eu.")?"GeoHide EU":name.StartsWith("us.")?"GeoHide US":name=="geohide.ru"?"GeoHide DNS":name,
                    Kind="dns",Address=name,Enabled=true
                });
                if (Schema < 4) Schema = 4;
            }
            if(Schema<5) { AutoAttempts=DefaultAttempts; Schema=5; }
            if (Enabled) PausedByHelper = false;
            if (Schema < 6) {
                var previous = new HashSet<string>(SelectedDomains ?? Domains.Default, StringComparer.OrdinalIgnoreCase);
                if (previous.SetEquals(Domains.Default)) SelectedDomains = Domains.Basic.ToArray();
                else if (previous.SetEquals(Domains.Default.Concat(Domains.Covers))) SelectedDomains = Domains.Recommended;
                Schema = 6;
            }
            if(AutoAttempts<0 || AutoAttempts>100) throw new InvalidDataException("Укажите от 1 до 100 попыток или введите 0, чтобы снять ограничение.");
            if(SourceEntries.Count>32) throw new InvalidDataException("Можно добавить до 32 источников.");
            foreach(var source in SourceEntries) source.Validate();
            if(SourceEntries.Select(x=>x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=SourceEntries.Count)
                throw new InvalidDataException("У двух источников совпадают идентификаторы. Удалите повторяющуюся строку и добавьте источник заново.");
            PublishedLists=SourceEntries.Any(x=>x.Enabled && x.Kind=="hosts");
            SmartDns=SourceEntries.Any(x=>x.Enabled && x.Kind=="smart");
            Sources=SourceEntries.Where(x=>x.Enabled && x.Kind=="dns").Select(x=>x.Address).ToArray();
            if (LastCoverIps == null) LastCoverIps = new Dictionary<string,string>();
            LastCoverIps = LastCoverIps.Where(x => Domains.Covers.Contains(x.Key) && Probe.IsPublicV4(x.Value)).ToDictionary(x=>x.Key,x=>x.Value);
            IntervalMinutes = Math.Max(15, Math.Min(1440, IntervalMinutes));
            TimeoutSeconds = Math.Max(3, Math.Min(20, TimeoutSeconds));
            LogDays = Math.Max(0, Math.Min(365, LogDays));
            if (OverviewTop <= 0 || OverviewBottom <= 0 || OverviewTop >= 1000 || OverviewBottom >= 1000 ||
                OverviewTop + OverviewBottom >= 1000) { OverviewTop = 620; OverviewBottom = 220; }
            CustomDomains = Domains.ValidateCustom(CustomDomains);
            RegionalDomains = SpotifyRegions.Validated(RegionalDomains).Except(CustomDomains).ToArray();
            SelectedDomains = (SelectedDomains ?? Domains.Default).Select(x => x.ToLowerInvariant()).Distinct().ToArray();
            if (SelectedDomains.Length == 0 || SelectedDomains.Any(x => !Domains.Contains(x) && !CustomDomains.Contains(x) && !RegionalDomains.Contains(x)))
                throw new InvalidDataException("На вкладке «Домены и IP» отметьте хотя бы один домен из списка.");
            Sources = (Sources ?? new string[0]).Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToArray();
            if (Sources.Length > 32 || Sources.Any(x => Uri.CheckHostName(x) != UriHostNameType.Dns || x.IndexOf('.') < 0))
                throw new InvalidDataException("Для DNS-пула укажите только имя, например eu.geohide.ru. Уберите https:// и путь.");
            ExtraIps = (ExtraIps ?? new string[0]).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToArray();
            if (ExtraIps.Length > 32) throw new InvalidDataException("В списке можно оставить до 32 дополнительных IP-адресов.");
            if (ExtraIps.Any(x => !Probe.IsPublicV4(x)))
                throw new InvalidDataException("Проверьте нижнее поле на вкладке «Домены и IP». В каждой строке должен быть один публичный IPv4 без имени домена.");
            if (!String.IsNullOrEmpty(LastIp) && !Probe.IsPublicV4(LastIp)) LastIp = "";
        }
        public static Settings Load()
        {
            try { var value = Json.Read<Settings>(Paths.UserFile("settings.json")); value.Validate(); return value; }
            catch (Exception e) { Log.Write("Не удалось прочитать настройки. Программа использует стандартные значения. " + e.Message); return new Settings(); }
        }
        public void Save() { Validate(); Json.Write(Paths.UserFile("settings.json"), this); }
        // Keep an explicit pause across upgrades, but undo a pause caused by
        // disconnecting the helper, including when Setup registers it again.
        internal bool ResumeAfterHelperInstall(bool wasMissing)
        {
            if (!PausedByHelper && !wasMissing) return false;
            PausedByHelper = false;
            Enabled = true;
            return true;
        }
        internal bool SameSearchSettings(Settings other)
        {
            return Enabled == other.Enabled && AutoApply == other.AutoApply &&
                IntervalMinutes == other.IntervalMinutes && AutoAttempts == other.AutoAttempts &&
                TimeoutSeconds == other.TimeoutSeconds && DirectCovers == other.DirectCovers && DirectApi == other.DirectApi &&
                AlternativeIps == other.AlternativeIps && new HashSet<string>(SelectedDomains).SetEquals(other.SelectedDomains) &&
                ExtraIps.SequenceEqual(other.ExtraIps) && SourceEntries.Count == other.SourceEntries.Count &&
                SourceEntries.Zip(other.SourceEntries, (a,b) => a.Id == b.Id && a.Enabled == b.Enabled &&
                    a.Name == b.Name && a.Kind == b.Kind && a.Address == b.Address).All(same => same);
        }
        public Settings Copy()
        {
            return new Settings { Enabled = Enabled, PausedByHelper = PausedByHelper, AutoApply = AutoApply, NotifyFailures = NotifyFailures,
                Schema = Schema, PublishedLists = PublishedLists, SmartDns = SmartDns, DirectCovers = DirectCovers,
                AlternativeIps = AlternativeIps, CheckUpdates = CheckUpdates, LastSource = LastSource, LastSourceIp = LastSourceIp,
                LastCoverIps = new Dictionary<string,string>(LastCoverIps),
                LogDays = LogDays, OverviewTop = OverviewTop, OverviewBottom = OverviewBottom,
                CustomDomains = CustomDomains.ToArray(), RegionalDomains = RegionalDomains.ToArray(), DirectApi = DirectApi,
                SourceEntries=SourceEntries.Select(x=>x.Copy()).ToList(),
                IntervalMinutes = IntervalMinutes, AutoAttempts=AutoAttempts, TimeoutSeconds = TimeoutSeconds, SelectedDomains = SelectedDomains.ToArray(),
                Sources = Sources.ToArray(), ExtraIps = ExtraIps.ToArray(), LastIp = LastIp, LastCheck = LastCheck };
        }
    }

    [DataContract] public class ProbeResult
    {
        [DataMember] public string Ip;
        [DataMember] public bool Good;
        [DataMember] public long Milliseconds;
        [DataMember] public string Detail;
        [DataMember] public string Source;
        [DataMember] public string[] WorkingDomains = new string[0];
        [DataMember] public string[] SkippedDomains = new string[0];
        [DataMember] public Dictionary<string,string> Routes = new Dictionary<string,string>();
        [DataMember] public int CoverTotal;
        [DataMember] public int CoverGood;
        [DataMember] public int ScanTotal;
        [DataMember] public int ScanChecked;
        [DataMember] public bool SearchFinished;
        [DataMember] public bool CoverCheckComplete;
        public int CoverAttempts;
        public int CoverCandidates;
        public bool CheckingCovers;
        public string CoverDetail;
        public bool ApiPassed;
        public bool CheckingAlternatives;
        public string PendingStatus;
        public Dictionary<string,string> Checks = new Dictionary<string,string>();
    }

    static class Probe
    {
        public static bool IsPublicV4(string text)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(text, out ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
                ip.ToString() != text) return false;
            var b = ip.GetAddressBytes();
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224 ||
                (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ||
                (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2)) ||
                (b[0] == 198 && (b[1] == 18 || b[1] == 19 || (b[1] == 51 && b[2] == 100))) ||
                (b[0] == 203 && b[1] == 0 && b[2] == 113));
        }
        internal static async Task Deadline(Task task, int seconds, CancellationToken token, string stage = "ответ сервера")
        {
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token)) {
                var delay = Task.Delay(seconds * 1000, stop.Token);
                if (await Task.WhenAny(task, delay).ConfigureAwait(false) != task) {
                    token.ThrowIfCancellationRequested(); throw new TimeoutException("тайм-аут (" + stage + ")");
                }
                stop.Cancel();
                await task.ConfigureAwait(false);
            }
        }
        public static Task<string> Endpoint(string ip, string domain, int timeout, CancellationToken token)
        {
            return EndpointAt(ip, domain, timeout, token, null);
        }
        internal static async Task<string> EndpointAt(string ip, string domain, int timeout, CancellationToken token, string imagePath)
        {
            using (var client = new TcpClient())
            using (token.Register(() => client.Close()))
            {
                await Deadline(client.ConnectAsync(IPAddress.Parse(ip), 443), timeout, token, "TCP").ConfigureAwait(false);
                // Connect to the candidate IP, but use the REAL domain for SNI and certificate validation.
                // No custom certificate acceptance callback, no hosts mutation, no user credentials.
                using (var tls = new SslStream(client.GetStream(), false)) {
                    await Deadline(tls.AuthenticateAsClientAsync(domain, null, SslProtocols.None, true), timeout, token, "TLS").ConfigureAwait(false);
                    bool image = Domains.Covers.Contains(domain);
                    // A real public album cover, obtained from Spotify oEmbed. A root 404 cannot validate image delivery.
                    string path = image ? imagePath ?? CoverRouting.Samples[0] : domain == "api.spotify.com" ? "/v1/me" : "/";
                    byte[] request = Encoding.ASCII.GetBytes("GET " + path + " HTTP/1.1\r\nHost: " + domain +
                        "\r\nUser-Agent: " + Paths.UserAgent + "\r\nAccept: " + (image ? "image/*\r\nRange: bytes=0-4095" : "application/json,*/*") +
                        "\r\nConnection: close\r\n\r\n");
                    await Deadline(tls.WriteAsync(request, 0, request.Length, token), timeout, token, "отправка HTTP").ConfigureAwait(false);
                    byte[] buffer = new byte[4096];
                    var response = new StringBuilder();
                    int headerEnd = -1;
                    // Bound both elapsed time and response size; never download a full music/page response.
                    var watch = Stopwatch.StartNew();
                    while (response.Length < 16384) {
                        if (watch.ElapsedMilliseconds >= timeout * 1000) throw new TimeoutException("сервер не ответил вовремя");
                        var read = tls.ReadAsync(buffer, 0, buffer.Length, token);
                        await Deadline(read, Math.Max(1, timeout - (int)(watch.ElapsedMilliseconds / 1000)), token, "ответ HTTP").ConfigureAwait(false);
                        int count = read.Result;
                        if (count == 0) break;
                        response.Append(Encoding.UTF8.GetString(buffer, 0, count));
                        headerEnd = response.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (headerEnd >= 0) {
                            if (image && response.Length > headerEnd + 20) break;
                            if (domain == "api.spotify.com" && response.ToString().Contains("\"error\"") &&
                                Regex.IsMatch(response.ToString(), @"""status""\s*:\s*401")) break;
                            if (!image && domain != "api.spotify.com") break;
                        }
                    }
                    return ValidateResponse(domain, response.ToString());
                }
            }
        }
        internal static string ValidateResponse(string domain, string response)
        {
            var status = Regex.Match(response, @"\AHTTP/1\.[01] (\d{3})(?: |\r)");
            if (!status.Success || !response.Contains("\r\n\r\n")) throw new IOException("неполный HTTP-ответ");
            int code = Int32.Parse(status.Groups[1].Value);
            if (Domains.Covers.Contains(domain)) {
                int end = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if ((code != 200 && code != 206) || response.IndexOf("Content-Type: image/", StringComparison.OrdinalIgnoreCase) < 0 ||
                    response.Length <= end + 20)
                    throw new IOException("не удалось загрузить обложку (HTTP " + code + ")");
            } else if (domain == "api.spotify.com") {
                if (code != 401 || response.IndexOf("\"error\"", StringComparison.OrdinalIgnoreCase) < 0 ||
                    !Regex.IsMatch(response, @"""status""\s*:\s*401"))
                    throw new IOException("неожиданный ответ API (HTTP " + code + ")");
            } else if (code != 200 && code != 204 && code != 301 && code != 302 && code != 307 &&
                       code != 308 && code != 400 && code != 401 && code != 404 && code != 405 && code != 426)
                throw new IOException("HTTP " + code);
            return code.ToString();
        }
        internal static async Task<ProbeResult> CheckCandidate(Settings settings, string ip, string source,
            Func<string, string, int, CancellationToken, Task<string>> endpoint, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            var result = new ProbeResult { Ip = ip, Source = source,
                CoverTotal=settings.SelectedDomains.Count(x=>Domains.Covers.Contains(x)) };
            result.CoverCheckComplete=result.CoverTotal==0;
            const string api = "api.spotify.com";
            token.ThrowIfCancellationRequested();
            try {
                string code = await endpoint(ip, api, settings.TimeoutSeconds, token).ConfigureAwait(false);
                result.ApiPassed = true;
                result.Checks[api] = UiText.Passed(api, code);
                if (settings.SelectedDomains.Contains(api)) result.Routes[api] = ip;
            } catch (OperationCanceledException) { throw; }
            catch (Exception e) {
                token.ThrowIfCancellationRequested();
                result.Detail = api + " · " + Friendly(e);
                result.Milliseconds = watch.ElapsedMilliseconds;
                return result;
            }

            // The control API must respond on this server. Other names are independent.
            using (var gate = new SemaphoreSlim(5)) {
                var names = settings.SelectedDomains.Where(x => x != api && !Domains.Covers.Contains(x));
                await Task.WhenAll(names.Select(async name => {
                    await gate.WaitAsync(token).ConfigureAwait(false);
                    try {
                        string code = await endpoint(ip, name, settings.TimeoutSeconds, token).ConfigureAwait(false);
                        lock (result.Checks) {
                            result.Checks[name] = UiText.Passed(name, code);
                            result.Routes[name] = ip;
                        }
                    } catch (OperationCanceledException) { throw; }
                    catch (Exception e) {
                        token.ThrowIfCancellationRequested();
                        lock (result.Checks) result.Checks[name] = name + " · пропущен (" + Friendly(e) + ")";
                    } finally { gate.Release(); }
                })).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            DomainRouting.Summarize(result, settings);
            result.Milliseconds = watch.ElapsedMilliseconds;
            return result;
        }
        public static bool IsComplete(ProbeResult result)
        {
            return result.Good && result.Routes!=null && result.Routes.Count>0 &&
                (result.CoverTotal==0 || (result.CoverCheckComplete && result.CoverGood==result.CoverTotal));
        }
        public static ProbeResult Best(IEnumerable<ProbeResult> results,string currentIp)
        {
            var sorted=results.Where(x=>x.Good).OrderByDescending(IsComplete).ThenByDescending(x=>x.CoverGood)
                .ThenByDescending(x=>x.WorkingDomains.Length).ThenBy(x=>x.Milliseconds).ToArray();
            if(sorted.Length==0) return null;
            var first=sorted[0];
            return sorted.FirstOrDefault(x=>x.Ip==currentIp && IsComplete(x)==IsComplete(first) &&
                x.CoverGood==first.CoverGood)??first;
        }
        public static async Task<List<ProbeResult>> Discover(Settings settings, Action<ProbeResult> progress, CancellationToken token, bool manual=true)
        {
            var candidates = new Dictionary<string, string>();
            foreach (var ip in settings.ExtraIps) if (!candidates.ContainsKey(ip)) candidates[ip] = "Добавлен вручную";
            if (settings.PublishedLists) {
                foreach (var entry in await Catalog.Fetch(settings.TimeoutSeconds, token, settings).ConfigureAwait(false)) {
                    candidates[entry.Key] = entry.Value;
                }
            }
            if (settings.SmartDns || settings.DirectApi) {
                var smartTask = settings.SmartDns ? DnsSources.Smart("api.spotify.com", Math.Min(5,settings.TimeoutSeconds), token,settings)
                    : Task.FromResult(new Dictionary<string,string>());
                var directTask = DnsSources.Direct("api.spotify.com",Math.Min(5,settings.TimeoutSeconds),token,settings);
                await Task.WhenAll(smartTask,directTask).ConfigureAwait(false);
                DomainRouting.AddDnsCandidates(candidates, smartTask.Result, directTask.Result, settings.DirectApi);
            }
            foreach (var source in SourceCatalog.Active(settings,"dns")) {
                token.ThrowIfCancellationRequested();
                try {
                    var lookup = Dns.GetHostAddressesAsync(source.Address);
                    await Deadline(lookup, settings.TimeoutSeconds, token).ConfigureAwait(false);
                    foreach (var ip in lookup.Result.Where(x => IsPublicV4(x.ToString())))
                        if (!candidates.ContainsKey(ip.ToString())) candidates[ip.ToString()] = source.Name;
                    SourceCatalog.Status[source.Id]=UiText.Addresses(lookup.Result.Count(x=>IsPublicV4(x.ToString())));
                } catch (OperationCanceledException) { throw; }
                catch (Exception e) { SourceCatalog.Status[source.Id]="Ошибка DNS"; Log.Write("DNS " + source.Name + ": " + e.Message); }
            }
            DomainRouting.IncludeLast(candidates,settings);
            if (candidates.Count == 0) throw new IOException("Нет IP для проверки. Проверьте подключение к интернету и включите нужные источники на вкладке «Источники».");
            var results = await ScanCandidates(settings, candidates, Endpoint, progress, token).ConfigureAwait(false);
            // Every API row uses the same cover domains and fallback pool. A full pass
            // tests each address once; never share its verdict with a later scan.
            ProbeResult checkedCovers = null;
            await CompleteCandidates(results,settings,manual,async result=>{
                result.SearchFinished=false; result.CheckingCovers=true; progress(result);
                if (checkedCovers == null) {
                    await CoverRouting.Complete(result,settings,candidates.Keys.ToArray(),token,progress,manual).ConfigureAwait(false);
                    checkedCovers = result;
                } else CoverRouting.Reuse(checkedCovers, result);
                result.CheckingCovers=false; result.SearchFinished=true; progress(result);
            },token).ConfigureAwait(false);
            return results;
        }
        internal static async Task CompleteCandidates(List<ProbeResult> results,Settings settings,bool manual,
            Func<ProbeResult,Task> complete,CancellationToken token)
        {
            foreach(var result in results.Where(x=>x.Good).OrderByDescending(x=>x.Ip==settings.LastIp).ThenBy(x=>x.Milliseconds)) {
                token.ThrowIfCancellationRequested();
                await complete(result).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if(!manual && IsComplete(result)) break;
            }
        }
        internal static async Task<List<ProbeResult>> ScanCandidates(Settings settings, Dictionary<string, string> candidates,
            Func<string, string, int, CancellationToken, Task<string>> endpoint, Action<ProbeResult> progress, CancellationToken token)
        {
            var results = new List<ProbeResult>();
            var selected=candidates.OrderByDescending(x=>x.Key==settings.LastIp).ToArray();
            int checkedCount=0;
            using (var gate = new SemaphoreSlim(3)) {
                var jobs = selected.Select(async entry => {
                        await gate.WaitAsync(token).ConfigureAwait(false);
                        ProbeResult result;
                        try { result = await CheckCandidate(settings, entry.Key, entry.Value, endpoint, token).ConfigureAwait(false); }
                        finally { gate.Release(); }
                        result.ScanTotal=selected.Length; result.ScanChecked=Interlocked.Increment(ref checkedCount);
                        lock (results) results.Add(result);
                        progress(result);
                }).ToArray();
                await Task.WhenAll(jobs).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
            if (settings.AlternativeIps)
                await DomainRouting.Recover(results, settings, candidates, endpoint, progress, token).ConfigureAwait(false);
            foreach(var result in results) { result.ScanChecked=selected.Length; result.SearchFinished=true; }
            return results;
        }
        internal static string Friendly(Exception e)
        {
            if (e is TimeoutException) return e.Message;
            if (e is AuthenticationException) return "не удалось установить защищённое соединение (TLS)";
            if (e is SocketException) return "не удалось подключиться к серверу";
            return e.GetBaseException().Message;
        }
    }

    public class HostsText
    {
        public const string Begin = "# BEGIN Spotify Hosts Tray";
        public const string End = "# END Spotify Hosts Tray";
        // Keep manually maintained subdomains, even after the user's list changes.
        const string CustomTag = "# Spotify Hosts custom";
        public string Text;
        public Encoding Encoding;
        public bool Bom;
        public static HostsText Read(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            Encoding encoding = new UTF8Encoding(false, true); bool bom = false; int skip = 0;
            if (bytes.Length >= 3 && bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191) { bom = true; skip = 3; }
            else if (bytes.Length >= 2 && bytes[0] == 255 && bytes[1] == 254) { encoding = new UnicodeEncoding(false, false, true); bom = true; skip = 2; }
            else if (bytes.Length >= 2 && bytes[0] == 254 && bytes[1] == 255) { encoding = new UnicodeEncoding(true, false, true); bom = true; skip = 2; }
            string text;
            try { text = encoding.GetString(bytes, skip, bytes.Length - skip); }
            catch (DecoderFallbackException) { encoding = Encoding.Default; text = encoding.GetString(bytes); bom = false; }
            return new HostsText { Text = text, Encoding = encoding, Bom = bom };
        }
        public byte[] Bytes(string text)
        {
            byte[] content = Encoding.GetBytes(text);
            if (!Bom) return content;
            byte[] prefix = Encoding.CodePage == 1200 ? new byte[] { 255, 254 } :
                Encoding.CodePage == 1201 ? new byte[] { 254, 255 } : new byte[] { 239, 187, 191 };
            return prefix.Concat(content).ToArray();
        }
        public static string RemoveSpotify(string text, ISet<string> customRoutes = null)
        {
            bool inBlock = false;
            var output = new StringBuilder();
            foreach (Match match in Regex.Matches(text, @"[^\r\n]*(?:\r\n|\n|\r|$)")) {
                string raw = match.Value; if (raw.Length == 0) continue;
                string line = raw.TrimEnd('\r', '\n'), newline = raw.Substring(line.Length);
                if (line.Trim() == Begin) { if (inBlock) throw new InvalidDataException("В файле hosts дважды отмечено начало блока Spotify. Проверьте строки BEGIN и END."); inBlock = true; continue; }
                if (line.Trim() == End) { if (!inBlock) throw new InvalidDataException("В файле hosts есть конец блока Spotify без начала. Проверьте строки BEGIN и END."); inBlock = false; continue; }
                // Preserve unrelated names/comments even if someone inserted them inside our block.
                int hash = line.IndexOf('#');
                string body = hash >= 0 ? line.Substring(0, hash) : line;
                string comment = hash >= 0 ? line.Substring(hash) : "";
                string[] parts = Regex.Split(body.Trim(), @"\s+");
                IPAddress parsed;
                if (parts.Length < 2 || !IPAddress.TryParse(parts[0], out parsed)) { output.Append(raw); continue; }
                bool tagged = inBlock && comment.TrimEnd() == CustomTag;
                var kept = parts.Skip(1).Where(x => !Domains.Contains(x) && !(tagged && Domains.IsCustomName(x))).ToArray();
                if (customRoutes != null) {
                    string conflict = kept.FirstOrDefault(customRoutes.Contains);
                    if (conflict != null)
                        throw new InvalidDataException("В файле hosts уже есть ручная запись для " + conflict + ". Чтобы оставить её, снимите галочку с домена и сохраните настройки.");
                }
                if (kept.Length == parts.Length - 1) { output.Append(raw); continue; }
                if (tagged) comment = "";
                if (kept.Length > 0) output.Append(parts[0] + "\t" + String.Join(" ", kept) + (comment.Length > 0 ? " " + comment : "") + newline);
                else if (comment.Length > 0) output.Append(comment + newline);
            }
            if (inBlock) throw new InvalidDataException("В файле hosts нет строки END для блока Spotify. Файл остался без изменений.");
            return output.ToString();
        }
        public static string Apply(string text, string ip, IEnumerable<string> domains)
        {
            var selected = domains.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (!Probe.IsPublicV4(ip) || selected.Length == 0 || selected.Any(x => !Domains.Contains(x)))
                throw new InvalidDataException("Проверьте IP-адрес сервера и список доменов Spotify.");
            return Apply(text, selected.ToDictionary(x=>x.ToLowerInvariant(),x=>ip));
        }
        public static string Apply(string text, IDictionary<string,string> routes, IEnumerable<string> selectedCustom = null)
        {
            var permitted = new HashSet<string>(Domains.ValidateCustom(selectedCustom, true), StringComparer.OrdinalIgnoreCase);
            if (routes == null || routes.Count == 0 || routes.Count > Domains.Allowed.Length + permitted.Count ||
                routes.Any(x=>!(Domains.Contains(x.Key) || (permitted.Contains(x.Key) && Domains.IsCustomName(x.Key))) || !Probe.IsPublicV4(x.Value)) ||
                routes.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=routes.Count)
                throw new InvalidDataException("Не удалось подтвердить адреса для записи в hosts. Проверьте выбранные домены и повторите поиск.");
            permitted.IntersectWith(routes.Keys);
            string clean = RemoveSpotify(text, permitted);
            string nl = text.Contains("\r\n") ? "\r\n" : text.Contains("\n") ? "\n" : "\r\n";
            if (clean.Length > 0 && !clean.EndsWith("\n") && !clean.EndsWith("\r")) clean += nl;
            var lines = routes.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).Select(x =>
                x.Value + " " + x.Key.ToLowerInvariant() + (permitted.Contains(x.Key) ? " " + CustomTag : ""));
            return clean + Begin + nl + String.Join(nl, lines) + nl + End + nl;
        }
        public static string ExtractSpotify(string text)
        {
            var records = new List<string>();
            bool inBlock = false;
            foreach (string line in Regex.Split(text, @"\r\n|\n|\r")) {
                if (line.Trim() == Begin) { inBlock = true; continue; }
                if (line.Trim() == End) { inBlock = false; continue; }
                string body = line.Split('#')[0]; var parts = Regex.Split(body.Trim(), @"\s+"); IPAddress ip;
                if (parts.Length > 1 && IPAddress.TryParse(parts[0], out ip)) {
                    bool tagged = inBlock && line.Substring(body.Length).TrimEnd() == CustomTag;
                    var domains = parts.Skip(1).Where(x => Domains.Contains(x) || (tagged && Domains.IsCustomName(x))).ToArray();
                    if (domains.Length > 0) records.Add(parts[0] + " " + String.Join(" ", domains));
                }
            }
            return String.Join("\r\n", records);
        }
        public static string RestoreSpotify(string current, string original)
        {
            string clean = RemoveSpotify(current), records = ExtractSpotify(original);
            if (records.Length == 0) return clean;
            string nl = current.Contains("\r\n") ? "\r\n" : "\n";
            if (clean.Length > 0 && !clean.EndsWith("\n") && !clean.EndsWith("\r")) clean += nl;
            return clean + records.Replace("\r\n", nl) + nl;
        }
    }

    [DataContract] public class WorkerRequest
    {
        [DataMember] public string Id;
        [DataMember] public string Action;
        [DataMember] public string Ip;
        [DataMember] public string[] Domains;
        [DataMember] public string ExpectedHash;
        [DataMember] public string CreatedUtc;
        [DataMember] public Dictionary<string,string> Routes;
    }
    [DataContract] public class WorkerReply
    {
        [DataMember] public string Id;
        [DataMember] public bool Ok;
        [DataMember] public string Message;
    }

    static class HostWriter
    {
        public static string Hash(byte[] bytes)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }
        public static string Commit(string hostsPath, string backupDir, WorkerRequest request, IEnumerable<string> selectedCustom = null)
        {
            Directory.CreateDirectory(backupDir);
            var info = new FileInfo(hostsPath);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Файл hosts заменён ссылкой. Программа не записывает данные по ссылкам.");
            byte[] before = File.ReadAllBytes(hostsPath);
            if (Hash(before) != request.ExpectedHash) throw new IOException("Во время проверки файл hosts изменился. Запустите проверку ещё раз.");
            var document = HostsText.Read(hostsPath);
            string baseline = Path.Combine(backupDir, "original.hosts");
            if (File.Exists(baseline) && (File.GetAttributes(baseline) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Вместо резервной копии найдена ссылка. Проверьте файл original.hosts.");
            string after;
            if (request.Action == "apply") after = request.Routes != null ? HostsText.Apply(document.Text, request.Routes, selectedCustom) :
                HostsText.Apply(document.Text, request.Ip, request.Domains ?? new string[0]);
            else if (request.Action == "disable") after = HostsText.RemoveSpotify(document.Text);
            else if (request.Action == "restore") {
                if (!File.Exists(baseline)) throw new IOException("Первой резервной копии hosts нет. Программа создаёт её перед первым изменением файла.");
                after = HostsText.RestoreSpotify(document.Text, HostsText.Read(baseline).Text);
            } else throw new InvalidDataException("Помощник не распознал команду.");
            byte[] output = document.Bytes(after);
            if (before.SequenceEqual(output)) return "В файле hosts уже стоят нужные адреса.";
            if (!File.Exists(baseline)) File.WriteAllBytes(baseline, before);
            File.WriteAllBytes(Path.Combine(backupDir, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".hosts"), before);
            // Lock the original file, recheck the hash under that lock, and preserve its ACL/attributes.
            using (var file = new FileStream(hostsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) {
                byte[] locked = new byte[file.Length];
                int read = 0; while (read < locked.Length) { int n = file.Read(locked, read, locked.Length - read); if (n == 0) break; read += n; }
                if (Hash(locked) != request.ExpectedHash) throw new IOException("Перед записью файл hosts изменился. Программа отменила запись. Повторите проверку.");
                try { file.Position = 0; file.Write(output, 0, output.Length); file.SetLength(output.Length); file.Flush(true); }
                catch { file.Position = 0; file.Write(before, 0, before.Length); file.SetLength(before.Length); file.Flush(true); throw; }
            }
            return request.Action == "apply" ? request.Routes != null ? "В файле hosts обновлены адреса " + UiText.ForDomains(request.Routes.Count) + " Spotify." :
                "Домены Spotify теперь используют IP " + request.Ip + "." :
                request.Action == "disable" ? "Программа убрала перенаправления Spotify из hosts. Адреса снова определяет DNS." :
                "Записи Spotify восстановлены из первой резервной копии. Остальные записи в hosts не изменились.";
        }
    }
}
