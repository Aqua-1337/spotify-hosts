using System.Net;
using System.Net.Sockets;
using System.Linq;

namespace SpotifyHostsTray
{
    static class UiText
    {
        static string Count(int number, string one, string few, string many)
        {
            int last = number % 10, lastTwo = number % 100;
            string word = lastTwo >= 11 && lastTwo <= 14 ? many :
                last == 1 ? one : last >= 2 && last <= 4 ? few : many;
            return number + " " + word;
        }

        internal static string Addresses(int n)
        {
            return n == 0 ? "Нет адресов" : Count(n, "адрес", "адреса", "адресов");
        }

        internal static string DomainsChecked(int n)
        {
            return Count(n, "домен", "домена", "доменов");
        }

        internal static string ForDomains(int n)
        {
            return "для " + Count(n, "домена", "доменов", "доменов");
        }

        internal static string AfterAttempts(int n)
        {
            return "За " + Count(n, "попытку", "попытки", "попыток");
        }

        internal static string WithCovers(string title, ProbeResult result)
        {
            return result.CoverTotal > 0 ? title + " · обложки " + result.CoverGood + "/" + result.CoverTotal : title;
        }

        internal static string Passed(string domain, string status)
        {
            return domain + " · проверка пройдена (HTTP " + status + ")";
        }

        internal static string ServerStatus(ProbeResult result)
        {
            if (!string.IsNullOrEmpty(result.PendingStatus)) return result.PendingStatus;
            if (result.CheckingAlternatives) return "Подбор других IP";
            if (!result.Good) return "Не прошёл проверку";
            string summary = result.CheckingCovers && result.CoverTotal > 0 ? "API ОК · проверка обложек" :
                result.CoverTotal > 0 && !result.CoverCheckComplete ? "API ОК · обложки не проверены" :
                WithCovers("API ОК", result);
            int missed = result.SkippedDomains.Count(x => !Domains.Covers.Contains(x));
            if (missed != 0) summary += " · пропущено " + missed;
            return summary;
        }

        internal static string InvalidDomain(string name)
        {
            IPAddress ip;
            if (IPAddress.TryParse(name, out ip)) {
                if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                    return "IPv6 не поддерживается. Для проверки сервера введите его публичный IPv4 в нижнее поле.";
                return "IP-адреса вводите в нижнее поле «Дополнительные IP-адреса серверов», по одному на строку.\r\n\r\n" +
                    "Кнопка «Добавить домен» нужна для имён вроде example.spotify.com.";
            }
            return "Здесь можно добавить только поддомен spotify.com, spotifycdn.com или scdn.co.\r\n\r\n" +
                "Введите имя без https:// и пути, например example.spotify.com. IP-адреса вводите в нижнее поле.";
        }
    }
}
