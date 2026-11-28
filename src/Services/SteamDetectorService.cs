using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ApexConnect.Models;
using Microsoft.Win32;

namespace ApexConnect.Services
{
    public static class SteamDetectorService
    {
        private const string ApexAppId = "1172470";

        public static SteamApexInfo Detect()
        {
            var info = new SteamApexInfo();

            string steamPath = GetSteamPath();
            if (!string.IsNullOrEmpty(steamPath))
            {
                string steamExe = Path.Combine(steamPath, "steam.exe");
                if (File.Exists(steamExe))
                {
                    info.SteamFound = true;
                    info.SteamExePath = steamExe;
                }

                string apexDir = FindApexDirectory(steamPath);
                if (!string.IsNullOrEmpty(apexDir) && Directory.Exists(apexDir))
                {
                    info.ApexFound = true;
                    info.ApexDir = apexDir;

                    string dx11 = Path.Combine(apexDir, "r5apex.exe");
                    string dx12 = Path.Combine(apexDir, "r5apex_dx12.exe");
                    if (File.Exists(dx11)) info.ApexExePath = dx11;
                    if (File.Exists(dx12)) info.ApexDx12ExePath = dx12;

                    info.JavelinInstallerPath = FindJavelinInstaller(apexDir);
                    string globalAc = @"C:\Program Files\EA\AC\EAAntiCheat.GameService.exe";
                    if (File.Exists(globalAc))
                        info.JavelinServicePath = globalAc;
                }
            }

            info.IsSteamRunning = NetworkFixerService.IsProcessRunning("steam");
            info.IsApexRunning = NetworkFixerService.IsProcessRunning("r5apex") ||
                                 NetworkFixerService.IsProcessRunning("r5apex_dx12");

            return info;
        }

        private static string GetSteamPath()
        {
            string[] regChecks =
            {
                @"HKEY_CURRENT_USER\Software\Valve\Steam|SteamPath",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam|InstallPath",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam|InstallPath"
            };

            foreach (string entry in regChecks)
            {
                string[] parts = entry.Split('|');
                try
                {
                    object val = Registry.GetValue(parts[0], parts[1], null);
                    string s = val as string;
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        string normalized = s.Replace('/', '\\');
                        if (Directory.Exists(normalized))
                            return normalized;
                    }
                }
                catch { }
            }

            string defaultSteam = @"C:\Program Files (x86)\Steam";
            return Directory.Exists(defaultSteam) ? defaultSteam : null;
        }

        private static string FindApexDirectory(string steamRoot)
        {
            var libraryRoots = new List<string> { steamRoot };
            string vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");

            if (File.Exists(vdfPath))
            {
                try
                {
                    string content = File.ReadAllText(vdfPath);
                    foreach (Match m in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\""))
                    {
                        string lib = m.Groups[1].Value.Replace(@"\\", @"\");
                        if (Directory.Exists(lib) && !libraryRoots.Contains(lib, StringComparer.OrdinalIgnoreCase))
                            libraryRoots.Add(lib);
                    }
                }
                catch { }
            }

            foreach (string lib in libraryRoots)
            {
                string acf = Path.Combine(lib, "steamapps", string.Format("appmanifest_{0}.acf", ApexAppId));
                string candidate = Path.Combine(lib, "steamapps", "common", "Apex Legends");
                if (File.Exists(acf) && Directory.Exists(candidate))
                    return candidate;
                if (Directory.Exists(candidate) &&
                    (File.Exists(Path.Combine(candidate, "r5apex.exe")) || File.Exists(Path.Combine(candidate, "r5apex_dx12.exe"))))
                    return candidate;
            }

            return null;
        }

        private static string FindJavelinInstaller(string apexDir)
        {
            string[] candidates =
            {
                Path.Combine(apexDir, "Installer", "EA AntiCheat", "EAAntiCheat.Installer.exe"),
                Path.Combine(apexDir, "__Installer", "EAJavelin", "EAAntiCheat.Installer.exe"),
                Path.Combine(apexDir, "__Installer", "EAAntiCheat", "EAAntiCheat.Installer.exe"),
                Path.Combine(apexDir, "EAAntiCheat.Installer.exe"),
                @"C:\Program Files\EA\AC\EAAntiCheat.Installer.exe"
            };

            return candidates.FirstOrDefault(File.Exists);
        }
    }
}
