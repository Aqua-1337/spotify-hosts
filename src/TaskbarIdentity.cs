using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SpotifyHostsTray
{
    // Keep the same taskbar identity for Start, autostart and direct launches.
    // Changing the version or replacing the EXE must not create another group.
    static class TaskbarIdentity
    {
        internal const string AppId = "Aqua1337.SpotifyHosts";
        const uint GpsReadWrite = 2, SystemIconIndex = 0x4000;
        const uint CreateItem = 2, UpdateItem = 0x2000, PathW = 0x0005, FlushNoWait = 0x3000;

        [DllImport("shell32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
        static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
        [DllImport("shell32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
        static extern void SHChangeNotify(uint change, uint flags, string item, IntPtr unused);
        [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
        static extern IntPtr SHGetFileInfo(string path,uint attributes,out ShellFileInfo info,int size,uint flags);
        [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
        static extern void SHUpdateImage(string path,int icon,uint flags,int index);
        [DllImport("shell32.dll", ExactSpelling=true, CharSet=CharSet.Unicode, PreserveSig=false)]
        static extern void SHGetPropertyStoreFromParsingName(string path, IntPtr context, uint flags,
            ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        struct ShellFileInfo
        {
            public IntPtr Icon;
            public int Index;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string Type;
        }

        [StructLayout(LayoutKind.Sequential, Pack=4)]
        struct PropertyKey { public Guid Format; public uint Id; }

        [StructLayout(LayoutKind.Sequential)]
        struct StringVariant
        {
            public ushort Type, Reserved1, Reserved2, Reserved3;
            public IntPtr Text, Padding;
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            void GetCount(out uint count);
            void GetAt(uint index, out PropertyKey key);
            void GetValue(ref PropertyKey key, IntPtr value);
            void SetValue(ref PropertyKey key, ref StringVariant value);
            void Commit();
        }

        internal static void IdentifyProcess()
        {
            int hr = SetCurrentProcessExplicitAppUserModelID(AppId);
            if (hr < 0) Log.Write("Не удалось связать окно со значком на панели задач. Код ошибки Windows " + hr.ToString("X8"));
        }

        internal static void SaveShortcut(string path, string executable)
        {
            bool existed = File.Exists(path);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic shortcut = shell.CreateShortcut(path);
            shortcut.TargetPath = executable;
            shortcut.Arguments = "--settings";
            shortcut.WorkingDirectory = Path.GetDirectoryName(executable);
            shortcut.Description = "Открыть Spotify Hosts";
            // csc /win32icon embeds RT_GROUP_ICON 32512 (IDI_APPLICATION).
            // Address it by resource ID. Explorer may still have the old
            // 16-color image cached under the default icon index (zero).
            shortcut.IconLocation = executable + ",-32512";
            shortcut.Save();

            // A Shell metadata error shouldn't interrupt helper installation.
            try { SetShortcutId(path); }
            catch (COMException e) { Log.Write("Не удалось связать ярлык Spotify Hosts с панелью задач. " + e.Message); }

            // Refresh just this icon, even on an in-place update with the same
            // executable path and version. Never invalidate the entire icon list.
            ShellFileInfo info;
            if (SHGetFileInfo(executable,0,out info,Marshal.SizeOf(typeof(ShellFileInfo)),SystemIconIndex) != IntPtr.Zero
                && info.Index > 0)
                SHUpdateImage(executable,0,0,info.Index);
            SHChangeNotify(existed ? UpdateItem : CreateItem,PathW|FlushNoWait,path,IntPtr.Zero);
        }

        static void SetShortcutId(string path)
        {
            // WScript.Shell doesn't expose System.AppUserModel.ID on the link.
            Guid iid = typeof(IPropertyStore).GUID;
            var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            IPropertyStore store;
            SHGetPropertyStoreFromParsingName(path,IntPtr.Zero,GpsReadWrite,ref iid,out store);
            try {
                var id = new StringVariant { Type = (ushort)VarEnum.VT_LPWSTR, Text = Marshal.StringToCoTaskMemUni(AppId) };
                try { store.SetValue(ref key,ref id); store.Commit(); }
                finally { Marshal.FreeCoTaskMem(id.Text); }
            } finally { Marshal.ReleaseComObject(store); }
        }
    }
}
