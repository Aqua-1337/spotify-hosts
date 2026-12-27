using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    static class DomainRouting
    {
        internal static void AddDnsCandidates(Dictionary<string,string> candidates, Dictionary<string,string> smart,
            Dictionary<string,string> direct, bool includeDirect)
        {
            if (direct.Count == 0) return;
            foreach (var entry in smart)
                if (Probe.IsPublicV4(entry.Key) && !direct.ContainsKey(entry.Key) && !candidates.ContainsKey(entry.Key))
                    candidates.Add(entry.Key, entry.Value);
            if (includeDirect)
                foreach (var entry in direct)
                    if (Probe.IsPublicV4(entry.Key) && !candidates.ContainsKey(entry.Key))
                        candidates.Add(entry.Key, entry.Value);
        }

        internal static void IncludeLast(Dictionary<string,string> candidates, Settings settings)
        {
            string ip = settings.LastIp;
            if (!Probe.IsPublicV4(ip) || candidates.ContainsKey(ip)) return;
            candidates[ip] = ip == settings.LastSourceIp && !String.IsNullOrWhiteSpace(settings.LastSource)
                ? settings.LastSource : "Прошлая проверка";
        }

        static Dictionary<string,string> Mappings(string entries)
        {
            var mapped = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in entries.Split('\r', '\n')) {
                var parts = line.Split(new[] {' ', '\t'}, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                foreach (string domain in parts.Skip(1)) {
                    if (domain.StartsWith("#")) break;
                    if (!mapped.ContainsKey(domain)) mapped[domain] = parts[0];
                }
            }
            return mapped;
        }

        // Only a mapping actually present in hosts can get the current badge.
        internal static string ActiveIp(string entries, string lastIp)
        {
            var mapped = Mappings(entries);
            string primary;
            if (mapped.TryGetValue("api.spotify.com", out primary))
                return Probe.IsPublicV4(primary) ? primary : "";
            var addresses = mapped.Where(x => !Domains.Covers.Contains(x.Key, StringComparer.OrdinalIgnoreCase)
                && Probe.IsPublicV4(x.Value)).Select(x => x.Value).Distinct().ToArray();
            if (addresses.Contains(lastIp)) return lastIp;
            return addresses.Length == 1 ? addresses[0] : "";
        }

        internal static string[] Missing(string entries, IEnumerable<string> selected)
        {
            var mapped = Mappings(entries);
            return selected.Where(x => !mapped.ContainsKey(x)).ToArray();
        }

        internal static string HostsPreview(string entries, string[] selected)
        {
            var missing = Missing(entries, selected);
            string text = "Файл hosts · записано " + (selected.Length - missing.Length) + " из " + selected.Length + " выбранных доменов";
            if (entries.Length > 0) text += "\r\n" + entries;
            if (missing.Length > 0)
                text += "\r\n\r\nБез записи в hosts · адрес определяет DNS\r\n" + String.Join("\r\n", missing);
            return text;
        }

        internal static ProbeResult Pending(string ip, Settings settings, string stage)
        {
            return new ProbeResult {
                Ip = ip, Source = ip == settings.LastSourceIp && !String.IsNullOrWhiteSpace(settings.LastSource) ?
                    settings.LastSource : "Файл hosts", PendingStatus = stage,
                Detail = "Основной IP из hosts. Адреса других доменов могут отличаться."
            };
        }

        internal static string Source(ProbeResult result, string activeIp)
        {
            var name = result.Source;
            bool current = !String.IsNullOrEmpty(activeIp) && result.Ip == activeIp;
            if (String.IsNullOrWhiteSpace(name) || name == "Текущий" || name == "Текущий маршрут")
                name = current ? "Файл hosts" : "Прошлая проверка";
            return name + (current ? " · текущий" : "");
        }

        internal static void Summarize(ProbeResult result, Settings settings)
        {
            var names = settings.SelectedDomains.Where(x => !Domains.Covers.Contains(x)).ToArray();
            result.WorkingDomains = names.Where(result.Routes.ContainsKey).ToArray();
            result.SkippedDomains = names.Where(x => !result.Routes.ContainsKey(x)).ToArray();
            result.Good = result.ApiPassed && !result.SkippedDomains.Any(Domains.IsCore) &&
                (result.Routes.Count != 0 || result.CoverTotal != 0);
            result.Detail = String.Join("\r\n", new[] { "api.spotify.com" }.Concat(names).Distinct()
                .Select(name => result.Checks[name]));
        }

        // Try each missing name once per scan, even when several rows need it.
        // Reuse successes from the initial pass before issuing any additional requests.
        internal static async Task Recover(List<ProbeResult> results, Settings settings,
            Dictionary<string,string> candidates, Func<string,string,int,CancellationToken,Task<string>> endpoint,
            Action<ProbeResult> progress, CancellationToken token)
        {
            var rows = results.Where(x => x.ApiPassed).ToArray();
            string[] names = rows.SelectMany(x => x.SkippedDomains).Distinct().ToArray();
            if (names.Length == 0) return;
            var watch = Stopwatch.StartNew();
            var pending = rows.Where(x => x.SkippedDomains.Length > 0).ToArray();
            foreach (var row in pending) { row.CheckingAlternatives = true; progress(row); }
            var untested = candidates.Keys.Except(rows.Select(x => x.Ip)).Where(Probe.IsPublicV4).ToArray();
            var found = new Dictionary<string,KeyValuePair<string,string>>();
            using (var gate = new SemaphoreSlim(9)) {
                await Task.WhenAll(names.Select(async name => {
                    token.ThrowIfCancellationRequested();
                    var known = rows.Where(x => x.Routes.ContainsKey(name)).OrderBy(x => x.Milliseconds).FirstOrDefault();
                    if (known != null) {
                        lock (found) found[name] = new KeyValuePair<string,string>(known.Ip, known.Checks[name]);
                        return;
                    }
                    for (int start = 0; start < untested.Length; start += 3) {
                        var batch = await Task.WhenAll(untested.Skip(start).Take(3).Select(async ip => {
                            await gate.WaitAsync(token).ConfigureAwait(false);
                            try {
                                string code = await endpoint(ip, name, settings.TimeoutSeconds, token).ConfigureAwait(false);
                                return new KeyValuePair<string,string>(ip, UiText.Passed(name, code));
                            } catch (OperationCanceledException) { throw; }
                            catch (Exception) { token.ThrowIfCancellationRequested(); return default(KeyValuePair<string,string>); }
                            finally { gate.Release(); }
                        })).ConfigureAwait(false);
                        var hit = batch.FirstOrDefault(x => x.Key != null);
                        if (hit.Key != null) { lock (found) found[name] = hit; return; }
                    }
                })).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            foreach (var row in pending) {
                foreach (string name in row.SkippedDomains) {
                    KeyValuePair<string,string> match;
                    if (found.TryGetValue(name, out match)) {
                        row.Routes[name] = match.Key;
                        row.Checks[name] = match.Value + " · " + match.Key + " (" + candidates[match.Key] + ")";
                    } else row.Checks[name] += " · другие IP не подошли";
                }
                Summarize(row, settings);
                row.Milliseconds += watch.ElapsedMilliseconds;
                row.CheckingAlternatives = false;
                progress(row);
            }
        }
    }
}
