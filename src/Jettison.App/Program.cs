using System.Runtime.InteropServices;

namespace Jettison.App;

public static class Program
{
    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && CliRunner.IsCliInvocation(args))
        {
            if (!Console.IsOutputRedirected)
                AttachConsole(ATTACH_PARENT_PROCESS);
            return CliRunner.Run(args);
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
