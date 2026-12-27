using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SpotifyHostsTray
{
    // Only accept the three Spotify service families requested from the resolver.
    [DataContract]
    internal sealed class SpotifyRegions
    {
        internal const int MaxNames = 12;
        static readonly Regex RegionalName = new Regex(
            @"\A[a-z]{3}[0-9]{1,2}-(?:spclient|dealer(?:\.g2)?)\.spotify\.com\z", RegexOptions.CultureInvariant);
        [DataMember(Name="dealer")] public string[] Dealer { get; set; }
        [DataMember(Name="dealer-g2")] public string[] DealerG2 { get; set; }
        [DataMember(Name="spclient")] public string[] Spclient { get; set; }

        internal static async Task<string[]> Fetch(int timeout, CancellationToken token)
        {
            const string url = "https://apresolve.spotify.com/?type=dealer&type=dealer-g2&type=spclient";
            byte[] data = await HttpsData.Get(url, "application/json", timeout, token).ConfigureAwait(false);
            return Parse(data);
        }

        static IEnumerable<string> Names(string[] entries, string service)
        {
            var filter = new Regex(@"\A[a-z]{3}[0-9]{1,2}-" + Regex.Escape(service) + @"\.spotify\.com:443\z");
            return (entries ?? new string[0]).Where(x => x != null && x.Length < 64 && filter.IsMatch(x))
                .Select(x => x.Substring(0, x.Length - 4)).Distinct().Take(4);
        }

        internal static string[] Parse(byte[] data)
        {
            using (var stream = new MemoryStream(data)) {
                var result = (SpotifyRegions)new DataContractJsonSerializer(typeof(SpotifyRegions)).ReadObject(stream);
                if (result == null) throw new InvalidDataException("Пустой ответ Spotify.");
                string[] names = Names(result.Spclient, "spclient").Concat(Names(result.Dealer, "dealer"))
                    .Concat(Names(result.DealerG2, "dealer.g2")).Distinct().ToArray();
                if (names.Length == 0) throw new InvalidDataException("Spotify не вернул подходящих имён серверов.");
                return names;
            }
        }

        internal static bool IsRegional(string name)
        {
            return name != null && name.Length < 64 && RegionalName.IsMatch(name);
        }

        internal static string[] Validated(IEnumerable<string> names)
        {
            return (names ?? Enumerable.Empty<string>()).Where(IsRegional).Where(x => !Domains.Contains(x))
                .Distinct().Take(MaxNames).ToArray();
        }

        internal static string[] Profile(IEnumerable<string> names, bool covers = true)
        {
            return (covers ? Domains.Recommended : Domains.Basic).Concat(names.Where(IsRegional)).Distinct().ToArray();
        }

        internal static bool ShouldRefresh(Settings settings)
        {
            // Respect a hand-edited profile, including unchecked discovered names.
            return Domains.Basic.Concat(settings.RegionalDomains).All(settings.SelectedDomains.Contains);
        }

        internal static bool Merge(Settings settings, IEnumerable<string> names)
        {
            if (!ShouldRefresh(settings)) return false;
            var incoming = names.Where(IsRegional).Distinct().ToArray();
            if (incoming.Length == 0) return false;
            // Keep previously discovered names when a response contains fewer regions.
            // Old versions stored resolver results among user domains. Preserve those as-is.
            var next = Validated(incoming.Concat(settings.RegionalDomains).Except(settings.CustomDomains));
            if (new HashSet<string>(next).SetEquals(settings.RegionalDomains)) return false;
            settings.SelectedDomains = settings.SelectedDomains.Except(settings.RegionalDomains).Concat(next).Distinct().ToArray();
            settings.RegionalDomains = next;
            return true;
        }
    }
}
