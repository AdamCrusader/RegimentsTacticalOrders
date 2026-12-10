using System;
using System.Collections.Generic;
using System.IO;

namespace RegimentsTacticalOrders.Installer
{
    public enum CliAction
    {
        LaunchGui = 0,
        Status = 1,
        Install = 2,
        Uninstall = 3,
        Help = 4
    }

    public sealed class ParsedArgs
    {
        public CliAction Action { get; set; } = CliAction.LaunchGui;
        public string TargetDir { get; set; }
        public bool RemoveConfig { get; set; }
    }

    public static class CliRunner
    {
        public static ParsedArgs ParseArgs(string[] args)
        {
            var result = new ParsedArgs();
            if (args == null || args.Length == 0)
                return result;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i]?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(arg))
                    continue;

                if (arg.Equals("--install", StringComparison.OrdinalIgnoreCase) || arg.Equals("-i", StringComparison.OrdinalIgnoreCase))
                {
                    result.Action = CliAction.Install;
                }
                else if (arg.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) || arg.Equals("-u", StringComparison.OrdinalIgnoreCase))
                {
                    result.Action = CliAction.Uninstall;
                }
                else if (arg.Equals("--status", StringComparison.OrdinalIgnoreCase) || arg.Equals("-s", StringComparison.OrdinalIgnoreCase))
                {
                    result.Action = CliAction.Status;
                }
                else if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase) || arg.Equals("-h", StringComparison.OrdinalIgnoreCase) || arg.Equals("/?", StringComparison.OrdinalIgnoreCase))
                {
                    result.Action = CliAction.Help;
                }
                else if (arg.Equals("--remove-config", StringComparison.OrdinalIgnoreCase))
                {
                    result.RemoveConfig = true;
                }
                else if (arg.Equals("--dir", StringComparison.OrdinalIgnoreCase) || arg.Equals("-d", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                        result.TargetDir = args[++i];
                }
                else if (arg.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                {
                    result.TargetDir = arg.Substring("--dir=".Length).Trim('"');
                }
            }

            return result;
        }

        public static string FormatElevatedArguments(
            string targetDir,
            CliAction pendingAction = CliAction.LaunchGui,
            bool removeConfig = false)
        {
            var parts = new List<string>();

            switch (pendingAction)
            {
                case CliAction.Install:
                    parts.Add("--install");
                    break;
                case CliAction.Uninstall:
                    parts.Add("--uninstall");
                    break;
                case CliAction.Status:
                    parts.Add("--status");
                    break;
            }

            if (removeConfig)
                parts.Add("--remove-config");

            if (!string.IsNullOrWhiteSpace(targetDir))
            {
                string clean = targetDir.Trim().Trim('"').TrimEnd('\\', '/');
                if (clean.Length == 2 && clean[1] == ':')
                    clean += "\\\\"; // Escape root drive backslash before closing quote (e.g. "C:\\")
                else
                    clean = clean.Replace("\"", "");

                parts.Add($"--dir \"{clean}\"");
            }

            return string.Join(" ", parts);
        }

        public static int ExecuteHeadless(
            ParsedArgs parsed,
            ModInstallerService service,
            TextWriter stdout,
            TextWriter stderr)
        {
            if (parsed == null)
                throw new ArgumentNullException(nameof(parsed));
            if (service == null)
                throw new ArgumentNullException(nameof(service));

            stdout = stdout ?? Console.Out;
            stderr = stderr ?? Console.Error;

            if (parsed.Action == CliAction.Help)
            {
                stdout.WriteLine("Regiments Tactical Orders Setup (v" + ModInstallerService.BundledModVersion + ")");
                stdout.WriteLine("Usage:");
                stdout.WriteLine("  RegimentsTacticalOrders_Setup.exe                          Launch GUI installer");
                stdout.WriteLine("  RegimentsTacticalOrders_Setup.exe --status [--dir <path>]  Inspect install status");
                stdout.WriteLine("  RegimentsTacticalOrders_Setup.exe --install [--dir <path>] Install or update mod");
                stdout.WriteLine("  RegimentsTacticalOrders_Setup.exe --uninstall [--remove-config] [--dir <path>]");
                return 0;
            }

            GameLocationResult location = GameLocator.AutoDetect(parsed.TargetDir);
            if (!location.IsValid)
            {
                stderr.WriteLine("ERROR: " + location.ValidationMessage);
                return 2;
            }

            if (parsed.Action == CliAction.Status)
            {
                InstallState state = service.InspectInstallState(location.RootPath);
                stdout.WriteLine($"GameDir: {location.RootPath}");
                stdout.WriteLine($"BepInExInstalled: {state.HasBepInEx}");
                stdout.WriteLine($"ModInstalled: {state.HasMod}");
                stdout.WriteLine($"ModVersion: {state.InstalledModVersion ?? "none"}");
                stdout.WriteLine($"OtherPlugins: {state.OtherPluginFiles.Count}");
                return 0;
            }

            OperationResult op = parsed.Action == CliAction.Install
                ? service.InstallOrUpdate(location.RootPath)
                : service.Uninstall(location.RootPath, removeModConfig: parsed.RemoveConfig);

            if (op.Success)
            {
                stdout.WriteLine("OK: " + op.Message);
                return 0;
            }

            stderr.WriteLine("ERROR: " + op.Message);
            if (op.GameIsRunning)
                return 3;
            if (op.RequiresElevation)
                return 4;
            return 1;
        }
    }
}
