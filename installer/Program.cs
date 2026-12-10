using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RegimentsTacticalOrders.Installer
{
    internal static class Program
    {
        private const int AttachParentProcess = -1;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            ParsedArgs parsed = CliRunner.ParseArgs(args);

            if (parsed.Action != CliAction.LaunchGui)
            {
                if (!Console.IsOutputRedirected && !Console.IsErrorRedirected)
                {
                    try { AttachConsole(AttachParentProcess); } catch { }
                }

                var service = new ModInstallerService();
                return CliRunner.ExecuteHeadless(parsed, service, Console.Out, Console.Error);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallerForm(parsed.TargetDir));
            return 0;
        }
    }
}
