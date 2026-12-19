using System;
using System.Configuration;
using System.IO;
using System.Reflection;
using System.Threading;

namespace SpotifyHostsTray
{
    static class RuntimeBootstrap
    {
        const string ConfiguredKey="SpotifyHosts.ConfigurationLoaded";
        public static bool Configured { get { return Object.Equals(AppDomain.CurrentDomain.GetData(ConfiguredKey),true); } }
        public static int Execute(string[] args)
        {
            string executable=Assembly.GetExecutingAssembly().Location;
            string config=InstallLayout.ConfigurationFor(executable);
            if(!File.Exists(config)) throw new FileNotFoundException("В папке со SpotifyHosts.exe нет файла SpotifyHosts.config. Верните его в эту папку или переустановите программу.",config);
            var setup=new AppDomainSetup {
                ApplicationBase=Path.GetDirectoryName(executable),
                ConfigurationFile=config,
                TargetFrameworkName=".NETFramework,Version=v4.8"
            };
            // Select the custom config before framework configuration is initialized.
            // This stays in the same process and creates no copies of the executable.
            var domain=AppDomain.CreateDomain("Spotify Hosts",null,setup);
            try {
                domain.SetData(ConfiguredKey,true);
                return domain.ExecuteAssembly(executable,args);
            } finally { AppDomain.Unload(domain); }
        }
        public static void WriteReport(string path)
        {
            bool tlsDefault; AppContext.TryGetSwitch("Switch.System.Net.DontEnableSystemDefaultTlsVersions",out tlsDefault);
            File.WriteAllLines(path,new[]{
                "ConfigurationFile="+AppDomain.CurrentDomain.SetupInformation.ConfigurationFile,
                "ConfigurationProbe="+ConfigurationManager.AppSettings["ConfigurationProbe"],
                "LegacyTlsDefault="+tlsDefault,
                "ApartmentState="+Thread.CurrentThread.GetApartmentState(),
                "Executable="+Assembly.GetExecutingAssembly().Location
            });
        }
    }
}
