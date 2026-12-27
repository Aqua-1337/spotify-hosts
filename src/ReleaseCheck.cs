using System;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    sealed class ReleaseCheck
    {
        const string Releases = "https://github.com/Aqua-1337/spotify-hosts/releases/";
        const string TagPrefix = Releases + "tag/";
        internal Version Number { get; private set; }
        internal string Page { get; private set; }

        internal static ReleaseCheck FromLocation(string location, Version installed)
        {
            if (location == null || !location.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("GitHub не вернул ссылку на релиз Spotify Hosts.");
            var tag = location.Substring(TagPrefix.Length);
            Version version;
            if (!Regex.IsMatch(tag, @"\Av?[0-9]+\.[0-9]+\.[0-9]+\z") ||
                !Version.TryParse(tag.TrimStart('v'), out version)) throw new InvalidDataException("Не удалось прочитать номер версии на GitHub.");
            return version > installed ? new ReleaseCheck { Page = TagPrefix + tag, Number = version } : null;
        }

        // Read only the stable release redirect. No asset download, API token or second request.
        internal static async Task<ReleaseCheck> LatestFor(Version installed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var request = (HttpWebRequest)WebRequest.Create(Releases + "latest");
            request.AllowAutoRedirect = false;
            request.Proxy = null;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            request.UserAgent = Paths.UserAgent;
            request.Method = "HEAD";
            using (token.Register(() => request.Abort())) {
                try {
                    var responseTask = request.GetResponseAsync();
                    await Probe.Deadline(responseTask, 8, token).ConfigureAwait(false);
                    using (var response = (HttpWebResponse)responseTask.Result) {
                        token.ThrowIfCancellationRequested();
                        if ((int)response.StatusCode < 300 || (int)response.StatusCode >= 400)
                            throw new InvalidDataException("GitHub не вернул ссылку на релиз.");
                        return FromLocation(response.Headers[HttpResponseHeader.Location], installed);
                    }
                } catch (WebException ex) {
                    if (ex.Response != null) ex.Response.Dispose();
                    token.ThrowIfCancellationRequested();
                    throw;
                } catch (TimeoutException) { request.Abort(); throw; }
            }
        }
    }

    // Owned by the tray process, not by the settings window or Spotify timer.
    sealed class UpdateSession
    {
        CancellationTokenSource pending;
        internal ReleaseCheck Available { get; private set; }
        internal bool Attempted { get; private set; }
        internal bool Busy { get { return pending != null; } }
        internal bool Failed { get; private set; }
        internal bool ShowManualResult { get; private set; }
        internal DateTime? CheckedAt { get; private set; }

        internal async Task Run(bool enabled, bool manual, Func<CancellationToken,Task<ReleaseCheck>> fetch)
        {
            if (Busy || (!manual && (!enabled || Attempted))) return;
            Attempted = true;
            ShowManualResult = manual;
            Failed = false;
            using (var request = new CancellationTokenSource()) {
                pending = request;
                try {
                    var latest = await fetch(request.Token);
                    if (!request.IsCancellationRequested) {
                        Available = latest;
                        CheckedAt = DateTime.Now;
                    }
                } catch (Exception e) {
                    if (!request.IsCancellationRequested) {
                        Failed = true;
                        Log.Write("Не удалось проверить обновления на GitHub. " + e.Message);
                    }
                } finally { if (pending == request) pending = null; }
            }
        }

        internal void Cancel()
        {
            ShowManualResult = false;
            var request = pending;
            pending = null;
            if (request != null) request.Cancel();
        }
    }
}
