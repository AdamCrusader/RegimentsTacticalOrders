using System;
using System.Collections.Generic;
using System.IO;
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
    }
}
