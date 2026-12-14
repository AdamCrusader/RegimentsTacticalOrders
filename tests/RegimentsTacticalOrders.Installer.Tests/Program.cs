using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using RegimentsTacticalOrders.Installer;

namespace RegimentsTacticalOrders.Installer.Tests
{
    internal sealed class AssertionFailedException : Exception
    {
        public AssertionFailedException(string message) : base(message) { }
    }

    internal static class Assert
    {
        public static void True(bool condition, string message = "Expected condition to be true.")
        {
            if (!condition)
                throw new AssertionFailedException(message);
        }

        public static void False(bool condition, string message = "Expected condition to be false.")
        {
            if (condition)
                throw new AssertionFailedException(message);
        }

        public static void Equal<T>(T expected, T actual, string message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                string detail = $"Expected <{expected}>, actual <{actual}>.";
                throw new AssertionFailedException(string.IsNullOrEmpty(message) ? detail : $"{message} {detail}");
            }
        }

        public static void Contains(string expectedSubstring, string actual, string message = null)
        {
            if (actual == null || actual.IndexOf(expectedSubstring, StringComparison.OrdinalIgnoreCase) < 0)
            {
                string detail = $"Expected string containing '{expectedSubstring}', actual '{actual}'.";
                throw new AssertionFailedException(string.IsNullOrEmpty(message) ? detail : $"{message} {detail}");
            }
        }

        public static TException Throws<TException>(Action action, string message = null) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException ex)
            {
                return ex;
            }
            catch (Exception ex)
            {
                throw new AssertionFailedException(
                    $"{message} Expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}".Trim());
            }

            throw new AssertionFailedException(
                $"{message} Expected {typeof(TException).Name} to be thrown, but no exception was thrown.".Trim());
        }
    }

    internal sealed class TempDirectory : IDisposable
    {
        public string Path { get; }

        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rto_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of temp directory
            }
        }
    }

    internal static class Program
    {
        private static int Main()
        {
            var tests = new List<(string Name, Action Body)>
            {
                ("Test_HarnessSmoke_PassesAndCatchesFailures", Test_HarnessSmoke_PassesAndCatchesFailures),
                ("Test_ParseSteamLibraries_HandlesEscapedPathsMissingDrivesAndCustomAcfInstallDir", Test_ParseSteamLibraries_HandlesEscapedPathsMissingDrivesAndCustomAcfInstallDir),
                ("Test_NormalizeAndValidate_SnapsNestedPathsAndRejectsOtherUnityGames", Test_NormalizeAndValidate_SnapsNestedPathsAndRejectsOtherUnityGames),
                ("Test_InstallAndFullUninstall_CleanVanillaRoundTrip", Test_InstallAndFullUninstall_CleanVanillaRoundTrip),
                ("Test_InstallAndUninstall_PreservesUserConfigsAndNonBepInExChangelog", Test_InstallAndUninstall_PreservesUserConfigsAndNonBepInExChangelog),
                ("Test_Uninstall_KeepsBepInExWhenNestedThirdPartyPluginOrPatcherExists", Test_Uninstall_KeepsBepInExWhenNestedThirdPartyPluginOrPatcherExists),
                ("Test_InstallAndUninstall_RefusesWhenGameIsRunning", Test_InstallAndUninstall_RefusesWhenGameIsRunning),
                ("Test_CliArgs_FormatsQuotedPathsWithTrailingBackslashAndDistinguishesGuiDirPreloadFromHeadless", Test_CliArgs_FormatsQuotedPathsWithTrailingBackslashAndDistinguishesGuiDirPreloadFromHeadless),
                ("Test_InstallAndFullUninstall_RemovesRealBepInExGitChangelogFormat", Test_InstallAndFullUninstall_RemovesRealBepInExGitChangelogFormat),
                ("Test_InstallOrUpdate_OverwritesReadOnlyExistingPluginDll", Test_InstallOrUpdate_OverwritesReadOnlyExistingPluginDll),
                ("Test_InstallerForm_PreservesAutoDetectedSourceLabel", Test_InstallerForm_PreservesAutoDetectedSourceLabel),
                ("Test_SelectValidGogInstallDir_SkipsStaleGogKeyAndFindsValidSecondEntry", Test_SelectValidGogInstallDir_SkipsStaleGogKeyAndFindsValidSecondEntry),
                ("Test_CollectOtherDlls_ContinuesSafelyWhenSubfolderEnumerationFails", Test_CollectOtherDlls_ContinuesSafelyWhenSubfolderEnumerationFails),
                ("Test_InstallOrUpdate_VerifiesExtractedFileByteSizesAndDetectsMismatch", Test_InstallOrUpdate_VerifiesExtractedFileByteSizesAndDetectsMismatch),
                ("Test_BundledModVersion_ReadsFromAssemblyMetadataSingleSource", Test_BundledModVersion_ReadsFromAssemblyMetadataSingleSource),
                ("Test_InstallerForm_LabelsDisableMnemonicsSoAmpersandsRenderCleanly", Test_InstallerForm_LabelsDisableMnemonicsSoAmpersandsRenderCleanly),
                ("Test_MultiMod_SelectiveInstallToggleOffAndCleanVanillaUninstall", Test_MultiMod_SelectiveInstallToggleOffAndCleanVanillaUninstall),
            };

            int passed = 0;
            int failed = 0;

            foreach (var (name, body) in tests)
            {
                try
                {
                    body();
                    Console.WriteLine($"[PASS] {name}");
                    passed++;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
                    failed++;
                }
            }

            Console.WriteLine($"Summary: {passed}/{tests.Count} passed, {failed} failed.");
            return failed == 0 ? 0 : 1;
        }

        internal static string CreateFakeRegimentsRoot(string baseDir, string folderName = "Regiments")
        {
            string root = Path.Combine(baseDir, folderName);
            string managed = Path.Combine(root, "Regiments_Data", "Managed");
            Directory.CreateDirectory(managed);
            File.WriteAllText(Path.Combine(root, "Regiments.exe"), "MZ-FAKE-EXE");
            File.WriteAllText(Path.Combine(managed, "MainAssembly.dll"), "MZ-FAKE-MAINASSEMBLY");
            return root;
        }

        private static void Test_HarnessSmoke_PassesAndCatchesFailures()
        {
            Assert.True(true);
            Assert.Equal(4, 2 + 2);
            Assert.Throws<AssertionFailedException>(() => Assert.True(false));
        }

        private static void Test_ParseSteamLibraries_HandlesEscapedPathsMissingDrivesAndCustomAcfInstallDir()
        {
            using (var tmp = new TempDirectory())
            {
                string lib1 = Path.Combine(tmp.Path, "SteamPrimary");
                Directory.CreateDirectory(Path.Combine(lib1, "steamapps", "common"));

                string lib2 = Path.Combine(tmp.Path, "SteamSecondary");
                string steamApps2 = Path.Combine(lib2, "steamapps");
                string common2 = Path.Combine(steamApps2, "common");
                Directory.CreateDirectory(common2);

                string expectedGameDir = CreateFakeRegimentsRoot(common2, "Regiments Custom");
                File.WriteAllText(
                    Path.Combine(steamApps2, "appmanifest_1109680.acf"),
                    "\"AppState\"\n{\n\t\"appid\"\t\t\"1109680\"\n\t\"name\"\t\t\"Regiments\"\n\t\"installdir\"\t\t\"Regiments Custom\"\n}\n");

                string escapedLib1 = lib1.Replace("\\", "\\\\");
                string escapedLib2 = lib2.Replace("\\", "\\\\");
                string vdf = "\"libraryfolders\"\n{\n" +
                             "\t\"0\"\n\t{\n\t\t\"path\"\t\t\"Z:\\\\NonExistentUnmountedDrive\\\\SteamLibrary\"\n\t}\n" +
                             "\t\"1\"\n\t{\n\t\t\"path\"\t\t\"" + escapedLib1 + "\"\n\t}\n" +
                             "\t\"2\"\n\t{\n\t\t\"path\"\t\t\"" + escapedLib2 + "\"\n\t}\n" +
                             "}\n";

                IReadOnlyList<string> parsedLibs = GameLocator.ParseSteamLibraryPaths(vdf);
                Assert.Equal(3, parsedLibs.Count);
                Assert.Equal(@"Z:\NonExistentUnmountedDrive\SteamLibrary", parsedLibs[0]);
                Assert.Equal(lib1, parsedLibs[1]);
                Assert.Equal(lib2, parsedLibs[2]);

                string acfDir = GameLocator.ParseAcfInstallDir(File.ReadAllText(Path.Combine(steamApps2, "appmanifest_1109680.acf")));
                Assert.Equal("Regiments Custom", acfDir);

                string resolved = GameLocator.ResolveFromSteamLibraries(parsedLibs);
                Assert.Equal(Path.GetFullPath(expectedGameDir), Path.GetFullPath(resolved));
            }
        }

        private static void Test_NormalizeAndValidate_SnapsNestedPathsAndRejectsOtherUnityGames()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path, "Regiments");
                string pluginsSubdir = Path.Combine(gameRoot, "BepInEx", "plugins");
                Directory.CreateDirectory(pluginsSubdir);

                // Selecting Regiments.exe directly
                var fromExe = GameLocator.ValidateGameRoot("\"" + Path.Combine(gameRoot, "Regiments.exe") + "\"");
                Assert.True(fromExe.IsValid, "Selecting Regiments.exe should snap to valid game root.");
                Assert.Equal(Path.GetFullPath(gameRoot), Path.GetFullPath(fromExe.RootPath));

                // Selecting Regiments_Data\Managed (2 levels deep)
                var fromManaged = GameLocator.ValidateGameRoot(Path.Combine(gameRoot, "Regiments_Data", "Managed"));
                Assert.True(fromManaged.IsValid, "Selecting Regiments_Data\\Managed should snap up to game root.");
                Assert.Equal(Path.GetFullPath(gameRoot), Path.GetFullPath(fromManaged.RootPath));

                // Selecting BepInEx\plugins (2 levels deep)
                var fromPlugins = GameLocator.ValidateGameRoot(pluginsSubdir);
                Assert.True(fromPlugins.IsValid, "Selecting BepInEx\\plugins should snap up to game root.");
                Assert.Equal(Path.GetFullPath(gameRoot), Path.GetFullPath(fromPlugins.RootPath));

                // Selecting a different Unity game folder
                string otherUnity = Path.Combine(tmp.Path, "OtherUnityGame");
                Directory.CreateDirectory(Path.Combine(otherUnity, "OtherGame_Data", "Managed"));
                File.WriteAllText(Path.Combine(otherUnity, "OtherGame.exe"), "MZ");
                File.WriteAllText(Path.Combine(otherUnity, "OtherGame_Data", "Managed", "Assembly-CSharp.dll"), "MZ");

                var invalidOther = GameLocator.ValidateGameRoot(otherUnity);
                Assert.False(invalidOther.IsValid);
                Assert.Contains("Regiments.exe", invalidOther.ValidationMessage);

                // Folder with Regiments.exe alone (e.g. wrong folder where user copied only the exe)
                string incomplete = Path.Combine(tmp.Path, "IncompleteRegiments");
                Directory.CreateDirectory(incomplete);
                File.WriteAllText(Path.Combine(incomplete, "Regiments.exe"), "MZ");

                var invalidIncomplete = GameLocator.ValidateGameRoot(incomplete);
                Assert.False(invalidIncomplete.IsValid);
                Assert.Contains("MainAssembly.dll", invalidIncomplete.ValidationMessage);
            }
        }

        internal static byte[] BuildSyntheticPayloadZipBytes(string changelogContent = null)
        {
            string actualChangelog = changelogContent ??
                "10 commits since v5.4.23.5\r\n\r\nChangelog (excluding merges):\r\n* (a37e8a3) [Arrowmaster] Upgrade UnityDoorstop to version 4.6.0 (#1419)\r\n* (d700bda) [Arrowmaster] Fix building from BepInEx:master GH workflows (#1398)\r\n";
            using (var ms = new MemoryStream())
            {
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    AddTextEntry(archive, ".doorstop_version", "4.4.0");
                    AddTextEntry(archive, "doorstop_config.ini", "[General]\nenabled=true\ntarget_assembly=BepInEx\\core\\BepInEx.Preloader.dll\n");
                    AddTextEntry(archive, "winhttp.dll", "MZ-FAKE-WINHTTP");
                    AddTextEntry(archive, "changelog.txt", actualChangelog);
                    AddTextEntry(archive, "BepInEx/core/BepInEx.dll", "MZ-FAKE-BEPINEX-CORE");
                    AddTextEntry(archive, "BepInEx/core/0Harmony.dll", "MZ-FAKE-HARMONY");
                    AddTextEntry(archive, "BepInEx/plugins/RegimentsTacticalOrders.dll", "MZ-FAKE-RTO-DLL");
                    AddTextEntry(archive, "BepInEx/plugins/RegimentsTacticalOrders.THIRD_PARTY_LICENSES.txt", "LGPL-2.1 BepInEx Notice");
                }
                return ms.ToArray();
            }
        }

        private static void AddTextEntry(ZipArchive archive, string entryName, string content)
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            using (Stream s = entry.Open())
            {
                s.Write(bytes, 0, bytes.Length);
            }
        }

        private static ModInstallerService CreateTestService(bool gameRunning = false)
        {
            byte[] payload = BuildSyntheticPayloadZipBytes();
            return new ModInstallerService(
                payloadStreamFactory: () => new MemoryStream(payload, writable: false),
                isGameRunningCheck: _ => gameRunning);
        }

        private static void Test_InstallAndFullUninstall_CleanVanillaRoundTrip()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                ModInstallerService svc = CreateTestService();

                InstallState before = svc.InspectInstallState(gameRoot);
                Assert.True(before.IsValidGameDir);
                Assert.False(before.HasBepInEx);
                Assert.False(before.HasMod);

                OperationResult installRes = svc.InstallOrUpdate(gameRoot);
                Assert.True(installRes.Success, installRes.Message);

                InstallState installed = svc.InspectInstallState(gameRoot);
                Assert.True(installed.HasBepInEx);
                Assert.True(installed.HasMod);
                Assert.Equal(0, installed.OtherPluginFiles.Count);
                Assert.True(File.Exists(Path.Combine(gameRoot, "winhttp.dll")));
                Assert.True(File.Exists(Path.Combine(gameRoot, "doorstop_config.ini")));
                Assert.True(File.Exists(Path.Combine(gameRoot, "BepInEx", "plugins", "RegimentsTacticalOrders.dll")));
                Assert.True(File.Exists(Path.Combine(gameRoot, "BepInEx", "plugins", "RegimentsTacticalOrders.THIRD_PARTY_LICENSES.txt")));

                // Simulate runtime BepInEx cache & log files generated during gameplay
                Directory.CreateDirectory(Path.Combine(gameRoot, "BepInEx", "cache"));
                File.WriteAllText(Path.Combine(gameRoot, "BepInEx", "cache", "chainloader.dat"), "cache");
                File.WriteAllText(Path.Combine(gameRoot, "BepInEx", "LogOutput.log"), "log");

                OperationResult uninstallRes = svc.Uninstall(gameRoot, removeModConfig: false);
                Assert.True(uninstallRes.Success, uninstallRes.Message);

                Assert.False(File.Exists(Path.Combine(gameRoot, "winhttp.dll")));
                Assert.False(File.Exists(Path.Combine(gameRoot, "doorstop_config.ini")));
                Assert.False(File.Exists(Path.Combine(gameRoot, ".doorstop_version")));
                Assert.False(File.Exists(Path.Combine(gameRoot, "changelog.txt")));
                Assert.False(Directory.Exists(Path.Combine(gameRoot, "BepInEx")));

                // Vanilla game files remain intact
                Assert.True(File.Exists(Path.Combine(gameRoot, "Regiments.exe")));
                Assert.True(File.Exists(Path.Combine(gameRoot, "Regiments_Data", "Managed", "MainAssembly.dll")));
            }
        }

        private static void Test_InstallAndUninstall_PreservesUserConfigsAndNonBepInExChangelog()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                string configDir = Path.Combine(gameRoot, "BepInEx", "config");
                Directory.CreateDirectory(configDir);

                string bepCfgPath = Path.Combine(configDir, "BepInEx.cfg");
                string modCfgPath = Path.Combine(configDir, "com.regiments.tacticalorders.cfg");
                string gameChangelogPath = Path.Combine(gameRoot, "changelog.txt");

                File.WriteAllText(bepCfgPath, "custom_console = true");
                File.WriteAllText(modCfgPath, "VisionOverlayCycleKey = H");
                File.WriteAllText(gameChangelogPath, "Regiments Patch 1.1.8 Notes");

                ModInstallerService svc = CreateTestService();
                OperationResult installRes = svc.InstallOrUpdate(gameRoot);
                Assert.True(installRes.Success, installRes.Message);

                Assert.Equal("custom_console = true", File.ReadAllText(bepCfgPath));
                Assert.Equal("VisionOverlayCycleKey = H", File.ReadAllText(modCfgPath));
                Assert.Equal("Regiments Patch 1.1.8 Notes", File.ReadAllText(gameChangelogPath));

                InstallState state = svc.InspectInstallState(gameRoot);
                Assert.True(state.HasModConfig);

                // Uninstall with removeModConfig: false -> keeps mod config & non-BepInEx changelog
                OperationResult uninstallKeepCfg = svc.Uninstall(gameRoot, removeModConfig: false);
                Assert.True(uninstallKeepCfg.Success, uninstallKeepCfg.Message);
                Assert.True(File.Exists(modCfgPath), "Mod config should be preserved when removeModConfig is false.");
                Assert.Equal("Regiments Patch 1.1.8 Notes", File.ReadAllText(gameChangelogPath));

                // Reinstall then uninstall with removeModConfig: true -> removes mod config, still keeps non-BepInEx changelog
                Assert.True(svc.InstallOrUpdate(gameRoot).Success);
                OperationResult uninstallRemoveCfg = svc.Uninstall(gameRoot, removeModConfig: true);
                Assert.True(uninstallRemoveCfg.Success, uninstallRemoveCfg.Message);
                Assert.False(File.Exists(modCfgPath), "Mod config should be deleted when removeModConfig is true.");
                Assert.Equal("Regiments Patch 1.1.8 Notes", File.ReadAllText(gameChangelogPath));
            }
        }

        private static void Test_Uninstall_KeepsBepInExWhenNestedThirdPartyPluginOrPatcherExists()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                ModInstallerService svc = CreateTestService();
                Assert.True(svc.InstallOrUpdate(gameRoot).Success);

                string nestedOtherPlugin = Path.Combine(gameRoot, "BepInEx", "plugins", "CameraMod", "CameraMod.dll");
                string otherPatcher = Path.Combine(gameRoot, "BepInEx", "patchers", "SomePatcher.dll");
                Directory.CreateDirectory(Path.GetDirectoryName(nestedOtherPlugin));
                Directory.CreateDirectory(Path.GetDirectoryName(otherPatcher));
                File.WriteAllText(nestedOtherPlugin, "MZ-OTHER-PLUGIN");
                File.WriteAllText(otherPatcher, "MZ-OTHER-PATCHER");

                InstallState state = svc.InspectInstallState(gameRoot);
                Assert.Equal(2, state.OtherPluginFiles.Count);

                OperationResult uninstallRes = svc.Uninstall(gameRoot, removeModConfig: false);
                Assert.True(uninstallRes.Success, uninstallRes.Message);

                Assert.False(File.Exists(Path.Combine(gameRoot, "BepInEx", "plugins", "RegimentsTacticalOrders.dll")));
                Assert.False(File.Exists(Path.Combine(gameRoot, "BepInEx", "plugins", "RegimentsTacticalOrders.THIRD_PARTY_LICENSES.txt")));

                // Shared BepInEx & third-party mod/patcher remain untouched
                Assert.True(File.Exists(Path.Combine(gameRoot, "winhttp.dll")));
                Assert.True(File.Exists(Path.Combine(gameRoot, "doorstop_config.ini")));
                Assert.True(File.Exists(Path.Combine(gameRoot, "BepInEx", "core", "BepInEx.dll")));
                Assert.True(File.Exists(nestedOtherPlugin));
                Assert.True(File.Exists(otherPatcher));
            }
        }

        private static void Test_InstallAndUninstall_RefusesWhenGameIsRunning()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                ModInstallerService runningSvc = CreateTestService(gameRunning: true);

                OperationResult installRes = runningSvc.InstallOrUpdate(gameRoot);
                Assert.False(installRes.Success);
                Assert.True(installRes.GameIsRunning);
                Assert.False(File.Exists(Path.Combine(gameRoot, "winhttp.dll")));

                // Install while closed, then verify uninstall refuses while running
                ModInstallerService closedSvc = CreateTestService(gameRunning: false);
                Assert.True(closedSvc.InstallOrUpdate(gameRoot).Success);

                OperationResult uninstallRes = runningSvc.Uninstall(gameRoot);
                Assert.False(uninstallRes.Success);
                Assert.True(uninstallRes.GameIsRunning);
                Assert.True(File.Exists(Path.Combine(gameRoot, "BepInEx", "plugins", "RegimentsTacticalOrders.dll")));
            }
        }

        [DllImport("shell32.dll", SetLastError = true)]
        private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string lpCmdLine, out int pNumArgs);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        private static string[] SplitWindowsCommandLineArgs(string argsOnly)
        {
            string fullCmd = "\"C:\\Setup.exe\" " + argsOnly;
            IntPtr ptr = CommandLineToArgvW(fullCmd, out int count);
            if (ptr == IntPtr.Zero)
                throw new InvalidOperationException("CommandLineToArgvW failed.");

            try
            {
                var result = new string[count - 1];
                for (int i = 1; i < count; i++)
                {
                    IntPtr argPtr = Marshal.ReadIntPtr(ptr, i * IntPtr.Size);
                    result[i - 1] = Marshal.PtrToStringUni(argPtr);
                }
                return result;
            }
            finally
            {
                LocalFree(ptr);
            }
        }

        private static void Test_CliArgs_FormatsQuotedPathsWithTrailingBackslashAndDistinguishesGuiDirPreloadFromHeadless()
        {
            string trickyPath = @"C:\Program Files (x86)\GOG Galaxy\Games\Regiments\";
            string formatted = CliRunner.FormatElevatedArguments(trickyPath);
            Assert.Equal("--dir \"C:\\Program Files (x86)\\GOG Galaxy\\Games\\Regiments\"", formatted);

            // Round-trip through real Win32 CommandLineToArgvW
            string[] win32Args = SplitWindowsCommandLineArgs(formatted);
            ParsedArgs preloadParsed = CliRunner.ParseArgs(win32Args);
            Assert.Equal(CliAction.LaunchGui, preloadParsed.Action);
            Assert.Equal(@"C:\Program Files (x86)\GOG Galaxy\Games\Regiments", preloadParsed.TargetDir);

            // Elevated pending install + remove-config round-trip
            string elevatedUninstall = CliRunner.FormatElevatedArguments(trickyPath, CliAction.Uninstall, removeConfig: true);
            ParsedArgs elevatedParsed = CliRunner.ParseArgs(SplitWindowsCommandLineArgs(elevatedUninstall));
            Assert.Equal(CliAction.Uninstall, elevatedParsed.Action);
            Assert.True(elevatedParsed.RemoveConfig);
            Assert.Equal(@"C:\Program Files (x86)\GOG Galaxy\Games\Regiments", elevatedParsed.TargetDir);

            // Headless install -> status -> uninstall round-trip + invalid dir exit code 2
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                ModInstallerService svc = CreateTestService();

                var outWriter = new StringWriter();
                var errWriter = new StringWriter();

                int badCode = CliRunner.ExecuteHeadless(
                    CliRunner.ParseArgs(new[] { "--install", "--dir", Path.Combine(tmp.Path, "NotAGame") }),
                    svc,
                    outWriter,
                    errWriter);
                Assert.Equal(2, badCode);

                int installCode = CliRunner.ExecuteHeadless(
                    CliRunner.ParseArgs(new[] { "--install", "--dir", gameRoot }),
                    svc,
                    outWriter,
                    errWriter);
                Assert.Equal(0, installCode);
                Assert.True(File.Exists(Path.Combine(gameRoot, "BepInEx", "plugins", "RegimentsTacticalOrders.dll")));

                string modCfg = Path.Combine(gameRoot, "BepInEx", "config", "com.regiments.tacticalorders.cfg");
                Directory.CreateDirectory(Path.GetDirectoryName(modCfg));
                File.WriteAllText(modCfg, "cfg=1");

                // Verify GUI form constructs cleanly without throwing
                using (var form = new InstallerForm(gameRoot, svc))
                {
                    Assert.Contains("Regiments Tactical Orders", form.Text);
                }

                int uninstallCode = CliRunner.ExecuteHeadless(
                    CliRunner.ParseArgs(new[] { "--uninstall", "--remove-config", "--dir", gameRoot }),
                    svc,
                    outWriter,
                    errWriter);
                Assert.Equal(0, uninstallCode);
                Assert.False(File.Exists(modCfg));
                Assert.False(Directory.Exists(Path.Combine(gameRoot, "BepInEx")));
            }
        }

        private static void Test_InstallAndFullUninstall_RemovesRealBepInExGitChangelogFormat()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                ModInstallerService svc = CreateTestService();

                Assert.True(svc.InstallOrUpdate(gameRoot).Success);
                Assert.True(File.Exists(Path.Combine(gameRoot, "changelog.txt")));

                OperationResult un = svc.Uninstall(gameRoot, removeModConfig: true);
                Assert.True(un.Success, un.Message);
                Assert.False(File.Exists(Path.Combine(gameRoot, "changelog.txt")), "Real BepInEx git changelog.txt must be deleted on clean uninstall.");
            }
        }

        private static void Test_InstallOrUpdate_OverwritesReadOnlyExistingPluginDll()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                string pluginDir = Path.Combine(gameRoot, "BepInEx", "plugins");
                Directory.CreateDirectory(pluginDir);

                string existingDll = Path.Combine(pluginDir, "RegimentsTacticalOrders.dll");
                string existingWinHttp = Path.Combine(gameRoot, "winhttp.dll");
                File.WriteAllText(existingDll, "OLD-READONLY-DLL");
                File.WriteAllText(existingWinHttp, "OLD-READONLY-WINHTTP");
                File.SetAttributes(existingDll, FileAttributes.ReadOnly);
                File.SetAttributes(existingWinHttp, FileAttributes.ReadOnly);

                try
                {
                    ModInstallerService svc = CreateTestService();
                    OperationResult res = svc.InstallOrUpdate(gameRoot);
                    Assert.True(res.Success, "Expected read-only files to be overwritten cleanly, got: " + res.Message);
                    Assert.False(res.RequiresElevation, "Read-only file attribute must not trigger false UAC elevation prompt.");
                    Assert.Equal("MZ-FAKE-RTO-DLL", File.ReadAllText(existingDll));
                }
                finally
                {
                    if (File.Exists(existingDll)) File.SetAttributes(existingDll, FileAttributes.Normal);
                    if (File.Exists(existingWinHttp)) File.SetAttributes(existingWinHttp, FileAttributes.Normal);
                }
            }
        }

        private static void Test_InstallerForm_PreservesAutoDetectedSourceLabel()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                ModInstallerService svc = CreateTestService();
                var steamDetected = GameLocator.ValidateGameRoot(gameRoot, DetectionSource.SteamLibrary);

                using (var form = new InstallerForm(initialLocation: steamDetected, service: svc))
                {
                    Assert.Contains("(Steam)", form.CurrentValidationText);
                }
            }
        }

        private static void Test_SelectValidGogInstallDir_SkipsStaleGogKeyAndFindsValidSecondEntry()
        {
            using (var tmp = new TempDirectory())
            {
                string staleDir = Path.Combine(tmp.Path, "UninstalledGogRegiments");
                Directory.CreateDirectory(staleDir); // leftover empty dir from uninstalled GOG copy

                string validGogRoot = CreateFakeRegimentsRoot(tmp.Path, "GogRegimentsActive");

                var entries = new[]
                {
                    (GameName: "SomeOtherGame", Exe: @"C:\GOG\Other\Other.exe", Path: @"C:\GOG\Other"),
                    (GameName: "Regiments", Exe: Path.Combine(staleDir, "Regiments.exe"), Path: staleDir),
                    (GameName: "Regiments", Exe: Path.Combine(validGogRoot, "Regiments.exe"), Path: "\"" + validGogRoot + "\"")
                };

                string selected = GameLocator.SelectValidGogInstallDir(entries);
                Assert.Equal(Path.GetFullPath(validGogRoot), Path.GetFullPath(selected));
            }
        }

        private static void Test_CollectOtherDlls_ContinuesSafelyWhenSubfolderEnumerationFails()
        {
            var found = ModInstallerService.EnumerateOtherDllsResilient(
                rootDirectory: @"C:\Fake\BepInEx\plugins",
                directoryExists: _ => true,
                getFilesInDirectory: dir =>
                {
                    if (dir.EndsWith("LockedSubfolder", StringComparison.OrdinalIgnoreCase))
                        throw new UnauthorizedAccessException("Simulated restricted ACL");
                    if (dir.EndsWith("GoodMod", StringComparison.OrdinalIgnoreCase))
                        return new[] { @"C:\Fake\BepInEx\plugins\GoodMod\GoodMod.dll" };
                    return new[] { @"C:\Fake\BepInEx\plugins\RegimentsTacticalOrders.dll" };
                },
                getSubdirectories: dir =>
                {
                    if (dir.EndsWith("plugins", StringComparison.OrdinalIgnoreCase))
                        return new[] { @"C:\Fake\BepInEx\plugins\LockedSubfolder", @"C:\Fake\BepInEx\plugins\GoodMod" };
                    if (dir.EndsWith("LockedSubfolder", StringComparison.OrdinalIgnoreCase))
                        throw new UnauthorizedAccessException("Simulated restricted ACL");
                    return Array.Empty<string>();
                });

            Assert.Equal(1, found.Count);
            Assert.Equal(@"C:\Fake\BepInEx\plugins\GoodMod\GoodMod.dll", found[0]);
        }

        private static void Test_InstallOrUpdate_VerifiesExtractedFileByteSizesAndDetectsMismatch()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                ModInstallerService svc = CreateTestService();
                OperationResult res = svc.InstallOrUpdate(gameRoot);
                Assert.True(res.Success, res.Message);

                string modDll = Path.Combine(gameRoot, "BepInEx", "plugins", "RegimentsTacticalOrders.dll");
                long actualLen = new FileInfo(modDll).Length;
                Assert.True(actualLen > 0);

                var validExpectations = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
                {
                    [modDll] = actualLen
                };
                Assert.Equal(null, ModInstallerService.VerifyExtractedFileSizes(validExpectations));

                // Simulate truncated file (wrong byte count)
                var mismatchExpectations = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
                {
                    [modDll] = actualLen + 128
                };
                string err = ModInstallerService.VerifyExtractedFileSizes(mismatchExpectations);
                Assert.Contains("size mismatch", err);
            }
        }

        private static void Test_BundledModVersion_ReadsFromAssemblyMetadataSingleSource()
        {
            string resolved = ModInstallerService.ResolveAssemblyModVersion(typeof(ModInstallerService).Assembly);
            string testAsmVersion = ModInstallerService.ResolveAssemblyModVersion(typeof(Program).Assembly);
            Assert.Equal(ModInstallerService.BundledModVersion, resolved);
            Assert.Equal(testAsmVersion, resolved);
            Assert.Equal("3.0.0", resolved);
        }

        private static void Test_InstallerForm_LabelsDisableMnemonicsSoAmpersandsRenderCleanly()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                ModInstallerService svc = CreateTestService();
                using (var form = new InstallerForm(gameRoot, svc))
                {
                    foreach (System.Windows.Forms.Control ctrl in EnumerateAllControls(form))
                    {
                        if (ctrl is System.Windows.Forms.Label lbl && lbl.Text.Contains("&"))
                            Assert.False(lbl.UseMnemonic, $"Label '{lbl.Text}' must set UseMnemonic=false so '&' is not swallowed.");
                        if (ctrl is System.Windows.Forms.CheckBox chk && chk.Text.Contains("&"))
                            Assert.False(chk.UseMnemonic, $"CheckBox '{chk.Text}' must set UseMnemonic=false so '&' is not swallowed.");
                    }
                }
            }
        }

        private static void Test_MultiMod_SelectiveInstallToggleOffAndCleanVanillaUninstall()
        {
            using (var tmp = new TempDirectory())
            {
                string gameRoot = CreateFakeRegimentsRoot(tmp.Path);
                byte[] multiPayload = CreateMultiModTestPayloadZipBytes();
                var svc = new ModInstallerService(
                    payloadStreamFactory: () => new MemoryStream(multiPayload),
                    isGameRunningCheck: _ => false);

                // 1. Selective install: core + blackbox + xodoctrine only
                OperationResult r1 = svc.InstallOrUpdate(gameRoot, new[] { "blackbox", "xodoctrine" });
                Assert.True(r1.Success, r1.Message);

                string pluginsDir = Path.Combine(gameRoot, "BepInEx", "plugins");
                Assert.True(File.Exists(Path.Combine(pluginsDir, "RegimentsTacticalOrders.dll")));
                Assert.True(File.Exists(Path.Combine(pluginsDir, "Regiments.BlackBoxTacView.dll")));
                Assert.True(File.Exists(Path.Combine(pluginsDir, "Regiments.XODoctrineAI.dll")));
                Assert.False(File.Exists(Path.Combine(pluginsDir, "Regiments.RedStormRadioNet.dll")));
                Assert.False(File.Exists(Path.Combine(pluginsDir, "Regiments.OperationalTheater.dll")));

                InstallState st1 = svc.InspectInstallState(gameRoot);
                Assert.Equal(2, st1.InstalledCompanionIds.Count);
                Assert.Equal(0, st1.OtherPluginFiles.Count, "Suite companion DLLs must not be misclassified as third-party plugins.");

                // 2. Toggle-off update: drop xodoctrine, add radionet
                OperationResult r2 = svc.InstallOrUpdate(gameRoot, new[] { "blackbox", "radionet" });
                Assert.True(r2.Success, r2.Message);
                Assert.True(File.Exists(Path.Combine(pluginsDir, "Regiments.BlackBoxTacView.dll")));
                Assert.True(File.Exists(Path.Combine(pluginsDir, "Regiments.RedStormRadioNet.dll")));
                Assert.False(File.Exists(Path.Combine(pluginsDir, "Regiments.XODoctrineAI.dll")));

                // 3. Full suite uninstall removes all suite DLLs + BepInEx cleanly
                OperationResult r3 = svc.Uninstall(gameRoot, removeModConfig: true, removeUnusedBepInEx: true);
                Assert.True(r3.Success, r3.Message);
                Assert.False(Directory.Exists(Path.Combine(gameRoot, "BepInEx")));
                Assert.False(File.Exists(Path.Combine(gameRoot, "winhttp.dll")));
            }
        }

        private static byte[] CreateMultiModTestPayloadZipBytes()
        {
            using (var ms = new MemoryStream())
            {
                using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    AddZipEntry(z, "winhttp.dll", "FAKE-WINHTTP");
                    AddZipEntry(z, "doorstop_config.ini", "[General]\nenabled=true\n");
                    AddZipEntry(z, "BepInEx/core/BepInEx.dll", "FAKE-BEPINEX");
                    AddZipEntry(z, "BepInEx/plugins/RegimentsTacticalOrders.dll", "FAKE-CORE");
                    AddZipEntry(z, "BepInEx/plugins/Regiments.BlackBoxTacView.dll", "FAKE-BB");
                    AddZipEntry(z, "BepInEx/plugins/Regiments.RedStormRadioNet.dll", "FAKE-RN");
                    AddZipEntry(z, "BepInEx/plugins/Regiments.XODoctrineAI.dll", "FAKE-XO");
                    AddZipEntry(z, "BepInEx/plugins/Regiments.OperationalTheater.dll", "FAKE-OT");
                }
                return ms.ToArray();
            }
        }

        private static void AddZipEntry(ZipArchive z, string path, string content)
        {
            var e = z.CreateEntry(path);
            using (var sw = new StreamWriter(e.Open(), Encoding.UTF8))
                sw.Write(content);
        }

        private static IEnumerable<System.Windows.Forms.Control> EnumerateAllControls(System.Windows.Forms.Control parent)
        {
            foreach (System.Windows.Forms.Control child in parent.Controls)
            {
                yield return child;
                foreach (System.Windows.Forms.Control grand in EnumerateAllControls(child))
                    yield return grand;
            }
        }
    }
}
