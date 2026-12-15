using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Jettison.Core;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Jettison.Tests;

public sealed class OutputSafetyTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _stateDir;
    private readonly string _outsideDir;
    private readonly List<string> _junctions = [];

    public OutputSafetyTests()
    {
        var guid = Guid.NewGuid().ToString("N")[..10];
        _tempDir = Path.Combine(Path.GetTempPath(), $"jettison-output-safety-{guid}");
        _stateDir = Path.Combine(_tempDir, "runs");
        _outsideDir = Path.Combine(_tempDir, "outside");
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(_outsideDir);
    }

    public void Dispose()
    {
        for (int i = _junctions.Count - 1; i >= 0; i--)
        {
            try
            {
                if (Directory.Exists(_junctions[i]))
                    Directory.Delete(_junctions[i], recursive: false);
            }
            catch { }
        }

        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class TrackingCliDebloatBackend : ICliDebloatBackend
    {
        public CatalogDocument Catalog { get; } = new()
        {
            SchemaVersion = 1,
            Items =
            [
                new() { Id = "ui.hide-taskbar-search", Title = "Hide search", Category = "ui", Kind = "registry", Scope = "CurrentUser", RollbackMethod = "RestoreRegistrySnapshot" },
                new() { Id = "ui.show-file-extensions", Title = "Show extensions", Category = "ui", Kind = "registry", Scope = "CurrentUser", RollbackMethod = "RestoreRegistrySnapshot" }
            ]
        };

        public ProfilesDocument Profiles { get; } = new()
        {
            SchemaVersion = 1,
            Profiles =
            [
                new() { Id = "smoke", Title = "Smoke", Items = ["ui.hide-taskbar-search"] },
                new() { Id = "all", Title = "All", Categories = ["ui"] }
            ]
        };

        public int SavePresetCalls { get; private set; }
        public int ListRunsCalls { get; private set; }
        public int ScanCalls { get; private set; }
        public int PlanCalls { get; private set; }
        public int ApplyCalls { get; private set; }
        public int RollbackCalls { get; private set; }

        public (PresetDocument Preset, List<string> ValidItemIds, List<string> UnknownItemIds) LoadPreset(string filePath)
            => (new PresetDocument { Name = "fake", ItemIds = ["ui.hide-taskbar-search"] }, ["ui.hide-taskbar-search"], []);

        public PresetDocument SavePreset(string filePath, string name, IReadOnlyCollection<string> itemIds, string? description = null)
        {
            SavePresetCalls++;
            var doc = new PresetDocument
            {
                SchemaVersion = 1,
                Name = name,
                Description = description,
                CreatedAt = "2026-12-15T18:00:00+00:00",
                ItemIds = itemIds.ToList()
            };
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(filePath, DebloatEngine.SerializeJson(doc));
            return doc;
        }

        public List<CatalogItem> ResolveItems(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
            => CatalogLoader.ResolveItems(Catalog.Items, Profiles.Profiles, profileId, categories, itemIds);

        public List<RunSummary> ListRuns()
        {
            ListRunsCalls++;
            return [];
        }

        public ScanReport Scan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
        {
            ScanCalls++;
            var items = ResolveItems(profileId, categories, itemIds);
            return new ScanReport
            {
                Action = "Scan",
                Profile = profileId,
                TotalItems = items.Count,
                Items = items.Select(i => new ItemScanResult { Id = i.Id, Title = i.Title, Category = i.Category, Kind = i.Kind, Scope = i.Scope, Eligible = true }).ToList()
            };
        }

        public PlanReport Plan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
        {
            PlanCalls++;
            var items = ResolveItems(profileId, categories, itemIds);
            return new PlanReport
            {
                Action = "Plan",
                Profile = profileId,
                TotalItems = items.Count,
                WillChangeItems = items.Count,
                Items = items.Select(i => new PlanItemResult { Id = i.Id, Title = i.Title, Category = i.Category, Kind = i.Kind, Scope = i.Scope, Eligible = true, WillChange = true }).ToList()
            };
        }

        public ApplyReport Apply(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null, string? runId = null, bool restartExplorer = false)
        {
            ApplyCalls++;
            var items = ResolveItems(profileId, categories, itemIds);
            return new ApplyReport
            {
                Action = "Apply",
                Profile = profileId,
                RunId = runId ?? "fake-run",
                SnapshotAction = "Created",
                SnapshotPath = Path.Combine(DebloatEngine.DefaultStateDir, runId ?? "fake-run", ApplyJournal.SnapshotFileName),
                AnyChanged = items.Count > 0,
                Items = items.Select(i => new AppliedItemRecord { Id = i.Id, Title = i.Title, Category = i.Category, Kind = i.Kind, Scope = i.Scope, Status = "Applied", Changed = true }).ToList()
            };
        }

        public RollbackReport Rollback(string? runId = null, bool force = false, bool dryRun = false, bool restartExplorer = false, IReadOnlyCollection<string>? itemIds = null, IReadOnlyCollection<string>? categories = null)
        {
            RollbackCalls++;
            return new RollbackReport
            {
                Action = "Rollback",
                RunId = runId ?? "fake-run",
                Force = force,
                DryRun = dryRun
            };
        }
    }

    private sealed class TrackingCliStartupBackend : ICliStartupBackend
    {
        public int ListAllCalls { get; private set; }

        public List<StartupAppEntry> ListAll()
        {
            ListAllCalls++;
            return [new() { Id = "hkcu:OneDriveSetup", Name = "OneDriveSetup", Location = "HKCU\\Run", Command = "OneDrive.exe", Enabled = true }];
        }

        public bool IsElevated() => true;
        public void SetEnabled(StartupAppEntry entry, bool enabled) => entry.Enabled = enabled;
    }

    [Fact]
    public void JsonOut_CustomStateDir_SnapshotBackupAndStateDirCollisions_RejectedBeforeDispatchAndBytesUnchanged()
    {
        var (runDir, snapPath, userBakPath, defaultBakPath) = SeedRunWithBackups(_stateDir, "run-01");
        var snapBytes = File.ReadAllBytes(snapPath);
        var userBakBytes = File.ReadAllBytes(userBakPath);
        var defaultBakBytes = File.ReadAllBytes(defaultBakPath);

        string[] blockedTargets =
        [
            snapPath,
            userBakPath,
            defaultBakPath,
            _stateDir,
            _stateDir + "\\",
            runDir,
            Path.Combine(_stateDir, "future-run", ApplyJournal.SnapshotFileName),
            snapPath.Replace('\\', '/'),
            @"\\?\" + snapPath,
            snapPath + ".",
            snapPath + "::$DATA"
        ];

        string[][] commands =
        [
            ["--scan", "--profile", "smoke", "--state-dir", _stateDir],
            ["--plan", "--profile", "smoke", "--state-dir", _stateDir],
            ["--apply", "--profile", "smoke", "--run-id", "run-01", "--state-dir", _stateDir],
            ["--rollback", "--run-id", "run-01", "--dry-run", "--state-dir", _stateDir],
            ["--rollback", "--run-id", "run-01", "--force", "--state-dir", _stateDir],
            ["--list-runs", "--state-dir", _stateDir]
        ];

        foreach (var target in blockedTargets)
        {
            foreach (var baseCmd in commands)
            {
                int factoryCalls = 0;
                var stdout = new StringWriter();
                var stderr = new StringWriter();
                var args = new List<string>(baseCmd) { "--json-out", target };

                int rc = CliDispatcher.Run(
                    args.ToArray(),
                    typeof(CliCommandParser).Assembly,
                    backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
                    stdout: stdout,
                    stderr: stderr);

                Assert.Equal(1, rc);
                Assert.Equal(0, factoryCalls);
                Assert.Contains("Refusing to write --json-out", stderr.ToString());
            }
        }

        Assert.Equal(snapBytes, File.ReadAllBytes(snapPath));
        Assert.Equal(userBakBytes, File.ReadAllBytes(userBakPath));
        Assert.Equal(defaultBakBytes, File.ReadAllBytes(defaultBakPath));
    }

    [Fact]
    public void JsonOut_DefaultStateDir_RejectedBeforeDispatchEvenWithDifferentCustomStateDir()
    {
        // 1. Real default state dir path rejected across all --json-out actions including --list-startup
        string[] literalDefaultTargets =
        [
            Path.Combine(DebloatEngine.DefaultStateDir, "run-01", ApplyJournal.SnapshotFileName),
            Path.Combine(DebloatEngine.DefaultStateDir, "run-01", "start2.bin.bak"),
            DebloatEngine.DefaultStateDir,
            (Path.Combine(DebloatEngine.DefaultStateDir, "run-01", ApplyJournal.SnapshotFileName)).Replace('\\', '/'),
            @"\\?\" + Path.Combine(DebloatEngine.DefaultStateDir, "run-01", ApplyJournal.SnapshotFileName)
        ];

        foreach (var target in literalDefaultTargets)
        {
            int factoryCalls = 0;
            var stderr = new StringWriter();
            int rcScan = CliDispatcher.Run(
                ["--scan", "--state-dir", _stateDir, "--json-out", target],
                typeof(CliCommandParser).Assembly,
                backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
                stdout: new StringWriter(),
                stderr: stderr);
            Assert.Equal(1, rcScan);
            Assert.Equal(0, factoryCalls);
            Assert.Contains("Refusing to write --json-out", stderr.ToString());

            var startup = new TrackingCliStartupBackend();
            var startupErr = new StringWriter();
            int rcStartup = CliDispatcher.Run(
                ["--list-startup", "--json-out", target],
                typeof(CliCommandParser).Assembly,
                startupBackend: startup,
                stdout: new StringWriter(),
                stderr: startupErr);
            Assert.Equal(1, rcStartup);
            Assert.Equal(0, startup.ListAllCalls);
            Assert.Contains("Refusing to write --json-out", startupErr.ToString());
        }

        // 2. Isolated default state dir override with real saved files preserves exact bytes
        var fakeDefaultState = Path.Combine(_tempDir, "default-runs");
        var (_, snapPath, userBakPath, _) = SeedRunWithBackups(fakeDefaultState, "run-default");
        var snapBytes = File.ReadAllBytes(snapPath);
        var bakBytes = File.ReadAllBytes(userBakPath);

        foreach (var target in new[] { snapPath, userBakPath })
        {
            int factoryCalls = 0;
            var stderr = new StringWriter();
            int rc = CliDispatcher.RunCore(
                ["--rollback", "--run-id", "run-default", "--dry-run", "--state-dir", _stateDir, "--json-out", target],
                typeof(CliCommandParser).Assembly,
                backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
                stdout: new StringWriter(),
                stderr: stderr,
                defaultStateDirOverride: fakeDefaultState);
            Assert.Equal(1, rc);
            Assert.Equal(0, factoryCalls);
            Assert.Contains("Refusing to write --json-out", stderr.ToString());
        }

        Assert.Equal(snapBytes, File.ReadAllBytes(snapPath));
        Assert.Equal(bakBytes, File.ReadAllBytes(userBakPath));
    }

    [Fact]
    public void ExportPreset_CollidingWithDefaultStateDirOrSavedSnapshotAndBackups_RejectedBeforeDispatch()
    {
        // 1. Real default state dir paths
        foreach (var target in new[]
        {
            Path.Combine(DebloatEngine.DefaultStateDir, "run-01", ApplyJournal.SnapshotFileName),
            Path.Combine(DebloatEngine.DefaultStateDir, "run-01", "start2.bin.bak"),
            Path.Combine(DebloatEngine.DefaultStateDir, "custom-preset.json")
        })
        {
            int factoryCalls = 0;
            var stderr = new StringWriter();
            int rc = CliDispatcher.Run(
                ["--export-preset", target, "--profile", "smoke"],
                typeof(CliCommandParser).Assembly,
                backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
                stdout: new StringWriter(),
                stderr: stderr);
            Assert.Equal(1, rc);
            Assert.Equal(0, factoryCalls);
            Assert.Contains("Refusing to write --export-preset", stderr.ToString());
        }

        // 2. Isolated default state dir override with real files
        var fakeDefaultState = Path.Combine(_tempDir, "default-runs-export");
        var (_, defSnap, defUserBak, defDefaultBak) = SeedRunWithBackups(fakeDefaultState, "run-exp-01");
        var defSnapBytes = File.ReadAllBytes(defSnap);
        var defUserBakBytes = File.ReadAllBytes(defUserBak);
        var defDefaultBakBytes = File.ReadAllBytes(defDefaultBak);

        foreach (var target in new[] { defSnap, defUserBak, defDefaultBak, Path.Combine(fakeDefaultState, "new-preset.json") })
        {
            int factoryCalls = 0;
            var stderr = new StringWriter();
            int rc = CliDispatcher.RunCore(
                ["--export-preset", target, "--profile", "smoke"],
                typeof(CliCommandParser).Assembly,
                backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
                stdout: new StringWriter(),
                stderr: stderr,
                defaultStateDirOverride: fakeDefaultState);
            Assert.Equal(1, rc);
            Assert.Equal(0, factoryCalls);
            Assert.Contains("Refusing to write --export-preset", stderr.ToString());
        }

        Assert.Equal(defSnapBytes, File.ReadAllBytes(defSnap));
        Assert.Equal(defUserBakBytes, File.ReadAllBytes(defUserBak));
        Assert.Equal(defDefaultBakBytes, File.ReadAllBytes(defDefaultBak));

        // 3. Saved snapshot and backups in an arbitrary custom state dir without --state-dir flag (via public Run)
        var (_, customSnap, customUserBak, customDefaultBak) = SeedRunWithBackups(_stateDir, "run-custom-exp");
        var customSnapBytes = File.ReadAllBytes(customSnap);
        var customUserBakBytes = File.ReadAllBytes(customUserBak);
        var customDefaultBakBytes = File.ReadAllBytes(customDefaultBak);

        foreach (var target in new[] { customSnap, customUserBak, customDefaultBak })
        {
            int factoryCalls = 0;
            var stderr = new StringWriter();
            int rc = CliDispatcher.Run(
                ["--export-preset", target, "--profile", "smoke"],
                typeof(CliCommandParser).Assembly,
                backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
                stdout: new StringWriter(),
                stderr: stderr);
            Assert.Equal(1, rc);
            Assert.Equal(0, factoryCalls);
            Assert.Contains("Refusing to write --export-preset", stderr.ToString());
        }

        Assert.Equal(customSnapBytes, File.ReadAllBytes(customSnap));
        Assert.Equal(customUserBakBytes, File.ReadAllBytes(customUserBak));
        Assert.Equal(customDefaultBakBytes, File.ReadAllBytes(customDefaultBak));
    }

    [Fact]
    public void RelativePaths_ForStateDirJsonOutAndExportPreset_RejectedBeforeDispatch()
    {
        var (_, snapPath, userBakPath, _) = SeedRunWithBackups(_stateDir, "run-rel");
        var snapBytes = File.ReadAllBytes(snapPath);
        var bakBytes = File.ReadAllBytes(userBakPath);

        var cwd = Environment.CurrentDirectory;
        var relStateDir = Path.GetRelativePath(cwd, _stateDir);
        var relSnapPath = Path.GetRelativePath(cwd, snapPath);
        var relBakPath = Path.GetRelativePath(cwd, userBakPath);
        var relTraversalSnap = Path.Combine(Path.GetRelativePath(cwd, _outsideDir), "..", "runs", "run-rel", ApplyJournal.SnapshotFileName);

        // Relative --json-out with absolute --state-dir
        AssertBlockedBeforeDispatch(["--scan", "--state-dir", _stateDir, "--json-out", relSnapPath], "--json-out");
        AssertBlockedBeforeDispatch(["--rollback", "--dry-run", "--state-dir", _stateDir, "--json-out", relBakPath], "--json-out");
        AssertBlockedBeforeDispatch(["--plan", "--state-dir", _stateDir, "--json-out", relTraversalSnap], "--json-out");

        // Relative --state-dir with both relative and absolute --json-out
        AssertBlockedBeforeDispatch(["--scan", "--state-dir", relStateDir, "--json-out", relSnapPath], "--json-out");
        AssertBlockedBeforeDispatch(["--scan", "--state-dir", relStateDir, "--json-out", snapPath], "--json-out");

        // Relative --export-preset targeting saved snapshot & backup
        AssertBlockedBeforeDispatch(["--export-preset", relSnapPath, "--profile", "smoke"], "--export-preset");
        AssertBlockedBeforeDispatch(["--export-preset", relBakPath, "--profile", "smoke"], "--export-preset");
        AssertBlockedBeforeDispatch(["--export-preset", relTraversalSnap, "--profile", "smoke"], "--export-preset");

        Assert.Equal(snapBytes, File.ReadAllBytes(snapPath));
        Assert.Equal(bakBytes, File.ReadAllBytes(userBakPath));
    }

    [Fact]
    public void JunctionAliases_ToStateDirRunDirAncestorAndDanglingDefaultStateDir_RejectedBeforeDispatch()
    {
        var (runDir, snapPath, userBakPath, _) = SeedRunWithBackups(_stateDir, "run-junc");
        var snapBytes = File.ReadAllBytes(snapPath);
        var bakBytes = File.ReadAllBytes(userBakPath);

        // 1. Junction directly to custom state dir
        var juncToState = Path.Combine(_outsideDir, "junc-state");
        CreateDirectoryJunction(juncToState, _stateDir);

        AssertBlockedBeforeDispatch(
            ["--rollback", "--run-id", "run-junc", "--dry-run", "--state-dir", _stateDir, "--json-out", Path.Combine(juncToState, "run-junc", ApplyJournal.SnapshotFileName)],
            "--json-out");
        AssertBlockedBeforeDispatch(
            ["--scan", "--state-dir", _stateDir, "--json-out", Path.Combine(juncToState, "run-junc", "start2.bin.bak")],
            "--json-out");
        AssertBlockedBeforeDispatch(
            ["--apply", "--profile", "smoke", "--state-dir", _stateDir, "--json-out", Path.Combine(juncToState, "future-run", ApplyJournal.SnapshotFileName)],
            "--json-out");

        // Reverse: --state-dir passed through junction, --json-out passed via real path
        AssertBlockedBeforeDispatch(
            ["--scan", "--state-dir", juncToState, "--json-out", snapPath],
            "--json-out");

        // 2. Junction directly to run directory
        var juncToRun = Path.Combine(_outsideDir, "junc-run");
        CreateDirectoryJunction(juncToRun, runDir);

        AssertBlockedBeforeDispatch(
            ["--scan", "--state-dir", _stateDir, "--json-out", Path.Combine(juncToRun, ApplyJournal.SnapshotFileName)],
            "--json-out");
        AssertBlockedBeforeDispatch(
            ["--export-preset", Path.Combine(juncToRun, ApplyJournal.SnapshotFileName), "--profile", "smoke"],
            "--export-preset");
        AssertBlockedBeforeDispatch(
            ["--export-preset", Path.Combine(juncToRun, "start2.bin.bak"), "--profile", "smoke"],
            "--export-preset");

        // 3. Junction to ancestor directory of stateDir
        var juncToAncestor = Path.Combine(_outsideDir, "junc-parent");
        CreateDirectoryJunction(juncToAncestor, _tempDir);

        AssertBlockedBeforeDispatch(
            ["--plan", "--state-dir", _stateDir, "--json-out", Path.Combine(juncToAncestor, "runs", "run-junc", ApplyJournal.SnapshotFileName)],
            "--json-out");

        // 4. Dangling junction to a non-existent default state dir
        var nonExistentDefaultState = Path.Combine(_tempDir, "not-yet-created-default-runs");
        var juncDangling = Path.Combine(_outsideDir, "junc-dangling-default");
        CreateDirectoryJunction(juncDangling, nonExistentDefaultState);

        int factoryCalls = 0;
        var errJson = new StringWriter();
        int rcJson = CliDispatcher.RunCore(
            ["--scan", "--json-out", Path.Combine(juncDangling, "run-01", ApplyJournal.SnapshotFileName)],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
            stdout: new StringWriter(),
            stderr: errJson,
            defaultStateDirOverride: nonExistentDefaultState);
        Assert.Equal(1, rcJson);
        Assert.Equal(0, factoryCalls);
        Assert.Contains("Refusing to write --json-out", errJson.ToString());

        var errPreset = new StringWriter();
        int rcPreset = CliDispatcher.RunCore(
            ["--export-preset", Path.Combine(juncDangling, "run-01", "preset.json"), "--profile", "smoke"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
            stdout: new StringWriter(),
            stderr: errPreset,
            defaultStateDirOverride: nonExistentDefaultState);
        Assert.Equal(1, rcPreset);
        Assert.Equal(0, factoryCalls);
        Assert.Contains("Refusing to write --export-preset", errPreset.ToString());

        Assert.Equal(snapBytes, File.ReadAllBytes(snapPath));
        Assert.Equal(bakBytes, File.ReadAllBytes(userBakPath));
    }

    [Fact]
    public void NtfsHardlinkAliases_ToSnapshotAndBackupFiles_RejectedBeforeDispatchAndBytesUnchanged()
    {
        var (_, snapPath, userBakPath, defaultBakPath) = SeedRunWithBackups(_stateDir, "run-hl");
        var snapBytes = File.ReadAllBytes(snapPath);
        var userBakBytes = File.ReadAllBytes(userBakPath);
        var defaultBakBytes = File.ReadAllBytes(defaultBakPath);

        var snapHardlink = Path.Combine(_outsideDir, "report-hardlink.json");
        var userBakHardlink = Path.Combine(_outsideDir, "user-bak-hardlink.json");
        var defaultBakHardlink = Path.Combine(_outsideDir, "default-bak-hardlink.json");
        CreateHardLink(snapHardlink, snapPath);
        CreateHardLink(userBakHardlink, userBakPath);
        CreateHardLink(defaultBakHardlink, defaultBakPath);

        var juncToOutside = Path.Combine(_tempDir, "junc-outside");
        CreateDirectoryJunction(juncToOutside, _outsideDir);
        var hardlinkThroughJunction = Path.Combine(juncToOutside, "report-hardlink.json");

        string[] hardlinkTargets =
        [
            snapHardlink,
            userBakHardlink,
            defaultBakHardlink,
            hardlinkThroughJunction,
            snapHardlink + ".",
            snapHardlink + "::$DATA"
        ];

        foreach (var target in hardlinkTargets)
        {
            AssertBlockedBeforeDispatch(["--rollback", "--run-id", "run-hl", "--dry-run", "--state-dir", _stateDir, "--json-out", target], "--json-out");
            AssertBlockedBeforeDispatch(["--scan", "--state-dir", _stateDir, "--json-out", target], "--json-out");
            AssertBlockedBeforeDispatch(["--apply", "--profile", "smoke", "--state-dir", _stateDir, "--json-out", target], "--json-out");

            // Also blocked via --export-preset (both public Run and with defaultStateDirOverride)
            AssertBlockedBeforeDispatch(["--export-preset", target, "--profile", "smoke"], "--export-preset");

            int factoryCalls = 0;
            var errDef = new StringWriter();
            int rcDef = CliDispatcher.RunCore(
                ["--export-preset", target, "--profile", "smoke"],
                typeof(CliCommandParser).Assembly,
                backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
                stdout: new StringWriter(),
                stderr: errDef,
                defaultStateDirOverride: _stateDir);
            Assert.Equal(1, rcDef);
            Assert.Equal(0, factoryCalls);
            Assert.Contains("Refusing to write --export-preset", errDef.ToString());
        }

        Assert.Equal(snapBytes, File.ReadAllBytes(snapPath));
        Assert.Equal(userBakBytes, File.ReadAllBytes(userBakPath));
        Assert.Equal(defaultBakBytes, File.ReadAllBytes(defaultBakPath));
    }

    [Fact]
    public void EdgeRecoveryBackupFiles_RejectedBeforeDispatch()
    {
        var policyBase = Path.Combine(Environment.SystemDirectory, "IntegratedServicesRegionPolicySet.json");
        foreach (var suffix in new[] { ".JettisonOriginal", ".JettisonPending", ".JettisonTemp", ".JettisonLock" })
        {
            var target = policyBase + suffix;
            AssertBlockedBeforeDispatch(["--scan", "--json-out", target], "--json-out");
            AssertBlockedBeforeDispatch(["--export-preset", target, "--profile", "smoke"], "--export-preset");
        }
    }

    [Fact]
    public void RegularReportsAndPresetExports_OutsideStateDirectories_ContinueToWorkCleanly()
    {
        var (_, snapPath, _, _) = SeedRunWithBackups(_stateDir, "run-ok");
        var snapBytes = File.ReadAllBytes(snapPath);

        var backend = new TrackingCliDebloatBackend();
        var startup = new TrackingCliStartupBackend();

        // 1. Standard VM-style reports outside stateDir
        var scanOut = Path.Combine(_outsideDir, "01-scan.json");
        var planOut = Path.Combine(_outsideDir, "01-plan.json");
        var applyOut = Path.Combine(_outsideDir, "02-apply.json");
        var rbOut = Path.Combine(_outsideDir, "05-rb-dry.json");
        var runsOut = Path.Combine(_outsideDir, "runs-list.json");
        var startupOut = Path.Combine(_outsideDir, "startup.json");
        var presetOut = Path.Combine(_outsideDir, "my-preset.json");

        // 2. Sibling paths sharing the stateDir string prefix (must NOT false-positive)
        var siblingPrefixFile = _stateDir + "-report.json";
        var siblingPrefixDirFile = Path.Combine(_stateDir + "2", "report.json");

        // 3. Safe junction pointing to an outside reports directory (must NOT false-positive)
        var safeReportsDir = Path.Combine(_outsideDir, "reports-real");
        Directory.CreateDirectory(safeReportsDir);
        var safeJunction = Path.Combine(_outsideDir, "reports-junc");
        CreateDirectoryJunction(safeJunction, safeReportsDir);
        var safeJunctionOut = Path.Combine(safeJunction, "via-safe-junction.json");

        // 4. Harmless hardlink between two files BOTH outside any state dir (must NOT false-positive)
        var regularFileA = Path.Combine(_outsideDir, "regular-a.json");
        var regularFileB = Path.Combine(_outsideDir, "regular-b.json");
        File.WriteAllText(regularFileA, "{}");
        CreateHardLink(regularFileB, regularFileA);

        // 5. Existing regular report named snapshot.json outside stateDir containing a ScanReport (not an Apply snapshot)
        var outsideSnapshotNamedReport = Path.Combine(_outsideDir, ApplyJournal.SnapshotFileName);
        File.WriteAllText(outsideSnapshotNamedReport, DebloatEngine.SerializeJson(new ScanReport { Action = "Scan" }));

        Assert.Equal(0, CliDispatcher.Run(["--scan", "--profile", "all", "--include-system", "--state-dir", _stateDir, "--json-out", scanOut], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--plan", "--profile", "all", "--include-system", "--state-dir", _stateDir, "--json-out", planOut], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--apply", "--profile", "all", "--include-system", "--run-id", "vm-01", "--restart-explorer", "--state-dir", _stateDir, "--json-out", applyOut], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        // Re-writing an existing regular ApplyReport file outside stateDir must still succeed
        Assert.Equal(0, CliDispatcher.Run(["--apply", "--profile", "smoke", "--run-id", "vm-02", "--state-dir", _stateDir, "--json-out", applyOut], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--rollback", "--run-id", "vm-01", "--dry-run", "--state-dir", _stateDir, "--json-out", rbOut], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--list-runs", "--state-dir", _stateDir, "--json-out", runsOut], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--list-startup", "--json-out", startupOut], typeof(CliCommandParser).Assembly, startupBackend: startup, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--export-preset", presetOut, "--profile", "smoke"], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        // Overwriting an existing regular preset must still succeed
        Assert.Equal(0, CliDispatcher.Run(["--export-preset", presetOut, "--profile", "all"], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));

        Assert.Equal(0, CliDispatcher.Run(["--scan", "--state-dir", _stateDir, "--json-out", siblingPrefixFile], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--scan", "--state-dir", _stateDir, "--json-out", siblingPrefixDirFile], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--scan", "--state-dir", _stateDir, "--json-out", safeJunctionOut], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--scan", "--state-dir", _stateDir, "--json-out", regularFileB], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));
        Assert.Equal(0, CliDispatcher.Run(["--scan", "--state-dir", _stateDir, "--json-out", outsideSnapshotNamedReport], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: new StringWriter(), stderr: new StringWriter()));

        Assert.True(File.Exists(scanOut));
        Assert.True(File.Exists(planOut));
        Assert.True(File.Exists(applyOut));
        Assert.True(File.Exists(rbOut));
        Assert.True(File.Exists(runsOut));
        Assert.True(File.Exists(startupOut));
        Assert.True(File.Exists(presetOut));
        Assert.True(File.Exists(siblingPrefixFile));
        Assert.True(File.Exists(siblingPrefixDirFile));
        Assert.True(File.Exists(Path.Combine(safeReportsDir, "via-safe-junction.json")));
        Assert.Contains("\"Action\": \"Scan\"", File.ReadAllText(regularFileA));
        Assert.Contains("\"Action\": \"Scan\"", File.ReadAllText(outsideSnapshotNamedReport));
        Assert.Equal(2, backend.ApplyCalls);
        Assert.Equal(2, backend.SavePresetCalls);
        Assert.Equal(1, startup.ListAllCalls);
        Assert.Equal(snapBytes, File.ReadAllBytes(snapPath));
    }

    private static void AssertBlockedBeforeDispatch(string[] args, string expectedOption)
    {
        int factoryCalls = 0;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int rc = CliDispatcher.Run(
            args,
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => { factoryCalls++; return new TrackingCliDebloatBackend(); },
            stdout: stdout,
            stderr: stderr);

        Assert.Equal(1, rc);
        Assert.Equal(0, factoryCalls);
        Assert.Contains($"Refusing to write {expectedOption}", stderr.ToString());
    }

    private static (string RunDir, string SnapshotPath, string UserBackupPath, string DefaultBackupPath) SeedRunWithBackups(string stateDir, string runId)
    {
        string runDir;
        string snapPath;
        using (var journal = new ApplyJournal(stateDir, runId))
        {
            runDir = journal.RunDir;
            snapPath = journal.SnapshotPath;
            journal.Save(new ApplyReport
            {
                SchemaVersion = 1,
                Action = "Apply",
                Profile = "smoke",
                RunId = runId,
                Timestamp = "2026-12-15T18:00:00+00:00",
                OS = new OsInfo
                {
                    ProductName = "Windows 11 Pro",
                    EditionId = "Professional",
                    Build = 26300,
                    UBR = 9457,
                    BuildString = "26300.9457",
                    Architecture = "Arm64"
                },
                AnyChanged = true,
                SnapshotPath = snapPath,
                SnapshotAction = "Created",
                Items =
                [
                    new AppliedItemRecord
                    {
                        Id = "ui.hide-taskbar-search",
                        Title = "Hide search",
                        Category = "ui",
                        Kind = "registry",
                        Scope = "CurrentUser",
                        Status = "Applied",
                        Changed = true
                    }
                ]
            });
        }

        var userBakPath = Path.Combine(runDir, "start2.bin.bak");
        var defaultBakPath = Path.Combine(runDir, "default-start2.bin.bak");
        File.WriteAllBytes(userBakPath, [0x01, 0x02, 0x03, 0x04, 0xAA, 0xBB]);
        File.WriteAllBytes(defaultBakPath, [0x10, 0x20, 0x30, 0x40, 0xCC, 0xDD]);
        return (runDir, snapPath, userBakPath, defaultBakPath);
    }

    private static void CreateHardLink(string newLinkPath, string existingFilePath)
    {
        if (!CreateHardLinkW(newLinkPath, existingFilePath, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateHardLinkW failed: '{newLinkPath}' -> '{existingFilePath}'");
    }

    private void CreateDirectoryJunction(string junctionPath, string targetDir)
    {
        Directory.CreateDirectory(junctionPath);
        _junctions.Add(junctionPath);

        var fullTarget = Path.GetFullPath(targetDir).TrimEnd('\\');
        var substituteName = @"\??\" + fullTarget;
        var printName = fullTarget;

        var subBytes = Encoding.Unicode.GetBytes(substituteName);
        var printBytes = Encoding.Unicode.GetBytes(printName);
        ushort reparseDataLength = checked((ushort)(8 + subBytes.Length + 2 + printBytes.Length + 2));

        var buffer = new byte[8 + reparseDataLength];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), 0xA0000003u); // IO_REPARSE_TAG_MOUNT_POINT
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4, 2), reparseDataLength);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10, 2), checked((ushort)subBytes.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12, 2), checked((ushort)(subBytes.Length + 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14, 2), checked((ushort)printBytes.Length));
        subBytes.CopyTo(buffer, 16);
        printBytes.CopyTo(buffer, 16 + subBytes.Length + 2);

        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_ALL = 0x00000007;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;

        using var handle = CreateFileW(
            junctionPath,
            GENERIC_WRITE,
            FILE_SHARE_ALL,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            IntPtr.Zero);

        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to open directory for junction: {junctionPath}");

        if (!DeviceIoControl(handle, FSCTL_SET_REPARSE_POINT, buffer, (uint)buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"FSCTL_SET_REPARSE_POINT failed for junction: {junctionPath}");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);
}
