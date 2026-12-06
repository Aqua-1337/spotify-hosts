using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    sealed class SearchOutcome
    {
        public readonly List<ProbeResult> Results = new List<ProbeResult>();
        public int Attempts;
        public Exception Error;
    }
    static class SearchRounds
    {
        internal static async Task<SearchOutcome> Run(
            Func<CancellationToken,Task<List<ProbeResult>>> scan,
            Action<int,List<ProbeResult>,Exception> retry,
            Func<CancellationToken,Task> wait,
            int limit,string currentIp,
            CancellationToken token)
        {
            if(limit<0) throw new ArgumentOutOfRangeException("limit");
            var outcome=new SearchOutcome();
            var collected=new Dictionary<string,ProbeResult>();
            while(true) {
                token.ThrowIfCancellationRequested();
                outcome.Attempts++;
                List<ProbeResult> results=new List<ProbeResult>(); Exception failure=null;
                try { results=await scan(token); }
                catch(OperationCanceledException) { throw; }
                catch(Exception e) { failure=e; }
                token.ThrowIfCancellationRequested();
                foreach(var result in results) {
                    ProbeResult previous;
                    // A new API failure invalidates the same server's previous success.
                    collected[result.Ip]=collected.TryGetValue(result.Ip,out previous) && previous.Good && result.Good?
                        Probe.Best(new[]{result,previous},currentIp):result;
                }
                outcome.Results.Clear(); outcome.Results.AddRange(collected.Values);
                outcome.Error=failure;
                if(outcome.Results.Any(Probe.IsComplete) || (limit>0 && outcome.Attempts>=limit)) return outcome;
                retry(outcome.Attempts,outcome.Results,failure);
                await wait(token);
            }
        }
    }
}
