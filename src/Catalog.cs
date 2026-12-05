using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    static class Catalog
    {
        internal static string[] Parse(string text)
        {
            var ips = new HashSet<string>();
            foreach (string raw in text.Split('\r', '\n')) {
                var parts = Regex.Split(raw.Split('#')[0].Trim(), @"\s+");
                if (parts.Length < 2 || !Probe.IsPublicV4(parts[0])) continue;
                // Import candidates only, never apply upstream hosts/comments/instructions.
                if (parts.Skip(1).Any(x => Domains.Contains(x) && Domains.IsCore(x))) ips.Add(parts[0]);
            }
            return ips.ToArray();
        }
        static async Task<string> Download(string url, int timeout, CancellationToken token)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.AllowAutoRedirect = false;
            request.Proxy = null;
            request.UserAgent = "SpotifyHostsTray/1.3";
            request.Timeout = timeout * 1000;
            request.ReadWriteTimeout = timeout * 1000;
            using (token.Register(() => request.Abort())) {
                try {
                    var get = request.GetResponseAsync();
                    await Probe.Deadline(get, timeout, token).ConfigureAwait(false);
                    using (var response = (HttpWebResponse)get.Result)
                    using (var stream = response.GetResponseStream())
                    using (var memory = new MemoryStream()) {
                        if (response.StatusCode != HttpStatusCode.OK) throw new IOException("HTTP " + (int)response.StatusCode);
                        byte[] buffer = new byte[8192];
                        while (memory.Length <= 1024 * 1024) {
                            var read = stream.ReadAsync(buffer, 0, buffer.Length, token);
                            await Probe.Deadline(read, timeout, token).ConfigureAwait(false);
                            if (read.Result == 0) return Encoding.UTF8.GetString(memory.ToArray());
                            memory.Write(buffer, 0, read.Result);
                        }
                        throw new IOException("Список больше 1 МБ.");
                    }
                } catch { request.Abort(); throw; }
            }
        }
        public static async Task<Dictionary<string, string>> Fetch(int timeout, CancellationToken token, Settings settings = null)
        {
            var output = new Dictionary<string, string>();
            var jobs = SourceCatalog.Active(settings,"hosts").Select(async source => {
                string text = null, cache = Paths.UserFile("catalog-" + source.Id + ".txt");
                try {
                    text = await Download(source.Address, timeout, token).ConfigureAwait(false);
                    if (Parse(text).Length == 0) throw new IOException("Нет подходящих адресов Spotify.");
                    File.WriteAllText(cache, text, Encoding.UTF8);
                    SourceCatalog.Status[source.Id]=Parse(text).Length+" адресов";
                    Log.Write("Обновлён список: " + source.Name);
                } catch (OperationCanceledException) { throw; }
                catch (Exception e) {
                    token.ThrowIfCancellationRequested();
                    SourceCatalog.Status[source.Id]="Недоступен / кеш";
                    Log.Write(source.Name + ": " + e.Message + ". Проверяю кеш и другие источники.");
                    if (File.Exists(cache) && new FileInfo(cache).Length <= 1024 * 1024) text = File.ReadAllText(cache);
                }
                if (text != null) lock (output) foreach (string ip in Parse(text)) output[ip] = source.Name+" · список";
            }).ToArray();
            await Task.WhenAll(jobs).ConfigureAwait(false);
            return output;
        }
    }
}
