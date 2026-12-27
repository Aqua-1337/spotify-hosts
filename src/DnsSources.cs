using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    [DataContract] class DnsJson
    {
        [DataMember] public int Status;
        [DataMember] public DnsAnswer[] Answer;
    }
    [DataContract] class DnsAnswer
    {
        [DataMember] public string name;
        [DataMember] public int type;
        [DataMember] public string data;
    }
    static class HttpsData
    {
        internal static async Task<byte[]> Get(string uri, string accept, int timeout, CancellationToken token, int limit = 65536)
        {
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.AllowAutoRedirect = false; request.Proxy = null; request.Accept = accept;
            request.UserAgent = Paths.UserAgent; request.Timeout = request.ReadWriteTimeout = timeout * 1000;
            using (token.Register(() => request.Abort())) {
                try {
                    var task = request.GetResponseAsync();
                    await Probe.Deadline(task, timeout, token).ConfigureAwait(false);
                    using (var response = (HttpWebResponse)task.Result)
                    using (var stream = response.GetResponseStream())
                    using (var memory = new MemoryStream()) {
                        if (response.StatusCode != HttpStatusCode.OK) throw new IOException("HTTP " + (int)response.StatusCode);
                        var buffer = new byte[4096];
                        while (memory.Length <= limit) {
                            var read = stream.ReadAsync(buffer, 0, buffer.Length, token);
                            await Probe.Deadline(read, timeout, token).ConfigureAwait(false);
                            if (read.Result == 0) return memory.ToArray();
                            memory.Write(buffer, 0, read.Result);
                        }
                        throw new IOException("Размер ответа сервера превышает " + (limit / 1024) + " КБ.");
                    }
                } catch { request.Abort(); token.ThrowIfCancellationRequested(); throw; }
            }
        }
    }
    static class DnsSources
    {
        public static async Task<Dictionary<string,string>> Direct(string domain, int timeout, CancellationToken token, Settings settings = null)
        {
            var output = new Dictionary<string,string>();
            await Task.WhenAll(SourceCatalog.Active(settings,"cdn").Select(async source => {
                try {
                    string url=source.Address+(source.Address.Contains("?")?"&":"?")+"name="+Uri.EscapeDataString(domain)+"&type=A";
                    byte[] data = await HttpsData.Get(url, "application/dns-json", timeout, token).ConfigureAwait(false);
                    using (var memory = new MemoryStream(data)) {
                        var message = (DnsJson)new DataContractJsonSerializer(typeof(DnsJson)).ReadObject(memory);
                        if (message.Status != 0 || message.Answer == null) { SourceCatalog.Status[source.Id]="Нет адресов"; return; }
                        SourceCatalog.Status[source.Id]=UiText.Addresses(message.Answer.Count(x=>x.type==1 && Probe.IsPublicV4(x.data)));
                        lock (output) foreach (var answer in message.Answer.Where(x => x.type == 1 && Probe.IsPublicV4(x.data)))
                            output[answer.data] = source.Name+" · прямой IP";
                    }
                } catch (OperationCanceledException) { throw; }
                catch (Exception e) { token.ThrowIfCancellationRequested(); SourceCatalog.Status[source.Id]="Недоступен"; Log.Write(source.Name + " " + domain + ": " + e.GetBaseException().Message); }
            })).ConfigureAwait(false);
            return output;
        }
        public static async Task<Dictionary<string,string>> Smart(string domain, int timeout, CancellationToken token, Settings settings = null)
        {
            var output = new Dictionary<string,string>();
            var jobs = SourceCatalog.Active(settings,"smart").Select(async source => {
                string name = source.Name;
                try {
                    byte[] query = DnsWire.Query(domain);
                    string encoded = Convert.ToBase64String(query).TrimEnd('=').Replace('+','-').Replace('/','_');
                    var data = await HttpsData.Get(source.Address + (source.Address.Contains("?")?"&":"?")+"dns=" + encoded, "application/dns-message", timeout, token).ConfigureAwait(false);
                    string[] ips = DnsWire.Answers(data, query, domain);
                    SourceCatalog.Status[source.Id]=UiText.Addresses(ips.Length);
                    lock (output) foreach (string ip in ips) output[ip] = name + " · Smart DNS";
                    Log.Write(name + " " + domain + ": " + (ips.Length == 0 ? "нет адресов" : String.Join(", ", ips)));
                } catch (OperationCanceledException) { throw; }
                catch (Exception e) { token.ThrowIfCancellationRequested(); SourceCatalog.Status[source.Id]="Недоступен"; Log.Write(name + " " + domain + ": " + e.GetBaseException().Message); }
            }).ToArray();
            await Task.WhenAll(jobs).ConfigureAwait(false);
            return output;
        }
    }
    static class DnsWire
    {
        public static byte[] Query(string domain)
        {
            var bytes = new List<byte>(64);
            byte[] id = new byte[2]; using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(id);
            bytes.AddRange(id);
            bytes.AddRange(new byte[] { 1,0,0,1,0,0,0,0,0,0 });
            foreach (string label in domain.Split('.')) {
                if (label.Length == 0 || label.Length > 63 || label.Any(x => x > 127)) throw new IOException("Недопустимое DNS-имя.");
                bytes.Add((byte)label.Length); bytes.AddRange(Encoding.ASCII.GetBytes(label));
            }
            bytes.AddRange(new byte[] { 0,0,1,0,1 });
            if (bytes.Count > 271) throw new IOException("Слишком длинное DNS-имя.");
            return bytes.ToArray();
        }
        static int Word(byte[] data, int offset)
        {
            if (offset < 0 || offset + 2 > data.Length) throw new IOException("Сервер прислал неполный ответ DNS.");
            return data[offset] * 256 + data[offset + 1];
        }
        static string Name(byte[] data, ref int offset)
        {
            int position = offset, end = -1;
            var labels = new List<string>(); var visited = new HashSet<int>();
            while (true) {
                if (position < 0 || position >= data.Length || !visited.Add(position) || visited.Count > 128)
                    throw new IOException("Не удалось прочитать сжатое имя в ответе DNS.");
                int length = data[position++];
                if ((length & 192) == 192) {
                    if (position >= data.Length) throw new IOException("В ответе DNS не хватает данных для чтения указателя.");
                    if (end < 0) end = position + 1;
                    position = ((length & 63) << 8) | data[position]; continue;
                }
                if (length > 63 || position + length > data.Length) throw new IOException("В ответе DNS повреждена часть доменного имени.");
                if (length == 0) { if (end < 0) end = position; break; }
                labels.Add(Encoding.ASCII.GetString(data, position, length).ToLowerInvariant()); position += length;
                if (labels.Sum(x => x.Length + 1) > 254) throw new IOException("Слишком длинное DNS-имя.");
            }
            offset = end; return String.Join(".", labels);
        }
        public static string[] Answers(byte[] data, byte[] query, string domain)
        {
            if (data.Length < 12 || query.Length < 12 || data[0] != query[0] || data[1] != query[1] ||
                (data[2] & 128) == 0 || (data[2] & 2) != 0 || Word(data,4) != 1)
                throw new IOException("Неверный DNS-ответ.");
            if ((data[3] & 15) != 0) return new string[0];
            int offset = 12;
            if (Name(data, ref offset) != domain.ToLowerInvariant() || Word(data, offset) != 1 || Word(data, offset + 2) != 1)
                throw new IOException("DNS-ответ не соответствует запросу.");
            offset += 4;
            int records = Word(data,6) + Word(data,8) + Word(data,10);
            if (records > 256) throw new IOException("Сервер вернул больше 256 записей DNS.");
            var addresses = new Dictionary<string,List<string>>();
            var aliases = new Dictionary<string,string>();
            for (int i = 0; i < records; i++) {
                string owner = Name(data, ref offset);
                int type = Word(data,offset), recordClass = Word(data,offset+2), length = Word(data,offset+8);
                offset += 10;
                if (offset + length > data.Length) throw new IOException("Сервер прислал неполную запись DNS.");
                if (recordClass == 1 && type == 1 && length == 4) {
                    string ip = new IPAddress(data.Skip(offset).Take(4).ToArray()).ToString();
                    if (Probe.IsPublicV4(ip)) {
                        if (!addresses.ContainsKey(owner)) addresses[owner] = new List<string>();
                        addresses[owner].Add(ip);
                    }
                } else if (recordClass == 1 && type == 5) {
                    int nameOffset = offset; string alias = Name(data, ref nameOffset);
                    if (nameOffset > offset + length) throw new IOException("В ответе DNS повреждена запись CNAME.");
                    aliases[owner] = alias;
                }
                offset += length;
            }
            var result = new HashSet<string>(); var seen = new HashSet<string>(); string name = domain.ToLowerInvariant();
            while (seen.Add(name) && seen.Count <= 16) {
                if (addresses.ContainsKey(name)) foreach (string ip in addresses[name]) result.Add(ip);
                string next; if (!aliases.TryGetValue(name, out next)) break; name = next;
            }
            return result.ToArray();
        }
    }
}
