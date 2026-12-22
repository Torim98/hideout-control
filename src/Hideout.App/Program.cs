using System.Runtime.InteropServices;
using Avalonia;
using Hideout.App.ViewModels;

namespace Hideout.App;

internal static partial class Program
{
    [LibraryImport("kernel32.dll")] private static partial int AttachConsole(int process);

    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) CrashLog.Write(ex); };
        if (args.Length > 0)
        {
            if (OperatingSystem.IsWindows()) _ = AttachConsole(-1);
            return Cli.Run(args).GetAwaiter().GetResult();
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
