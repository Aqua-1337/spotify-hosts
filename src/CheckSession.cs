using System;
using System.Threading;

namespace SpotifyHostsTray
{
    sealed class CheckSession : IDisposable
    {
        readonly CancellationTokenSource source = new CancellationTokenSource();
        volatile bool finished;
        volatile bool stopping;
        public CancellationToken Token { get { return source.Token; } }
        public bool AcceptsProgress { get { return !finished && !stopping && !source.IsCancellationRequested; } }
        public void Cancel(Action onStopping)
        {
            if(!AcceptsProgress) return;
            stopping=true;
            // Cancellation may synchronously finish the entire check on this thread.
            if(onStopping!=null) onStopping();
            source.Cancel();
        }
        public void Dispose()
        {
            if(finished) return;
            finished=true;
            source.Dispose();
        }
    }
}
