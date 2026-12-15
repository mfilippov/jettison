using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Jettison.Core;

namespace Jettison.App;

public static class CliRunner
{
    private static readonly HashSet<string> CliFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--scan", "--plan", "--apply", "--rollback",
        "--list-profiles", "--list-items", "--list-runs",
        "--list-startup", "--disable-startup", "--enable-startup",
        "--export-preset",
        "--version", "-v", "--help", "-h"
    };

    public static bool IsCliInvocation(string[] args)
        => args.Any(a => CliFlags.Contains(a));

    public static int Run(string[] args)
    {
        try
        {
            string? action = null;
            string? profile = null;
            string? presetPath = null;
            string? exportPresetPath = null;
            var categories = new List<string>();
            var itemIds = new List<string>();
            string? stateDir = null;
            string? runId = null;
            string? jsonOut = null;
            string? startupTarget = null;
            bool force = false;
            bool dryRun = false;
            bool restartExplorer = false;
            bool includeSystem = false;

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
                    case "--list-startup": action = "list-startup"; break;
                    case "--disable-startup": action = "disable-startup"; startupTarget = NextArg(args, ref i, a); break;
                    case "--enable-startup": action = "enable-startup"; startupTarget = NextArg(args, ref i, a); break;
                    case "--scan": action = "scan"; break;
                    case "--plan": action = "plan"; break;
                    case "--apply": action = "apply"; break;
                    case "--rollback": action = "rollback"; break;
                    case "--force": force = true; break;
                    case "--dry-run": dryRun = true; break;
                    case "--restart-explorer": restartExplorer = true; break;
                    case "--include-system": includeSystem = true; break;
                    case "--profile": profile = NextArg(args, ref i, a); break;
                    case "--preset": presetPath = NextArg(args, ref i, a); break;
                    case "--export-preset": action = "export-preset"; exportPresetPath = NextArg(args, ref i, a); break;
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

            if (includeSystem && action is not ("scan" or "plan" or "apply" or "rollback"))
                throw new ArgumentException("--include-system requires --scan, --plan, --apply or --rollback.");
            var engine = new DebloatEngine(stateDir: stateDir) { IncludeSystemTasks = includeSystem };
            if (!string.IsNullOrWhiteSpace(presetPath))
            {
                var (presetDoc, validIds, unknownIds) = engine.LoadPreset(presetPath);
                if (unknownIds.Count > 0)
                    Console.Error.WriteLine($"WARNING: Preset '{presetDoc.Name}' contains {unknownIds.Count} unknown item ID(s): {string.Join(", ", unknownIds)}");
                if (validIds.Count == 0)
                    throw new InvalidOperationException($"Preset '{presetPath}' matched 0 known catalog items.");
                foreach (var vid in validIds)
                    itemIds.Add(vid);
            }

            var catList = categories.Count > 0 ? categories : null;
            var idList = itemIds.Count > 0 ? itemIds : null;

            switch (action)
            {
                case "export-preset":
                {
                    var resolved = engine.ResolveItems(profile, catList, idList);
                    var presetName = profile ?? Path.GetFileNameWithoutExtension(exportPresetPath!);
                    var saved = engine.SavePreset(exportPresetPath!, presetName, resolved.Select(i => i.Id).ToList(), $"Exported from Jettison ({resolved.Count} items)");
                    Console.WriteLine($"Exported preset '{saved.Name}' ({saved.ItemIds.Count} items) to {exportPresetPath}");
                    return 0;
                }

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

                case "list-startup":
                {
                    var startups = StartupAppsEngine.ListAll();
                    WriteJsonIfRequested(jsonOut, DebloatEngine.SerializeJson(startups));
                    int enabledCnt = startups.Count(s => s.Enabled);
                    Console.WriteLine($"=== Jettison STARTUP APPS (Total={startups.Count}, Enabled={enabledCnt}, Disabled={startups.Count - enabledCnt}) ===");
                    foreach (var s in startups)
                    {
                        var st = s.Enabled ? "ENABLED" : "DISABLED";
                        Console.WriteLine($"[{st,-8}] [{s.Location,-13}] {s.Name} -> {s.Command}");
                    }
                    return 0;
                }

                case "disable-startup":
                case "enable-startup":
                {
                    bool wantEnable = action == "enable-startup";
                    var startups = StartupAppsEngine.ListAll();
                    var matches = startups
                        .Where(s => s.Name.Equals(startupTarget, StringComparison.OrdinalIgnoreCase)
                                 || s.Id.Equals(startupTarget, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (matches.Count == 0)
                    {
                        Console.Error.WriteLine($"Startup app not found: {startupTarget}");
                        return 1;
                    }
                    var osInfo = DebloatEngine.GetOsInfo();
                    foreach (var m in matches)
                    {
                        if (m.RequiresElevation && !osInfo.IsElevated)
                            throw new UnauthorizedAccessException($"Modifying all-users startup entry '{m.Name}' ({m.Location}) requires Administrator elevation.");
                        StartupAppsEngine.SetEnabled(m, wantEnable);
                        Console.WriteLine($"{(wantEnable ? "Enabled" : "Disabled")} startup app: {m.Name} ({m.Location})");
                    }
                    return 0;
                }

                case "scan":
                {
                    var report = engine.Scan(profile, catList, idList);
                    WriteJsonIfRequested(jsonOut, DebloatEngine.SerializeJson(report));
                    Console.WriteLine($"=== Jettison SCAN (Items={report.TotalItems}, Compliant={report.CompliantItems}, Pending={report.PendingItems}) ===");
                    Console.WriteLine($"OS: {report.OS.EditionId} ({report.OS.DisplayVersion}) | Arch: {report.OS.Architecture} | Build: {report.OS.BuildString} | User: {report.OS.User} (Elevated={report.OS.IsElevated})");
                    foreach (var r in report.Items)
                    {
                        var tag = !r.Eligible ? "INELIGIBLE" : r.Compliant ? "COMPLIANT" : "PENDING";
                        Console.WriteLine($"[{tag,-9}] [{r.Category,-7}] {r.Id} ({r.Kind}, scope={r.Scope})");
                        foreach (var note in r.EligibilityNotes)
                            Console.WriteLine($"    {note}");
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
                        else if (r.FeatureOperations is not null)
                        {
                            foreach (var f in r.FeatureOperations)
                                Console.WriteLine($"    {f.FeatureName} : current={f.CurrentState} -> target={f.DesiredState}");
                        }
                        else if (r.CapabilityOperations is not null)
                        {
                            foreach (var c in r.CapabilityOperations)
                                Console.WriteLine($"    {c.FullName} : current={c.CurrentState} -> target={c.DesiredState}");
                        }
                        else if (r.SystemFolderState is { } folder)
                            Console.WriteLine($"    {SystemFolderEngine.DisplayPath(r.Id)}: {folder.Note}");
                        else if (r.AccessibilityShortcutsState is { } acc)
                        {
                            Console.WriteLine($"    {AccessibilityShortcutsEngine.DisplayDirectoryPath}: {acc.Note}");
                            foreach (var f in acc.Files)
                            {
                                var detail = f.Status switch
                                {
                                    "ReadyToHide" => $"Visible -> set Hidden (sha256={f.Sha256?[..Math.Min(12, f.Sha256.Length)]}...)",
                                    "AlreadyHidden" => "Already hidden",
                                    "Missing" => "Absent",
                                    "SkippedCustom" => $"Skipped custom ({f.Note})",
                                    _ => $"{f.Status} ({f.Note})"
                                };
                                Console.WriteLine($"    {AccessibilityShortcutsEngine.DisplayFilePath(f.FileName)} : {detail}");
                            }
                        }
                        else if (r.StartPinsState is not null)
                        {
                            var sp = r.StartPinsState;
                            Console.WriteLine($"    start2.bin={sp.UserStartBinPath} (Exists={sp.UserStartBinExists}, Size={sp.UserStartBinSize}B) | Policy={sp.PolicyConfigured} | Marker={sp.ClearedMarkerSet}");
                        }
                        else if (r.OneDriveState is not null)
                        {
                            var od = r.OneDriveState;
                            Console.WriteLine($"    OneDrive Installed={od.Installed} | SetupRunning={od.SetupRunning} | UninstallKey={od.UninstallKeyPresent} ({od.InstalledVersion ?? "n/a"}) | OneDriveExe={od.OneDriveExeExists} | SetupExe={od.SetupExePath} (Exists={od.SetupExeExists}) | Residue/SetupLogs={od.ResidueEligibleFileCount} files ({od.ResidueEligibleBytes}B)");
                            if (!string.IsNullOrWhiteSpace(od.ResidueBlockedReason))
                                Console.WriteLine($"    CleanupBlocked: {od.ResidueBlockedReason}");
                            if (!string.IsNullOrWhiteSpace(od.ResidueError))
                                Console.WriteLine($"    CleanupError: {od.ResidueError}");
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
                        foreach (var note in p.EligibilityNotes)
                            Console.WriteLine($"    {note}");
                        if (p.WillChange && p.Id is "capabilities.remove-legacy-player" or "dev.unpin-store")
                            Console.WriteLine($"    {p.RollbackNotes}");
                        foreach (var t in p.Targets)
                            Console.WriteLine($"    Target [{t.ObjectType}] {t.Target} => {t.Action}");
                    }
                    return 0;
                }

                case "apply":
                {
                    foreach (var item in engine.ResolveItems(profile, catList, idList))
                        if (item.Id is "capabilities.remove-legacy-player" or "dev.unpin-store")
                            Console.WriteLine($"    {item.Title}: {item.RollbackNotes}");
                    var report = engine.Apply(profile, catList, idList, runId, restartExplorer);
                    WriteJsonIfRequested(jsonOut, DebloatEngine.SerializeJson(report));
                    Console.WriteLine($"=== Jettison APPLY (RunId={report.RunId}, Snapshot={report.SnapshotAction}, Failed={report.FailedCount}) ===");
                    foreach (var r in report.Items)
                    {
                        Console.WriteLine($"  [{r.Category,-7}] {r.Id,-42} => {r.Status}");
                        if (r.Status == "SkippedIneligible")
                            Console.WriteLine($"    Skipped: {r.Reason}");
                        if (r.OneDriveRecord is { } odRec && (odRec.ResidueRemovedFileCount > 0 || odRec.ResidueFailedCount > 0))
                        {
                            var cleanupLabel = OneDriveEngine.IsSetupLogsDirPath(odRec.ResidueDirPath)
                                ? "OneDrive setup logs"
                                : "OneDrive residue";
                            Console.WriteLine($"    {cleanupLabel}: removed {odRec.ResidueRemovedFileCount} file(s) ({odRec.ResidueRemovedBytes}B), preserved={odRec.ResiduePreservedFileCount}, failed={odRec.ResidueFailedCount}");
                        }
                        if (r.AccessibilityShortcutsRecord is { Changed: true } accRec)
                            Console.WriteLine($"    Accessibility shortcuts: marked Hidden={accRec.HiddenCount}, already hidden={accRec.AlreadyHiddenCount}, absent={accRec.MissingCount}, custom skipped={accRec.SkippedCustomCount}");
                        if (r.Status == "Failed" && !string.IsNullOrWhiteSpace(r.Reason))
                            Console.Error.WriteLine($"    ERROR ({r.Id}): {r.Reason}");
                    }
                    if (report.HasFailures)
                    {
                        Console.Error.WriteLine($"ERROR: Apply completed with {report.FailedCount} failed item(s). Snapshot: {report.SnapshotPath}");
                        return 1;
                    }
                    if (report.Items.Any(r => r.Status == "SkippedIneligible" &&
                        (includeSystem || r.Id == "local.remove-openssh-client")))
                    {
                        Console.Error.WriteLine("Some selected items could not be applied. Review skipped items above.");
                        return 1;
                    }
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
                            if (r.Kind is "windows-capability" or "onedrive-uninstall" or "optional-feature")
                                Console.WriteLine($"    Reinstall: {r.ReinstallCommand}");
                            else
                                Console.WriteLine($"    Reinstall: {r.ReinstallCommand} | AppDataBefore={r.AppDataExistedBefore} AppDataNow={r.AppDataExistsNow}");
                        }
                        else if (r.Status is "Conflict" or "Failed" or "NotReversible" && !string.IsNullOrWhiteSpace(r.Note))
                        {
                            Console.WriteLine($"    Note: {r.Note}");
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
              --list-profiles | --list-items | --list-runs | --list-startup
              --edge [--ui-lang en|ru]     Open the interactive Edge browser assistant
              --edge-recover               Restore pending Edge policy changes (admin)
              --disable-startup <name> | --enable-startup <name>
              --scan [--profile <id>] [--preset <file.json>] [--category <cat>] [--item <id>] [--json-out <file>]
              --plan [--profile <id>] [--preset <file.json>] [--category <cat>] [--item <id>] [--json-out <file>]
              --apply [--profile <id>] [--preset <file.json>] [--run-id <id>] [--restart-explorer] [--json-out <file>]
              --export-preset <file.json> [--profile <id>] [--category <cat>] [--item <id>]
              --rollback [--run-id <id>] [--dry-run] [--force] [--restart-explorer] [--json-out <file>]
              --include-system   Include the two protected task groups as Administrator for scan, plan, apply or rollback.
            Exit codes: 0 = OK, 1 = Error or incomplete explicit apply, 2 = Rollback conflicts detected (re-run with --force to override).
            """);
    }
}
