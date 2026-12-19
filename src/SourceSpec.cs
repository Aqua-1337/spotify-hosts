using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace SpotifyHostsTray
{
    [DataContract] public class SourceSpec
    {
        [DataMember] public string Id;
        [DataMember] public string Name;
        [DataMember] public string Kind;
        [DataMember] public string Address;
        [DataMember] public bool Enabled = true;
        public SourceSpec Copy() { return new SourceSpec { Id=Id,Name=Name,Kind=Kind,Address=Address,Enabled=Enabled }; }
        public void Validate()
        {
            Name=(Name??"").Trim(); Address=(Address??"").Trim();
            if (String.IsNullOrEmpty(Id)) Id=Guid.NewGuid().ToString("N");
            if (Id.Length>64 || Id.Any(x=>!Char.IsLetterOrDigit(x) && x!='-')) throw new InvalidDataException("Проверьте идентификатор источника. Допустимы буквы, цифры, дефис и знак подчёркивания.");
            if (Name.Length==0 || Name.Length>80) throw new InvalidDataException("Введите название источника длиной от 1 до 80 символов.");
            if (!SourceCatalog.Kinds.Contains(Kind)) throw new InvalidDataException("Выберите тип источника.");
            if (Kind=="dns") {
                if (Uri.CheckHostName(Address)!=UriHostNameType.Dns || !Address.Contains("."))
                    throw new InvalidDataException("Для источника «" + Name + "» введите DNS-имя без https:// и пути, например eu.geohide.ru.");
            } else {
                Uri uri;
                if (!Uri.TryCreate(Address,UriKind.Absolute,out uri) || uri.Scheme!="https" ||
                    String.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length>0 || uri.Fragment.Length>0)
                    throw new InvalidDataException("Для источника «" + Name + "» укажите HTTPS-ссылку без логина, пароля и части после знака #.");
            }
        }
    }
    static class SourceCatalog
    {
        public static readonly string[] Kinds = { "hosts","smart","dns","cdn" };
        public static readonly string[] Labels = { "Список hosts (HTTPS)","Smart DNS (DoH)","DNS-имя пула","DNS для обложек" };
        public static readonly ConcurrentDictionary<string,string> Status = new ConcurrentDictionary<string,string>();
        static SourceSpec Make(string id,string name,string kind,string address)
        {
            return new SourceSpec { Id=id,Name=name,Kind=kind,Address=address,Enabled=true };
        }
        public static List<SourceSpec> Defaults()
        {
            return new List<SourceSpec> {
                Make("malw-hosts","MALW","hosts","https://raw.githubusercontent.com/ImMALWARE/dns.malw.link/refs/heads/master/hosts"),
                Make("geohide-hosts","GeoHide","hosts","https://raw.githubusercontent.com/Internet-Helper/GeoHideDNS/refs/heads/main/hosts/hosts"),
                Make("comss","Comss","smart","https://dns.comss.one/dns-query"),
                Make("bezmezhau","Bezmezhau","smart","https://dns.bezmezhau.com/dns-query"),
                Make("bezmezhau-ru","Bezmezhau RU","smart","https://sync.bezmezhau.com/dns-query"),
                Make("astracat","AstraCat","smart","https://dns.astracat.ru/dns-query"),
                Make("mafioznik","Mafioznik","smart","https://dns.mafioznik.xyz/dns-query"),
                Make("geohide-eu","GeoHide EU","dns","eu.geohide.ru"),
                Make("geohide-us","GeoHide US","dns","us.geohide.ru"),
                Make("geohide-dns","GeoHide DNS","dns","geohide.ru"),
                Make("google-cdn","Google Public DNS","cdn","https://dns.google/resolve"),
                Make("cloudflare-cdn","Cloudflare DNS","cdn","https://cloudflare-dns.com/dns-query")
            };
        }
        public static List<SourceSpec> Active(Settings settings,string kind)
        {
            return (settings==null?Defaults():settings.SourceEntries).Where(x=>x.Enabled && x.Kind==kind).ToList();
        }
        public static string Label(string kind) { return Labels[Array.IndexOf(Kinds,kind)]; }
        public static string Kind(string label) { int i=Array.IndexOf(Labels,label); return i<0?"hosts":Kinds[i]; }
    }
}
