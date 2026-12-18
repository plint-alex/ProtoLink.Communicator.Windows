using System.Windows;

namespace LocalFolderTreeSpike;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        var args = e.Args is { Length: > 0 } ? e.Args : Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (SpikeCli.TryRun(args, out var exitCode))
        {
            Shutdown(exitCode);
            return;
        }

        base.OnStartup(e);
        new MainWindow().Show();
    }
}
