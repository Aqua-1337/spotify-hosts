using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Security.AccessControl;

namespace SpotifyHostsTray
{
    static class InstanceControl
    {
        public static string ExitEventName { get { return @"Local\SpotifyHostsTray-Exit-"+Paths.Sid; } }
        public static bool Running
        {
            get {
                try {
                    Mutex existing;
                    if(!Mutex.TryOpenExisting(@"Local\SpotifyHostsTray-"+Paths.Sid,MutexRights.Synchronize,out existing)) return false;
                    existing.Dispose(); return true;
                } catch(UnauthorizedAccessException) { return true; }
            }
        }
        public static void RequestExit()
        {
            try {
                EventWaitHandle existing;
                if(EventWaitHandle.TryOpenExisting(ExitEventName,out existing)) using(existing) existing.Set();
            } catch(UnauthorizedAccessException) { }
        }
        [DllImport("wtsapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool WTSQuerySessionInformation(IntPtr server,int session,int infoClass,out IntPtr buffer,out int bytes);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr buffer);
        static string SessionValue(int infoClass)
        {
            IntPtr data; int bytes;
            if(!WTSQuerySessionInformation(IntPtr.Zero,Process.GetCurrentProcess().SessionId,infoClass,out data,out bytes)) return "";
            try { return Marshal.PtrToStringUni(data)??""; }
            finally { WTSFreeMemory(data); }
        }
        public static bool InteractiveUser
        {
            get {
                string name=SessionValue(5),domain=SessionValue(7);
                return name.Length>0 && String.Equals(WindowsIdentity.GetCurrent().Name,domain+"\\"+name,StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
