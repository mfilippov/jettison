using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Jettison.Core;

namespace Jettison.App;

public static class CliRunner
{
    private static readonly HashSet<string> CliFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--scan", "--plan", "--apply", "--rollback", "--list-profiles", "--list-items", "--list-runs", "--version", "-v", "--help", "-h"
    };

    public static bool IsCliInvocation(string[] args)
        => args.Any(a => CliFlags.Contains(a));

    public static int Run(string[] args)
    {
        try
        {
            string? action = null;
            string? profile = null;
            var categories = new List<string>();
            var itemIds = new List<string>();
            string? stateDir = null;
            string? runId = null;
            string? jsonOut = null;
            bool force = false;
            bool dryRun = false;
            bool restartExplorer = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                switch (a.ToLowerInvariant())
                {
                    case "--help":
                    case "-h":
                        PrintUsage();
                        return 0;
                    case "--version":
                    case "-v":
                        var ver = Assembly.GetExecutingAssembly()
                            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
                            ?? "0.2.0";
                        int plusIdx = ver.IndexOf('+');
                        if (plusIdx > 0) ver = ver[..plusIdx];
                        Console.WriteLine($"Jettison {ver} ({RuntimeInformation.ProcessArchitecture})");
                        return 0;
                    case "--list-profiles": action = "list-profiles"; break;
                    case "--list-items": action = "list-items"; break;
                    case "--list-runs": action = "list-runs"; break;
                    case "--scan": action = "scan"; break;
                    case "--plan": action = "plan"; break;
                    case "--apply": action = "apply"; break;
                    case "--rollback": action = "rollback"; break;
                    case "--force": force = true; break;
                    case "--dry-run": dryRun = true; break;
                    case "--restart-explorer": restartExplorer = true; break;
                    case "--profile": profile = NextArg(args, ref i, a); break;
                    case "--category": categories.Add(NextArg(args, ref i, a)); break;
                    case "--item": itemIds.Add(NextArg(args, ref i, a)); break;
                    case "--state-dir": stateDir = NextArg(args, ref i, a); break;
                    case "--run-id": runId = NextArg(args, ref i, a); break;
                    case "--json-out": jsonOut = NextArg(args, ref i, a); break;
                    default:
                        Console.Error.WriteLine($"Unknown argument: {a}");
                        PrintUsage();
                        return 1;
                }
            }

            if (action is null)
            {
                PrintUsage();
                return 1;
            }

            var engine = new DebloatEngine(stateDir: stateDir);
            var catList = categories.Count > 0 ? categories : null;
            var idList = itemIds.Count > 0 ? itemIds : null;

            switch (action)
            {
                case "list-profiles":
                    Console.WriteLine("=== Jettison PROFILES ===");
                    foreach (var p in engine.Profiles.Profiles)
                    {
                        var count = engine.ResolveItems(p.Id).Count;
                        Console.WriteLine($"- {p.Id,-14} ({count,2} items): {p.Title}");
                    }
                    return 0;

                case "list-items":
                    var items = engine.ResolveItems(profile, catList, idList);
                    Console.WriteLine($"=== Jettison ITEMS ({items.Count}) ===");
                    foreach (var it in items)
                        Console.WriteLine($"- [{it.Category,-7}] {it.Id,-42} ({it.Scope}, {it.RollbackMethod})");
                    return 0;

                case "list-runs":
                    var runs = engine.ListRuns();
                    WriteJsonIfRequested(jsonOut, DebloatEngine.SerializeJson(runs));
                    Console.WriteLine($"=== Jettison RUNS ({runs.Count}) ===");
                    foreach (var r in runs)
                        Console.WriteLine($"- {r.RunId,-22} {r.Timestamp} | profile={r.Profile ?? "custom"} | changed={r.ChangedItems}/{r.TotalItems}");
                    return 0;

                case "scan":
                {
                    var report = engine.Scan(profile, catList, idList);
                    WriteJsonIfRequested(jsonOut, DebloatEngine.SerializeJson(report));
                    Console.WriteLine($"=== Jettison SCAN (Items={report.TotalItems}, Compliant={report.CompliantItems}, Pending={report.PendingItems}) ===");
                    Console.WriteLine($"OS: {report.OS.EditionId} ({report.OS.DisplayVersion}) | Arch: {report.OS.Architecture} | Build: {report.OS.BuildString} | User: {report.OS.User} (Elevated={report.OS.IsElevated})");
                    foreach (var r in report.Items)
                    {
                        var tag = r.Compliant ? "COMPLIANT" : "PENDING";
                        Console.WriteLine($"[{tag,-9}] [{r.Category,-7}] {r.Id} ({r.Kind}, scope={r.Scope})");
                        if (r.Operations is not null)
                        {
                            foreach (var o in r.Operations)
                            {
                                var cur = o.ValueExists ? $"{o.CurrentKind}={o.CurrentValue}" : o.KeyExists ? "<value absent>" : "<key+value absent>";
                                Console.WriteLine($"    {o.Path} : current={cur} -> target={o.DesiredKind}={o.DesiredValue}");
                            }
                        }
                        else if (r.TaskOperations is not null)
                        {
                            foreach (var t in r.TaskOperations)
                                Console.WriteLine($"    {t.FullPath} : current={t.CurrentState} -> target={t.DesiredState}");
                        }
                        else if (r.AppxState is not null)
                        {
                            var a = r.AppxState;
                            Console.WriteLine($"    Package={a.PackageName} | CurrentUser={a.CurrentUserInstalled} ({a.CurrentUserVersion}) | Provisioned={a.ProvisionedInstalled} ({a.ProvisionedVersion}) | AppDataExists={a.AppDataExists}");
                        }
                    }
                    return 0;
                }

                case "plan":
                {
                    var report = engine.Plan(profile, catList, idList);
                    WriteJsonIfRequested(jsonOut, DebloatEngine.SerializeJson(report));
                    Console.WriteLine($"=== Jettison PLAN (Items={report.TotalItems}, WillChange={report.WillChangeItems}) ===");
                    Console.WriteLine($"OS: {report.OS.EditionId} ({report.OS.DisplayVersion}) | Arch: {report.OS.Architecture} | Build: {report.OS.BuildString}");
                    foreach (var p in report.Items)
                    {
                        Console.WriteLine($"- [{p.Category,-7}] {p.Id}: {p.Title}");
                        Console.WriteLine($"    Scope: {p.Scope} | Eligible: {p.Eligible} | WillChange: {p.WillChange} | Reboot: {p.RebootRequirement} | Rollback: {p.RollbackMethod}");
                        foreach (var t in p.Targets)
                            Console.WriteLine($"    Target [{t.ObjectType}] {t.Target} => {t.Action}");
                    }
                    return 0;
                }

                case "apply":
                {
                    var report = engine.Apply(profile, catList, idList, runId, restartExplorer);
                    WriteJsonIfRequested(jsonOut, DebloatEngine.SerializeJson(report));
                    Console.WriteLine($"=== Jettison APPLY (RunId={report.RunId}, Snapshot={report.SnapshotAction}) ===");
                    foreach (var r in report.Items)
                        Console.WriteLine($"  [{r.Category,-7}] {r.Id,-42} => {r.Status}");
                    return 0;
                }

                case "rollback":
                {
                    var report = engine.Rollback(runId, force, dryRun, restartExplorer, idList, catList);
                    WriteJsonIfRequested(jsonOut, DebloatEngine.SerializeJson(report));
                    Console.WriteLine($"=== Jettison ROLLBACK (RunId={report.RunId}, DryRun={report.DryRun}, Force={report.Force}, Conflicts={report.ConflictCount}) ===");
                    foreach (var r in report.Items)
                    {
                        Console.WriteLine($"  [{r.Category,-7}] {r.Id,-42} => {r.Status}");
                        if (r.Operations is not null)
                        {
                            foreach (var o in r.Operations.Where(x => x.Status == "Conflict"))
                                Console.WriteLine($"    CONFLICT {o.FullPath}: expected {o.ExpectedKind}={o.ExpectedValue}, actual exists={o.ActualExists} {o.ActualKind}={o.ActualValue}");
                        }
                        else if (r.Status == "ReinstallRequired")
                        {
                            Console.WriteLine($"    Reinstall: {r.ReinstallCommand} | AppDataBefore={r.AppDataExistedBefore} AppDataNow={r.AppDataExistsNow}");
                        }
                    }
                    return report.ConflictCount > 0 ? 2 : 0;
                }
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            return 1;
        }
    }

    private static string NextArg(string[] args, ref int index, string flag)
    {
        if (index + 1 >= args.Length)
            throw new ArgumentException($"Missing value for {flag}.");
        return args[++index];
    }

    private static void WriteJsonIfRequested(string? path, string json)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, json);
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            Jettison — Reversible Windows 11 Debloat & Audit Tool
            Launch with no arguments to open the WPF Fluent GUI, or pass CLI flags:
              --version | -v | --help | -h
              --list-profiles | --list-items | --list-runs
              --scan [--profile <id>] [--category <cat>] [--item <id>] [--json-out <file>]
              --plan [--profile <id>] [--category <cat>] [--item <id>] [--json-out <file>]
              --apply [--profile <id>] [--run-id <id>] [--restart-explorer] [--json-out <file>]
              --rollback [--run-id <id>] [--dry-run] [--force] [--restart-explorer] [--json-out <file>]
            Exit codes: 0 = OK, 1 = Error, 2 = Rollback conflicts detected (re-run with --force to override).
            """);
    }
}
