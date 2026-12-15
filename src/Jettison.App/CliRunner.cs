using System.Reflection;
using Jettison.Core;

namespace Jettison.App;

public static class CliRunner
{
    public static bool IsCliInvocation(string[] args)
        => CliCommandParser.IsCliInvocation(args);

    public static int Run(string[] args)
        => CliDispatcher.Run(args, Assembly.GetExecutingAssembly());
}
