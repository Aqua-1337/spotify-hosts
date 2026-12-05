using System;
using System.IO;
using System.Linq;
using System.Text;
using SpotifyHostsTray;

static class CoreTests
{
    static int count;
    static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL: " + name);
        count++; Console.WriteLine("PASS: " + name);
    }
    static void Throws(Action action, string name)
    {
        bool threw = false; try { action(); } catch { threw = true; } Assert(threw, name);
    }
    static WorkerRequest Request(string path, string action, string ip)
    {
        return new WorkerRequest { Action = action, Ip = ip, Domains = Domains.Default, ExpectedHash = HostWriter.Hash(File.ReadAllBytes(path)) };
    }
    static byte[] Reply(byte[] query, string ip, string owner)
    {
        var bytes = new System.Collections.Generic.List<byte>(query);
        bytes[2] = 129; bytes[3] = 128; bytes[6] = 0; bytes[7] = 1;
        if (owner == null) bytes.AddRange(new byte[] { 192,12 });
        else { var name = DnsWire.Query(owner); bytes.AddRange(name.Skip(12).Take(name.Length-16)); }
        bytes.AddRange(new byte[] { 0,1,0,1,0,0,0,60,0,4 });
        bytes.AddRange(System.Net.IPAddress.Parse(ip).GetAddressBytes()); return bytes.ToArray();
    }
    public static int Main()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "SpotifyHostsTray-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try {
            string original = "# local settings\r\n127.0.0.1 localhost\r\n188.130.251.99 API.SPOTIFY.COM intranet.example # keep this\r\n" +
                "188.130.251.99 open.spotify.com\r\n::1 ipv6.example api-partner.spotify.com\r\n# spotify.com in a comment\r\n";
            string applied = HostsText.Apply(original, "217.60.179.6", Domains.Default);
            Assert(applied.Contains("127.0.0.1 localhost\r\n"), "Unrelated line is byte-for-byte unchanged");
            Assert(applied.Contains("188.130.251.99\tintranet.example # keep this\r\n"), "Mixed aliases and inline comment survive");
            Assert(applied.Contains("::1\tipv6.example\r\n"), "Remove conflicting IPv6 Spotify alias only");
            Assert(!applied.Contains("188.130.251.99 open.spotify.com"), "Legacy Spotify override outside markers removed");
            Assert(applied.Contains("# spotify.com in a comment\r\n"), "Comment is not a domain mapping");
            Assert(applied == HostsText.Apply(applied, "217.60.179.6", Domains.Default), "Apply is idempotent");
            Assert(!HostsText.RemoveSpotify(applied).Contains("217.60.179.6"), "Disable removes managed overrides");
            string customBlock = HostsText.Begin + "\n217.60.179.6 api.spotify.com\n10.0.0.2 internal.example\n# user note\n" + HostsText.End + "\n";
            string cleaned = HostsText.RemoveSpotify(customBlock);
            Assert(cleaned.Contains("10.0.0.2 internal.example\n") && cleaned.Contains("# user note\n"), "Unrelated additions inside managed block preserved");
            Throws(() => HostsText.RemoveSpotify(HostsText.Begin + "\napi.spotify.com"), "Broken block fails closed");
            Throws(() => HostsText.Apply(original, "127.0.0.1", Domains.Default), "Loopback candidate rejected");
            Throws(() => HostsText.Apply(original, "217.60.179.6", new[] { "accounts.google.com" }), "Worker rejects unrelated domains");
            foreach (string ip in new[] { "0.0.0.0", "10.1.2.3", "172.16.0.1", "192.168.1.1", "100.64.0.1", "169.254.1.1", "224.1.1.1", "::1", "192.0.2.1", "198.51.100.1", "2130706433", "0xd93cb306", "217.60.179.006" })
                Assert(!Probe.IsPublicV4(ip), "Reject special address " + ip);
            Assert(Probe.IsPublicV4("217.60.179.6"), "Public IPv4 accepted");
            Assert(Probe.ValidateResponse("api.spotify.com", "HTTP/1.1 401 Unauthorized\r\nContent-Type: application/json\r\n\r\n{\"error\":{\"status\":401}}") == "401", "Expected unauthenticated Spotify API response accepted");
            Throws(() => Probe.ValidateResponse("api.spotify.com", "HTTP/1.1 200 OK\r\n\r\nproxy page"), "Generic proxy success page rejected");
            Throws(() => Probe.ValidateResponse("api.spotify.com", "HTTP/1.1 401 Unauthorized\r\n\r\n<html>denied</html>"), "Generic unauthorized page rejected");
            Throws(() => Probe.ValidateResponse("api.spotify.com", "HTTP/1.1 401 Unauthorized\r\n"), "Truncated headers rejected");
            Throws(() => Probe.ValidateResponse("gew1-spclient.spotify.com", "HTTP/1.1 403 Forbidden\r\n\r\nblocked"), "Blocked endpoint rejected");
            string path = Path.Combine(scratch, "hosts"), backups = Path.Combine(scratch, "backups");
            File.WriteAllText(path, original, new UTF8Encoding(false));
            HostWriter.Commit(path, backups, Request(path, "apply", "217.60.179.6"));
            Assert(File.ReadAllText(path) == applied, "File transaction writes expected content");
            Assert(File.ReadAllText(Path.Combine(backups, "original.hosts")) == original, "Initial backup precedes mutation");
            int backupCount = Directory.GetFiles(backups).Length;
            HostWriter.Commit(path, backups, Request(path, "apply", "217.60.179.6"));
            Assert(Directory.GetFiles(backups).Length == backupCount, "Unchanged hosts produces no backup churn");
            var stale = Request(path, "disable", null);
            File.AppendAllText(path, "10.0.0.7 new.internal\r\n");
            Throws(() => HostWriter.Commit(path, backups, stale), "Concurrent edit aborts transaction");
            HostWriter.Commit(path, backups, Request(path, "restore", null));
            string restored = File.ReadAllText(path);
            Assert(restored.Contains("10.0.0.7 new.internal\r\n"), "Rollback preserves intervening unrelated edits");
            Assert(restored.Contains("188.130.251.99 API.SPOTIFY.COM") || restored.Contains("188.130.251.99 api.spotify.com"), "Rollback restores original Spotify addresses");
            Assert(!restored.Contains(HostsText.Begin), "Rollback removes application block");
            HostWriter.Commit(path, backups, Request(path, "disable", null));
            Assert(HostsText.ExtractSpotify(File.ReadAllText(path)).Length == 0, "Disable returns all allowlisted names to normal DNS");
            foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true), Encoding.GetEncoding(1251) }) {
                File.WriteAllText(path, "# локальная запись\r\n127.0.0.1 localhost\r\n", encoding);
                byte[] expectedPrefix = File.ReadAllBytes(path);
                var document = HostsText.Read(path);
                Assert(document.Bytes(document.Text).SequenceEqual(expectedPrefix), "Encoding round-trip " + encoding.EncodingName);
            }
            var settings = new Settings(); settings.Validate();
            string config = Path.Combine(scratch, "settings.json"); Json.Write(config, settings);
            var loaded = Json.Read<Settings>(config); loaded.Validate();
            Assert(loaded.SelectedDomains.SequenceEqual(Domains.Recommended) && loaded.IntervalMinutes == 180, "Settings persist and validate");
            loaded.SourceEntries.First(x=>x.Kind=="dns").Address="https://example.com/x";
            Throws(() => loaded.Validate(), "DNS source URLs rejected");
            var allDomains = new Settings { SelectedDomains = Domains.Allowed, PublishedLists = false };
            Func<string, string, int, System.Threading.CancellationToken, System.Threading.Tasks.Task<string>> fake =
                (ip, domain, seconds, token) => {
                    if (domain == "login.app.spotify.com" || domain == "appresolve.spotify.com") throw new IOException("TLS closed");
                    return System.Threading.Tasks.Task.FromResult("200");
                };
            var partial = Probe.CheckCandidate(allDomains, "217.60.179.6", "test", fake, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(partial.Good, "Selecting all domains does not reject a healthy core route");
            Assert(partial.SkippedDomains.Contains("login.app.spotify.com") && !partial.WorkingDomains.Contains("login.app.spotify.com"), "Unavailable optional domain is not written to hosts");
            Assert(Domains.Default.All(x => partial.WorkingDomains.Contains(x)), "Core domains remain applicable despite optional failure");
            Func<string, string, int, System.Threading.CancellationToken, System.Threading.Tasks.Task<string>> deadCore =
                (ip, domain, seconds, token) => { throw new IOException("Core unavailable"); };
            Assert(!Probe.CheckCandidate(allDomains, "217.60.179.6", "test", deadCore, System.Threading.CancellationToken.None).GetAwaiter().GetResult().Good,
                "A failing core endpoint still rejects the candidate");
            Throws(() => Probe.ValidateResponse("i.scdn.co", "HTTP/1.1 404 Not Found\r\n\r\nmissing"), "A CDN root 404 is not a successful cover test");
            Assert(Probe.ValidateResponse("i.scdn.co", "HTTP/1.1 206 Partial Content\r\nContent-Type: image/jpeg\r\n\r\nabcdefghijklmnopqrstuv") == "206", "Actual image partial response is accepted");
            Throws(() => Probe.ValidateResponse("i.scdn.co", "HTTP/1.1 200 OK\r\nContent-Type: text/html\r\n\r\nabcdefghijklmnopqrstuv"), "CDN error HTML is rejected");
            var catalogIps = Catalog.Parse("# comment\n217.60.179.6 api.spotify.com\n0.0.0.0 api.spotify.com\n127.0.0.1 api.spotify.com\n8.8.8.8 unrelated.example\n217.60.179.6 API.SPOTIFY.COM\n159.194.200.33 gew1-spclient.spotify.com\n");
            Assert(catalogIps.Length == 2 && catalogIps.Contains("217.60.179.6") && catalogIps.Contains("159.194.200.33"), "Published lists import only public Spotify candidates, no block rules or unrelated names");
            var migrated = new Settings { Schema = 0, PublishedLists = false, SelectedDomains = Domains.Allowed };
            migrated.Validate();
            Assert(migrated.PublishedLists && migrated.SelectedDomains.Length == Domains.Allowed.Length, "Settings migration enables live catalogs and preserves domain choices");
            var scan = Probe.ScanCandidates(new Settings(), new System.Collections.Generic.Dictionary<string,string> {
                { "217.60.179.6", "working" }, { "217.144.190.216", "slow" }
            }, (ip, domain, seconds, token) => ip == "217.60.179.6" ? System.Threading.Tasks.Task.FromResult("200") :
                System.Threading.Tasks.Task.Delay(20, token).ContinueWith(t => { t.GetAwaiter().GetResult(); return "200"; }),
                r => {}, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(scan.Count == 2 && scan.All(x=>x.Good), "Every API candidate is checked even after an early success");
            using (var stop = new System.Threading.CancellationTokenSource()) {
                stop.Cancel();
                Throws(() => Probe.ScanCandidates(new Settings(), new System.Collections.Generic.Dictionary<string,string> {
                    { "217.60.179.6", "test" }
                }, fake, r => {}, stop.Token).GetAwaiter().GetResult(), "User cancellation still stops before application");
            }
            using (var disposed = new System.Threading.CancellationTokenSource()) {
                bool cancelled = false;
                try { Probe.CheckCandidate(new Settings(), "217.60.179.6", "test",
                    (ip, domain, seconds, token) => { disposed.Cancel(); throw new ObjectDisposedException("stream"); },
                    disposed.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { cancelled = true; }
                Assert(cancelled, "Closing a cancelled socket is reported as cancellation, not a server failure");
            }
            var mixedRoutes = new System.Collections.Generic.Dictionary<string,string> {
                { "api.spotify.com", "217.60.179.6" }, { "i.scdn.co", "2.20.245.181" },
                { "image-cdn-fa.spotifycdn.com", "199.232.210.250" }
            };
            string mixed = HostsText.Apply(original,mixedRoutes);
            Assert(mixed.Contains("217.60.179.6 api.spotify.com") && mixed.Contains("2.20.245.181 i.scdn.co") &&
                mixed.Contains("199.232.210.250 image-cdn-fa.spotifycdn.com"), "API and individual CDNs can use different verified IPs");
            Assert(mixed == HostsText.Apply(mixed,mixedRoutes), "A per-domain routing map remains idempotent");
            Throws(()=>HostsText.Apply(original,new System.Collections.Generic.Dictionary<string,string>{{"i.scdn.co","127.0.0.1"}}), "Per-domain map rejects private addresses");
            Throws(()=>HostsText.Apply(original,new System.Collections.Generic.Dictionary<string,string>{{"example.com","2.20.245.181"}}), "Per-domain worker still cannot edit unrelated names");
            Throws(()=>HostsText.Apply(original,new System.Collections.Generic.Dictionary<string,string>{{"i.scdn.co","2.20.245.181"},{"I.SCDN.CO","2.20.245.168"}}), "Conflicting case variants of the same domain are rejected");
            File.WriteAllText(path,original,new UTF8Encoding(false));
            var routeRequest = Request(path,"apply","217.60.179.6"); routeRequest.Routes = mixedRoutes;
            HostWriter.Commit(path,backups,routeRequest);
            Assert(File.ReadAllText(path)==mixed, "Worker applies a validated mixed routing map");
            string jsonMap = Path.Combine(scratch,"routes.json"); Json.Write(jsonMap,routeRequest);
            Assert(Json.Read<WorkerRequest>(jsonMap).Routes["i.scdn.co"]=="2.20.245.181", "Worker protocol round-trips a simple JSON routing map");
            var query = DnsWire.Query("api.spotify.com");
            var dnsReply = Reply(query,"31.58.216.201",null);
            Assert(DnsWire.Answers(dnsReply,query,"api.spotify.com").SequenceEqual(new[]{"31.58.216.201"}), "DNS-over-HTTPS parser accepts a matching compressed A record");
            Assert(DnsWire.Answers(Reply(query,"127.0.0.1",null),query,"api.spotify.com").Length==0, "DNS response cannot introduce private proxy candidates");
            Assert(DnsWire.Answers(Reply(query,"8.8.8.8","unrelated.example"),query,"api.spotify.com").Length==0, "Unrelated DNS records are excluded");
            var wrongId = (byte[])dnsReply.Clone(); wrongId[0] ^= 1;
            Throws(()=>DnsWire.Answers(wrongId,query,"api.spotify.com"), "Wrong DNS transaction rejected");
            var loopName = (byte[])dnsReply.Clone(); loopName[12]=192; loopName[13]=12;
            Throws(()=>DnsWire.Answers(loopName,query,"api.spotify.com"), "DNS pointer loop rejected");
            Throws(()=>DnsWire.Answers(dnsReply.Take(dnsReply.Length-1).ToArray(),query,"api.spotify.com"), "Truncated DNS address rejected");
            Throws(()=>DnsWire.Answers(dnsReply,query,"i.scdn.co"), "DNS response must echo the requested domain");
            var beforeUpgrade = new Settings { Schema=2, Enabled=false,
                SelectedDomains=Domains.Default.Concat(new[]{"i.scdn.co","image-cdn-ak.spotifycdn.com"}).ToArray() };
            beforeUpgrade.Validate();
            Assert(beforeUpgrade.SelectedDomains.Contains("image-cdn-fa.spotifycdn.com") && !beforeUpgrade.Enabled && beforeUpgrade.SmartDns,
                "Upgrade adds Fastly cover support and independent DNS sources without undoing pause");
            var defaults=SourceCatalog.Defaults();
            Assert(defaults.Count==12 && defaults.Any(x=>x.Name=="Bezmezhau") && defaults.Any(x=>x.Name=="AstraCat"),
                "Unified source list exposes all twelve real sources with Latin names");
            var sourceSettings=new Settings();
            sourceSettings.SourceEntries.First(x=>x.Id=="comss").Enabled=false;
            Assert(!SourceCatalog.Active(sourceSettings,"smart").Any(x=>x.Id=="comss"),"A source checkbox actually excludes that endpoint");
            sourceSettings.SourceEntries.First(x=>x.Id=="malw-hosts").Address="https://example.com/custom-hosts";
            Assert(SourceCatalog.Active(sourceSettings,"hosts").First().Address=="https://example.com/custom-hosts",
                "Edited source URLs are consumed by the fetcher");
            Throws(()=>new SourceSpec { Id="bad",Name="Bad",Kind="smart",Address="http://example.com/dns-query" }.Validate(),
                "Source editor rejects unencrypted HTTPS-source URLs");
            Json.Write(config,sourceSettings); var sourceLoaded=Json.Read<Settings>(config); sourceLoaded.Validate();
            Assert(!sourceLoaded.SourceEntries.First(x=>x.Id=="comss").Enabled &&
                sourceLoaded.SourceEntries.First(x=>x.Id=="malw-hosts").Address=="https://example.com/custom-hosts",
                "Custom source URLs and per-source switches persist");
            var largePool=Enumerable.Range(1,140).ToDictionary(i=>"8.8.4."+i,i=>"test");
            var scannedPool=Probe.ScanCandidates(new Settings { SelectedDomains=new[]{"api.spotify.com"} },largePool,
                (ip,domain,seconds,token)=>System.Threading.Tasks.Task.FromResult("401"),r=>{},
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(scannedPool.Count==140 && scannedPool.All(x=>x.ScanTotal==140),
                "API scan checks every collected address beyond the former 128-address limit");
            var candidateIps=Enumerable.Range(1,12).ToDictionary(i=>"8.8.4."+i,i=>"test");
            var tried=new System.Collections.Generic.HashSet<string>();
            var coverWinner=CoverRouting.Find("i.scdn.co",candidateIps,new Settings(),(ip,domain,seconds,token,sample)=>{
                lock(tried) tried.Add(ip);
                if(ip!="8.8.4.12") throw new IOException("Unavailable");
                return System.Threading.Tasks.Task.FromResult("206");
            },System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(coverWinner=="8.8.4.12" && tried.Count==12,"Cover search reaches a working address beyond former five/eight-address limits");
            tried.Clear();
            var noCover=CoverRouting.Find("i.scdn.co",candidateIps,new Settings(),(ip,domain,seconds,token,sample)=>{
                lock(tried) tried.Add(ip); throw new IOException("Unavailable");
            },System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(noCover==null && tried.Count==12,"Missing CDN exhausts every collected candidate before reporting failure");
            tried.Clear();
            var fullCover=CoverRouting.Find("i.scdn.co",candidateIps,new Settings(),(ip,domain,seconds,token,sample)=>{
                lock(tried) tried.Add(ip); return System.Threading.Tasks.Task.FromResult("206");
            },System.Threading.CancellationToken.None,null,true).GetAwaiter().GetResult();
            Assert(fullCover!=null && tried.Count==12,"Manual CDN search checks every address even when the first address works");
            Func<string,ProbeResult> resultFor=ip=>new ProbeResult { Ip=ip,Good=true,WorkingDomains=Domains.Default,
                Routes=Domains.Default.ToDictionary(x=>x,x=>ip),CoverTotal=3 };
            var autoResults=new System.Collections.Generic.List<ProbeResult>{resultFor("8.8.4.1"),resultFor("8.8.4.2"),resultFor("8.8.4.3")};
            int coverCalls=0;
            Probe.CompleteCandidates(autoResults,new Settings(),false,r=>{
                coverCalls++; r.CoverCheckComplete=true; r.CoverGood=coverCalls==1?2:3;
                return System.Threading.Tasks.Task.FromResult(0);
            },System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(coverCalls==2 && !Probe.IsComplete(autoResults[0]) && Probe.IsComplete(autoResults[1]),
                "Automatic round continues after 2/3 and stops only on a complete route");
            int fullCalls=0;
            var manualResults=new System.Collections.Generic.List<ProbeResult>{resultFor("8.8.4.1"),resultFor("8.8.4.2"),resultFor("8.8.4.3")};
            Probe.CompleteCandidates(manualResults,new Settings(),true,r=>{
                fullCalls++; r.CoverCheckComplete=true; r.CoverGood=3; return System.Threading.Tasks.Task.FromResult(0);
            },System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(fullCalls==3,"Manual mode checks covers for every healthy API even after finding 3/3");
            int rounds=0,retries=0;
            var finalRound=SearchRounds.UntilComplete(ct=>{
                rounds++; var r=resultFor("8.8.4.1"); r.CoverCheckComplete=true; r.CoverGood=rounds<3?2:3;
                return System.Threading.Tasks.Task.FromResult(new System.Collections.Generic.List<ProbeResult>{r});
            },(r,e)=>{retries++;},ct=>System.Threading.Tasks.Task.FromResult(0),
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(rounds==3 && retries==2 && Probe.IsComplete(finalRound[0]),
                "Automatic search refreshes and repeats incomplete rounds until 3/3");
            using(var autoStop=new System.Threading.CancellationTokenSource()) {
                bool stopped=false;
                try { SearchRounds.UntilComplete(ct=>System.Threading.Tasks.Task.FromResult(
                    new System.Collections.Generic.List<ProbeResult>{resultFor("8.8.4.1")}),
                    (r,e)=>autoStop.Cancel(),ct=>System.Threading.Tasks.Task.Delay(30000,ct),autoStop.Token).GetAwaiter().GetResult(); }
                catch(OperationCanceledException) {stopped=true;}
                Assert(stopped,"Pause/cancel interrupts automatic waiting between rounds");
            }
            Console.WriteLine("All " + count + " checks passed."); return 0;
        } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally {
            if (Path.GetFullPath(scratch).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                Directory.Delete(scratch, true);
        }
    }
}
