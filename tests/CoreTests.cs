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
    static void CheckLog(string folder)
    {
        var now = new DateTime(2026, 1, 20, 12, 0, 0);
        string file = Path.Combine(folder, "history.log");
        var log = new ActivityLog(file);
        log.Append(now.AddDays(-8), "old archived\r\nobsolete line");
        log.Append(now.AddDays(-7), "exactly seven days");
        File.Move(file, file + ".previous");
        log.Append(now.AddDays(-7).AddSeconds(-1), "old current");
        log.Append(now, "first line\r\nsecond line");
        string revision = log.Revision;
        log.Append(now, "latest");
        string text = log.NewestFirst();
        Assert(revision != log.Revision && text.StartsWith("2026-01-20 12:00:00  latest\r\n"), "Last write appears first even for matching timestamps");
        Assert(text.Contains("first line\r\nsecond line") && text.Contains("old archived"), "Multiline entries and rotated log are shown intact");
        log.Prune(now, 0);
        Assert(log.NewestFirst() == text, "Zero days disables age-based log cleanup");
        log.Prune(now, 7);
        text = log.NewestFirst();
        Assert(!text.Contains("old ") && !text.Contains("obsolete") && text.Contains("exactly seven days") && text.Contains("second line"),
            "Cleanup removes only whole expired records from both logs");
        log.Clear();
        Assert(!File.Exists(file) && !File.Exists(file + ".previous") && log.NewestFirst() == "", "Clear removes both files");
        log.Append(now, "after clear");
        Assert(log.NewestFirst().Contains("after clear"), "Logging resumes normally after clear");
    }

    static void CheckUserText()
    {
        Assert(UiText.Addresses(0) == "Нет адресов" && UiText.Addresses(1) == "1 адрес" &&
            UiText.Addresses(2) == "2 адреса" && UiText.Addresses(5) == "5 адресов", "Address counts use the correct Russian form");
        Assert(UiText.Addresses(11) == "11 адресов" && UiText.Addresses(14) == "14 адресов" &&
            UiText.Addresses(21) == "21 адрес" && UiText.Addresses(122) == "122 адреса", "Address counts handle teens and larger numbers");
        Assert(UiText.ForDomains(1) == "для 1 домена" && UiText.ForDomains(11) == "для 11 доменов" &&
            UiText.DomainsChecked(24) == "24 домена", "Domain counts agree with their context");
        Assert(UiText.AfterAttempts(1) == "За 1 попытку" && UiText.AfterAttempts(2) == "За 2 попытки" &&
            UiText.AfterAttempts(15) == "За 15 попыток", "Retry descriptions use the right noun form");
        Assert(UiText.WithCovers("Готово", new ProbeResult()) == "Готово" &&
            UiText.WithCovers("Готово", new ProbeResult { CoverGood = 0, CoverTotal = 3 }).EndsWith("0/3"),
            "Disabled covers omit the score, failed checks retain it");
        Assert(UiText.InvalidDomain("example.com").Contains("example.spotify.com") &&
            UiText.InvalidDomain("217.60.179.6").Contains("нижнее поле") &&
            UiText.InvalidDomain("::1").Contains("IPv6"), "Domain guidance distinguishes a name, IPv4 and IPv6");
        Assert(UiText.Passed("api.spotify.com", "401").Contains("проверка пройдена (HTTP 401)"), "A successful API probe explains its HTTP code");
    }

    static void CheckCustomDomains(string folder)
    {
        const string name = "example.spotify.com";
        foreach (string invalid in new[] { "example.com", "spotify.com.bad.test", "fakespotify.com", "api.spotify.com",
            "*.spotify.com", ".spotify.com", "a..spotify.com", "-bad.spotify.com", "bad-.spotify.com",
            "bad.spotif\u0443.com", "127.0.0.1", "https://a.spotify.com", "a.spotify.com:80", "a.spotify.com/path",
            "1.2.3.4 b.spotify.com", "a.spotify.com\n", "a.spotify.com\r\n1.1.1.1 x.spotify.com",
            new string('x',64) + ".spotify.com", String.Concat(Enumerable.Repeat("valid.", 41)) + "scdn.co." + name })
            Assert(!Domains.IsCustomName(invalid), "Reject invalid or built-in custom name " + invalid.Replace("\r", "").Replace("\n", ""));
        Throws(() => Domains.ValidateCustom(new[] { name, name.ToUpperInvariant() }), "Reject custom domain duplicates regardless of case");
        Throws(() => Domains.ValidateCustom(Enumerable.Range(0, 33).Select(i => "site" + i + ".spotify.com")), "Limit custom entries");
        Throws(() => new Settings { SelectedDomains = new[] { name } }.Validate(), "Unknown selection requires an explicit custom entry");
        var settings = new Settings {
            CustomDomains = new[] { name.ToUpperInvariant(), "my-site.cdn.spotifycdn.com", "unused.scdn.co" },
            SelectedDomains = Domains.Default.Concat(new[] { name, "my-site.cdn.spotifycdn.com" }).ToArray(),
            LogDays = 0, OverviewTop = 500, OverviewBottom = 270
        };
        settings.Validate();
        var file = Path.Combine(folder, "custom.json");
        Json.Write(file, settings.Copy());
        var read = Json.Read<Settings>(file); read.Validate();
        Assert(read.CustomDomains.Contains(name) && read.CustomDomains.Contains("unused.scdn.co") && !read.SelectedDomains.Contains("unused.scdn.co"),
            "Keep checked and unchecked names separately after restart");
        Assert(read.OverviewTop == 500 && read.OverviewBottom == 270 && read.LogDays == 0, "Pane sizes and disabled log cleanup survive save and reload");
        File.WriteAllText(file, "{\"Schema\":5,\"AutoAttempts\":0,\"SelectedDomains\":[\"api.spotify.com\"]}");
        var old = Json.Read<Settings>(file); old.Validate();
        Assert(old.LogDays == 7 && old.AutoAttempts == 0 && old.CustomDomains.Length == 0 && old.OverviewTop > 0 &&
            old.SelectedDomains.SequenceEqual(new[] { "api.spotify.com" }), "Pre-1.5 settings retain choices and get safe defaults");
        var result = Probe.CheckCandidate(read, "217.60.179.6", "local", (ip, domain, timeout, token) => {
            if (domain == "my-site.cdn.spotifycdn.com") throw new IOException("no route");
            return System.Threading.Tasks.Task.FromResult("200");
        }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
        Assert(result.Good && result.Routes.ContainsKey(name) && result.SkippedDomains.Contains("my-site.cdn.spotifycdn.com") &&
            !result.Routes.ContainsKey("unused.scdn.co"), "Optional custom names use the probe and only checked successes reach the map");
        var onlyCustom = new Settings { CustomDomains = new[] { name }, SelectedDomains = new[] { name } };
        onlyCustom.Validate();
        var unavailable = Probe.CheckCandidate(onlyCustom, "217.60.179.6", "local", (ip, domain, timeout, token) => {
            if (domain == name) throw new IOException("offline");
            return System.Threading.Tasks.Task.FromResult("401");
        }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
        Assert(!unavailable.Good && unavailable.Routes.Count == 0, "A working control API alone cannot apply an empty custom-only result");
        string original = "10.1.2.3 manual.spotify.com # keep\r\n";
        string hosts = Path.Combine(folder, "custom-hosts"), backups = Path.Combine(folder, "custom-backups");
        File.WriteAllText(hosts, original);
        var request = Request(hosts, "apply", result.Ip);
        request.Routes = result.Routes;
        Throws(() => HostWriter.Commit(hosts, backups, request), "Worker requires a separately allowed custom name");
        Throws(() => HostsText.Apply(original, result.Routes, new[] { "example.com" }), "Invalid allowlist cannot expand the worker scope");
        Throws(() => HostsText.Apply("10.1.2.3 EXAMPLE.SPOTIFY.COM\n", result.Routes, new[] { name }), "Conflicting manual custom aliases are protected");
        HostWriter.Commit(hosts, backups, request, read.CustomDomains.Intersect(read.SelectedDomains));
        string applied = File.ReadAllText(hosts);
        Assert(HostsText.ExtractSpotify(applied).Contains(name) && HostsText.Apply(applied, result.Routes, new[] { name }) == applied,
            "Custom result is visible and reapplying is idempotent");
        Assert(HostsText.RemoveSpotify(applied) == original && HostsText.RestoreSpotify(applied, original) == original,
            "Disable and restore remove managed custom entries and preserve manual ones");
        Assert(!HostsText.Apply(applied, result.Ip, Domains.Default).Contains(name), "Next apply drops removed custom names");
    }

    public static int Main()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "SpotifyHostsTray-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        Log.Store = new ActivityLog(Path.Combine(scratch, "activity.log"));
        try {
            CheckUserText();
            CheckLog(scratch);
            CheckCustomDomains(scratch);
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
            var finalRound=SearchRounds.Run(ct=>{
                rounds++; var r=resultFor("8.8.4.1"); r.CoverCheckComplete=true; r.CoverGood=rounds<3?2:3;
                return System.Threading.Tasks.Task.FromResult(new System.Collections.Generic.List<ProbeResult>{r});
            },(attempt,r,e)=>{retries++;},ct=>System.Threading.Tasks.Task.FromResult(0),0,"",
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(rounds==3 && retries==2 && Probe.IsComplete(finalRound.Results[0]),
                "Automatic search refreshes and repeats incomplete rounds until 3/3");
            using(var autoStop=new System.Threading.CancellationTokenSource()) {
                bool stopped=false;
                try { SearchRounds.Run(ct=>System.Threading.Tasks.Task.FromResult(
                    new System.Collections.Generic.List<ProbeResult>{resultFor("8.8.4.1")}),
                    (attempt,r,e)=>autoStop.Cancel(),ct=>System.Threading.Tasks.Task.Delay(30000,ct),0,"",autoStop.Token).GetAwaiter().GetResult(); }
                catch(OperationCanceledException) {stopped=true;}
                Assert(stopped,"Pause/cancel interrupts automatic waiting between rounds");
            }
            Assert(new Settings().AutoAttempts==2,"Automatic search defaults to two attempts");
            var upgradedAttempts=new Settings { Schema=4,Enabled=false,AutoAttempts=0 };
            upgradedAttempts.Validate();
            Assert(upgradedAttempts.AutoAttempts==2 && !upgradedAttempts.Enabled,"Old settings acquire a finite default without undoing pause");
            var unlimitedSettings=new Settings { AutoAttempts=0 }; Json.Write(config,unlimitedSettings);
            var readUnlimited=Json.Read<Settings>(config); readUnlimited.Validate();
            Assert(readUnlimited.AutoAttempts==0 && readUnlimited.Copy().AutoAttempts==0,"Explicit unlimited mode persists and is copied");
            Throws(()=>new Settings { AutoAttempts=-1 }.Validate(),"Invalid attempt count cannot silently become unlimited");
            for(int limit=1;limit<=2;limit++) {
                int checkedRounds=0,waits=0;
                var bounded=SearchRounds.Run(ct=>{
                    checkedRounds++; var r=resultFor("8.8.4.1"); r.CoverGood=2; r.CoverCheckComplete=true;
                    return System.Threading.Tasks.Task.FromResult(new System.Collections.Generic.List<ProbeResult>{r});
                },(attempt,r,e)=>{},ct=>{waits++;return System.Threading.Tasks.Task.FromResult(0);},limit,"",
                    System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Assert(checkedRounds==limit && waits==limit-1 && bounded.Attempts==limit,
                    "Finite limit "+limit+" ends without an extra retry or delay");
            }
            int failedRounds=0;
            var failuresResult=SearchRounds.Run(ct=>{
                failedRounds++; throw new IOException("Source unavailable");
            },(attempt,r,e)=>{},ct=>System.Threading.Tasks.Task.FromResult(0),2,"",
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(failedRounds==2 && failuresResult.Results.Count==0 && failuresResult.Error!=null,
                "Errors consume the attempt budget and return control to the schedule");
            int bestRound=0;
            var retained=SearchRounds.Run(ct=>{
                bestRound++; var r=resultFor("8.8.4.1"); r.CoverGood=bestRound==1?2:1; r.CoverCheckComplete=true;
                return System.Threading.Tasks.Task.FromResult(new System.Collections.Generic.List<ProbeResult>{r});
            },(attempt,r,e)=>{},ct=>System.Threading.Tasks.Task.FromResult(0),2,"",
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(retained.Results.Single().CoverGood==2,"The best available result across attempts remains available for rechecking");
            int deadRound=0;
            var invalidated=SearchRounds.Run(ct=>{
                deadRound++; var r=resultFor("8.8.4.1"); r.Good=deadRound==1; r.CoverGood=2; r.CoverCheckComplete=true;
                return System.Threading.Tasks.Task.FromResult(new System.Collections.Generic.List<ProbeResult>{r});
            },(attempt,r,e)=>{},ct=>System.Threading.Tasks.Task.FromResult(0),2,"",
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(!invalidated.Results.Single().Good,"A later API failure invalidates that server's earlier success");
            int successfulRounds=0;
            SearchRounds.Run(ct=>{
                successfulRounds++; var r=resultFor("8.8.4.1"); r.CoverGood=3; r.CoverCheckComplete=true;
                return System.Threading.Tasks.Task.FromResult(new System.Collections.Generic.List<ProbeResult>{r});
            },(attempt,r,e)=>{throw new Exception("Unexpected retry");},ct=>System.Threading.Tasks.Task.FromResult(0),2,"",
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(successfulRounds==1,"A complete route can finish before the attempt limit");
            for(int currentCovers=0;currentCovers<=3;currentCovers++) for(int newCovers=0;newCovers<=3;newCovers++) {
                var current=resultFor("8.8.4.1"); current.CoverGood=currentCovers; current.CoverCheckComplete=true;
                var candidate=resultFor("8.8.4.2"); candidate.CoverGood=newCovers; candidate.CoverCheckComplete=true;
                Assert(CurrentRoute.ShouldReplace(candidate,current)==(newCovers>currentCovers),
                    "Route comparison "+currentCovers+"/3 -> "+newCovers+"/3 preserves ties and rejects regressions");
            }
            var healthyZero=resultFor("8.8.4.1"); healthyZero.CoverCheckComplete=true;
            var deadCurrent=resultFor("8.8.4.2"); deadCurrent.Good=false;
            Assert(CurrentRoute.ShouldReplace(healthyZero,deadCurrent),"A working API with 0/3 can replace a failed API");
            var unverified=resultFor("8.8.4.1");
            Assert(!CurrentRoute.ShouldReplace(unverified,deadCurrent),"Unchecked covers never qualify for automatic application");
            var tiedCurrent=resultFor("8.8.4.1"); tiedCurrent.CoverGood=2; tiedCurrent.CoverCheckComplete=true; tiedCurrent.Milliseconds=5000;
            var fasterNew=resultFor("8.8.4.2"); fasterNew.CoverGood=2; fasterNew.CoverCheckComplete=true; fasterNew.Milliseconds=1;
            fasterNew.WorkingDomains=Domains.Allowed;
            Assert(Object.ReferenceEquals(Probe.Best(new[]{fasterNew,tiedCurrent},tiedCurrent.Ip),tiedCurrent),
                "Equal cover coverage keeps the current API regardless of latency or optional domains");
            using(var session=new CheckSession()) {
                string state="running"; bool acceptedWhileStopping=true;
                session.Token.Register(()=>{state="stopped";session.Dispose();});
                session.Cancel(()=>{state="stopping";acceptedWhileStopping=session.AcceptsProgress;});
                Assert(state=="stopped" && !acceptedWhileStopping,"Synchronous cancellation completion cannot be overwritten by Stopping");
                session.Cancel(()=>state="stopping");
                Assert(state=="stopped" && !session.AcceptsProgress,"Repeated cancellation and late progress cannot revive a completed check");
            }
            using(var oldSession=new CheckSession()) using(var nextSession=new CheckSession()) {
                int writes=0; Action queued=()=>{if(oldSession.AcceptsProgress) writes++;};
                oldSession.Dispose(); queued();
                Assert(writes==0 && nextSession.AcceptsProgress,"Queued progress from an old run is rejected while a new run is active");
            }
            Func<string,System.Threading.CancellationToken,System.Threading.Tasks.Task<string[]>> fakeDns=
                (domain,ct)=>System.Threading.Tasks.Task.FromResult(new[]{domain=="api.spotify.com"?"8.8.4.1":"8.8.4.2"});
            Func<string,string,int,System.Threading.CancellationToken,string,System.Threading.Tasks.Task<string>> currentEndpoint=
                (ip,domain,seconds,ct,sample)=>System.Threading.Tasks.Task.FromResult(sample==null?"401":"206");
            var verifiedCurrent=CurrentRoute.Check(new Settings(),System.Threading.CancellationToken.None,fakeDns,currentEndpoint).GetAwaiter().GetResult();
            Assert(verifiedCurrent.Good && verifiedCurrent.CoverGood==3 && verifiedCurrent.Ip=="8.8.4.1",
                "The current DNS/hosts route is tested independently from discovered replacement routes");
            var partlyCurrent=CurrentRoute.Check(new Settings(),System.Threading.CancellationToken.None,fakeDns,
                (ip,domain,seconds,ct,sample)=>{
                    if(domain=="i.scdn.co") throw new IOException("Image unavailable");
                    return currentEndpoint(ip,domain,seconds,ct,sample);
                }).GetAwaiter().GetResult();
            Assert(partlyCurrent.Good && partlyCurrent.CoverGood==2 && partlyCurrent.SkippedDomains.Contains("i.scdn.co"),
                "A missing current CDN is counted without rejecting its healthy API");
            var selected=resultFor("8.8.4.1"); selected.CoverGood=2; selected.CoverCheckComplete=true;
            selected.Routes["i.scdn.co"]="8.8.4.2"; selected.Routes["image-cdn-ak.spotifycdn.com"]="8.8.4.2";
            var rechecked=CurrentRoute.Recheck(selected,new Settings(),System.Threading.CancellationToken.None,currentEndpoint).GetAwaiter().GetResult();
            Assert(rechecked.Good && rechecked.CoverGood==2 && rechecked.Routes.Count==7,
                "Final verification tests the selected map without inventing a route for a missing CDN");
            string portableDir=Path.Combine(scratch,"portable"),installedDir=Path.Combine(scratch,"installed");
            Directory.CreateDirectory(portableDir); Directory.CreateDirectory(installedDir);
            string portableExe=Path.Combine(portableDir,InstallLayout.ExecutableName);
            File.WriteAllText(portableExe,"program");
            File.WriteAllText(Path.Combine(portableDir,InstallLayout.ConfigurationName),"configuration");
            File.WriteAllText(Path.Combine(portableDir,"LICENSE"),"license");
            InstallLayout.CopyPayload(portableExe,installedDir);
            Assert(Directory.GetFiles(installedDir).Length==3 && File.Exists(Path.Combine(installedDir,"SpotifyHosts.config")),
                "Install uses one canonical EXE, the short config name and license");
            File.WriteAllText(Path.Combine(installedDir,"SpotifyHostsTray.exe"),"old");
            File.WriteAllText(Path.Combine(installedDir,"SpotifyHostsTray.exe.config"),"old");
            File.WriteAllText(Path.Combine(installedDir,"SpotifyHosts.exe.config"),"old");
            InstallLayout.RemoveLegacyFiles(installedDir);
            Assert(Directory.GetFiles(installedDir).Length==3,"Migration removes all three obsolete filenames");
            InstallLayout.CopyPayload(Path.Combine(installedDir,InstallLayout.ExecutableName),installedDir);
            InstallLayout.RemoveLegacyFiles(installedDir);
            Assert(Directory.GetFiles(installedDir).Length==3,"Installing from the installed folder does not create copies or copy onto itself");
            File.WriteAllText(Path.Combine(installedDir,"unrelated.txt"),"keep");
            InstallLayout.RemoveLegacyFiles(installedDir);
            Assert(File.ReadAllText(Path.Combine(installedDir,"unrelated.txt"))=="keep","Migration preserves unrelated files");
            File.WriteAllText(Path.Combine(installedDir,"settings.json"),"saved preferences");
            InstallLayout.CopyPayload(portableExe,installedDir); InstallLayout.RemoveLegacyFiles(installedDir);
            Assert(File.ReadAllText(Path.Combine(installedDir,"settings.json"))=="saved preferences","Updating application files does not reset saved settings");
            Assert(InstallLayout.IsWorkerPath(Path.Combine(installedDir,"SpotifyHosts.exe"),installedDir) &&
                InstallLayout.IsWorkerPath(Path.Combine(installedDir,"SpotifyHostsTray.exe"),installedDir) &&
                !InstallLayout.IsWorkerPath(portableExe,installedDir),
                "Worker detection supports old and new names only inside the protected install directory");
            Assert(InstallLayout.ConfigurationFor(portableExe)==Path.Combine(portableDir,"SpotifyHosts.config"),
                "Runtime and installation agree on the short configuration name");
            string incompleteDir=Path.Combine(scratch,"incomplete"); Directory.CreateDirectory(incompleteDir);
            string incompleteExe=Path.Combine(incompleteDir,"SpotifyHosts.exe"); File.WriteAllText(incompleteExe,"program");
            Throws(()=>InstallLayout.CopyPayload(incompleteExe,Path.Combine(scratch,"untouched")),
                "An incomplete payload fails before copying partial files");
            string oldUninstall=Path.Combine(installedDir,"uninstall"); Directory.CreateDirectory(oldUninstall);
            File.WriteAllText(Path.Combine(oldUninstall,"unins000.exe"),"old uninstaller");
            File.WriteAllText(Path.Combine(oldUninstall,"unins000.dat"),"old log");
            InstallLayout.RemoveLegacyUninstaller(installedDir);
            Assert(File.Exists(Path.Combine(oldUninstall,"unins000.exe")),"Old uninstaller remains until its replacement exists");
            File.WriteAllText(Path.Combine(installedDir,"unins000.exe"),"new uninstaller");
            File.WriteAllText(Path.Combine(installedDir,"unins000.dat"),"new log");
            InstallLayout.RemoveLegacyUninstaller(installedDir);
            Assert(!Directory.Exists(oldUninstall) && File.Exists(Path.Combine(installedDir,"unins000.exe")),
                "Successful migration removes the old folder while preserving the new root uninstaller");
            Directory.CreateDirectory(oldUninstall);
            File.WriteAllText(Path.Combine(oldUninstall,"user-note.txt"),"keep");
            File.WriteAllText(Path.Combine(oldUninstall,"unins000.exe"),"old");
            InstallLayout.RemoveLegacyUninstaller(installedDir);
            Assert(File.ReadAllText(Path.Combine(oldUninstall,"user-note.txt"))=="keep" &&
                !File.Exists(Path.Combine(oldUninstall,"unins000.exe")),"Uninstaller cleanup preserves unrelated user files");
            Console.WriteLine("All " + count + " checks passed."); return 0;
        } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally {
            if (Path.GetFullPath(scratch).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                Directory.Delete(scratch, true);
        }
    }
}
