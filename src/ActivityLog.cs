using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SpotifyHostsTray
{
    static class Log
    {
        internal static ActivityLog Store = new ActivityLog(Path.Combine(Paths.UserData, "activity.log"));

        public static void Write(string text)
        {
            // A locked or read-only log must not interrupt network checks.
            try { Store.Append(DateTime.Now, text); } catch (Exception) { }
        }
    }

    sealed class ActivityLog
    {
        const string Format = "yyyy-MM-dd HH:mm:ss";
        const int MaxBytes = 1024 * 1024;
        readonly string path, previous, lockName;

        internal ActivityLog(string path)
        {
            this.path = path;
            previous = path + ".previous";
            lockName = @"Local\SpotifyHostsTray-log-" + HostWriter.Hash(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()));
        }

        // Both the tray and the separately launched helper write to this file.
        void WithLock(Action action)
        {
            using (var gate = new Mutex(false, lockName)) {
                try {
                    if (!gate.WaitOne(1500)) throw new IOException("Журнал занят. Попробуйте ещё раз.");
                } catch (AbandonedMutexException) { /* This thread now owns the mutex. */ }
                try { action(); } finally { gate.ReleaseMutex(); }
            }
        }

        internal void Append(DateTime time, string text)
        {
            WithLock(() => {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes) {
                    if (File.Exists(previous)) File.Replace(path, previous, null);
                    else File.Move(path, previous);
                }
                File.AppendAllText(path, time.ToString(Format, CultureInfo.InvariantCulture) + "  " +
                    text + Environment.NewLine, Encoding.UTF8);
            });
        }

        static string Stamp(string file)
        {
            var info = new FileInfo(file);
            return info.Exists ? info.LastWriteTimeUtc.Ticks + "/" + info.Length : "-";
        }
        internal string Revision { get { return Stamp(previous) + "|" + Stamp(path); } }

        // A timestamp starts a record. Keep all its continuation lines in their original order.
        static IEnumerable<string> Entries(string file, DateTime cutoff)
        {
            if (!File.Exists(file)) yield break;
            var entry = new StringBuilder();
            bool keep = true;
            foreach (var line in File.ReadLines(file, Encoding.UTF8)) {
                DateTime time;
                if (line.Length >= 21 && line[19] == ' ' && line[20] == ' ' &&
                    DateTime.TryParseExact(line.Substring(0, 19), Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out time)) {
                    if (entry.Length > 0) yield return entry.ToString();
                    entry.Clear();
                    keep = time >= cutoff;
                }
                if (keep) entry.AppendLine(line);
            }
            if (entry.Length > 0) yield return entry.ToString();
        }

        internal string NewestFirst()
        {
            string result = "";
            WithLock(() => result = String.Concat(Entries(previous, DateTime.MinValue)
                .Concat(Entries(path, DateTime.MinValue)).Reverse()));
            return result;
        }

        internal void Prune(DateTime now, int days)
        {
            if (days <= 0) return;
            var cutoff = now.AddDays(-days);
            WithLock(() => {
                foreach (var file in new[] { previous, path }) {
                    if (!File.Exists(file)) continue;
                    string kept = String.Concat(Entries(file, cutoff));
                    if (kept.Length == 0) { File.Delete(file); continue; }
                    if (kept == File.ReadAllText(file, Encoding.UTF8)) continue;
                    string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try {
                        File.WriteAllText(tmp, kept, Encoding.UTF8);
                        File.Replace(tmp, file, null);
                    } finally { if (File.Exists(tmp)) File.Delete(tmp); }
                }
            });
        }

        internal void Clear()
        {
            WithLock(() => {
                if (File.Exists(previous)) File.Delete(previous);
                if (File.Exists(path)) File.Delete(path);
            });
        }
    }
}
