using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;

namespace RegimentsTacticalOrders.Installer
{
    public sealed class CompanionModDescriptor
    {
        public string Id { get; }
        public string DisplayName { get; }
        public string DllFileName { get; }
        public string ConfigFileName { get; }

        public CompanionModDescriptor(string id, string displayName, string dllFileName, string configFileName)
        {
            Id = id;
            DisplayName = displayName;
            DllFileName = dllFileName;
            ConfigFileName = configFileName;
        }
    }

    public sealed class InstallState
    {
        public bool IsValidGameDir { get; set; }
        public bool HasBepInEx { get; set; }
        public bool HasMod { get; set; }
        public string InstalledModVersion { get; set; }
        public bool HasModConfig { get; set; }
        public IReadOnlyList<string> InstalledCompanionIds { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> OtherPluginFiles { get; set; } = Array.Empty<string>();
    }

    public sealed class OperationResult
    {
        public bool Success { get; set; }
        public bool RequiresElevation { get; set; }
        public bool GameIsRunning { get; set; }
        public string Message { get; set; }

        public static OperationResult Ok(string message) =>
            new OperationResult { Success = true, Message = message };

        public static OperationResult Fail(string message, bool requiresElevation = false, bool gameIsRunning = false) =>
            new OperationResult
            {
                Success = false,
                RequiresElevation = requiresElevation,
                GameIsRunning = gameIsRunning,
                Message = message
            };
    }

    public sealed class ModInstallerService
    {
        public const string EmbeddedPayloadResourceName = "RegimentsTacticalOrders.Installer.payload.zip";
        public static string BundledModVersion { get; } = ResolveAssemblyModVersion(typeof(ModInstallerService).Assembly);
        public const string BundledBepInExVersion = "5.4.23.6";

        public static string ResolveAssemblyModVersion(Assembly assembly)
        {
            if (assembly != null)
            {
                var infoAttr = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                if (!string.IsNullOrWhiteSpace(infoAttr?.InformationalVersion))
                    return NormalizeVersionString(infoAttr.InformationalVersion);

                var fileAttr = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>();
                if (!string.IsNullOrWhiteSpace(fileAttr?.Version))
                    return NormalizeVersionString(fileAttr.Version);

                Version asmVer = assembly.GetName().Version;
                if (asmVer != null)
                    return NormalizeVersionString(asmVer.ToString());
            }

            return "2.2.1";
        }

        private static string NormalizeVersionString(string ver)
        {
            ver = ver.Trim();
            int plusIdx = ver.IndexOf('+');
            if (plusIdx > 0)
                ver = ver.Substring(0, plusIdx);

            string[] parts = ver.Split('.');
            if (parts.Length == 4 && parts[3] == "0")
                return $"{parts[0]}.{parts[1]}.{parts[2]}";

            return ver;
        }

        private const string ModDllFileName = "RegimentsTacticalOrders.dll";
        private const string ModLicenseFileName = "RegimentsTacticalOrders.THIRD_PARTY_LICENSES.txt";
        private const string ModConfigFileName = "com.regiments.tacticalorders.cfg";

        public static IReadOnlyList<CompanionModDescriptor> CompanionMods { get; } = new[]
        {
            new CompanionModDescriptor("blackbox", "BlackBox 3D TacView (F7 / Shift+F7)", "Regiments.BlackBoxTacView.dll", "com.regiments.blackboxtacview.cfg"),
            new CompanionModDescriptor("radionet", "Red Storm Radio Net (F9 / Shift+F9)", "Regiments.RedStormRadioNet.dll", "com.regiments.redstormradionet.cfg"),
            new CompanionModDescriptor("xodoctrine", "XO Doctrine AI (F6 / Shift+F6)", "Regiments.XODoctrineAI.dll", "com.regiments.xodoctrineai.cfg"),
            new CompanionModDescriptor("theater", "1989 Operational Theater (Tab in War Paths)", "Regiments.OperationalTheater.dll", "com.regiments.operationaltheater.cfg"),
        };

        private static readonly HashSet<string> OwnedPluginDllNames = BuildOwnedPluginDllNames();

        private static HashSet<string> BuildOwnedPluginDllNames()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModDllFileName };
            foreach (CompanionModDescriptor comp in CompanionMods)
                set.Add(comp.DllFileName);
            return set;
        }

        private readonly Func<Stream> _payloadStreamFactory;
        private readonly Func<string, bool> _isGameRunningCheck;

        public ModInstallerService(
            Func<Stream> payloadStreamFactory = null,
            Func<string, bool> isGameRunningCheck = null)
        {
            _payloadStreamFactory = payloadStreamFactory ?? OpenEmbeddedPayloadStream;
            _isGameRunningCheck = isGameRunningCheck ?? DefaultIsGameRunning;
        }

        public InstallState InspectInstallState(string gameRoot)
        {
            GameLocationResult validation = GameLocator.ValidateGameRoot(gameRoot);
            if (!validation.IsValid)
            {
                return new InstallState
                {
                    IsValidGameDir = false,
                    OtherPluginFiles = Array.Empty<string>()
                };
            }

            string root = validation.RootPath;
            string winhttp = Path.Combine(root, "winhttp.dll");
            string bepCore = Path.Combine(root, "BepInEx", "core", "BepInEx.dll");
            string modDll = Path.Combine(root, "BepInEx", "plugins", ModDllFileName);
            string modCfg = Path.Combine(root, "BepInEx", "config", ModConfigFileName);

            bool hasMod = File.Exists(modDll);
            string modVersion = null;
            if (hasMod)
                modVersion = TryReadModVersion(modDll);

            var installedCompanions = new List<string>();
            string pluginsDir = Path.Combine(root, "BepInEx", "plugins");
            foreach (CompanionModDescriptor comp in CompanionMods)
            {
                if (File.Exists(Path.Combine(pluginsDir, comp.DllFileName)))
                    installedCompanions.Add(comp.Id);
            }

            var otherPlugins = new List<string>();
            CollectOtherDlls(pluginsDir, otherPlugins);
            CollectOtherDlls(Path.Combine(root, "BepInEx", "patchers"), otherPlugins);

            return new InstallState
            {
                IsValidGameDir = true,
                HasBepInEx = File.Exists(winhttp) && File.Exists(bepCore),
                HasMod = hasMod,
                InstalledModVersion = modVersion,
                HasModConfig = File.Exists(modCfg),
                InstalledCompanionIds = installedCompanions,
                OtherPluginFiles = otherPlugins
            };
        }

        public bool ProbeWriteAccess(string gameRoot)
        {
            return ProbeWriteAccessDetailed(gameRoot, out _, out _);
        }

        private static bool ProbeWriteAccessDetailed(string gameRoot, out bool requiresElevation, out string errorMessage)
        {
            requiresElevation = false;
            errorMessage = null;

            if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
            {
                errorMessage = "Target game directory does not exist.";
                return false;
            }

            string probeFile = Path.Combine(gameRoot, ".rto_write_test_" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(probeFile, "ok");
                File.Delete(probeFile);
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                requiresElevation = true;
                errorMessage = "Administrator permission is required to write to this folder.";
                return false;
            }
            catch (System.Security.SecurityException)
            {
                requiresElevation = true;
                errorMessage = "Administrator permission is required to write to this folder.";
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = $"Cannot write to target folder: {ex.Message}";
                return false;
            }
        }

        public OperationResult InstallOrUpdate(string gameRoot, IReadOnlyCollection<string> selectedCompanionIds = null)
        {
            GameLocationResult validation = GameLocator.ValidateGameRoot(gameRoot);
            if (!validation.IsValid)
                return OperationResult.Fail(validation.ValidationMessage);

            string root = validation.RootPath;

            if (_isGameRunningCheck(root))
            {
                return OperationResult.Fail(
                    "Regiments is currently running. Please close Regiments before installing or updating the mod.",
                    gameIsRunning: true);
            }

            if (!ProbeWriteAccessDetailed(root, out bool installNeedsAdmin, out string installWriteErr))
            {
                return OperationResult.Fail(installWriteErr, requiresElevation: installNeedsAdmin);
            }

            HashSet<string> selectedSet = selectedCompanionIds != null
                ? new HashSet<string>(selectedCompanionIds, StringComparer.OrdinalIgnoreCase)
                : null;

            try
            {
                using (Stream payloadStream = _payloadStreamFactory())
                {
                    if (payloadStream == null)
                    {
                        return OperationResult.Fail(
                            "Installer payload resource is missing from this build. Please download the official release package.");
                    }

                    Dictionary<string, long> extractedExpectedSizes;
                    using (var archive = new ZipArchive(payloadStream, ZipArchiveMode.Read))
                    {
                        extractedExpectedSizes = ExtractPayloadArchive(archive, root, selectedSet);
                    }

                    string sizeVerifyError = VerifyExtractedFileSizes(extractedExpectedSizes);
                    if (!string.IsNullOrEmpty(sizeVerifyError))
                        return OperationResult.Fail(sizeVerifyError);
                }

                // If caller explicitly supplied companion selections, remove any unselected companion DLLs
                if (selectedSet != null)
                {
                    string pluginsDir = Path.Combine(root, "BepInEx", "plugins");
                    foreach (CompanionModDescriptor comp in CompanionMods)
                    {
                        if (!selectedSet.Contains(comp.Id))
                            DeleteFileIfExists(Path.Combine(pluginsDir, comp.DllFileName));
                    }
                }

                // Post-install required file & non-zero size verification
                string[] requiredFiles =
                {
                    Path.Combine(root, "winhttp.dll"),
                    Path.Combine(root, "doorstop_config.ini"),
                    Path.Combine(root, "BepInEx", "core", "BepInEx.dll"),
                    Path.Combine(root, "BepInEx", "plugins", ModDllFileName)
                };

                foreach (string required in requiredFiles)
                {
                    var fi = new FileInfo(required);
                    if (!fi.Exists || fi.Length <= 0)
                        return OperationResult.Fail($"Install verification failed: expected file missing or empty ({Path.GetFileName(required)}).");
                }

                int installedCompCount = 0;
                foreach (CompanionModDescriptor comp in CompanionMods)
                {
                    if (File.Exists(Path.Combine(root, "BepInEx", "plugins", comp.DllFileName)))
                        installedCompCount++;
                }

                string compSuffix = installedCompCount > 0
                    ? $" + {installedCompCount} companion mod{(installedCompCount == 1 ? "" : "s")}"
                    : string.Empty;

                return OperationResult.Ok(
                    $"Installed Regiments Tactical Orders v{BundledModVersion}{compSuffix} (with BepInEx {BundledBepInExVersion}). Launch Regiments normally to play.");
            }
            catch (UnauthorizedAccessException)
            {
                return OperationResult.Fail(
                    "Administrator permission is required to modify files in this folder.",
                    requiresElevation: true);
            }
            catch (IOException ex)
            {
                return OperationResult.Fail($"File write error (make sure Regiments is closed): {ex.Message}");
            }
            catch (Exception ex)
            {
                return OperationResult.Fail($"Installation failed: {ex.Message}");
            }
        }

        public OperationResult Uninstall(string gameRoot, bool removeModConfig = false, bool removeUnusedBepInEx = true)
        {
            GameLocationResult validation = GameLocator.ValidateGameRoot(gameRoot);
            if (!validation.IsValid)
                return OperationResult.Fail(validation.ValidationMessage);

            string root = validation.RootPath;

            if (_isGameRunningCheck(root))
            {
                return OperationResult.Fail(
                    "Regiments is currently running. Please close Regiments before uninstalling the mod.",
                    gameIsRunning: true);
            }

            if (!ProbeWriteAccessDetailed(root, out bool uninstallNeedsAdmin, out string uninstallWriteErr))
            {
                return OperationResult.Fail(uninstallWriteErr, requiresElevation: uninstallNeedsAdmin);
            }

            try
            {
                InstallState state = InspectInstallState(root);

                DeleteFileIfExists(Path.Combine(root, "BepInEx", "plugins", ModDllFileName));
                DeleteFileIfExists(Path.Combine(root, "BepInEx", "plugins", ModLicenseFileName));
                foreach (CompanionModDescriptor comp in CompanionMods)
                    DeleteFileIfExists(Path.Combine(root, "BepInEx", "plugins", comp.DllFileName));

                if (removeModConfig)
                {
                    DeleteFileIfExists(Path.Combine(root, "BepInEx", "config", ModConfigFileName));
                    foreach (CompanionModDescriptor comp in CompanionMods)
                        DeleteFileIfExists(Path.Combine(root, "BepInEx", "config", comp.ConfigFileName));
                }

                bool hasOtherMods = state.OtherPluginFiles.Count > 0;
                if (!hasOtherMods && removeUnusedBepInEx)
                {
                    DeleteFileIfExists(Path.Combine(root, "winhttp.dll"));
                    DeleteFileIfExists(Path.Combine(root, "doorstop_config.ini"));
                    DeleteFileIfExists(Path.Combine(root, ".doorstop_version"));

                    string rootChangelog = Path.Combine(root, "changelog.txt");
                    if (IsBepInExChangelog(rootChangelog))
                        DeleteFileIfExists(rootChangelog);

                    DeleteDirectoryIfExists(Path.Combine(root, "BepInEx", "core"), recursive: true);
                    DeleteDirectoryIfExists(Path.Combine(root, "BepInEx", "cache"), recursive: true);
                    DeleteFileIfExists(Path.Combine(root, "BepInEx", "LogOutput.log"));

                    if (removeModConfig || !File.Exists(Path.Combine(root, "BepInEx", "config", ModConfigFileName)))
                        DeleteFileIfExists(Path.Combine(root, "BepInEx", "config", "BepInEx.cfg"));

                    DeleteDirectoryIfEmpty(Path.Combine(root, "BepInEx", "plugins"));
                    DeleteDirectoryIfEmpty(Path.Combine(root, "BepInEx", "patchers"));
                    DeleteDirectoryIfEmpty(Path.Combine(root, "BepInEx", "config"));
                    DeleteDirectoryIfEmpty(Path.Combine(root, "BepInEx"));

                    return OperationResult.Ok("Uninstalled Regiments Tactical Orders and removed BepInEx cleanly.");
                }

                return OperationResult.Ok(
                    hasOtherMods
                        ? "Removed Regiments Tactical Orders. Kept BepInEx because other plugins are installed."
                        : "Removed Regiments Tactical Orders.");
            }
            catch (UnauthorizedAccessException)
            {
                return OperationResult.Fail(
                    "Administrator permission is required to remove files from this folder.",
                    requiresElevation: true);
            }
            catch (IOException ex)
            {
                return OperationResult.Fail($"File removal error (make sure Regiments is closed): {ex.Message}");
            }
            catch (Exception ex)
            {
                return OperationResult.Fail($"Uninstall failed: {ex.Message}");
            }
        }

        public static string VerifyExtractedFileSizes(IReadOnlyDictionary<string, long> expectedSizes)
        {
            if (expectedSizes == null)
                return null;

            foreach (var kvp in expectedSizes)
            {
                var fi = new FileInfo(kvp.Key);
                if (!fi.Exists)
                    return $"Install verification failed: extracted file missing ({Path.GetFileName(kvp.Key)}).";
                if (fi.Length != kvp.Value)
                    return $"Install verification failed: file size mismatch on {Path.GetFileName(kvp.Key)} (expected {kvp.Value} bytes, found {fi.Length} bytes).";
            }

            return null;
        }

        private static Dictionary<string, long> ExtractPayloadArchive(
            ZipArchive archive,
            string gameRoot,
            HashSet<string> selectedCompanionIds)
        {
            var expectedSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            string fullRoot = Path.GetFullPath(gameRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string rootPrefix = fullRoot + Path.DirectorySeparatorChar;

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                string relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                if (selectedCompanionIds != null && IsUnselectedCompanionEntry(relativePath, selectedCompanionIds))
                    continue;

                string destPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath));

                if (!destPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Blocked unsafe archive entry path: {entry.FullName}");

                // Never clobber existing user configuration files under BepInEx\config\
                if (relativePath.StartsWith("BepInEx" + Path.DirectorySeparatorChar + "config" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(destPath))
                {
                    continue;
                }

                // Never clobber a pre-existing non-BepInEx changelog.txt in the game root
                if (relativePath.Equals("changelog.txt", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(destPath)
                    && !IsBepInExChangelog(destPath))
                {
                    continue;
                }

                string parentDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(parentDir))
                    Directory.CreateDirectory(parentDir);

                if (File.Exists(destPath))
                    File.SetAttributes(destPath, FileAttributes.Normal);

                using (Stream src = entry.Open())
                using (FileStream dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    src.CopyTo(dst);
                }

                expectedSizes[destPath] = entry.Length;
            }

            return expectedSizes;
        }

        public static IReadOnlyList<string> EnumerateOtherDllsResilient(
            string rootDirectory,
            Func<string, bool> directoryExists,
            Func<string, IEnumerable<string>> getFilesInDirectory,
            Func<string, IEnumerable<string>> getSubdirectories)
        {
            var results = new List<string>();
            if (string.IsNullOrWhiteSpace(rootDirectory))
                return results;

            try
            {
                if (!directoryExists(rootDirectory))
                    return results;
            }
            catch
            {
                return results;
            }

            var queue = new Queue<string>();
            queue.Enqueue(rootDirectory);

            while (queue.Count > 0)
            {
                string current = queue.Dequeue();

                try
                {
                    foreach (string dll in getFilesInDirectory(current))
                    {
                        if (!string.IsNullOrWhiteSpace(dll)
                            && dll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                            && !OwnedPluginDllNames.Contains(Path.GetFileName(dll)))
                        {
                            results.Add(dll);
                        }
                    }
                }
                catch
                {
                    // Skip unreadable folder without aborting sibling folders
                }

                try
                {
                    foreach (string sub in getSubdirectories(current))
                    {
                        if (!string.IsNullOrWhiteSpace(sub))
                            queue.Enqueue(sub);
                    }
                }
                catch
                {
                    // Skip unreadable subfolder listing without aborting sibling folders
                }
            }

            return results;
        }

        private static bool IsUnselectedCompanionEntry(string relativePath, HashSet<string> selectedCompanionIds)
        {
            string fileName = Path.GetFileName(relativePath);
            if (string.IsNullOrEmpty(fileName))
                return false;

            foreach (CompanionModDescriptor comp in CompanionMods)
            {
                if (fileName.Equals(comp.DllFileName, StringComparison.OrdinalIgnoreCase))
                    return !selectedCompanionIds.Contains(comp.Id);
            }
            return false;
        }

        private static void CollectOtherDlls(string directory, List<string> target)
        {
            IReadOnlyList<string> found = EnumerateOtherDllsResilient(
                directory,
                Directory.Exists,
                dir => Directory.GetFiles(dir, "*.dll", SearchOption.TopDirectoryOnly),
                dir => Directory.GetDirectories(dir, "*", SearchOption.TopDirectoryOnly));
            target.AddRange(found);
        }

        private static string TryReadModVersion(string modDllPath)
        {
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(modDllPath);
                string ver = info.FileVersion;
                if (string.IsNullOrWhiteSpace(ver))
                    ver = info.ProductVersion;

                if (!string.IsNullOrWhiteSpace(ver))
                    return NormalizeVersionString(ver);
            }
            catch { }

            return BundledModVersion;
        }

        private static bool IsBepInExChangelog(string filePath)
        {
            try
            {
                if (!File.Exists(filePath))
                    return false;

                string text = File.ReadAllText(filePath);
                if (string.IsNullOrWhiteSpace(text))
                    return false;

                string trimmed = text.TrimStart();
                if (trimmed.StartsWith("BepInEx", StringComparison.OrdinalIgnoreCase))
                    return true;

                // Official BepInEx v5 git release changelog format:
                // "<N> commits since v5.x.y...\n\nChangelog (excluding merges):\n* (...) ... BepInEx / UnityDoorstop / HarmonyX ..."
                if (trimmed.IndexOf("Changelog (excluding merges):", StringComparison.OrdinalIgnoreCase) >= 0
                    && (trimmed.IndexOf("BepInEx", StringComparison.OrdinalIgnoreCase) >= 0
                        || trimmed.IndexOf("UnityDoorstop", StringComparison.OrdinalIgnoreCase) >= 0
                        || trimmed.IndexOf("HarmonyX", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static void DeleteFileIfExists(string path)
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }

        private static void DeleteDirectoryIfExists(string path, bool recursive)
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive);
        }

        private static void DeleteDirectoryIfEmpty(string path)
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path, recursive: false);
        }

        private static Stream OpenEmbeddedPayloadStream()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPayloadResourceName);
        }

        private static bool DefaultIsGameRunning(string gameRoot)
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("Regiments");
                try
                {
                    return procs.Length > 0;
                }
                finally
                {
                    foreach (Process p in procs)
                        p.Dispose();
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
