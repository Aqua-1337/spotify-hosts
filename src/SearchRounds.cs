using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    static class SearchRounds
    {
        internal static async Task<List<ProbeResult>> UntilComplete(
            Func<CancellationToken,Task<List<ProbeResult>>> scan,
            Action<List<ProbeResult>,Exception> retry,
            Func<CancellationToken,Task> wait,
            CancellationToken token)
        {
            while(true) {
                token.ThrowIfCancellationRequested();
                List<ProbeResult> results=new List<ProbeResult>(); Exception failure=null;
                try { results=await scan(token); }
                catch(OperationCanceledException) { throw; }
                catch(Exception e) { failure=e; }
                token.ThrowIfCancellationRequested();
                if(results.Exists(Probe.IsComplete)) return results;
                retry(results,failure);
                await wait(token);
            }
        }
    }
}
