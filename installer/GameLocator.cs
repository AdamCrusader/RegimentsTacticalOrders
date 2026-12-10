using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RegimentsTacticalOrders.Installer
{
    public enum DetectionSource
    {
        None = 0,
        ManualOrCli = 1,
        SteamLibrary = 2,
        SteamRegistry = 3,
        GogRegistry = 4,
        CommonDrive = 5
    }

    public sealed class GameLocationResult
    {
        public string RootPath { get; }
        public bool IsValid { get; }
        public DetectionSource Source { get; }
        public string ValidationMessage { get; }

        public GameLocationResult(string rootPath, bool isValid, DetectionSource source, string validationMessage)
        {
            RootPath = rootPath ?? string.Empty;
            IsValid = isValid;
            Source = source;
            ValidationMessage = validationMessage ?? string.Empty;
        }
    }

    public static class GameLocator
    {
        public const int SteamAppId = 1109680;
        private const string ExeFileName = "Regiments.exe";
        private static readonly string ManagedAssemblyRelPath = Path.Combine("Regiments_Data", "Managed", "MainAssembly.dll");

        private static readonly Regex VdfPathRegex = new Regex(
            "\"(?:path|\\d+)\"\\s+\"([^\"]+)\"",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AcfInstallDirRegex = new Regex(
            "\"installdir\"\\s+\"([^\"]+)\"",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string NormalizeCandidatePath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return string.Empty;

            string cleaned = rawPath.Trim().Trim('"').Trim();
            if (string.IsNullOrWhiteSpace(cleaned))
                return string.Empty;

            try
            {
                cleaned = cleaned.Replace('/', Path.DirectorySeparatorChar);

                if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || File.Exists(cleaned))
                {
                    string parent = Path.GetDirectoryName(cleaned);
                    if (!string.IsNullOrWhiteSpace(parent))
                        cleaned = parent;
                }

                string full = Path.GetFullPath(cleaned).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (full.Length == 2 && full[1] == ':')
                    full += Path.DirectorySeparatorChar;

                string current = full;
                for (int depth = 0; depth <= 3 && !string.IsNullOrWhiteSpace(current); depth++)
                {
                    if (HasCompleteGameSignature(current))
                        return current;

                    DirectoryInfo parentInfo = Directory.GetParent(current);
                    current = parentInfo?.FullName;
                }

                return full;
            }
            catch
            {
                return cleaned;
            }
        }

        public static GameLocationResult ValidateGameRoot(string candidatePath, DetectionSource source = DetectionSource.ManualOrCli)
        {
            string normalized = NormalizeCandidatePath(candidatePath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return new GameLocationResult(
                    string.Empty,
                    false,
                    DetectionSource.None,
                    "Select your Regiments installation folder (containing Regiments.exe).");
            }

            try
            {
                if (!Directory.Exists(normalized))
                {
                    return new GameLocationResult(
                        normalized,
                        false,
                        source,
                        $"Folder does not exist: {normalized}");
                }

                string exePath = Path.Combine(normalized, ExeFileName);
                if (!File.Exists(exePath))
                {
                    return new GameLocationResult(
                        normalized,
                        false,
                        source,
                        $"Missing {ExeFileName} in selected folder.");
                }

                string mainAssemblyPath = Path.Combine(normalized, ManagedAssemblyRelPath);
                if (!File.Exists(mainAssemblyPath))
                {
                    return new GameLocationResult(
                        normalized,
                        false,
                        source,
                        $"Found {ExeFileName}, but missing {ManagedAssemblyRelPath}.");
                }

                return new GameLocationResult(
                    normalized,
                    true,
                    source,
                    FormatValidSourceMessage(source));
            }
            catch (Exception ex)
            {
                return new GameLocationResult(
                    normalized,
                    false,
                    source,
                    $"Unable to inspect folder: {ex.Message}");
            }
        }

        public static IReadOnlyList<string> ParseSteamLibraryPaths(string vdfContent)
        {
            var results = new List<string>();
            if (string.IsNullOrWhiteSpace(vdfContent))
                return results;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in VdfPathRegex.Matches(vdfContent))
            {
                string raw = match.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                string unescaped = raw.Replace("\\\\", "\\").Replace("/", "\\").Trim();
                // Skip numeric values from legacy VDF metadata lines like "1" "0" that are not filesystem paths
                if (unescaped.IndexOf(':') < 0 && !unescaped.StartsWith("\\\\", StringComparison.Ordinal))
                    continue;

                if (seen.Add(unescaped))
                    results.Add(unescaped);
            }

            return results;
        }

        public static string ParseAcfInstallDir(string acfContent)
        {
            if (string.IsNullOrWhiteSpace(acfContent))
                return null;

            Match match = AcfInstallDirRegex.Match(acfContent);
            if (!match.Success)
                return null;

            string dir = match.Groups[1].Value.Replace("\\\\", "\\").Trim();
            return string.IsNullOrWhiteSpace(dir) ? null : dir;
        }

        public static string ResolveFromSteamLibraries(IEnumerable<string> steamLibraryRoots)
        {
            if (steamLibraryRoots == null)
                return null;

            foreach (string rawLib in steamLibraryRoots)
            {
                if (string.IsNullOrWhiteSpace(rawLib))
                    continue;

                try
                {
                    if (!Directory.Exists(rawLib))
                        continue;

                    string steamApps = Path.Combine(rawLib, "steamapps");
                    if (!Directory.Exists(steamApps))
                        continue;

                    string acfPath = Path.Combine(steamApps, $"appmanifest_{SteamAppId}.acf");
                    if (File.Exists(acfPath))
                    {
                        string installDir = ParseAcfInstallDir(File.ReadAllText(acfPath));
                        if (!string.IsNullOrWhiteSpace(installDir))
                        {
                            string acfCandidate = Path.Combine(steamApps, "common", installDir);
                            if (HasCompleteGameSignature(acfCandidate))
                                return Path.GetFullPath(acfCandidate);
                        }
                    }

                    string defaultCandidate = Path.Combine(steamApps, "common", "Regiments");
                    if (HasCompleteGameSignature(defaultCandidate))
                        return Path.GetFullPath(defaultCandidate);
                }
                catch
                {
                    // Ignore inaccessible or disconnected drives
                }
            }

            return null;
        }

        public static GameLocationResult AutoDetect(string cliDirOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(cliDirOverride))
                return ValidateGameRoot(cliDirOverride, DetectionSource.ManualOrCli);

            // 1. Steam libraryfolders.vdf discovery
            string steamRoot = TryFindSteamInstallRoot();
            if (!string.IsNullOrWhiteSpace(steamRoot))
            {
                var libraries = new List<string> { steamRoot };
                try
                {
                    string vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
                    if (File.Exists(vdfPath))
                        libraries.AddRange(ParseSteamLibraryPaths(File.ReadAllText(vdfPath)));
                }
                catch
                {
                    // Continue with primary Steam root
                }

                string resolvedSteamLib = ResolveFromSteamLibraries(libraries);
                if (!string.IsNullOrWhiteSpace(resolvedSteamLib))
                    return ValidateGameRoot(resolvedSteamLib, DetectionSource.SteamLibrary);
            }

            // 2. Steam Uninstall Registry entry
            string steamUninstallDir = TryReadRegistryInstallLocation(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App {SteamAppId}",
                "InstallLocation");
            if (!string.IsNullOrWhiteSpace(steamUninstallDir) && HasCompleteGameSignature(steamUninstallDir))
                return ValidateGameRoot(steamUninstallDir, DetectionSource.SteamRegistry);

            // 3. GOG Registry entries
            string gogDir = TryFindGogInstallDir();
            if (!string.IsNullOrWhiteSpace(gogDir) && HasCompleteGameSignature(gogDir))
                return ValidateGameRoot(gogDir, DetectionSource.GogRegistry);

            // 4. Common fixed-drive fallback folders
            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                        continue;

                    string root = drive.RootDirectory.FullName;
                    string[] candidates =
                    {
                        Path.Combine(root, "Program Files (x86)", "Steam", "steamapps", "common", "Regiments"),
                        Path.Combine(root, "SteamLibrary", "steamapps", "common", "Regiments"),
                        Path.Combine(root, "Steam", "steamapps", "common", "Regiments"),
                        Path.Combine(root, "GOG Games", "Regiments"),
                        Path.Combine(root, "Program Files (x86)", "GOG Galaxy", "Games", "Regiments"),
                        Path.Combine(root, "Games", "Regiments")
                    };

                    foreach (string candidate in candidates)
                    {
                        if (HasCompleteGameSignature(candidate))
                            return ValidateGameRoot(candidate, DetectionSource.CommonDrive);
                    }
                }
            }
            catch
            {
                // Ignore drive enumeration failures
            }

            return new GameLocationResult(
                string.Empty,
                false,
                DetectionSource.None,
                "Could not auto-detect Regiments. Click Browse... and select Regiments.exe or your Regiments folder.");
        }

        private static bool HasCompleteGameSignature(string dir)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(dir)
                    && Directory.Exists(dir)
                    && File.Exists(Path.Combine(dir, ExeFileName))
                    && File.Exists(Path.Combine(dir, ManagedAssemblyRelPath));
            }
            catch
            {
                return false;
            }
        }

        private static string FormatValidSourceMessage(DetectionSource source)
        {
            switch (source)
            {
                case DetectionSource.SteamLibrary:
                case DetectionSource.SteamRegistry:
                    return "Valid Regiments installation detected (Steam).";
                case DetectionSource.GogRegistry:
                    return "Valid Regiments installation detected (GOG).";
                case DetectionSource.CommonDrive:
                    return "Valid Regiments installation detected.";
                default:
                    return "Valid Regiments installation folder selected.";
            }
        }

        private static string TryFindSteamInstallRoot()
        {
            try
            {
                using (RegistryKey cuKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    string steamPath = cuKey?.GetValue("SteamPath") as string;
                    if (!string.IsNullOrWhiteSpace(steamPath))
                    {
                        string normalized = steamPath.Replace('/', '\\');
                        if (Directory.Exists(normalized))
                            return normalized;
                    }
                }
            }
            catch { }

            string wowPath = TryReadRegistryInstallLocation(@"SOFTWARE\Valve\Steam", "InstallPath");
            if (!string.IsNullOrWhiteSpace(wowPath) && Directory.Exists(wowPath))
                return wowPath;

            const string defaultSteam = @"C:\Program Files (x86)\Steam";
            return Directory.Exists(defaultSteam) ? defaultSteam : null;
        }

        private static string TryReadRegistryInstallLocation(string subKeyPath, string valueName)
        {
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey subKey = baseKey.OpenSubKey(subKeyPath))
                    {
                        string value = subKey?.GetValue(valueName) as string;
                        if (!string.IsNullOrWhiteSpace(value))
                            return value.Trim().Trim('"');
                    }
                }
                catch { }
            }

            return null;
        }

        public static string SelectValidGogInstallDir(IEnumerable<(string GameName, string Exe, string Path)> gogEntries)
        {
            if (gogEntries == null)
                return null;

            foreach (var entry in gogEntries)
            {
                string gameName = entry.GameName ?? string.Empty;
                string exe = entry.Exe ?? string.Empty;
                string rawPath = entry.Path ?? string.Empty;

                if ((gameName.Equals("Regiments", StringComparison.OrdinalIgnoreCase)
                     || exe.EndsWith(ExeFileName, StringComparison.OrdinalIgnoreCase))
                    && !string.IsNullOrWhiteSpace(rawPath))
                {
                    string candidate = rawPath.Trim().Trim('"').Trim();
                    if (HasCompleteGameSignature(candidate))
                        return candidate;
                }
            }

            return null;
        }

        private static string TryFindGogInstallDir()
        {
            var entries = new List<(string GameName, string Exe, string Path)>();

            foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey gogGames = baseKey.OpenSubKey(@"SOFTWARE\GOG.com\Games"))
                    {
                        if (gogGames == null)
                            continue;

                        foreach (string id in gogGames.GetSubKeyNames())
                        {
                            try
                            {
                                using (RegistryKey gameKey = gogGames.OpenSubKey(id))
                                {
                                    string gameName = gameKey?.GetValue("gameName") as string ?? string.Empty;
                                    string exe = gameKey?.GetValue("exe") as string ?? string.Empty;
                                    string path = gameKey?.GetValue("path") as string ?? string.Empty;
                                    entries.Add((gameName, exe, path));
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            return SelectValidGogInstallDir(entries);
        }
    }
}
