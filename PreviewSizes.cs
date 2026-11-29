using System;
using System.Security;
using Microsoft.Win32;

namespace WindowPeek
{
    internal static class PreviewSizes
    {
        private const string Key = @"Software\WindowPeek\PreviewWidths";
        internal static int Read(string app)
        {
            if (String.IsNullOrEmpty(app) || app.StartsWith("PID ")) return 0;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key))
                {
                    object value = key == null ? null : key.GetValue(app);
                    return value is int && (int)value > 0 && (int)value <= 32000 ? (int)value : 0;
                }
            }
            catch (SecurityException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
            catch (System.IO.IOException) { return 0; }
        }
        internal static bool Save(string app, int width)
        {
            if (String.IsNullOrEmpty(app) || app.StartsWith("PID ")) return false;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Key))
                    key.SetValue(app, width, RegistryValueKind.DWord);
                return true;
            }
            catch (SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.IO.IOException) { return false; }
        }
    }
}
