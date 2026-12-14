using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace RHI.Linux.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is not ([] or ["--steam-root", _]))
        {
            Console.Error.WriteLine("Usage: RHI.Linux.Desktop [--steam-root <path>]");
            return 2;
        }
        return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(desktop.Args is ["--steam-root", var root] ? root : null);
        base.OnFrameworkInitializationCompleted();
    }
}
