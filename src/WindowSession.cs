using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace WindowPeek
{
    internal static class WindowSession
    {
        private const string RegistryPath=@"Software\WindowPeek";
        private const string ValueName="LastWindow";
        [DllImport("kernel32")] private static extern IntPtr OpenProcess(uint access,bool inherit,uint pid);
        [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr process);
        [DllImport("kernel32")] private static extern bool GetProcessTimes(IntPtr process,out long created,out long exited,out long kernel,out long user);

        internal static string Identify(Target item)
        {
            if (item==null || !item.Exists()) return null;
            IntPtr process=OpenProcess(0x1000,false,item.ProcessId);
            if (process==IntPtr.Zero) return null;
            try
            {
                long created,exited,kernel,user;
                if (!GetProcessTimes(process,out created,out exited,out kernel,out user) || !item.Exists()) return null;
                return String.Format(CultureInfo.InvariantCulture,"{0}:{1}:{2}",item.ProcessId,item.Handle.ToInt64(),created);
            }
            finally { CloseHandle(process); }
        }

        internal static Target Resolve(string id)
        {
            if (String.IsNullOrEmpty(id)) return null;
            foreach (Target item in Target.ListWindows())
            {
                string prefix=String.Format(CultureInfo.InvariantCulture,"{0}:{1}:",item.ProcessId,item.Handle.ToInt64());
                if (id.StartsWith(prefix,StringComparison.Ordinal) && Identify(item)==id) return item;
            }
            return null;
        }

        internal static string Load()
        {
            try
            {
                using (var key=Registry.CurrentUser.OpenSubKey(RegistryPath))
                    return key==null ? null : key.GetValue(ValueName) as string;
            }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
            catch (IOException) { return null; }
        }

        internal static void Save(string id)
        {
            try
            {
                using (var key=Registry.CurrentUser.CreateSubKey(RegistryPath))
                {
                    if (id==null) key.DeleteValue(ValueName,false);
                    else key.SetValue(ValueName,id);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            catch (IOException) { }
        }

        internal static Target ForStartup(string[] args,bool elevated,bool verbose)
        {
            if (Array.IndexOf(args,"--picker")>=0) return null;
            int i=Array.IndexOf(args,"--resume");
            if (i>=0) return i+1<args.Length ? Resolve(args[i+1]) : null;
            return elevated || verbose ? Resolve(Load()) : null;
        }
    }
}
