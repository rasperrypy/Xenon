using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Xenon.Core.Cli;
using Xenon.GameScanner;

namespace Xenon.Editor;

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--headless", StringComparison.OrdinalIgnoreCase))
        {
            // The editor is a GUI executable. When started from a terminal for headless work, attach to its console.
            try { AttachConsole(-1); } catch { /* not on Windows or no parent console */ }
            try { Console.OutputEncoding = Encoding.UTF8; } catch { /* redirected or unavailable */ }
            return XenonCli.RunAsync(args.Skip(1).ToArray(), new RealGameScanner(), Console.Out, Console.Error).GetAwaiter().GetResult();
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
