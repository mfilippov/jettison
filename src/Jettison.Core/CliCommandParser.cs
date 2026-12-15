using System.Reflection;
using System.Runtime.InteropServices;

namespace Jettison.Core;

public enum CliAction
{
    Help,
    Version,
    ListProfiles,
    ListItems,
    ListRuns,
    ListStartup,
    DisableStartup,
    EnableStartup,
    ExportPreset,
    Scan,
    Plan,
    Apply,
    Rollback
}

public sealed class ParsedCliCommand
{
    public CliAction Action { get; init; }
    public string ActionFlag { get; init; } = "";
    public string? Profile { get; init; }
    public string? PresetPath { get; init; }
    public string? ExportPresetPath { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<string> ItemIds { get; init; } = [];
    public string? StateDir { get; init; }
    public string? RunId { get; init; }
    public string? JsonOut { get; init; }
    public string? StartupTarget { get; init; }
    public bool Force { get; init; }
    public bool DryRun { get; init; }
    public bool RestartExplorer { get; init; }
    public bool IncludeSystem { get; init; }

    public bool HasExplicitScope =>
        !string.IsNullOrWhiteSpace(Profile)
        || !string.IsNullOrWhiteSpace(PresetPath)
        || Categories.Count > 0
        || ItemIds.Count > 0;
}

public sealed class CliParseResult
{
    public bool Success { get; init; }
    public ParsedCliCommand? Command { get; init; }
    public string? ErrorMessage { get; init; }
    public bool ShowUsage { get; init; }

    public static CliParseResult Ok(ParsedCliCommand command)
        => new() { Success = true, Command = command };

    public static CliParseResult Fail(string errorMessage, bool showUsage = false)
        => new() { Success = false, ErrorMessage = errorMessage, ShowUsage = showUsage };
}

public interface ICliDebloatBackend
{
    CatalogDocument Catalog { get; }
    ProfilesDocument Profiles { get; }
    (PresetDocument Preset, List<string> ValidItemIds, List<string> UnknownItemIds) LoadPreset(string filePath);
    PresetDocument SavePreset(string filePath, string name, IReadOnlyCollection<string> itemIds, string? description = null);
    List<CatalogItem> ResolveItems(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null);
    List<RunSummary> ListRuns();
    ScanReport Scan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null);
    PlanReport Plan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null);
    ApplyReport Apply(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null, string? runId = null, bool restartExplorer = false);
    RollbackReport Rollback(string? runId = null, bool force = false, bool dryRun = false, bool restartExplorer = false, IReadOnlyCollection<string>? itemIds = null, IReadOnlyCollection<string>? categories = null);
}

public sealed class DebloatEngineCliBackend : ICliDebloatBackend
{
    private readonly DebloatEngine _engine;

    public DebloatEngineCliBackend(DebloatEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _engine = engine;
    }

    public CatalogDocument Catalog => _engine.Catalog;
    public ProfilesDocument Profiles => _engine.Profiles;

    public (PresetDocument Preset, List<string> ValidItemIds, List<string> UnknownItemIds) LoadPreset(string filePath)
        => _engine.LoadPreset(filePath);

    public PresetDocument SavePreset(string filePath, string name, IReadOnlyCollection<string> itemIds, string? description = null)
        => _engine.SavePreset(filePath, name, itemIds, description);

    public List<CatalogItem> ResolveItems(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
        => _engine.ResolveItems(profileId, categories, itemIds);

    public List<RunSummary> ListRuns() => _engine.ListRuns();

    public ScanReport Scan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
        => _engine.Scan(profileId, categories, itemIds);

    public PlanReport Plan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
        => _engine.Plan(profileId, categories, itemIds);

    public ApplyReport Apply(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null, string? runId = null, bool restartExplorer = false)
        => _engine.Apply(profileId, categories, itemIds, runId, restartExplorer);

    public RollbackReport Rollback(string? runId = null, bool force = false, bool dryRun = false, bool restartExplorer = false, IReadOnlyCollection<string>? itemIds = null, IReadOnlyCollection<string>? categories = null)
        => _engine.Rollback(runId, force, dryRun, restartExplorer, itemIds, categories);
}

public interface ICliStartupBackend
{
    List<StartupAppEntry> ListAll();
    bool IsElevated();
    void SetEnabled(StartupAppEntry entry, bool enabled);
}

public sealed class LiveCliStartupBackend : ICliStartupBackend
{
    public List<StartupAppEntry> ListAll() => StartupAppsEngine.ListAll();
    public bool IsElevated() => DebloatEngine.GetOsInfo().IsElevated;
    public void SetEnabled(StartupAppEntry entry, bool enabled) => StartupAppsEngine.SetEnabled(entry, enabled);
}

public static class CliCommandParser
{
    private static readonly HashSet<string> AllKnownFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--scan", "--plan", "--apply", "--rollback",
        "--list-profiles", "--list-items", "--list-runs",
        "--list-startup", "--disable-startup", "--enable-startup",
        "--export-preset",
        "--version", "-v", "--help", "-h",
        "--force", "--dry-run", "--restart-explorer", "--include-system",
        "--profile", "--preset", "--category", "--item",
        "--state-dir", "--run-id", "--json-out"
    };

    public const string UsageText = """
        Jettison — Reversible Windows 11 Debloat & Audit Tool
        Launch with no arguments to open the WPF Fluent GUI, or pass CLI flags:
          --version | -v | --help | -h
          --list-profiles | --list-items [--profile <id>] [--preset <file.json>] [--category <cat>] [--item <id>]
          --list-runs [--state-dir <dir>] [--json-out <file>]
          --list-startup [--json-out <file>]
          --edge [--ui-lang en|ru]     Open the interactive Edge browser assistant
          --edge-recover               Restore pending Edge policy changes (admin)
          --disable-startup <name> | --enable-startup <name>
          --scan [--profile <id>] [--preset <file.json>] [--category <cat>] [--item <id>] [--state-dir <dir>] [--json-out <file>]
          --plan [--profile <id>] [--preset <file.json>] [--category <cat>] [--item <id>] [--state-dir <dir>] [--json-out <file>]
          --apply (--profile <id> | --preset <file.json> | --category <cat> | --item <id>) [--run-id <id>] [--restart-explorer] [--state-dir <dir>] [--json-out <file>]
                  Use --profile all to explicitly apply the full catalog. Use --plan to preview apply changes.
          --export-preset <file.json> [--profile <id>] [--preset <file.json>] [--category <cat>] [--item <id>]
          --rollback [--run-id <id>] [--preset <file.json>] [--category <cat>] [--item <id>] [--dry-run] [--force] [--restart-explorer] [--state-dir <dir>] [--json-out <file>]
          --include-system   Include the two protected task groups as Administrator for scan, plan, apply or rollback.
        Filter rules: repeated --category/--item flags are deduplicated; combining different filters (--profile, --preset, --category, --item) intersects them.
        Exit codes: 0 = OK, 1 = Error, failed item(s), or incomplete explicit apply, 2 = Rollback conflicts detected (no failures; re-run with --force to override).
        """;

    public static bool IsCliInvocation(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        foreach (var a in args)
        {
            if (a is not null && AllKnownFlags.Contains(a))
                return true;
        }
        return false;
    }

    public static CliParseResult Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        CliAction? action = null;
        string actionFlag = "";
        string? profile = null;
        string? presetPath = null;
        string? exportPresetPath = null;
        var categories = new List<string>();
        var seenCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var itemIds = new List<string>();
        var seenItemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? stateDir = null;
        string? runId = null;
        string? jsonOut = null;
        string? startupTarget = null;
        bool force = false;
        bool dryRun = false;
        bool restartExplorer = false;
        bool includeSystem = false;

        bool TrySetAction(CliAction next, string flag, out CliParseResult? error)
        {
            if (action.HasValue)
            {
                error = action.Value == next
                    ? CliParseResult.Fail($"Action '{flag}' cannot be specified more than once.")
                    : CliParseResult.Fail($"Conflicting actions: cannot combine '{actionFlag}' with '{flag}'. Specify only one action.");
                return false;
            }
            action = next;
            actionFlag = flag;
            error = null;
            return true;
        }

        bool TryReadValue(ref int index, string flag, out string value, out CliParseResult? error)
        {
            if (index + 1 >= args.Count)
            {
                value = "";
                error = CliParseResult.Fail($"Missing value for {flag}.");
                return false;
            }

            var next = args[++index];
            if (string.IsNullOrWhiteSpace(next))
            {
                value = "";
                error = CliParseResult.Fail($"Value for {flag} cannot be empty.");
                return false;
            }

            if (AllKnownFlags.Contains(next))
            {
                value = "";
                error = CliParseResult.Fail($"Missing value for {flag} (got flag '{next}').");
                return false;
            }

            value = next;
            error = null;
            return true;
        }

        bool TryReadSingleOption(ref string? slot, string flag, ref int index, out CliParseResult? error)
        {
            if (slot is not null)
            {
                error = CliParseResult.Fail($"Option '{flag}' cannot be specified more than once.");
                return false;
            }
            if (!TryReadValue(ref index, flag, out var val, out error))
                return false;
            slot = val;
            return true;
        }

        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i] ?? "";
            switch (a.ToLowerInvariant())
            {
                case "--help":
                case "-h":
                    if (!TrySetAction(CliAction.Help, a, out var helpErr)) return helpErr!;
                    break;
                case "--version":
                case "-v":
                    if (!TrySetAction(CliAction.Version, a, out var verErr)) return verErr!;
                    break;
                case "--list-profiles":
                    if (!TrySetAction(CliAction.ListProfiles, a, out var lpErr)) return lpErr!;
                    break;
                case "--list-items":
                    if (!TrySetAction(CliAction.ListItems, a, out var liErr)) return liErr!;
                    break;
                case "--list-runs":
                    if (!TrySetAction(CliAction.ListRuns, a, out var lrErr)) return lrErr!;
                    break;
                case "--list-startup":
                    if (!TrySetAction(CliAction.ListStartup, a, out var lsErr)) return lsErr!;
                    break;
                case "--disable-startup":
                {
                    if (!TrySetAction(CliAction.DisableStartup, a, out var dsErr)) return dsErr!;
                    if (!TryReadValue(ref i, a, out var targetVal, out var dsValErr)) return dsValErr!;
                    startupTarget = targetVal;
                    break;
                }
                case "--enable-startup":
                {
                    if (!TrySetAction(CliAction.EnableStartup, a, out var esErr)) return esErr!;
                    if (!TryReadValue(ref i, a, out var targetVal, out var esValErr)) return esValErr!;
                    startupTarget = targetVal;
                    break;
                }
                case "--scan":
                    if (!TrySetAction(CliAction.Scan, a, out var scanErr)) return scanErr!;
                    break;
                case "--plan":
                    if (!TrySetAction(CliAction.Plan, a, out var planErr)) return planErr!;
                    break;
                case "--apply":
                    if (!TrySetAction(CliAction.Apply, a, out var applyErr)) return applyErr!;
                    break;
                case "--rollback":
                    if (!TrySetAction(CliAction.Rollback, a, out var rbErr)) return rbErr!;
                    break;
                case "--export-preset":
                {
                    if (!TrySetAction(CliAction.ExportPreset, a, out var epErr)) return epErr!;
                    if (!TryReadValue(ref i, a, out var exportVal, out var epValErr)) return epValErr!;
                    exportPresetPath = exportVal;
                    break;
                }
                case "--force":
                    force = true;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--restart-explorer":
                    restartExplorer = true;
                    break;
                case "--include-system":
                    includeSystem = true;
                    break;
                case "--profile":
                    if (!TryReadSingleOption(ref profile, a, ref i, out var profErr)) return profErr!;
                    break;
                case "--preset":
                    if (!TryReadSingleOption(ref presetPath, a, ref i, out var preErr)) return preErr!;
                    break;
                case "--category":
                {
                    if (!TryReadValue(ref i, a, out var catVal, out var catErr)) return catErr!;
                    var trimmedCat = catVal.Trim();
                    if (seenCategories.Add(trimmedCat))
                        categories.Add(trimmedCat);
                    break;
                }
                case "--item":
                {
                    if (!TryReadValue(ref i, a, out var itemVal, out var itemErr)) return itemErr!;
                    var trimmedId = itemVal.Trim();
                    if (seenItemIds.Add(trimmedId))
                        itemIds.Add(trimmedId);
                    break;
                }
                case "--state-dir":
                    if (!TryReadSingleOption(ref stateDir, a, ref i, out var sdErr)) return sdErr!;
                    break;
                case "--run-id":
                    if (!TryReadSingleOption(ref runId, a, ref i, out var ridErr)) return ridErr!;
                    break;
                case "--json-out":
                    if (!TryReadSingleOption(ref jsonOut, a, ref i, out var jsonErr)) return jsonErr!;
                    break;
                default:
                    return CliParseResult.Fail($"Unknown argument: {a}", showUsage: true);
            }
        }

        if (!action.HasValue)
            return CliParseResult.Fail("No CLI action specified.", showUsage: true);

        var act = action.Value;

        if (act is CliAction.Help or CliAction.Version)
        {
            string? disallowed =
                profile is not null ? "--profile" :
                presetPath is not null ? "--preset" :
                categories.Count > 0 ? "--category" :
                itemIds.Count > 0 ? "--item" :
                stateDir is not null ? "--state-dir" :
                runId is not null ? "--run-id" :
                jsonOut is not null ? "--json-out" :
                force ? "--force" :
                dryRun ? "--dry-run" :
                restartExplorer ? "--restart-explorer" :
                includeSystem ? "--include-system" :
                null;
            if (disallowed is not null)
                return CliParseResult.Fail($"Option '{disallowed}' cannot be combined with '{actionFlag}'.");
        }

        if (dryRun && act != CliAction.Rollback)
        {
            return act == CliAction.Apply
                ? CliParseResult.Fail("--dry-run is only supported with --rollback. Use --plan to preview apply changes without modifying the system.")
                : CliParseResult.Fail($"--dry-run is only supported with --rollback (cannot be combined with '{actionFlag}').");
        }

        if (force && act != CliAction.Rollback)
            return CliParseResult.Fail($"--force is only supported with --rollback (cannot be combined with '{actionFlag}').");

        if (restartExplorer && act is not (CliAction.Apply or CliAction.Rollback))
            return CliParseResult.Fail($"--restart-explorer is only supported with --apply or --rollback (cannot be combined with '{actionFlag}').");

        if (includeSystem && act is not (CliAction.Scan or CliAction.Plan or CliAction.Apply or CliAction.Rollback))
            return CliParseResult.Fail($"--include-system requires --scan, --plan, --apply, or --rollback (cannot be combined with '{actionFlag}').");

        if (runId is not null && act is not (CliAction.Apply or CliAction.Rollback))
            return CliParseResult.Fail($"--run-id is only supported with --apply or --rollback (cannot be combined with '{actionFlag}').");

        if (jsonOut is not null && act is not (CliAction.Scan or CliAction.Plan or CliAction.Apply or CliAction.Rollback or CliAction.ListRuns or CliAction.ListStartup))
            return CliParseResult.Fail($"--json-out is not supported with '{actionFlag}'.");

        if (stateDir is not null && act is not (CliAction.ListRuns or CliAction.Scan or CliAction.Plan or CliAction.Apply or CliAction.Rollback))
            return CliParseResult.Fail($"--state-dir is not supported with '{actionFlag}'.");

        if (profile is not null)
        {
            if (act == CliAction.Rollback)
                return CliParseResult.Fail("--profile is not supported with --rollback. Use --item, --category, or --preset to filter rollback items.");
            if (act is not (CliAction.ListItems or CliAction.ExportPreset or CliAction.Scan or CliAction.Plan or CliAction.Apply))
                return CliParseResult.Fail($"--profile is not supported with '{actionFlag}'.");
        }

        if (presetPath is not null && act is not (CliAction.ListItems or CliAction.ExportPreset or CliAction.Scan or CliAction.Plan or CliAction.Apply or CliAction.Rollback))
            return CliParseResult.Fail($"--preset is not supported with '{actionFlag}'.");

        if (categories.Count > 0 && act is not (CliAction.ListItems or CliAction.ExportPreset or CliAction.Scan or CliAction.Plan or CliAction.Apply or CliAction.Rollback))
            return CliParseResult.Fail($"--category is not supported with '{actionFlag}'.");

        if (itemIds.Count > 0 && act is not (CliAction.ListItems or CliAction.ExportPreset or CliAction.Scan or CliAction.Plan or CliAction.Apply or CliAction.Rollback))
            return CliParseResult.Fail($"--item is not supported with '{actionFlag}'.");

        var parsed = new ParsedCliCommand
        {
            Action = act,
            ActionFlag = actionFlag,
            Profile = profile?.Trim(),
            PresetPath = presetPath,
            ExportPresetPath = exportPresetPath,
            Categories = categories,
            ItemIds = itemIds,
            StateDir = stateDir,
            RunId = runId,
            JsonOut = jsonOut,
            StartupTarget = startupTarget,
            Force = force,
            DryRun = dryRun,
            RestartExplorer = restartExplorer,
            IncludeSystem = includeSystem
        };

        if (act == CliAction.Apply && !parsed.HasExplicitScope)
        {
            return CliParseResult.Fail(
                "--apply requires an explicit selection (--profile <id>, --preset <file>, --category <cat>, or --item <id>). Use --profile all to explicitly select the full catalog.");
        }

        return CliParseResult.Ok(parsed);
    }

    /// <summary>
    /// Combines optional preset item IDs with optional explicit --item IDs.
    /// Repeated values within either list are deduplicated case-insensitively in stable order.
    /// When both presetValidIds and explicitItemIds are present, they are intersected; an empty
    /// intersection throws InvalidOperationException so callers fail closed instead of falling back to unfiltered selection.
    /// </summary>
    public static List<string>? CombinePresetAndItemIds(
        IReadOnlyList<string>? presetValidIds,
        IReadOnlyList<string> explicitItemIds,
        IReadOnlyList<CatalogItem>? catalogItemsForValidation = null)
    {
        ArgumentNullException.ThrowIfNull(explicitItemIds);

        var dedupExplicit = DeduplicateStable(explicitItemIds);
        if (catalogItemsForValidation is not null && dedupExplicit.Count > 0)
        {
            var known = catalogItemsForValidation.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in dedupExplicit)
            {
                if (!known.Contains(id))
                    throw new ArgumentException($"Unknown catalog item id: '{id}'.");
            }
        }

        if (presetValidIds is null)
            return dedupExplicit.Count > 0 ? dedupExplicit : null;

        var dedupPreset = DeduplicateStable(presetValidIds);
        if (dedupPreset.Count == 0)
            throw new InvalidOperationException("Preset matched 0 known catalog items.");

        if (dedupExplicit.Count == 0)
            return dedupPreset;

        var presetSet = new HashSet<string>(dedupPreset, StringComparer.OrdinalIgnoreCase);
        var intersected = dedupExplicit.Where(id => presetSet.Contains(id)).ToList();
        if (intersected.Count == 0)
            throw new InvalidOperationException("The combined --preset and --item filters matched 0 catalog items.");

        return intersected;
    }

    public static List<string> DeduplicateStable(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in values)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var trimmed = raw.Trim();
            if (seen.Add(trimmed))
                result.Add(trimmed);
        }
        return result;
    }

    public static string ResolveVersion(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var asmVersion = assembly.GetName().Version;
        return FormatVersion(infoVersion, asmVersion);
    }

    public static string FormatVersion(string? informationalVersion, Version? assemblyVersion)
    {
        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            var ver = informationalVersion.Trim();
            int plusIdx = ver.IndexOf('+');
            if (plusIdx >= 0)
                ver = ver[..plusIdx].Trim();
            if (!string.IsNullOrWhiteSpace(ver))
                return ver;
        }

        if (assemblyVersion is not null &&
            (assemblyVersion.Major > 0 || assemblyVersion.Minor > 0 || assemblyVersion.Build > 0 || assemblyVersion.Revision > 0))
        {
            return assemblyVersion.Build >= 0
                ? assemblyVersion.ToString(3)
                : $"{assemblyVersion.Major}.{assemblyVersion.Minor}.0";
        }

        return "unknown";
    }

    public static int CountApplyFailures(ApplyReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        int itemFailures = report.Items.Count(r => string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase));
        return Math.Max(report.FailedCount, itemFailures);
    }

    public static bool HasBlockingSkippedItems(ApplyReport report, bool includeSystem)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Items.Any(r =>
            string.Equals(r.Status, "SkippedIneligible", StringComparison.OrdinalIgnoreCase) &&
            (includeSystem || string.Equals(r.Id, "local.remove-openssh-client", StringComparison.OrdinalIgnoreCase)));
    }

    public static int GetApplyExitCode(ApplyReport report, bool includeSystem)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.HasFailures || CountApplyFailures(report) > 0)
            return 1;
        if (HasBlockingSkippedItems(report, includeSystem))
            return 1;
        return 0;
    }

    public static int CountRollbackFailures(RollbackReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Items.Count(item =>
            string.Equals(item.Status, "Failed", StringComparison.OrdinalIgnoreCase)
            || (item.Operations?.Any(op => string.Equals(op.Status, "Failed", StringComparison.OrdinalIgnoreCase)) ?? false));
    }

    public static int GetRollbackExitCode(RollbackReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (CountRollbackFailures(report) > 0)
            return 1;

        bool hasConflicts = report.ConflictCount > 0
            || report.Items.Any(item =>
                string.Equals(item.Status, "Conflict", StringComparison.OrdinalIgnoreCase)
                || (item.Operations?.Any(op => string.Equals(op.Status, "Conflict", StringComparison.OrdinalIgnoreCase)) ?? false));
        return hasConflicts ? 2 : 0;
    }
}

public static class CliDispatcher
{
    public static int Run(
        string[] args,
        Assembly versionAssembly,
        Func<string?, bool, ICliDebloatBackend>? backendFactory = null,
        ICliStartupBackend? startupBackend = null,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        Action<string, string>? writeTextFile = null)
    {
        stdout ??= Console.Out;
        stderr ??= Console.Error;
        writeTextFile ??= WriteFileDefault;

        try
        {
            var parsed = CliCommandParser.Parse(args);
            if (!parsed.Success || parsed.Command is null)
            {
                if (!string.IsNullOrWhiteSpace(parsed.ErrorMessage))
                    stderr.WriteLine($"ERROR: {parsed.ErrorMessage}");
                if (parsed.ShowUsage)
                    stdout.WriteLine(CliCommandParser.UsageText);
                return 1;
            }

            var cmd = parsed.Command;

            if (cmd.Action == CliAction.Help)
            {
                stdout.WriteLine(CliCommandParser.UsageText);
                return 0;
            }

            if (cmd.Action == CliAction.Version)
            {
                var ver = CliCommandParser.ResolveVersion(versionAssembly);
                stdout.WriteLine($"Jettison {ver} ({RuntimeInformation.ProcessArchitecture})");
                return 0;
            }

            if (cmd.Action is CliAction.ListStartup or CliAction.DisableStartup or CliAction.EnableStartup)
            {
                var startup = startupBackend ?? new LiveCliStartupBackend();
                if (cmd.Action == CliAction.ListStartup)
                {
                    var startups = startup.ListAll();
                    WriteJsonIfRequested(cmd.JsonOut, DebloatEngine.SerializeJson(startups), writeTextFile);
                    int enabledCnt = startups.Count(s => s.Enabled);
                    stdout.WriteLine($"=== Jettison STARTUP APPS (Total={startups.Count}, Enabled={enabledCnt}, Disabled={startups.Count - enabledCnt}) ===");
                    foreach (var s in startups)
                    {
                        var st = s.Enabled ? "ENABLED" : "DISABLED";
                        stdout.WriteLine($"[{st,-8}] [{s.Location,-13}] {s.Name} -> {s.Command}");
                    }
                    return 0;
                }

                bool wantEnable = cmd.Action == CliAction.EnableStartup;
                var allStartups = startup.ListAll();
                var matches = allStartups
                    .Where(s => s.Name.Equals(cmd.StartupTarget, StringComparison.OrdinalIgnoreCase)
                             || s.Id.Equals(cmd.StartupTarget, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matches.Count == 0)
                {
                    stderr.WriteLine($"Startup app not found: {cmd.StartupTarget}");
                    return 1;
                }
                bool isElevated = startup.IsElevated();
                foreach (var m in matches)
                {
                    if (m.RequiresElevation && !isElevated)
                        throw new UnauthorizedAccessException($"Modifying all-users startup entry '{m.Name}' ({m.Location}) requires Administrator elevation.");
                    startup.SetEnabled(m, wantEnable);
                    stdout.WriteLine($"{(wantEnable ? "Enabled" : "Disabled")} startup app: {m.Name} ({m.Location})");
                }
                return 0;
            }

            var factory = backendFactory ?? ((stateDir, includeSystem) =>
                new DebloatEngineCliBackend(new DebloatEngine(stateDir: stateDir) { IncludeSystemTasks = includeSystem }));
            var backend = factory(cmd.StateDir, cmd.IncludeSystem);

            List<string>? presetValidIds = null;
            if (!string.IsNullOrWhiteSpace(cmd.PresetPath))
            {
                var (presetDoc, validIds, unknownIds) = backend.LoadPreset(cmd.PresetPath);
                if (unknownIds.Count > 0)
                    stderr.WriteLine($"WARNING: Preset '{presetDoc.Name}' contains {unknownIds.Count} unknown item ID(s): {string.Join(", ", unknownIds)}");
                if (validIds.Count == 0)
                    throw new InvalidOperationException($"Preset '{cmd.PresetPath}' matched 0 known catalog items.");
                presetValidIds = validIds;
            }

            IReadOnlyList<CatalogItem>? catalogForValidation = cmd.Action == CliAction.Rollback
                ? null
                : backend.Catalog.Items;
            var idList = CliCommandParser.CombinePresetAndItemIds(presetValidIds, cmd.ItemIds, catalogForValidation);
            var catList = cmd.Categories.Count > 0 ? cmd.Categories : null;

            switch (cmd.Action)
            {
                case CliAction.ExportPreset:
                {
                    var resolved = backend.ResolveItems(cmd.Profile, catList, idList);
                    if (resolved.Count == 0)
                        throw new InvalidOperationException("The specified selection filters matched 0 catalog items; cannot export an empty preset.");
                    var presetName = cmd.Profile ?? Path.GetFileNameWithoutExtension(cmd.ExportPresetPath!);
                    var saved = backend.SavePreset(cmd.ExportPresetPath!, presetName, resolved.Select(i => i.Id).ToList(), $"Exported from Jettison ({resolved.Count} items)");
                    stdout.WriteLine($"Exported preset '{saved.Name}' ({saved.ItemIds.Count} items) to {cmd.ExportPresetPath}");
                    return 0;
                }

                case CliAction.ListProfiles:
                    stdout.WriteLine("=== Jettison PROFILES ===");
                    foreach (var p in backend.Profiles.Profiles)
                    {
                        var count = backend.ResolveItems(p.Id).Count;
                        stdout.WriteLine($"- {p.Id,-14} ({count,2} items): {p.Title}");
                    }
                    return 0;

                case CliAction.ListItems:
                {
                    var items = backend.ResolveItems(cmd.Profile, catList, idList);
                    stdout.WriteLine($"=== Jettison ITEMS ({items.Count}) ===");
                    foreach (var it in items)
                        stdout.WriteLine($"- [{it.Category,-7}] {it.Id,-42} ({it.Scope}, {it.RollbackMethod})");
                    return 0;
                }

                case CliAction.ListRuns:
                {
                    var runs = backend.ListRuns();
                    WriteJsonIfRequested(cmd.JsonOut, DebloatEngine.SerializeJson(runs), writeTextFile);
                    stdout.WriteLine($"=== Jettison RUNS ({runs.Count}) ===");
                    foreach (var r in runs)
                        stdout.WriteLine($"- {r.DisplayId,-22} {r.Timestamp} | profile={r.Profile ?? "custom"} | changed={r.ChangedItems}/{r.TotalItems}");
                    return 0;
                }

                case CliAction.Scan:
                {
                    var report = backend.Scan(cmd.Profile, catList, idList);
                    WriteJsonIfRequested(cmd.JsonOut, DebloatEngine.SerializeJson(report), writeTextFile);
                    stdout.WriteLine($"=== Jettison SCAN (Items={report.TotalItems}, Compliant={report.CompliantItems}, Pending={report.PendingItems}) ===");
                    stdout.WriteLine($"OS: {report.OS.EditionId} ({report.OS.DisplayVersion}) | Arch: {report.OS.Architecture} | Build: {report.OS.BuildString} | User: {report.OS.User} (Elevated={report.OS.IsElevated})");
                    foreach (var r in report.Items)
                    {
                        var tag = !r.Eligible ? "INELIGIBLE" : r.Compliant ? "COMPLIANT" : "PENDING";
                        stdout.WriteLine($"[{tag,-9}] [{r.Category,-7}] {r.Id} ({r.Kind}, scope={r.Scope})");
                        foreach (var note in r.EligibilityNotes)
                            stdout.WriteLine($"    {note}");
                        if (r.Operations is not null)
                        {
                            foreach (var o in r.Operations)
                            {
                                var cur = o.ValueExists ? $"{o.CurrentKind}={o.CurrentValue}" : o.KeyExists ? "<value absent>" : "<key+value absent>";
                                stdout.WriteLine($"    {o.Path} : current={cur} -> target={o.DesiredKind}={o.DesiredValue}");
                            }
                        }
                        else if (r.TaskOperations is not null)
                        {
                            foreach (var t in r.TaskOperations)
                                stdout.WriteLine($"    {t.FullPath} : current={t.CurrentState} -> target={t.DesiredState}");
                        }
                        else if (r.FeatureOperations is not null)
                        {
                            foreach (var f in r.FeatureOperations)
                                stdout.WriteLine($"    {f.FeatureName} : current={f.CurrentState} -> target={f.DesiredState}");
                        }
                        else if (r.CapabilityOperations is not null)
                        {
                            foreach (var c in r.CapabilityOperations)
                                stdout.WriteLine($"    {c.FullName} : current={c.CurrentState} -> target={c.DesiredState}");
                        }
                        else if (r.SystemFolderState is { } folder)
                            stdout.WriteLine($"    {SystemFolderEngine.DisplayPath(r.Id)}: {folder.Note}");
                        else if (r.AccessibilityShortcutsState is { } acc)
                        {
                            stdout.WriteLine($"    {AccessibilityShortcutsEngine.DisplayDirectoryPath}: {acc.Note}");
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
                                stdout.WriteLine($"    {AccessibilityShortcutsEngine.DisplayFilePath(f.FileName)} : {detail}");
                            }
                        }
                        else if (r.StartPinsState is not null)
                        {
                            var sp = r.StartPinsState;
                            stdout.WriteLine($"    start2.bin={sp.UserStartBinPath} (Exists={sp.UserStartBinExists}, Size={sp.UserStartBinSize}B) | Policy={sp.PolicyConfigured} | Marker={sp.ClearedMarkerSet}");
                        }
                        else if (r.OneDriveState is not null)
                        {
                            var od = r.OneDriveState;
                            stdout.WriteLine($"    OneDrive Installed={od.Installed} | SetupRunning={od.SetupRunning} | UninstallKey={od.UninstallKeyPresent} ({od.InstalledVersion ?? "n/a"}) | OneDriveExe={od.OneDriveExeExists} | SetupExe={od.SetupExePath} (Exists={od.SetupExeExists}) | Residue/SetupLogs={od.ResidueEligibleFileCount} files ({od.ResidueEligibleBytes}B)");
                            if (!string.IsNullOrWhiteSpace(od.ResidueBlockedReason))
                                stdout.WriteLine($"    CleanupBlocked: {od.ResidueBlockedReason}");
                            if (!string.IsNullOrWhiteSpace(od.ResidueError))
                                stdout.WriteLine($"    CleanupError: {od.ResidueError}");
                        }
                        else if (r.AppxState is not null)
                        {
                            var a = r.AppxState;
                            stdout.WriteLine($"    Package={a.PackageName} | CurrentUser={a.CurrentUserInstalled} ({a.CurrentUserVersion}) | Provisioned={a.ProvisionedInstalled} ({a.ProvisionedVersion}) | AppDataExists={a.AppDataExists}");
                        }
                    }
                    return 0;
                }

                case CliAction.Plan:
                {
                    var report = backend.Plan(cmd.Profile, catList, idList);
                    WriteJsonIfRequested(cmd.JsonOut, DebloatEngine.SerializeJson(report), writeTextFile);
                    stdout.WriteLine($"=== Jettison PLAN (Items={report.TotalItems}, WillChange={report.WillChangeItems}) ===");
                    stdout.WriteLine($"OS: {report.OS.EditionId} ({report.OS.DisplayVersion}) | Arch: {report.OS.Architecture} | Build: {report.OS.BuildString}");
                    foreach (var p in report.Items)
                    {
                        stdout.WriteLine($"- [{p.Category,-7}] {p.Id}: {p.Title}");
                        stdout.WriteLine($"    Scope: {p.Scope} | Eligible: {p.Eligible} | WillChange: {p.WillChange} | Reboot: {p.RebootRequirement} | Rollback: {p.RollbackMethod}");
                        foreach (var note in p.EligibilityNotes)
                            stdout.WriteLine($"    {note}");
                        if (p.WillChange && p.Id is "capabilities.remove-legacy-player" or "dev.unpin-store")
                            stdout.WriteLine($"    {p.RollbackNotes}");
                        foreach (var t in p.Targets)
                            stdout.WriteLine($"    Target [{t.ObjectType}] {t.Target} => {t.Action}");
                    }
                    return 0;
                }

                case CliAction.Apply:
                {
                    var resolved = backend.ResolveItems(cmd.Profile, catList, idList);
                    if (resolved.Count == 0)
                        throw new InvalidOperationException("The specified selection filters matched 0 catalog items; nothing to apply.");
                    foreach (var item in resolved)
                        if (item.Id is "capabilities.remove-legacy-player" or "dev.unpin-store")
                            stdout.WriteLine($"    {item.Title}: {item.RollbackNotes}");
                    var report = backend.Apply(cmd.Profile, catList, idList, cmd.RunId, cmd.RestartExplorer);
                    WriteJsonIfRequested(cmd.JsonOut, DebloatEngine.SerializeJson(report), writeTextFile);
                    int failedCount = CliCommandParser.CountApplyFailures(report);
                    stdout.WriteLine($"=== Jettison APPLY (RunId={report.RunId}, Snapshot={report.SnapshotAction}, Failed={failedCount}) ===");
                    foreach (var r in report.Items)
                    {
                        stdout.WriteLine($"  [{r.Category,-7}] {r.Id,-42} => {r.Status}");
                        if (r.Status == "SkippedIneligible")
                            stdout.WriteLine($"    Skipped: {r.Reason}");
                        if (r.OneDriveRecord is { } odRec && (odRec.ResidueRemovedFileCount > 0 || odRec.ResidueFailedCount > 0))
                        {
                            var cleanupLabel = OneDriveEngine.IsSetupLogsDirPath(odRec.ResidueDirPath)
                                ? "OneDrive setup logs"
                                : "OneDrive residue";
                            stdout.WriteLine($"    {cleanupLabel}: removed {odRec.ResidueRemovedFileCount} file(s) ({odRec.ResidueRemovedBytes}B), preserved={odRec.ResiduePreservedFileCount}, failed={odRec.ResidueFailedCount}");
                        }
                        if (r.AccessibilityShortcutsRecord is { Changed: true } accRec)
                            stdout.WriteLine($"    Accessibility shortcuts: marked Hidden={accRec.HiddenCount}, already hidden={accRec.AlreadyHiddenCount}, absent={accRec.MissingCount}, custom skipped={accRec.SkippedCustomCount}");
                        if (string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(r.Reason))
                            stderr.WriteLine($"    ERROR ({r.Id}): {r.Reason}");
                    }
                    if (report.HasFailures || failedCount > 0)
                    {
                        stderr.WriteLine($"ERROR: Apply completed with {failedCount} failed item(s). Snapshot: {report.SnapshotPath}");
                    }
                    else if (CliCommandParser.HasBlockingSkippedItems(report, cmd.IncludeSystem))
                    {
                        stderr.WriteLine("Some selected items could not be applied. Review skipped items above.");
                    }
                    return CliCommandParser.GetApplyExitCode(report, cmd.IncludeSystem);
                }

                case CliAction.Rollback:
                {
                    var report = backend.Rollback(cmd.RunId, cmd.Force, cmd.DryRun, cmd.RestartExplorer, idList, catList);
                    WriteJsonIfRequested(cmd.JsonOut, DebloatEngine.SerializeJson(report), writeTextFile);
                    int failedCount = CliCommandParser.CountRollbackFailures(report);
                    stdout.WriteLine($"=== Jettison ROLLBACK (RunId={report.RunId}, DryRun={report.DryRun}, Force={report.Force}, Conflicts={report.ConflictCount}, Failed={failedCount}) ===");
                    foreach (var r in report.Items)
                    {
                        stdout.WriteLine($"  [{r.Category,-7}] {r.Id,-42} => {r.Status}");
                        if (r.Operations is not null)
                        {
                            foreach (var o in r.Operations.Where(x => string.Equals(x.Status, "Conflict", StringComparison.OrdinalIgnoreCase)))
                                stdout.WriteLine($"    CONFLICT {o.FullPath}: expected {o.ExpectedKind}={o.ExpectedValue}, actual exists={o.ActualExists} {o.ActualKind}={o.ActualValue}");
                            foreach (var o in r.Operations.Where(x => string.Equals(x.Status, "Failed", StringComparison.OrdinalIgnoreCase)))
                                stderr.WriteLine($"    ERROR {o.FullPath}: {o.Message ?? "Operation failed."}");
                            if (string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(r.Note))
                                stderr.WriteLine($"    ERROR ({r.Id}): {r.Note}");
                        }
                        else if (r.Status == "ProvisioningRequired")
                            stdout.WriteLine($"    {r.Note}");
                        else if (r.Status == "ReinstallRequired")
                        {
                            if (r.Kind == "appx" && r.ProvisionedRemoved && !r.ProvisionedInstalledNow)
                                stdout.WriteLine($"    {r.Note}");
                            if (r.Kind is "windows-capability" or "onedrive-uninstall" or "optional-feature")
                                stdout.WriteLine($"    Reinstall: {r.ReinstallCommand}");
                            else
                                stdout.WriteLine($"    Reinstall: {r.ReinstallCommand} | AppDataBefore={r.AppDataExistedBefore} AppDataNow={r.AppDataExistsNow}");
                        }
                        else if (string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(r.Note))
                        {
                            stderr.WriteLine($"    ERROR ({r.Id}): {r.Note}");
                        }
                        else if (r.Status is "Conflict" or "NotReversible" && !string.IsNullOrWhiteSpace(r.Note))
                        {
                            stdout.WriteLine($"    Note: {r.Note}");
                        }
                    }
                    if (failedCount > 0)
                        stderr.WriteLine($"ERROR: Rollback completed with {failedCount} failed item(s).");
                    return CliCommandParser.GetRollbackExitCode(report);
                }
            }

            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"ERROR: {ex.Message}");
            return 1;
        }
    }

    private static void WriteJsonIfRequested(string? path, string json, Action<string, string> writeTextFile)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        writeTextFile(path, json);
    }

    private static void WriteFileDefault(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
    }
}
