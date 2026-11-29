using System;
using System.Runtime.InteropServices;

namespace WindowPeek
{
    internal static class IntegrityLevel
    {
        [DllImport("kernel32")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint id);
        [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32")] private static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr value, uint size, out uint required);
        [DllImport("advapi32")] private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
        [DllImport("advapi32")] private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

        [DllImport("kernel32",CharSet=CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process,uint flags,System.Text.StringBuilder path,ref uint length);

        internal static string ReadName(uint pid)
        {
            IntPtr process=OpenProcess(0x1000,false,pid);
            if (process==IntPtr.Zero) return null;
            try
            {
                var path=new System.Text.StringBuilder(32768);
                uint length=(uint)path.Capacity;
                return QueryFullProcessImageName(process,0,path,ref length) ? System.IO.Path.GetFileNameWithoutExtension(path.ToString()) : null;
            }
            finally { CloseHandle(process); }
        }

        internal static int Read(uint pid)
        {
            IntPtr process = OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero) return -1;
            try
            {
                IntPtr token;
                if (!OpenProcessToken(process, 8, out token)) return -1;
                try
                {
                    uint size;
                    GetTokenInformation(token, 25, IntPtr.Zero, 0, out size);
                    if (size == 0 || size > 4096) return -1;
                    IntPtr data = Marshal.AllocHGlobal((int)size);
                    try
                    {
                        if (!GetTokenInformation(token, 25, data, size, out size)) return -1;
                        IntPtr sid = Marshal.ReadIntPtr(data);
                        byte count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                        if (count == 0) return -1;
                        return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                    }
                    finally { Marshal.FreeHGlobal(data); }
                }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(process); }
        }
    }
}
