using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace WindowPeek
{
    internal enum InputMode { Standard, BackgroundGame, ForegroundGame }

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

        internal static InputMode ReadMode(string processName)
        {
            string app = AppKey(processName);
            if (String.IsNullOrEmpty(app)) return InputMode.Standard;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key))
                {
                    object value = key == null ? null : key.GetValue(app);
                    if (value is int)
                    {
                        switch ((int)value)
                        {
                            case 0: return InputMode.Standard;
                            case 1: return GameDefault(app); // Older versions saved a compatibility checkbox.
                            case 2: return InputMode.ForegroundGame;
                            case 3: return InputMode.BackgroundGame;
                        }
                    }
                }
            }
            catch (SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            return KnownClients.Contains(app) ? GameDefault(app) : InputMode.Standard;
        }

        private static InputMode GameDefault(string app)
        {
            return String.Equals(app,"ZenlessZoneZero",StringComparison.OrdinalIgnoreCase)
                ? InputMode.ForegroundGame : InputMode.BackgroundGame;
        }

        internal static bool Save(string processName, InputMode mode)
        {
            string app = AppKey(processName);
            if (String.IsNullOrEmpty(app)) return false;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Key))
                    key.SetValue(app, mode==InputMode.BackgroundGame ? 3 : (int)mode, RegistryValueKind.DWord);
                return true;
            }
            catch (SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
        }
    }
}
