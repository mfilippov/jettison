using System.Runtime.InteropServices;
using Jettison.Core;

namespace Jettison.App;

public static class Program
{
    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    public static int Main(string[] args)
    {
        // Recovery never enters the normal WPF startup path or applies a profile.
        if (args is ["--edge-recover"])
        {
            try { EdgeRemoval.Restore(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 2; }
        }
        if (args.Length > 0 && CliRunner.IsCliInvocation(args))
        {
            if (!Console.IsOutputRedirected)
                AttachConsole(ATTACH_PARENT_PROCESS);
            return CliRunner.Run(args);
        }

        var app = new App();
        app.InitializeComponent();
        if (args is ["--edge"] or ["--edge", "--ui-lang", "ru"] or ["--edge", "--ui-lang", "en"])
        {
            if (args.Length == 3) AppStrings.Current.SetLanguage(args[2]);
            app.StartupUri = new Uri("EdgeWindow.xaml", UriKind.Relative);
        }
        return app.Run();
    }
}
