using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace WindowPeek
{
    internal static class GameCompatibility
    {
        private const string Key = @"Software\WindowPeek\GameCompatibility";

        // Process.ProcessName omits .exe. Match only the game client, never its launcher.
        private static readonly HashSet<string> KnownClients = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // HoYoPlay
            "YuanShen", "GenshinImpact", "BH3", "StarRail", "ZenlessZoneZero", "NexusAnima", "PetitPlanet",
            // Hypergryph
            "Arknights", "Endfield", "Popucom"
        };

        private static string AppKey(string name)
        {
            if (String.IsNullOrEmpty(name)) return null;
            uint pid;
            if (name.StartsWith("PID ", StringComparison.OrdinalIgnoreCase) && UInt32.TryParse(name.Substring(4), out pid))
                return null;
            return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
        }

        internal static bool Read(string processName)
        {
            string app = AppKey(processName);
            if (String.IsNullOrEmpty(app)) return false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key))
                {
                    object value = key == null ? null : key.GetValue(app);
                    if (value is int && ((int)value == 0 || (int)value == 1)) return (int)value == 1;
                }
            }
            catch (SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            return KnownClients.Contains(app);
        }

        internal static bool Save(string processName, bool enabled)
        {
            string app = AppKey(processName);
            if (String.IsNullOrEmpty(app)) return false;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Key))
                    key.SetValue(app, enabled ? 1 : 0, RegistryValueKind.DWord);
                return true;
            }
            catch (SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
        }
    }
}
