using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class CliValidationTests
{
    private static readonly List<CatalogItem> SampleItems =
    [
        new() { Id = "ui.hide-taskbar-search", Title = "Hide search", Category = "ui", Kind = "registry", Scope = "CurrentUser", RollbackMethod = "RestoreRegistrySnapshot" },
        new() { Id = "ui.show-file-extensions", Title = "Show extensions", Category = "ui", Kind = "registry", Scope = "CurrentUser", RollbackMethod = "RestoreRegistrySnapshot" },
        new() { Id = "privacy.disable-telemetry", Title = "Disable telemetry", Category = "privacy", Kind = "registry", Scope = "Machine", RequiresElevation = true, RollbackMethod = "RestoreRegistrySnapshot" },
        new() { Id = "appx.remove-bing-news", Title = "Remove Bing News", Category = "appx", Kind = "appx", Scope = "CurrentUser+Provisioned", RequiresElevation = true, PackageName = "Microsoft.BingNews", RollbackMethod = "ReinstallRequired" }
    ];

    private static readonly List<ProfileDefinition> SampleProfiles =
    [
        new() { Id = "smoke", Title = "Smoke", Items = ["ui.hide-taskbar-search", "appx.remove-bing-news"] },
        new() { Id = "ui-safe", Title = "UI Safe", Categories = ["ui"] },
        new() { Id = "all", Title = "All", Categories = ["ui", "privacy", "appx"] }
    ];

    private sealed class FakeCliDebloatBackend : ICliDebloatBackend
    {
        public CatalogDocument Catalog { get; } = new() { SchemaVersion = 1, Items = [.. SampleItems] };
        public ProfilesDocument Profiles { get; } = new() { SchemaVersion = 1, Profiles = [.. SampleProfiles] };

        public int LoadPresetCalls { get; private set; }
        public int SavePresetCalls { get; private set; }
        public int ScanCalls { get; private set; }
        public int PlanCalls { get; private set; }
        public int ApplyCalls { get; private set; }
        public int RollbackCalls { get; private set; }

        public string? LastProfile { get; private set; }
        public IReadOnlyCollection<string>? LastCategories { get; private set; }
        public IReadOnlyCollection<string>? LastItemIds { get; private set; }
        public string? LastRunId { get; private set; }
        public bool LastForce { get; private set; }
        public bool LastDryRun { get; private set; }
        public bool LastRestartExplorer { get; private set; }

        public Func<string, (PresetDocument, List<string>, List<string>)>? LoadPresetHandler { get; set; }
        public Func<ApplyReport>? ApplyResultFactory { get; set; }
        public Func<RollbackReport>? RollbackResultFactory { get; set; }

        public (PresetDocument Preset, List<string> ValidItemIds, List<string> UnknownItemIds) LoadPreset(string filePath)
        {
            LoadPresetCalls++;
            if (LoadPresetHandler is not null)
                return LoadPresetHandler(filePath);
            return (new PresetDocument { Name = "fake-preset", ItemIds = ["ui.hide-taskbar-search", "appx.remove-bing-news"] },
                ["ui.hide-taskbar-search", "appx.remove-bing-news"],
                []);
        }

        public PresetDocument SavePreset(string filePath, string name, IReadOnlyCollection<string> itemIds, string? description = null)
        {
            SavePresetCalls++;
            LastItemIds = itemIds;
            return new PresetDocument
            {
                Name = name,
                Description = description,
                ItemIds = itemIds.ToList()
            };
        }

        public List<CatalogItem> ResolveItems(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
            => CatalogLoader.ResolveItems(Catalog.Items, Profiles.Profiles, profileId, categories, itemIds);

        public List<RunSummary> ListRuns() => [];

        public ScanReport Scan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
        {
            ScanCalls++;
            LastProfile = profileId;
            LastCategories = categories;
            LastItemIds = itemIds;
            var items = ResolveItems(profileId, categories, itemIds);
            return new ScanReport
            {
                Profile = profileId,
                TotalItems = items.Count,
                Items = items.Select(i => new ItemScanResult { Id = i.Id, Title = i.Title, Category = i.Category, Kind = i.Kind, Scope = i.Scope, Eligible = true }).ToList()
            };
        }

        public PlanReport Plan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
        {
            PlanCalls++;
            LastProfile = profileId;
            LastCategories = categories;
            LastItemIds = itemIds;
            var items = ResolveItems(profileId, categories, itemIds);
            return new PlanReport
            {
                Profile = profileId,
                TotalItems = items.Count,
                WillChangeItems = items.Count,
                Items = items.Select(i => new PlanItemResult { Id = i.Id, Title = i.Title, Category = i.Category, Kind = i.Kind, Scope = i.Scope, Eligible = true, WillChange = true }).ToList()
            };
        }

        public ApplyReport Apply(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null, string? runId = null, bool restartExplorer = false)
        {
            ApplyCalls++;
            LastProfile = profileId;
            LastCategories = categories;
            LastItemIds = itemIds;
            LastRunId = runId;
            LastRestartExplorer = restartExplorer;
            if (ApplyResultFactory is not null)
                return ApplyResultFactory();
            var items = ResolveItems(profileId, categories, itemIds);
            return new ApplyReport
            {
                Profile = profileId,
                RunId = runId ?? "fake-run",
                SnapshotAction = "Created",
                AnyChanged = items.Count > 0,
                Items = items.Select(i => new AppliedItemRecord { Id = i.Id, Title = i.Title, Category = i.Category, Kind = i.Kind, Scope = i.Scope, Status = "Applied", Changed = true }).ToList()
            };
        }

        public RollbackReport Rollback(string? runId = null, bool force = false, bool dryRun = false, bool restartExplorer = false, IReadOnlyCollection<string>? itemIds = null, IReadOnlyCollection<string>? categories = null)
        {
            RollbackCalls++;
            LastRunId = runId;
            LastForce = force;
            LastDryRun = dryRun;
            LastRestartExplorer = restartExplorer;
            LastItemIds = itemIds;
            LastCategories = categories;
            if (RollbackResultFactory is not null)
                return RollbackResultFactory();
            return new RollbackReport
            {
                RunId = runId ?? "fake-run",
                Force = force,
                DryRun = dryRun
            };
        }
    }

    private sealed class FakeCliStartupBackend : ICliStartupBackend
    {
        public int SetEnabledCalls { get; private set; }
        public bool Elevated { get; set; } = true;
        public List<StartupAppEntry> Entries { get; } =
        [
            new() { Id = "hkcu:OneDriveSetup", Name = "OneDriveSetup", Location = "HKCU\\Run", Command = "OneDrive.exe", Enabled = true }
        ];

        public List<StartupAppEntry> ListAll() => Entries;
        public bool IsElevated() => Elevated;

        public void SetEnabled(StartupAppEntry entry, bool enabled)
        {
            SetEnabledCalls++;
            entry.Enabled = enabled;
        }
    }

    // -------------------------------------------------------------------------
    // 1. CatalogLoader.ResolveItems: explicit empty input, dedup, intersection
    // -------------------------------------------------------------------------

    [Fact]
    public void CatalogLoader_ResolveItems_RejectsExplicitEmptyItemIdsAndCategories()
    {
        Assert.Throws<ArgumentException>(() =>
            CatalogLoader.ResolveItems(SampleItems, SampleProfiles, itemIds: Array.Empty<string>()));

        Assert.Throws<ArgumentException>(() =>
            CatalogLoader.ResolveItems(SampleItems, SampleProfiles, categories: Array.Empty<string>()));

        Assert.Throws<ArgumentException>(() =>
            CatalogLoader.ResolveItems(SampleItems, SampleProfiles, profileId: "smoke", itemIds: Array.Empty<string>()));

        Assert.Throws<ArgumentException>(() =>
            CatalogLoader.ResolveItems(SampleItems, SampleProfiles, itemIds: ["   "]));

        Assert.Throws<ArgumentException>(() =>
            CatalogLoader.ResolveItems(SampleItems, SampleProfiles, categories: [""]));
    }

    [Fact]
    public void CatalogLoader_ResolveItems_OmittedNullFiltersStillReturnAllItems()
    {
        var all = CatalogLoader.ResolveItems(SampleItems, SampleProfiles);
        Assert.Equal(SampleItems.Count, all.Count);
    }

    [Fact]
    public void CatalogLoader_ResolveItems_DeduplicatesItemIdsCaseInsensitivelyInStableOrder()
    {
        var resolved = CatalogLoader.ResolveItems(
            SampleItems,
            SampleProfiles,
            itemIds: ["appx.remove-bing-news", "UI.HIDE-TASKBAR-SEARCH", "APPX.REMOVE-BING-NEWS", "ui.hide-taskbar-search"]);

        Assert.Equal(
            ["appx.remove-bing-news", "ui.hide-taskbar-search"],
            resolved.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void CatalogLoader_ResolveItems_IntersectsProfileCategoriesAndItemIds()
    {
        // Profile 'smoke' = { ui.hide-taskbar-search, appx.remove-bing-news }
        var profAndItem = CatalogLoader.ResolveItems(
            SampleItems,
            SampleProfiles,
            profileId: "smoke",
            itemIds: ["ui.show-file-extensions", "UI.HIDE-TASKBAR-SEARCH", "ui.hide-taskbar-search"]);

        Assert.Equal(["ui.hide-taskbar-search"], profAndItem.Select(i => i.Id).ToArray());

        var catAndItem = CatalogLoader.ResolveItems(
            SampleItems,
            SampleProfiles,
            categories: ["appx"],
            itemIds: ["ui.hide-taskbar-search", "appx.remove-bing-news", "APPX.REMOVE-BING-NEWS"]);

        Assert.Equal(["appx.remove-bing-news"], catAndItem.Select(i => i.Id).ToArray());

        var profCatAndItem = CatalogLoader.ResolveItems(
            SampleItems,
            SampleProfiles,
            profileId: "smoke",
            categories: ["ui"],
            itemIds: ["appx.remove-bing-news", "ui.hide-taskbar-search"]);

        Assert.Equal(["ui.hide-taskbar-search"], profCatAndItem.Select(i => i.Id).ToArray());

        var disjoint = CatalogLoader.ResolveItems(
            SampleItems,
            SampleProfiles,
            profileId: "ui-safe",
            categories: ["appx"]);
        Assert.Empty(disjoint);
    }

    [Fact]
    public void CatalogLoader_ResolveItems_ValidatesUnknownItemIdEvenWhenOtherFiltersAreSet()
    {
        Assert.Throws<ArgumentException>(() =>
            CatalogLoader.ResolveItems(
                SampleItems,
                SampleProfiles,
                profileId: "smoke",
                itemIds: ["ui.hide-taskbar-search", "unknown.typo.id"]));
    }

    // -------------------------------------------------------------------------
    // 2. CLI Parsing & Fail-Closed Option Validation
    // -------------------------------------------------------------------------

    [Fact]
    public void Parse_RejectsBareApplyAndAllowsExplicitScopesIncludingProfileAll()
    {
        var bare = CliCommandParser.Parse(["--apply"]);
        Assert.False(bare.Success);
        Assert.Contains("--profile all", bare.ErrorMessage ?? "");

        var bareWithRunId = CliCommandParser.Parse(["--apply", "--run-id", "r1", "--restart-explorer"]);
        Assert.False(bareWithRunId.Success);

        var profileAll = CliCommandParser.Parse(["--apply", "--profile", "all"]);
        Assert.True(profileAll.Success);
        Assert.Equal(CliAction.Apply, profileAll.Command!.Action);
        Assert.Equal("all", profileAll.Command.Profile);

        var byCategory = CliCommandParser.Parse(["--apply", "--category", "ui"]);
        Assert.True(byCategory.Success);

        var byItem = CliCommandParser.Parse(["--apply", "--item", "ui.hide-taskbar-search"]);
        Assert.True(byItem.Success);

        var byPreset = CliCommandParser.Parse(["--apply", "--preset", "custom.json"]);
        Assert.True(byPreset.Success);
    }

    [Theory]
    [InlineData("--apply", "--profile", "recommended", "--dry-run")]
    [InlineData("--scan", "--dry-run")]
    [InlineData("--plan", "--dry-run")]
    [InlineData("--apply", "--profile", "recommended", "--force")]
    [InlineData("--scan", "--force")]
    [InlineData("--scan", "--restart-explorer")]
    [InlineData("--plan", "--restart-explorer")]
    [InlineData("--scan", "--run-id", "r1")]
    [InlineData("--plan", "--run-id", "r1")]
    [InlineData("--rollback", "--profile", "recommended")]
    [InlineData("--list-profiles", "--include-system")]
    [InlineData("--list-profiles", "--profile", "recommended")]
    [InlineData("--list-profiles", "--json-out", "out.json")]
    [InlineData("--list-items", "--json-out", "out.json")]
    [InlineData("--list-runs", "--profile", "recommended")]
    [InlineData("--list-startup", "--category", "ui")]
    [InlineData("--disable-startup", "OneDriveSetup", "--dry-run")]
    [InlineData("--help", "--profile", "recommended")]
    [InlineData("--version", "--json-out", "out.json")]
    public void Parse_RejectsIncompatibleOptions(params string[] args)
    {
        var result = CliCommandParser.Parse(args);
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public void Parse_ApplyWithDryRun_PointsUserToPlan()
    {
        var result = CliCommandParser.Parse(["--apply", "--profile", "ui-safe", "--dry-run"]);
        Assert.False(result.Success);
        Assert.Contains("--plan", result.ErrorMessage ?? "");
    }

    [Theory]
    [InlineData("--scan", "--apply", "--profile", "ui-safe")]
    [InlineData("--plan", "--apply", "--profile", "ui-safe")]
    [InlineData("--apply", "--rollback", "--profile", "ui-safe")]
    [InlineData("--help", "--apply", "--profile", "ui-safe")]
    [InlineData("--apply", "--profile", "ui-safe", "--help")]
    [InlineData("--version", "--scan")]
    [InlineData("--list-profiles", "--list-items")]
    [InlineData("--disable-startup", "Foo", "--enable-startup", "Foo")]
    [InlineData("--apply", "--apply", "--profile", "ui-safe")]
    [InlineData("--export-preset", "p.json", "--scan")]
    public void Parse_RejectsConflictingOrDuplicateActions(params string[] args)
    {
        var result = CliCommandParser.Parse(args);
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Theory]
    [InlineData("--scan", "--profile", "ui-safe", "--profile", "all")]
    [InlineData("--rollback", "--run-id", "a", "--run-id", "b")]
    [InlineData("--scan", "--preset", "a.json", "--preset", "b.json")]
    [InlineData("--scan", "--json-out", "a.json", "--json-out", "b.json")]
    [InlineData("--list-runs", "--state-dir", "a", "--state-dir", "b")]
    [InlineData("--scan", "--profile")]
    [InlineData("--scan", "--profile", "   ")]
    [InlineData("--profile", "--scan")]
    [InlineData("--apply", "--item", "")]
    public void Parse_RejectsDuplicateSingleOptionsAndMissingOrEmptyValues(params string[] args)
    {
        var result = CliCommandParser.Parse(args);
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public void Parse_DeduplicatesRepeatedItemsAndCategoriesInStableOrder()
    {
        var result = CliCommandParser.Parse([
            "--plan",
            "--category", "privacy",
            "--category", "UI",
            "--category", "PRIVACY",
            "--item", "appx.remove-bing-news",
            "--item", "ui.hide-taskbar-search",
            "--item", "APPX.REMOVE-BING-NEWS"
        ]);

        Assert.True(result.Success);
        Assert.Equal(["privacy", "UI"], result.Command!.Categories);
        Assert.Equal(["appx.remove-bing-news", "ui.hide-taskbar-search"], result.Command.ItemIds);
    }

    [Fact]
    public void IsCliInvocation_DistinguishesCliFlagsFromGuiArgs()
    {
        Assert.True(CliCommandParser.IsCliInvocation(["--apply", "--profile", "ui-safe"]));
        Assert.True(CliCommandParser.IsCliInvocation(["--dry-run"]));
        Assert.True(CliCommandParser.IsCliInvocation(["--profile", "recommended"]));
        Assert.False(CliCommandParser.IsCliInvocation([]));
        Assert.False(CliCommandParser.IsCliInvocation(["--ui-theme", "dark", "--ui-lang", "en", "--ui-section", "catalog", "--ui-screenshot", "shot.png"]));
        Assert.False(CliCommandParser.IsCliInvocation(["--edge", "--ui-lang", "ru"]));
    }

    // -------------------------------------------------------------------------
    // 3. Preset + Item filter combination
    // -------------------------------------------------------------------------

    [Fact]
    public void CombinePresetAndItemIds_IntersectsAndDeduplicatesWithoutAppendingDuplicates()
    {
        var combined = CliCommandParser.CombinePresetAndItemIds(
            presetValidIds: ["ui.hide-taskbar-search", "appx.remove-bing-news", "UI.HIDE-TASKBAR-SEARCH"],
            explicitItemIds: ["appx.remove-bing-news", "ui.show-file-extensions", "APPX.REMOVE-BING-NEWS"],
            catalogItemsForValidation: SampleItems);

        Assert.Equal(["appx.remove-bing-news"], combined);

        // Disjoint preset + item fails closed
        Assert.Throws<InvalidOperationException>(() =>
            CliCommandParser.CombinePresetAndItemIds(
                presetValidIds: ["ui.hide-taskbar-search"],
                explicitItemIds: ["ui.show-file-extensions"],
                catalogItemsForValidation: SampleItems));

        // Unknown explicit item still throws ArgumentException
        Assert.Throws<ArgumentException>(() =>
            CliCommandParser.CombinePresetAndItemIds(
                presetValidIds: ["ui.hide-taskbar-search"],
                explicitItemIds: ["does.not.exist"],
                catalogItemsForValidation: SampleItems));
    }

    // -------------------------------------------------------------------------
    // 4. Fake-Engine Dispatch Verification (No OS Mutations)
    // -------------------------------------------------------------------------

    [Fact]
    public void Dispatch_InvalidOptionsNeverConstructOrInvokeBackend()
    {
        int factoryCalls = 0;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int rcDryApply = CliDispatcher.Run(
            ["--apply", "--profile", "ui-safe", "--dry-run"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => { factoryCalls++; return new FakeCliDebloatBackend(); },
            stdout: stdout,
            stderr: stderr);
        Assert.Equal(1, rcDryApply);
        Assert.Equal(0, factoryCalls);

        int rcBareApply = CliDispatcher.Run(
            ["--apply"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => { factoryCalls++; return new FakeCliDebloatBackend(); },
            stdout: stdout,
            stderr: stderr);
        Assert.Equal(1, rcBareApply);
        Assert.Equal(0, factoryCalls);

        int rcConflictAction = CliDispatcher.Run(
            ["--scan", "--apply", "--profile", "all"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => { factoryCalls++; return new FakeCliDebloatBackend(); },
            stdout: stdout,
            stderr: stderr);
        Assert.Equal(1, rcConflictAction);
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public void Dispatch_ApplyWithEmptyFilterIntersectionFailsClosedBeforeMutating()
    {
        var backend = new FakeCliDebloatBackend();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int rc = CliDispatcher.Run(
            ["--apply", "--profile", "ui-safe", "--category", "appx"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: stdout,
            stderr: stderr);

        Assert.Equal(1, rc);
        Assert.Equal(0, backend.ApplyCalls);
        Assert.Contains("0 catalog items", stderr.ToString());
    }

    [Fact]
    public void Dispatch_RollbackWithDisjointPresetAndItemFailsClosedBeforeRollingBack()
    {
        var backend = new FakeCliDebloatBackend();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int rc = CliDispatcher.Run(
            ["--rollback", "--run-id", "r1", "--preset", "p.json", "--item", "ui.show-file-extensions"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: stdout,
            stderr: stderr);

        Assert.Equal(1, rc);
        Assert.Equal(1, backend.LoadPresetCalls);
        Assert.Equal(0, backend.RollbackCalls);
        Assert.Contains("0 catalog items", stderr.ToString());
    }

    [Fact]
    public void Dispatch_ValidVmScriptCommandsPassExactParametersToBackend()
    {
        var backend = new FakeCliDebloatBackend();
        var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        bool? capturedIncludeSystem = null;

        int rcApply = CliDispatcher.Run(
            ["--apply", "--profile", "all", "--include-system", "--run-id", "vm-01", "--restart-explorer", "--json-out", "apply.json"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, inc) => { capturedIncludeSystem = inc; return backend; },
            stdout: stdout,
            stderr: stderr,
            writeTextFile: (p, c) => written[p] = c);

        Assert.Equal(0, rcApply);
        Assert.True(capturedIncludeSystem);
        Assert.Equal(1, backend.ApplyCalls);
        Assert.Equal("all", backend.LastProfile);
        Assert.Equal("vm-01", backend.LastRunId);
        Assert.True(backend.LastRestartExplorer);
        Assert.True(written.ContainsKey("apply.json"));

        int rcRbDry = CliDispatcher.Run(
            ["--rollback", "--run-id", "vm-01", "--dry-run", "--json-out", "rb-dry.json"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: stdout,
            stderr: stderr,
            writeTextFile: (p, c) => written[p] = c);

        Assert.Equal(0, rcRbDry);
        Assert.Equal(1, backend.RollbackCalls);
        Assert.True(backend.LastDryRun);
        Assert.False(backend.LastForce);
        Assert.Equal("vm-01", backend.LastRunId);
        Assert.True(written.ContainsKey("rb-dry.json"));

        int rcRbForce = CliDispatcher.Run(
            ["--rollback", "--run-id", "vm-01", "--force", "--restart-explorer"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: stdout,
            stderr: stderr);

        Assert.Equal(0, rcRbForce);
        Assert.Equal(2, backend.RollbackCalls);
        Assert.False(backend.LastDryRun);
        Assert.True(backend.LastForce);
        Assert.True(backend.LastRestartExplorer);

        var startup = new FakeCliStartupBackend();
        int rcStartup = CliDispatcher.Run(
            ["--disable-startup", "OneDriveSetup"],
            typeof(CliCommandParser).Assembly,
            startupBackend: startup,
            stdout: stdout,
            stderr: stderr);
        Assert.Equal(0, rcStartup);
        Assert.Equal(1, startup.SetEnabledCalls);
        Assert.False(startup.Entries[0].Enabled);
    }

    [Fact]
    public void Dispatch_ApplyWithDuplicateItemsAndPresetPassesDeduplicatedIntersection()
    {
        var backend = new FakeCliDebloatBackend();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int rc = CliDispatcher.Run(
            [
                "--apply",
                "--preset", "p.json",
                "--item", "appx.remove-bing-news",
                "--item", "APPX.REMOVE-BING-NEWS",
                "--item", "ui.show-file-extensions",
                "--run-id", "dedup-01"
            ],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: stdout,
            stderr: stderr);

        Assert.Equal(0, rc);
        Assert.Equal(1, backend.ApplyCalls);
        Assert.Equal(["appx.remove-bing-news"], backend.LastItemIds);
    }

    // -------------------------------------------------------------------------
    // 5. Exit Codes for Failed vs Conflict vs Mixed Rollback & Apply
    // -------------------------------------------------------------------------

    [Fact]
    public void RollbackExitCode_Returns1ForFailures_2ForConflictsOnly_1ForMixed_0ForClean()
    {
        // Clean
        var clean = new RollbackReport
        {
            RunId = "r0",
            ConflictCount = 0,
            Items = [new() { Id = "ui.hide-taskbar-search", Status = "Restored" }]
        };
        Assert.Equal(0, CliCommandParser.GetRollbackExitCode(clean));

        // Conflict only -> 2
        var conflictOnly = new RollbackReport
        {
            RunId = "r1",
            ConflictCount = 1,
            Items = [new() { Id = "ui.hide-taskbar-search", Status = "Conflict", Note = "External edit" }]
        };
        Assert.Equal(2, CliCommandParser.GetRollbackExitCode(conflictOnly));

        // Failure only (ConflictCount=0) -> 1
        var failedOnly = new RollbackReport
        {
            RunId = "r2",
            ConflictCount = 0,
            Items = [new() { Id = "dev.hide-inetpub", Status = "Failed", Note = "Access denied" }]
        };
        Assert.Equal(1, CliCommandParser.GetRollbackExitCode(failedOnly));

        // Failure even if legacy engine incremented ConflictCount -> still 1
        var failedWithLegacyConflictCount = new RollbackReport
        {
            RunId = "r3",
            ConflictCount = 1,
            Items = [new() { Id = "dev.hide-inetpub", Status = "Failed", Note = "I/O error" }]
        };
        Assert.Equal(1, CliCommandParser.GetRollbackExitCode(failedWithLegacyConflictCount));

        // Mixed Conflict + Failed -> 1 (failures take precedence over conflicts)
        var mixed = new RollbackReport
        {
            RunId = "r4",
            ConflictCount = 1,
            Items =
            [
                new() { Id = "ui.hide-taskbar-search", Status = "Conflict", Note = "External edit" },
                new() { Id = "dev.hide-inetpub", Status = "Failed", Note = "I/O error" }
            ]
        };
        Assert.Equal(1, CliCommandParser.GetRollbackExitCode(mixed));

        // Operation-level Failed -> 1
        var opFailed = new RollbackReport
        {
            RunId = "r5",
            ConflictCount = 0,
            Items =
            [
                new()
                {
                    Id = "ui.hide-taskbar-search",
                    Status = "Restored",
                    Operations = [new() { FullPath = "HKCU:\\Test", Status = "Failed", Message = "Write denied" }]
                }
            ]
        };
        Assert.Equal(1, CliCommandParser.GetRollbackExitCode(opFailed));
    }

    [Fact]
    public void Dispatch_RollbackExitCodesMatchFailureConflictAndMixedReports()
    {
        var backend = new FakeCliDebloatBackend();

        // 1. Failure-only rollback returns exit code 1 and writes error to stderr
        backend.RollbackResultFactory = () => new RollbackReport
        {
            RunId = "rb-fail",
            ConflictCount = 0,
            Items = [new() { Id = "dev.hide-inetpub", Category = "dev", Status = "Failed", Note = "Sharing violation" }]
        };
        var out1 = new StringWriter();
        var err1 = new StringWriter();
        int rc1 = CliDispatcher.Run(["--rollback", "--run-id", "rb-fail"], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: out1, stderr: err1);
        Assert.Equal(1, rc1);
        Assert.Contains("Sharing violation", err1.ToString());

        // 2. Mixed conflict + failure returns exit code 1 (not 2)
        backend.RollbackResultFactory = () => new RollbackReport
        {
            RunId = "rb-mixed",
            ConflictCount = 1,
            Items =
            [
                new() { Id = "ui.hide-taskbar-search", Category = "ui", Status = "Conflict", Note = "Modified externally" },
                new() { Id = "dev.hide-inetpub", Category = "dev", Status = "Failed", Note = "Sharing violation" }
            ]
        };
        var out2 = new StringWriter();
        var err2 = new StringWriter();
        int rc2 = CliDispatcher.Run(["--rollback", "--run-id", "rb-mixed"], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: out2, stderr: err2);
        Assert.Equal(1, rc2);
        Assert.Contains("failed item", err2.ToString());

        // 3. Conflict-only returns exit code 2
        backend.RollbackResultFactory = () => new RollbackReport
        {
            RunId = "rb-conflict",
            ConflictCount = 1,
            Items = [new() { Id = "ui.hide-taskbar-search", Category = "ui", Status = "Conflict", Note = "Modified externally" }]
        };
        var out3 = new StringWriter();
        var err3 = new StringWriter();
        int rc3 = CliDispatcher.Run(["--rollback", "--run-id", "rb-conflict"], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: out3, stderr: err3);
        Assert.Equal(2, rc3);
    }

    [Fact]
    public void ApplyExitCode_Returns1ForFailedItemsEvenWithoutHasFailuresFlag()
    {
        var report = new ApplyReport
        {
            RunId = "ap-fail",
            HasFailures = false,
            FailedCount = 0,
            Items = [new() { Id = "ui.hide-taskbar-search", Category = "ui", Status = "Failed", Reason = "Disk full" }]
        };
        Assert.Equal(1, CliCommandParser.GetApplyExitCode(report, includeSystem: false));

        var backend = new FakeCliDebloatBackend { ApplyResultFactory = () => report };
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int rc = CliDispatcher.Run(["--apply", "--profile", "ui-safe"], typeof(CliCommandParser).Assembly, (_, _) => backend, stdout: stdout, stderr: stderr);
        Assert.Equal(1, rc);
        Assert.Contains("Disk full", stderr.ToString());
    }

    // -------------------------------------------------------------------------
    // 6. Version Fallback (No stale 0.2.0)
    // -------------------------------------------------------------------------

    [Fact]
    public void FormatVersion_StripsBuildMetadataAndNeverFallsBackToStale020()
    {
        Assert.Equal("0.8.0", CliCommandParser.FormatVersion("0.8.0+865a0a9", new Version(0, 8, 0, 0)));
        Assert.Equal("0.8.0", CliCommandParser.FormatVersion(null, new Version(0, 8, 0, 0)));
        Assert.Equal("1.2.0", CliCommandParser.FormatVersion("", new Version(1, 2)));
        Assert.Equal("unknown", CliCommandParser.FormatVersion(null, null));
        Assert.Equal("unknown", CliCommandParser.FormatVersion("   ", new Version(0, 0, 0, 0)));
        Assert.Equal("unknown", CliCommandParser.FormatVersion("+onlymetadata", null));
        Assert.NotEqual("0.2.0", CliCommandParser.FormatVersion(null, null));
    }

    [Fact]
    public void Dispatch_VersionCommandOutputsResolvedVersion()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int rc = CliDispatcher.Run(["--version"], typeof(CliCommandParser).Assembly, stdout: stdout, stderr: stderr);

        Assert.Equal(0, rc);
        Assert.StartsWith("Jettison ", stdout.ToString());
        Assert.DoesNotContain("0.2.0", stdout.ToString());
    }

    // -------------------------------------------------------------------------
    // 7. Standard-user Appx ProvisioningUnknown CLI Output vs Plan
    // -------------------------------------------------------------------------

    [Fact]
    public void Dispatch_Scan_StandardUserUnverifiedAppxProvisioningMatchesPlanAndDoesNotClaimAbsent()
    {
        var unknownEngine = new DebloatEngine
        {
            IsElevatedOverride = false,
            QueryPackages = (packages, _) => packages.ToDictionary(
                p => p,
                p => new AppxItemState
                {
                    PackageName = p,
                    CurrentUserInstalled = false,
                    ProvisionedInstalled = false,
                    ProvisioningUnknown = true
                },
                StringComparer.OrdinalIgnoreCase)
        };

        var appxItem = Assert.Single(unknownEngine.ResolveItems(itemIds: ["appx.remove-bing-news"]));
        Assert.True(appxItem.RemoveProvisioned);
        Assert.False(string.IsNullOrWhiteSpace(appxItem.PackageName));

        var plan = unknownEngine.Plan(itemIds: ["appx.remove-bing-news"]);
        var provisionedTarget = Assert.Single(
            Assert.Single(plan.Items).Targets,
            t => t.ObjectType == "AppxProvisionedPackage (NewUsers)");
        Assert.Equal("Unknown (run as administrator to check provisioning)", provisionedTarget.Action);

        var planOut = new StringWriter();
        var planErr = new StringWriter();
        int rcPlan = CliDispatcher.Run(
            ["--plan", "--item", "appx.remove-bing-news"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => new DebloatEngineCliBackend(unknownEngine),
            stdout: planOut,
            stderr: planErr);

        Assert.Equal(0, rcPlan);
        Assert.Empty(planErr.ToString());
        Assert.Contains(
            $"Target [AppxProvisionedPackage (NewUsers)] {appxItem.PackageName} => {provisionedTarget.Action}",
            planOut.ToString());

        var scanOut = new StringWriter();
        var scanErr = new StringWriter();
        int rcScan = CliDispatcher.Run(
            ["--scan", "--item", "appx.remove-bing-news"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => new DebloatEngineCliBackend(unknownEngine),
            stdout: scanOut,
            stderr: scanErr);

        Assert.Equal(0, rcScan);
        Assert.Empty(scanErr.ToString());
        Assert.Contains($"Provisioned={provisionedTarget.Action}", scanOut.ToString());
        Assert.DoesNotContain("Provisioned=False", scanOut.ToString());

        var verifiedAbsentEngine = new DebloatEngine
        {
            IsElevatedOverride = true,
            QueryPackages = (packages, _) => packages.ToDictionary(
                p => p,
                p => new AppxItemState
                {
                    PackageName = p,
                    CurrentUserInstalled = false,
                    ProvisionedInstalled = false,
                    ProvisioningUnknown = false
                },
                StringComparer.OrdinalIgnoreCase)
        };

        var absentOut = new StringWriter();
        var absentErr = new StringWriter();
        int rcAbsent = CliDispatcher.Run(
            ["--scan", "--item", "appx.remove-bing-news"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => new DebloatEngineCliBackend(verifiedAbsentEngine),
            stdout: absentOut,
            stderr: absentErr);

        Assert.Equal(0, rcAbsent);
        Assert.Empty(absentErr.ToString());
        Assert.Contains("Provisioned=False ()", absentOut.ToString());
        Assert.DoesNotContain("Unknown (run as administrator to check provisioning)", absentOut.ToString());

        var verifiedInstalledEngine = new DebloatEngine
        {
            IsElevatedOverride = true,
            QueryPackages = (packages, _) => packages.ToDictionary(
                p => p,
                p => new AppxItemState
                {
                    PackageName = p,
                    CurrentUserInstalled = false,
                    ProvisionedInstalled = true,
                    ProvisionedVersion = "4.0.0.0",
                    ProvisioningUnknown = false
                },
                StringComparer.OrdinalIgnoreCase)
        };

        var installedOut = new StringWriter();
        var installedErr = new StringWriter();
        int rcInstalled = CliDispatcher.Run(
            ["--scan", "--item", "appx.remove-bing-news"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => new DebloatEngineCliBackend(verifiedInstalledEngine),
            stdout: installedOut,
            stderr: installedErr);

        Assert.Equal(0, rcInstalled);
        Assert.Empty(installedErr.ToString());
        Assert.Contains("Provisioned=True (4.0.0.0)", installedOut.ToString());
    }

    // -------------------------------------------------------------------------
    // 8. Startup Elevation Pre-Validation Across Identically Named HKCU + HKLM Pair
    // -------------------------------------------------------------------------

    [Fact]
    public void Dispatch_StartupToggle_UnauthorizedMixedHkcuAndHklmPairPerformsZeroWrites()
    {
        var startup = new FakeCliStartupBackend { Elevated = false };
        startup.Entries.Clear();
        startup.Entries.Add(new StartupAppEntry
        {
            Id = "HKCU_Run:SharedApp",
            Name = "SharedApp",
            Location = "HKCU_Run",
            Command = "shared.exe",
            RequiresElevation = false,
            Enabled = true
        });
        startup.Entries.Add(new StartupAppEntry
        {
            Id = "HKLM_Run:SharedApp",
            Name = "SharedApp",
            Location = "HKLM_Run",
            Command = "shared.exe",
            RequiresElevation = true,
            Enabled = true
        });

        var disableOut = new StringWriter();
        var disableErr = new StringWriter();
        int rcDisable = CliDispatcher.Run(
            ["--disable-startup", "SharedApp"],
            typeof(CliCommandParser).Assembly,
            startupBackend: startup,
            stdout: disableOut,
            stderr: disableErr);

        Assert.Equal(1, rcDisable);
        Assert.Equal(0, startup.SetEnabledCalls);
        Assert.True(startup.Entries[0].Enabled);
        Assert.True(startup.Entries[1].Enabled);
        Assert.Empty(disableOut.ToString());
        Assert.Contains("Administrator elevation", disableErr.ToString());

        startup.Entries[0].Enabled = false;
        startup.Entries[1].Enabled = false;

        var enableOut = new StringWriter();
        var enableErr = new StringWriter();
        int rcEnable = CliDispatcher.Run(
            ["--enable-startup", "SharedApp"],
            typeof(CliCommandParser).Assembly,
            startupBackend: startup,
            stdout: enableOut,
            stderr: enableErr);

        Assert.Equal(1, rcEnable);
        Assert.Equal(0, startup.SetEnabledCalls);
        Assert.False(startup.Entries[0].Enabled);
        Assert.False(startup.Entries[1].Enabled);
        Assert.Empty(enableOut.ToString());
        Assert.Contains("Administrator elevation", enableErr.ToString());

        // Targeting the HKCU entry specifically by its unique ID remains allowed for standard users.
        var hkcuOnlyOut = new StringWriter();
        var hkcuOnlyErr = new StringWriter();
        int rcHkcuOnly = CliDispatcher.Run(
            ["--enable-startup", "HKCU_Run:SharedApp"],
            typeof(CliCommandParser).Assembly,
            startupBackend: startup,
            stdout: hkcuOnlyOut,
            stderr: hkcuOnlyErr);

        Assert.Equal(0, rcHkcuOnly);
        Assert.Equal(1, startup.SetEnabledCalls);
        Assert.True(startup.Entries[0].Enabled);
        Assert.False(startup.Entries[1].Enabled);
        Assert.Empty(hkcuOnlyErr.ToString());
    }

    // -------------------------------------------------------------------------
    // 9. Historical / Retired Preset IDs on Rollback
    // -------------------------------------------------------------------------

    [Fact]
    public void Dispatch_RollbackWithRetiredPresetItemAlone_UsesOriginalIdWithoutCatalogWarning()
    {
        var backend = new FakeCliDebloatBackend
        {
            LoadPresetHandler = _ => (
                new PresetDocument { Name = "retired-only", ItemIds = ["dev.show-hidden-files"] },
                [],
                ["dev.show-hidden-files"])
        };

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int rc = CliDispatcher.Run(
            ["--rollback", "--run-id", "r1", "--preset", "retired.json"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: stdout,
            stderr: stderr);

        Assert.Equal(0, rc);
        Assert.Equal(1, backend.LoadPresetCalls);
        Assert.Equal(1, backend.RollbackCalls);
        Assert.Equal(["dev.show-hidden-files"], backend.LastItemIds);
        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public void Dispatch_RollbackWithMixedPreset_PreservesOriginalIdsAndIntersections()
    {
        var backend = new FakeCliDebloatBackend
        {
            LoadPresetHandler = _ => (
                new PresetDocument
                {
                    Name = "mixed",
                    ItemIds = ["dev.show-hidden-files", "ui.hide-taskbar-search", "DEV.SHOW-HIDDEN-FILES"]
                },
                ["ui.hide-taskbar-search"],
                ["dev.show-hidden-files"])
        };

        // 1. Mixed preset alone preserves both retired and current IDs without warning.
        var out1 = new StringWriter();
        var err1 = new StringWriter();
        int rc1 = CliDispatcher.Run(
            ["--rollback", "--run-id", "r1", "--preset", "mixed.json"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: out1,
            stderr: err1);

        Assert.Equal(0, rc1);
        Assert.Equal(1, backend.RollbackCalls);
        Assert.Equal(["dev.show-hidden-files", "ui.hide-taskbar-search"], backend.LastItemIds);
        Assert.Empty(err1.ToString());

        // 2. Mixed preset + matching retired --item preserves the intersection.
        var out2 = new StringWriter();
        var err2 = new StringWriter();
        int rc2 = CliDispatcher.Run(
            ["--rollback", "--run-id", "r1", "--preset", "mixed.json", "--item", "dev.show-hidden-files"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: out2,
            stderr: err2);

        Assert.Equal(0, rc2);
        Assert.Equal(2, backend.RollbackCalls);
        Assert.Equal(["dev.show-hidden-files"], backend.LastItemIds);
        Assert.Empty(err2.ToString());

        // 3. Mixed preset + disjoint --item fails closed before invoking rollback.
        var out3 = new StringWriter();
        var err3 = new StringWriter();
        int rc3 = CliDispatcher.Run(
            ["--rollback", "--run-id", "r1", "--preset", "mixed.json", "--item", "ui.show-file-extensions"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: out3,
            stderr: err3);

        Assert.Equal(1, rc3);
        Assert.Equal(2, backend.RollbackCalls);
        Assert.Contains("0 catalog items", err3.ToString());
    }

    [Fact]
    public void Dispatch_ApplyWithRetiredOnlyPreset_StillFailsClosedWithWarning()
    {
        var backend = new FakeCliDebloatBackend
        {
            LoadPresetHandler = _ => (
                new PresetDocument { Name = "retired-only", ItemIds = ["dev.show-hidden-files"] },
                [],
                ["dev.show-hidden-files"])
        };

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int rc = CliDispatcher.Run(
            ["--apply", "--preset", "retired.json"],
            typeof(CliCommandParser).Assembly,
            backendFactory: (_, _) => backend,
            stdout: stdout,
            stderr: stderr);

        Assert.Equal(1, rc);
        Assert.Equal(0, backend.ApplyCalls);
        Assert.Contains("WARNING:", stderr.ToString());
        Assert.Contains("0 known catalog items", stderr.ToString());
    }
}
