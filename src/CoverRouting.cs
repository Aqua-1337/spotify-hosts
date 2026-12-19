using System;
using System.Collections.Generic;
using System.Linq;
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
                var candidates=settings.DirectCovers ?
                    await DnsSources.Direct(domain,Math.Min(5,settings.TimeoutSeconds),token,settings).ConfigureAwait(false) :
                    new Dictionary<string,string>();
                string previous;
                if(settings.DirectCovers && settings.LastCoverIps.TryGetValue(domain,out previous) && !candidates.ContainsKey(previous))
                    candidates[previous]="IP из прошлой проверки";
                if(!candidates.ContainsKey(result.Ip)) candidates[result.Ip]="Сервер API";
                Action onAttempt=()=>{Interlocked.Increment(ref result.CoverAttempts); if(progress!=null) progress(result);};
                Func<Dictionary<string,string>,Task<string>> stage=async input=>{
                    var fresh=input.Where(x=>attempted.Add(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
                    Interlocked.Add(ref result.CoverCandidates,fresh.Count);
                    return await Find(domain,fresh,settings,endpoint,token,onAttempt,exhaustive).ConfigureAwait(false);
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
                        detail.Add(domain+" · обложки не загрузились ("+UiText.Addresses(attempted.Count)+")");
                    }
                }
                if(progress!=null) progress(result);
            })).ConfigureAwait(false);
            result.WorkingDomains=result.Routes.Keys.ToArray();
            result.SkippedDomains=skipped.Distinct().ToArray();
            result.CoverCheckComplete=true;
            if (result.CoverTotal > 0)
                result.Detail += "\r\nОбложки " + result.CoverGood + "/" + result.CoverTotal + "\r\n" + String.Join("\r\n", detail);
            result.Milliseconds+=watch.ElapsedMilliseconds;
        }
        internal static async Task<string> Find(string domain, Dictionary<string,string> candidates, Settings settings,
            Func<string,string,int,CancellationToken,string,Task<string>> endpoint, CancellationToken token,
            Action onAttempt=null, bool exhaustive=false)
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
                        if(!found.IsCancellationRequested) Log.Write("CDN "+domain+" "+candidate.Key+": "+e.GetBaseException().Message);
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
