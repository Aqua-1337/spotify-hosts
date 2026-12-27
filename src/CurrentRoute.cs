using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    static class CurrentRoute
    {
        internal static bool ShouldReplace(ProbeResult candidate,ProbeResult current)
        {
            if(candidate==null || !candidate.Good || (candidate.CoverTotal>0 && !candidate.CoverCheckComplete)) return false;
            return current==null || !current.Good || candidate.CoverGood>current.CoverGood;
        }
        internal static async Task<ProbeResult> Recheck(ProbeResult candidate,Settings settings,CancellationToken token,
            Func<string,string,int,CancellationToken,string,Task<string>> endpoint=null)
        {
            if (candidate.Routes == null || candidate.Routes.Count == 0 || !Probe.IsPublicV4(candidate.Ip) ||
                candidate.Routes.Any(x => !settings.SelectedDomains.Contains(x.Key) || !Probe.IsPublicV4(x.Value)) ||
                (candidate.Routes.ContainsKey("api.spotify.com") && candidate.Routes["api.spotify.com"] != candidate.Ip))
                throw new InvalidDataException("Список адресов устарел. Нажмите «Проверить сейчас».");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var verified=await Check(settings,token,(domain,ct)=>{
                string ip;
                if(candidate.Routes.TryGetValue(domain,out ip)) return Task.FromResult(new[]{ip});
                return Task.FromResult(domain=="api.spotify.com"?new[]{candidate.Ip}:new string[0]);
            },endpoint).ConfigureAwait(false);
            verified.Ip=candidate.Ip;
            verified.Source=candidate.Source;
            verified.Milliseconds=watch.ElapsedMilliseconds;
            verified.Detail="Повторная проверка перед записью в hosts\r\n"+verified.Detail;
            return verified;
        }
        // System DNS includes the current hosts file. No candidate routes are installed here.
        internal static async Task<ProbeResult> Check(Settings settings,CancellationToken token,
            Func<string,CancellationToken,Task<string[]>> resolve=null,
            Func<string,string,int,CancellationToken,string,Task<string>> endpoint=null)
        {
            if(endpoint==null) endpoint=Probe.EndpointAt;
            if(resolve==null) resolve=async (domain,ct)=>{
                var lookup=Dns.GetHostAddressesAsync(domain);
                await Probe.Deadline(lookup,settings.TimeoutSeconds,ct).ConfigureAwait(false);
                return lookup.Result.Select(x=>x.ToString()).Where(Probe.IsPublicV4).Distinct().ToArray();
            };
            var lookups=new Dictionary<string,Task<string[]>>();
            var observed=new Dictionary<string,string>();
            Func<string,Task<string[]>> addresses=domain=>{
                lock(lookups) {
                    Task<string[]> found;
                    if(!lookups.TryGetValue(domain,out found)) { found=resolve(domain,token); lookups.Add(domain,found); }
                    return found;
                }
            };
            string apiIp="";
            var result=await Probe.CheckCandidate(settings,"","Системный DNS",async (unused,domain,seconds,ct)=>{
                Exception failure=null;
                foreach(string ip in (await addresses(domain).ConfigureAwait(false)).Where(Probe.IsPublicV4).Distinct()) {
                    ct.ThrowIfCancellationRequested();
                    try {
                        string response=await endpoint(ip,domain,seconds,ct,null).ConfigureAwait(false);
                        lock(observed) observed[domain]=ip;
                        if(domain=="api.spotify.com") apiIp=ip;
                        return response;
                    } catch(OperationCanceledException) { throw; }
                    catch(Exception e) { ct.ThrowIfCancellationRequested(); failure=e; }
                }
                throw new IOException(failure==null?"Нет доступных IP-адресов":failure.GetBaseException().Message);
            },token).ConfigureAwait(false);
            result.Ip=apiIp;
            if(!result.Good) return result;
            var missing=new List<string>(result.SkippedDomains);
            await Task.WhenAll(settings.SelectedDomains.Where(x=>Domains.Covers.Contains(x)).Select(async domain=>{
                string chosen=null;
                try {
                    var ips=(await addresses(domain).ConfigureAwait(false)).Where(Probe.IsPublicV4).Distinct()
                        .ToDictionary(x=>x,x=>"Текущий адрес из DNS или hosts");
                    if (ips.Count > 0) chosen=await CoverRouting.Find(domain,ips,settings,endpoint,token).ConfigureAwait(false);
                } catch(OperationCanceledException) { throw; }
                catch(Exception) { token.ThrowIfCancellationRequested(); }
                lock(observed) {
                    if(chosen!=null) { observed[domain]=chosen; result.CoverGood++; }
                    else missing.Add(domain);
                }
            })).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            result.Routes=observed.Where(x=>settings.SelectedDomains.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
            result.WorkingDomains=result.Routes.Keys.ToArray();
            result.SkippedDomains=missing.ToArray();
            result.CoverCheckComplete=true;
            if (result.CoverTotal > 0) result.Detail += "\r\nОбложки " + result.CoverGood + "/" + result.CoverTotal;
            foreach (var pair in result.Routes.Where(x => Domains.Covers.Contains(x.Key) || x.Value != apiIp))
                result.Detail += "\r\n" + pair.Key + " → " + pair.Value;
            foreach (string name in missing.Where(x => Domains.Covers.Contains(x)))
                result.Detail += "\r\n" + name + " · нет проверенного адреса";
            return result;
        }
    }
}
