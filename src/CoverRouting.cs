using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    static class CoverRouting
    {
        internal static readonly string[] Samples = {
            "/image/ab67616d00001e02baf89eb11ec7c657805d2da0",
            "/image/ab67616d0000b273462818e6d014d09e3ca48ee5"
        };
        public static async Task Complete(ProbeResult result, Settings settings, string[] fallbackIps, CancellationToken token,
            Action<ProbeResult> progress = null, bool exhaustive=false,
            Func<string,string,int,CancellationToken,string,Task<string>> endpoint=null)
        {
            if(endpoint==null) endpoint=Probe.EndpointAt;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var detail=new List<string>();
            var skipped=new List<string>(result.SkippedDomains.Where(x=>!Domains.Covers.Contains(x)));
            var covers=settings.SelectedDomains.Where(x=>Domains.Covers.Contains(x)).ToArray();
            foreach(string cover in Domains.Covers) result.Routes.Remove(cover);
            result.CoverTotal=covers.Length; result.CoverGood=0; result.CoverCheckComplete=false;
            result.CoverAttempts=0; result.CoverCandidates=0;
            await Task.WhenAll(covers.Select(async domain => {
                var attempted=new HashSet<string>();
                var failures = new List<string>();
                var candidates=settings.DirectCovers ?
                    await DnsSources.Direct(domain,Math.Min(5,settings.TimeoutSeconds),token,settings).ConfigureAwait(false) :
                    new Dictionary<string,string>();
                string previous;
                if(settings.DirectCovers && settings.LastCoverIps.TryGetValue(domain,out previous) && !candidates.ContainsKey(previous))
                    candidates[previous]="IP из прошлой проверки";
                if (settings.DirectCovers) {
                    try {
                        var lookup = Dns.GetHostAddressesAsync(domain);
                        await Probe.Deadline(lookup, Math.Min(4,settings.TimeoutSeconds), token, "DNS").ConfigureAwait(false);
                        foreach (var address in lookup.Result.Select(x=>x.ToString()).Where(Probe.IsPublicV4))
                            if (!candidates.ContainsKey(address)) candidates[address]="Адрес из Windows";
                    } catch (OperationCanceledException) { throw; }
                    catch (Exception e) { token.ThrowIfCancellationRequested(); Log.Write(domain + " · DNS Windows · " + Probe.Friendly(e)); }
                }
                if(!candidates.ContainsKey(result.Ip)) candidates[result.Ip]="Сервер API";
                Action onAttempt=()=>{Interlocked.Increment(ref result.CoverAttempts); if(progress!=null) progress(result);};
                Func<Dictionary<string,string>,Task<string>> stage=async input=>{
                    var fresh=input.Where(x=>attempted.Add(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
                    Interlocked.Add(ref result.CoverCandidates,fresh.Count);
                    return await Find(domain,fresh,settings,endpoint,token,onAttempt,exhaustive,
                        reason => { lock (failures) failures.Add(reason); }).ConfigureAwait(false);
                };
                string chosen=await stage(candidates).ConfigureAwait(false);
                string source=chosen==null?"":candidates[chosen];
                if((exhaustive || chosen==null) && settings.SmartDns) {
                    var smart=await DnsSources.Smart(domain,Math.Min(5,settings.TimeoutSeconds),token,settings).ConfigureAwait(false);
                    var alternative=await stage(smart).ConfigureAwait(false);
                    if(chosen==null && alternative!=null) { chosen=alternative; source=smart[chosen]; }
                }
                if(exhaustive || chosen==null) {
                    var rest=fallbackIps.Distinct().ToDictionary(x=>x,x=>"Резервный прокси");
                    var alternative=await stage(rest).ConfigureAwait(false);
                    if(chosen==null && alternative!=null) { chosen=alternative; source=rest[chosen]; }
                }
                lock(result.Routes) {
                    if(chosen!=null) {
                        result.Routes[domain]=chosen; result.CoverGood++;
                        string message=domain+" → "+chosen+" ("+source+", обе обложки загрузились)";
                        detail.Add(message); Log.Write(message);
                    } else {
                        skipped.Add(domain);
                        string message = FailureSummary(domain, attempted.Count, failures);
                        detail.Add(message); Log.Write(message);
                    }
                }
                if(progress!=null) progress(result);
            })).ConfigureAwait(false);
            result.WorkingDomains=result.Routes.Keys.ToArray();
            result.SkippedDomains=skipped.Distinct().ToArray();
            result.CoverCheckComplete=true;
            if (result.CoverTotal > 0) {
                result.CoverDetail = "Обложки " + result.CoverGood + "/" + result.CoverTotal + "\r\n" + String.Join("\r\n", detail);
                result.Detail += "\r\n" + result.CoverDetail;
            }
            result.Milliseconds+=watch.ElapsedMilliseconds;
        }
        internal static string FailureSummary(string domain, int count, List<string> failures)
        {
            string reason = failures.Count == 0 ? "не удалось загрузить обложки" :
                string.Join(", ", failures.GroupBy(x => x).OrderByDescending(g => g.Count()).Take(3)
                .Select(g => g.Key + " на " + g.Count() + " IP"));
            return domain + " · " + reason + " (всего " + UiText.Addresses(count) + ")";
        }

        internal static void Reuse(ProbeResult source, ProbeResult target)
        {
            foreach (var pair in source.Routes.Where(x => Domains.Covers.Contains(x.Key)))
                target.Routes[pair.Key] = pair.Value;
            target.WorkingDomains = target.Routes.Keys.ToArray();
            target.SkippedDomains = target.SkippedDomains.Where(x => !Domains.Covers.Contains(x))
                .Concat(source.SkippedDomains.Where(x => Domains.Covers.Contains(x))).ToArray();
            target.CoverTotal = source.CoverTotal; target.CoverGood = source.CoverGood;
            target.CoverCheckComplete = source.CoverCheckComplete;
            target.CoverDetail = source.CoverDetail;
            if (source.CoverTotal > 0) target.Detail += "\r\n" + source.CoverDetail;
        }
        internal static async Task<string> Find(string domain, Dictionary<string,string> candidates, Settings settings,
            Func<string,string,int,CancellationToken,string,Task<string>> endpoint, CancellationToken token,
            Action onAttempt=null, bool exhaustive=false, Action<string> onFailure=null)
        {
            string winner=null; object winnerLock=new object();
            using(var gate=new SemaphoreSlim(3))
            using(var found=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                var jobs=candidates.Select(async candidate=>{
                    bool entered=false;
                    try {
                        await gate.WaitAsync(found.Token).ConfigureAwait(false); entered=true;
                        foreach(string sample in Samples)
                            await endpoint(candidate.Key,domain,settings.TimeoutSeconds,found.Token,sample).ConfigureAwait(false);
                        lock(winnerLock) if(winner==null) winner=candidate.Key;
                        if(!exhaustive) found.Cancel();
                    } catch(OperationCanceledException) { token.ThrowIfCancellationRequested(); }
                    catch(Exception e) {
                        token.ThrowIfCancellationRequested();
                        if (!found.IsCancellationRequested) {
                            string reason = Probe.Friendly(e);
                            if (onFailure != null) onFailure(reason);
                            Log.Write("CDN "+domain+" "+candidate.Key+" · "+reason);
                        }
                    } finally {
                        if(entered) { gate.Release(); if(onAttempt!=null) onAttempt(); }
                    }
                }).ToArray();
                await Task.WhenAll(jobs).ConfigureAwait(false); token.ThrowIfCancellationRequested();
            }
            return winner;
        }
    }
}
