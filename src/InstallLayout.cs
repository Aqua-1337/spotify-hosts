using System;
using System.IO;
using System.Linq;

namespace SpotifyHostsTray
{
    static class InstallLayout
    {
        public const string ExecutableName="SpotifyHosts.exe";
        public const string ConfigurationName="SpotifyHosts.config";
        public const string LegacyExecutableName="SpotifyHostsTray.exe";
        static readonly string[] LegacyNames={LegacyExecutableName,"SpotifyHostsTray.exe.config","SpotifyHosts.exe.config"};
        public static string ConfigurationFor(string executable)
        {
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable)),ConfigurationName);
        }
        public static bool SamePath(string first,string second)
        {
            return String.Equals(Path.GetFullPath(first),Path.GetFullPath(second),StringComparison.OrdinalIgnoreCase);
        }
        public static bool IsWorkerPath(string executable,string installDirectory)
        {
            try { return new[]{ExecutableName,LegacyExecutableName}.Any(name=>SamePath(executable,Path.Combine(installDirectory,name))); }
            catch { return false; }
        }
        public static string[] PayloadPaths(string directory)
        {
            return new[]{ExecutableName,ConfigurationName,"LICENSE"}.Select(name=>Path.Combine(directory,name)).ToArray();
        }
        public static void CopyPayload(string sourceExecutable,string installDirectory)
        {
            string sourceDirectory=Path.GetDirectoryName(Path.GetFullPath(sourceExecutable));
            var sources=new[]{sourceExecutable,ConfigurationFor(sourceExecutable),Path.Combine(sourceDirectory,"LICENSE")};
            var destinations=PayloadPaths(installDirectory);
            foreach(string source in sources)
                if(!File.Exists(source)) throw new FileNotFoundException("В папке программы нет файла " + Path.GetFileName(source) + ". Запустите установщик ещё раз.",source);
            for(int i=0;i<sources.Length;i++)
                if(!SamePath(sources[i],destinations[i])) File.Copy(sources[i],destinations[i],true);
        }
        public static void RemoveLegacyFiles(string installDirectory)
        {
            string root=Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            foreach(string name in LegacyNames) {
                string path=Path.GetFullPath(Path.Combine(root,name));
                if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase)) throw new IOException("Файл старой версии находится за пределами папки программы. Удаление отменено.");
                if(!File.Exists(path)) continue;
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException("Файл " + name + " заменён ссылкой. Удаление отменено.");
                File.Delete(path);
            }
        }
        public static void RemoveLegacyUninstaller(string installDirectory)
        {
            string root=Path.GetFullPath(installDirectory);
            // Do not remove the old uninstaller until the new one has been created.
            if(!File.Exists(Path.Combine(root,"unins000.exe")) || !File.Exists(Path.Combine(root,"unins000.dat"))) return;
            string old=Path.Combine(root,"uninstall");
            if(!Directory.Exists(old)) return;
            if((File.GetAttributes(old)&FileAttributes.ReparsePoint)!=0) throw new IOException("Старая папка uninstall оказалась ссылкой. Программа оставила её на месте.");
            foreach(string name in new[]{"unins000.exe","unins000.dat","unins000.msg"}) {
                string path=Path.Combine(old,name);
                if(!File.Exists(path)) continue;
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException("Файл старой версии в папке uninstall оказался ссылкой. Удаление отменено.");
                File.Delete(path);
            }
            if(Directory.GetFileSystemEntries(old).Length==0) Directory.Delete(old,false);
        }
    }
}
