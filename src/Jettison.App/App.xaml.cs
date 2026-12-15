using System.Windows;

namespace Jettison.App;

public partial class App : Application
{
    public static IReadOnlyList<string> StartupArgs { get; private set; } = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        StartupArgs = e.Args ?? [];
        base.OnStartup(e);
    }
}
