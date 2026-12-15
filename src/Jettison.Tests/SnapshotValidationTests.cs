using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Jettison.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Jettison.Tests;

public sealed class SnapshotValidationTests : IDisposable
{
    private readonly string _regRoot;
    private readonly string _tempDir;
    private readonly string _stateDir;
    private readonly string _catalogPath;
    private readonly List<string> _junctions = [];

    public SnapshotValidationTests()
    {
        var guid = Guid.NewGuid().ToString("N")[..10];
        _regRoot = $@"Software\JettisonUnitTests\SnapshotValidation\{guid}";
        _tempDir = Path.Combine(Path.GetTempPath(), $"jettison-snap-val-{guid}");
        _stateDir = Path.Combine(_tempDir, "runs");
        _catalogPath = Path.Combine(_tempDir, "catalog.json");
        Directory.CreateDirectory(_tempDir);
        using var k = Registry.CurrentUser.CreateSubKey(_regRoot, writable: true);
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

        try { Registry.CurrentUser.DeleteSubKeyTree(_regRoot, throwOnMissingSubKey: false); } catch { }
        try
        {
            using var parent = Registry.CurrentUser.OpenSubKey(@"Software\JettisonUnitTests\SnapshotValidation", writable: false);
            if (parent is not null && parent.SubKeyCount == 0 && parent.ValueCount == 0)
                Registry.CurrentUser.DeleteSubKey(@"Software\JettisonUnitTests\SnapshotValidation", throwOnMissingSubKey: false);
        }
        catch { }
        try
        {
            using var rootParent = Registry.CurrentUser.OpenSubKey(@"Software\JettisonUnitTests", writable: false);
            if (rootParent is not null && rootParent.SubKeyCount == 0 && rootParent.ValueCount == 0)
                Registry.CurrentUser.DeleteSubKey(@"Software\JettisonUnitTests", throwOnMissingSubKey: false);
        }
        catch { }
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Rollback_ValidItemAndInconsistentSecondItem_WritesNeitherEvenWithForce(bool reverseOrder, bool force)
    {
        var firstKey = $@"{_regRoot}\Item1";
        var secondKey = $@"{_regRoot}\Item2";
        var victimKey = $@"{_regRoot}\UnrelatedVictim";

        RegistryEngine.WriteValue("HKCU", firstKey, "SettingA", "DWord", "1");
        RegistryEngine.WriteValue("HKCU", victimKey, "Important", "DWord", "42");

        WriteTestCatalog($$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.first",
                  "title": "First valid registry item",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(firstKey)}}, "valueName": "SettingA", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                },
                {
                  "id": "test.second",
                  "title": "Second registry item",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(secondKey)}}, "valueName": "SettingB", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                }
              ]
            }
            """);

        var validFirst = new AppliedItemRecord
        {
            Id = "test.first",
            Title = "First valid registry item",
            Category = "ui",
            Kind = "registry",
            Scope = "CurrentUser",
            Status = "Applied",
            Changed = true,
            Operations =
            [
                new AppliedRegistryOpRecord
                {
                    Hive = "HKCU",
                    SubKey = firstKey,
                    FullPath = $@"HKCU:\{firstKey}\SettingA",
                    ValueName = "SettingA",
                    Status = "Applied",
                    Changed = true,
                    KeyExistedBefore = true,
                    ExistingAncestorSubKey = firstKey,
                    ValueExistedBefore = true,
                    OriginalKind = "DWord",
                    OriginalValue = "0",
                    AppliedKind = "DWord",
                    AppliedValue = "1"
                }
            ]
        };

        // Tampered second item redirects rollback to an unrelated HKCU value.
        var tamperedSecond = new AppliedItemRecord
        {
            Id = "test.second",
            Title = "Second registry item",
            Category = "ui",
            Kind = "registry",
            Scope = "CurrentUser",
            Status = "Applied",
            Changed = true,
            Operations =
            [
                new AppliedRegistryOpRecord
                {
                    Hive = "HKCU",
                    SubKey = victimKey,
                    FullPath = $@"HKCU:\{victimKey}\Important",
                    ValueName = "Important",
                    Status = "Applied",
                    Changed = true,
                    KeyExistedBefore = true,
                    ExistingAncestorSubKey = victimKey,
                    ValueExistedBefore = true,
                    OriginalKind = "DWord",
                    OriginalValue = "999",
                    AppliedKind = "DWord",
                    AppliedValue = "42"
                }
            ]
        };

        string runId = $"mixed-{(reverseOrder ? "rev" : "fwd")}-{(force ? "force" : "safe")}";
        List<AppliedItemRecord> items = reverseOrder
            ? [tamperedSecond, validFirst]
            : [validFirst, tamperedSecond];
        SaveSnapshot(runId, items);

        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath);

        Assert.Throws<InvalidDataException>(() => engine.Rollback(runId: runId, force: force, dryRun: true));
        Assert.Throws<InvalidDataException>(() => engine.Rollback(runId: runId, force: force, dryRun: false));

        // Neither the valid first item nor the unrelated victim target may be modified.
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", firstKey, "SettingA").ValueSerialized);
        Assert.Equal("42", RegistryEngine.ReadState("HKCU", victimKey, "Important").ValueSerialized);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rollback_ValidRegistryItemFollowedByTamperedStartPins_WritesNeitherEvenWithForce(bool force)
    {
        var firstKey = $@"{_regRoot}\BeforeStartPins";
        RegistryEngine.WriteValue("HKCU", firstKey, "Flag", "DWord", "1");

        var victimFile = Path.Combine(_tempDir, "victim-target.bin");
        var victimBytes = "untouched-victim-file"u8.ToArray();
        File.WriteAllBytes(victimFile, victimBytes);

        WriteTestCatalog($$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.first",
                  "title": "First valid registry item",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(firstKey)}}, "valueName": "Flag", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                },
                {
                  "id": "hardening.clear-start-menu-pins",
                  "title": "Clear Start Menu pins",
                  "category": "hardening",
                  "kind": "start-pins",
                  "risk": "medium",
                  "scope": "CurrentUser+Machine",
                  "requiresElevation": true,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 22000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreStartPinsBackup"
                }
              ]
            }
            """);

        string runId = force ? "startpins-tamper-force" : "startpins-tamper-safe";
        var runDir = Path.Combine(_stateDir, runId);
        Directory.CreateDirectory(runDir);
        var backupPath = Path.Combine(runDir, "start2.bin.bak");
        var backupBytes = "attacker-controlled-bytes"u8.ToArray();
        File.WriteAllBytes(backupPath, backupBytes);

        var items = new List<AppliedItemRecord>
        {
            new()
            {
                Id = "test.first",
                Title = "First valid registry item",
                Category = "ui",
                Kind = "registry",
                Scope = "CurrentUser",
                Status = "Applied",
                Changed = true,
                Operations =
                [
                    new AppliedRegistryOpRecord
                    {
                        Hive = "HKCU",
                        SubKey = firstKey,
                        FullPath = $@"HKCU:\{firstKey}\Flag",
                        ValueName = "Flag",
                        Status = "Applied",
                        Changed = true,
                        KeyExistedBefore = true,
                        ExistingAncestorSubKey = firstKey,
                        ValueExistedBefore = true,
                        OriginalKind = "DWord",
                        OriginalValue = "0",
                        AppliedKind = "DWord",
                        AppliedValue = "1"
                    }
                ]
            },
            new()
            {
                Id = "hardening.clear-start-menu-pins",
                Title = "Clear Start Menu pins",
                Category = "hardening",
                Kind = "start-pins",
                Scope = "CurrentUser+Machine",
                Status = "Applied",
                Changed = true,
                StartPinsRecord = new AppliedStartPinsRecord
                {
                    UserStartBinPath = victimFile,
                    DefaultStartBinPath = StartMenuPinsEngine.GetDefaultProfileStartBinPath(),
                    BackupFilePath = backupPath,
                    Changed = true,
                    Status = "Applied",
                    UserBinExistedBefore = true,
                    OriginalUserBinSize = backupBytes.Length,
                    OriginalUserBinSha256 = StartMenuPinsEngine.ComputeSha256(backupBytes),
                    DefaultBinExistedBefore = false,
                    DefaultBinWritten = false
                }
            }
        };
        SaveSnapshot(runId, items);

        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath)
        {
            IsElevatedOverride = true
        };

        Assert.Throws<InvalidDataException>(() => engine.Rollback(runId: runId, force: force, dryRun: false));
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", firstKey, "Flag").ValueSerialized);
        Assert.Equal(victimBytes, File.ReadAllBytes(victimFile));
    }

    [Fact]
    public void Rollback_ValidRegistryItemAndTamperedTaskItem_NeverWritesOrInvokesSetTasks()
    {
        var firstKey = $@"{_regRoot}\BeforeTask";
        RegistryEngine.WriteValue("HKCU", firstKey, "Flag", "DWord", "1");

        WriteTestCatalog($$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.first",
                  "title": "First valid registry item",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(firstKey)}}, "valueName": "Flag", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                },
                {
                  "id": "tasks.disable-maps-updates",
                  "title": "Disable Maps tasks",
                  "category": "tasks",
                  "kind": "scheduled-task",
                  "risk": "low",
                  "scope": "Machine",
                  "requiresElevation": true,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 22000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreScheduledTaskSnapshot",
                  "taskOperations": [
                    { "taskPath": "\\Microsoft\\Windows\\Maps\\", "taskName": "MapsUpdateTask", "desiredState": "Disabled" }
                  ]
                }
              ]
            }
            """);

        SaveSnapshot("task-tamper", [
            new AppliedItemRecord
            {
                Id = "test.first",
                Title = "First valid registry item",
                Category = "ui",
                Kind = "registry",
                Scope = "CurrentUser",
                Status = "Applied",
                Changed = true,
                Operations =
                [
                    new AppliedRegistryOpRecord
                    {
                        Hive = "HKCU",
                        SubKey = firstKey,
                        FullPath = $@"HKCU:\{firstKey}\Flag",
                        ValueName = "Flag",
                        Status = "Applied",
                        Changed = true,
                        KeyExistedBefore = true,
                        ExistingAncestorSubKey = firstKey,
                        ValueExistedBefore = true,
                        OriginalKind = "DWord",
                        OriginalValue = "0",
                        AppliedKind = "DWord",
                        AppliedValue = "1"
                    }
                ]
            },
            new AppliedItemRecord
            {
                Id = "tasks.disable-maps-updates",
                Title = "Disable Maps tasks",
                Category = "tasks",
                Kind = "scheduled-task",
                Scope = "Machine",
                Status = "Applied",
                Changed = true,
                TaskOperations =
                [
                    new AppliedTaskOpRecord
                    {
                        TaskPath = @"\Microsoft\Windows\Windows Defender\",
                        TaskName = "Windows Defender Scheduled Scan",
                        FullPath = @"\Microsoft\Windows\Windows Defender\Windows Defender Scheduled Scan",
                        Status = "Applied",
                        Changed = true,
                        ExistedBefore = true,
                        OriginalState = "Ready",
                        AppliedState = "Disabled"
                    }
                ]
            }
        ]);

        bool setTasksCalled = false;
        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath)
        {
            IsElevatedOverride = true,
            QueryTasks = () => [new() { TaskPath = @"\Microsoft\Windows\Windows Defender\", TaskName = "Windows Defender Scheduled Scan", State = "Disabled" }],
            SetTasks = _ => setTasksCalled = true
        };

        Assert.Throws<InvalidDataException>(() => engine.Rollback(runId: "task-tamper", force: true, dryRun: false));
        Assert.False(setTasksCalled);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", firstKey, "Flag").ValueSerialized);
    }

    [Fact]
    public void StartPins_CanonicalDestinationsBackupsReparsePointsAndHardlinks_ValidatedStrictly()
    {
        var catalog = CatalogLoader.LoadCatalog().Items;
        var runDir = Path.Combine(_stateDir, "pins-valid");
        var userDir = Path.Combine(_tempDir, "UserLocalState");
        var defaultDir = Path.Combine(_tempDir, "DefaultLocalState");
        Directory.CreateDirectory(runDir);
        Directory.CreateDirectory(userDir);
        Directory.CreateDirectory(defaultDir);

        var expectedUserBin = Path.Combine(userDir, "start2.bin");
        var expectedDefaultBin = Path.Combine(defaultDir, "start2.bin");
        var userBackup = Path.Combine(runDir, "start2.bin.bak");
        var defaultBackup = Path.Combine(runDir, "default-start2.bin.bak");

        var userBytes = "orig-user-bin"u8.ToArray();
        var defaultBytes = "orig-default-bin"u8.ToArray();
        File.WriteAllBytes(expectedUserBin, StartMenuPinsEngine.LoadBlankTemplateBytes());
        File.WriteAllBytes(expectedDefaultBin, StartMenuPinsEngine.LoadBlankTemplateBytes());
        File.WriteAllBytes(userBackup, userBytes);
        File.WriteAllBytes(defaultBackup, defaultBytes);

        AppliedItemRecord MakePinsItem(Action<AppliedStartPinsRecord>? mutate = null)
        {
            var sp = new AppliedStartPinsRecord
            {
                UserStartBinPath = expectedUserBin,
                DefaultStartBinPath = expectedDefaultBin,
                BackupFilePath = userBackup,
                DefaultBackupFilePath = defaultBackup,
                Changed = true,
                Status = "Applied",
                UserBinExistedBefore = true,
                OriginalUserBinSize = userBytes.Length,
                OriginalUserBinSha256 = StartMenuPinsEngine.ComputeSha256(userBytes),
                DefaultBinExistedBefore = true,
                DefaultBinWritten = true,
                OriginalDefaultBinSha256 = StartMenuPinsEngine.ComputeSha256(defaultBytes),
                PolicyKeyExistedBefore = true,
                PolicyExistingAncestor = StartMenuPinsEngine.PolicySubKey,
                PolicyValueExistedBefore = false,
                MarkerKeyExistedBefore = false,
                MarkerExistingAncestor = "Software",
                MarkerValueExistedBefore = false
            };
            mutate?.Invoke(sp);
            return new AppliedItemRecord
            {
                Id = "hardening.clear-start-menu-pins",
                Title = "Clear Start Menu pins",
                Category = "hardening",
                Kind = "start-pins",
                Scope = "CurrentUser+Machine",
                Status = "Applied",
                Changed = true,
                StartPinsRecord = sp
            };
        }

        // 1. Valid canonical record passes.
        SnapshotValidation.ValidateInternal([MakePinsItem()], catalog, runDir,
            currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin);

        // 2. Changed user profile / redirected destinations fail.
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.UserStartBinPath = Path.Combine(_tempDir, "OtherUser", "start2.bin"))],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.DefaultStartBinPath = Path.Combine(_tempDir, "OtherDefault", "start2.bin"))],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.UserStartBinPath = expectedUserBin + "::$DATA")],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.UserStartBinPath = expectedUserBin + ".")],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));

        // 3. Invalid backup locations, traversal, unexpected backup when absent, or invalid hashes fail.
        var outsideBackup = Path.Combine(_tempDir, "start2.bin.bak");
        File.WriteAllBytes(outsideBackup, userBytes);
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.BackupFilePath = outsideBackup)],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.BackupFilePath = Path.Combine(runDir, "..", "pins-valid", "start2.bin.bak"))],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.DefaultBackupFilePath = Path.Combine(runDir, "other.bak"))],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => { sp.UserBinExistedBefore = false; sp.BackupFilePath = userBackup; })],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.OriginalUserBinSha256 = "not-a-sha256")],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.PolicyExistingAncestor = @"SOFTWARE\Unrelated")],
            catalog, runDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));

        // 4. Outer Changed=false while StartPinsRecord.Changed=true fails (blocks ownership/elevation bypass).
        var bypassedOuter = MakePinsItem();
        bypassedOuter.Changed = false;
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.ValidateInternal(
            [bypassedOuter], catalog, runDir,
            currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));

        // 5. Reparse point (junction) on user destination ancestor fails with IOException.
        var realTargetDir = Path.Combine(_tempDir, "RealLocalState");
        Directory.CreateDirectory(realTargetDir);
        var juncUserDir = Path.Combine(_tempDir, "JuncLocalState");
        CreateDirectoryJunction(juncUserDir, realTargetDir);
        var juncUserBin = Path.Combine(juncUserDir, "start2.bin");
        Assert.Throws<IOException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp => sp.UserStartBinPath = juncUserBin)],
            catalog, runDir, currentUserStartBinOverride: juncUserBin, defaultProfileStartBinOverride: expectedDefaultBin));

        // 6. Reparse point (junction) on runDir fails with IOException.
        var juncRunDir = Path.Combine(_tempDir, "junc-run");
        CreateDirectoryJunction(juncRunDir, runDir);
        Assert.Throws<IOException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp =>
            {
                sp.BackupFilePath = Path.Combine(juncRunDir, "start2.bin.bak");
                sp.DefaultBackupFilePath = Path.Combine(juncRunDir, "default-start2.bin.bak");
            })],
            catalog, juncRunDir, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));

        // 7. Reparse point at backup file itself (directory junction at start2.bin.bak) fails with IOException.
        var runDirBadBak = Path.Combine(_stateDir, "pins-bad-bak");
        Directory.CreateDirectory(runDirBadBak);
        var bakJunction = Path.Combine(runDirBadBak, "start2.bin.bak");
        CreateDirectoryJunction(bakJunction, realTargetDir);
        Assert.Throws<IOException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem(sp =>
            {
                sp.BackupFilePath = bakJunction;
                sp.DefaultBinWritten = false;
                sp.DefaultBinExistedBefore = false;
                sp.DefaultBackupFilePath = null;
            })],
            catalog, runDirBadBak, currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));

        // 8. NTFS hardlink at destination start2.bin fails with IOException.
        var hardlinkAlias = Path.Combine(_tempDir, "hardlink-user-alias.bin");
        CreateHardLink(hardlinkAlias, expectedUserBin);
        Assert.Throws<IOException>(() => SnapshotValidation.ValidateInternal(
            [MakePinsItem()], catalog, runDir,
            currentUserStartBinOverride: expectedUserBin, defaultProfileStartBinOverride: expectedDefaultBin));
        File.Delete(hardlinkAlias);
    }

    [Fact]
    public void RegistryTargets_UserSidResolutionAncestorsAndMetadata_ValidatedStrictly()
    {
        var catalog = CatalogLoader.LoadCatalog().Items;
        var runDir = Path.Combine(_stateDir, "reg-val");
        Directory.CreateDirectory(runDir);

        // User-scoped PolicyManager item using {USER_SID}
        const string currentSid = "S-1-5-21-100-200-300-1001";
        const string otherSid = "S-1-5-21-100-200-300-1002";
        var crossDeviceCatalogItem = catalog.First(i =>
            i.Kind == "registry" && (i.Operations?.Any(o =>
                o.SubKey.Contains(RegistryEngine.UserSidToken, StringComparison.OrdinalIgnoreCase)
                && o.ValueKind.Equals("DWord", StringComparison.OrdinalIgnoreCase)) ?? false));
        var sidOpSpec = crossDeviceCatalogItem.Operations!.First(o =>
            o.SubKey.Contains(RegistryEngine.UserSidToken, StringComparison.OrdinalIgnoreCase)
            && o.ValueKind.Equals("DWord", StringComparison.OrdinalIgnoreCase));
        var validSubKey = RegistryEngine.ResolveSubKey(sidOpSpec.SubKey, currentSid);
        var wrongSubKey = RegistryEngine.ResolveSubKey(sidOpSpec.SubKey, otherSid);

        AppliedItemRecord MakeSidRecord(string subKey, string? ancestor = null, string? fullPath = null, string? appliedKind = null, bool keyExisted = false, bool valueExisted = false, string originalKind = "None", string? originalValue = null) => new()
        {
            Id = crossDeviceCatalogItem.Id,
            Title = crossDeviceCatalogItem.Title,
            Category = crossDeviceCatalogItem.Category,
            Kind = "registry",
            Scope = crossDeviceCatalogItem.Scope,
            Status = "Applied",
            Changed = true,
            Operations =
            [
                new AppliedRegistryOpRecord
                {
                    Hive = sidOpSpec.Hive,
                    SubKey = subKey,
                    FullPath = fullPath ?? $@"{sidOpSpec.Hive}:\{subKey}\{sidOpSpec.ValueName}",
                    ValueName = sidOpSpec.ValueName,
                    Status = "Applied",
                    Changed = true,
                    KeyExistedBefore = keyExisted,
                    ExistingAncestorSubKey = ancestor ?? @"SOFTWARE\Microsoft\PolicyManager\current",
                    ValueExistedBefore = valueExisted,
                    OriginalKind = originalKind,
                    OriginalValue = originalValue,
                    AppliedKind = appliedKind ?? sidOpSpec.ValueKind,
                    AppliedValue = "1"
                }
            ]
        };

        SnapshotValidation.ValidateInternal([MakeSidRecord(validSubKey)], catalog, runDir, userSidOverride: currentSid);

        // Wrong user SID -> rejected
        Assert.Throws<InvalidDataException>(() =>
            SnapshotValidation.ValidateInternal([MakeSidRecord(wrongSubKey)], catalog, runDir, userSidOverride: currentSid));

        // Unrelated ancestor -> rejected
        Assert.Throws<InvalidDataException>(() =>
            SnapshotValidation.ValidateInternal([MakeSidRecord(validSubKey, ancestor: @"SOFTWARE\Policies")], catalog, runDir, userSidOverride: currentSid));

        // Spoofed FullPath -> rejected
        Assert.Throws<InvalidDataException>(() =>
            SnapshotValidation.ValidateInternal([MakeSidRecord(validSubKey, fullPath: @"HKLM:\SOFTWARE\Other\Fake")], catalog, runDir, userSidOverride: currentSid));

        // Wrong AppliedKind -> rejected
        Assert.Throws<InvalidDataException>(() =>
            SnapshotValidation.ValidateInternal([MakeSidRecord(validSubKey, appliedKind: "String")], catalog, runDir, userSidOverride: currentSid));

        // ValueExistedBefore=true while KeyExistedBefore=false -> rejected
        Assert.Throws<InvalidDataException>(() =>
            SnapshotValidation.ValidateInternal([MakeSidRecord(validSubKey, keyExisted: false, valueExisted: true, originalKind: "DWord", originalValue: "0")], catalog, runDir, userSidOverride: currentSid));

        // Missing and overflowing numeric data must fail before the first write.
        foreach (var bad in new string?[] { null, "4294967296", "-2147483649" })
            Assert.Throws<InvalidDataException>(() =>
                SnapshotValidation.ValidateInternal([MakeSidRecord(validSubKey, keyExisted: true, valueExisted: true,
                    originalKind: "DWord", originalValue: bad)], catalog, runDir, userSidOverride: currentSid));

        // Malformed DWord value -> rejected
        Assert.Throws<InvalidDataException>(() =>
            SnapshotValidation.ValidateInternal([MakeSidRecord(validSubKey, keyExisted: true, valueExisted: true, originalKind: "DWord", originalValue: "not-a-number")], catalog, runDir, userSidOverride: currentSid));
    }

    [Fact]
    public void CapabilityInstructionsRequireMatchingChangeFlagsAndCatalogTargets()
    {
        var catalog = CatalogLoader.LoadCatalog().Items;
        var op = new AppliedCapabilityOpRecord { Changed = true, FullName = "Media.WindowsMediaPlayer~~~~0.0.12.0" };
        var item = new AppliedItemRecord { Id = "capabilities.remove-legacy-player", Kind = "windows-capability",
            Changed = false, CapabilityOperations = [op] };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([item], catalog, _stateDir));
        item.Changed = true;
        SnapshotValidation.Validate([item], catalog, _stateDir);
        op.FullName = "Other~~~~0.0.1.0";
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([item], catalog, _stateDir));
        op.Changed = false;
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([item], catalog, _stateDir));
    }

    [Fact]
    public void V07StartPinsSnapshotAllowsOnlyTheHistoricalMachinePolicy()
    {
        var catalog = CatalogLoader.LoadCatalog().Items;
        var op = new AppliedRegistryOpRecord
        {
            Hive = "HKLM", SubKey = @"SOFTWARE\Policies\Microsoft\Windows\Explorer",
            ValueName = "ConfigureStartPins", AppliedKind = "String", AppliedValue = "{\"pinnedList\":[]}", Changed = true
        };
        var item = new AppliedItemRecord
        {
            Id = "hardening.clear-start-menu-pins", Kind = "registry", Scope = "Machine",
            Changed = true, Operations = [op]
        };
        SnapshotValidation.Validate([item], catalog, _stateDir);
        op.ValueName = "Other";
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([item], catalog, _stateDir));
    }

    [Fact]
    public void RetiredIdsAndHistoricalTargets_AllowedOnlyForExactKnownTargets()
    {
        var catalog = CatalogLoader.LoadCatalog().Items;
        var runDir = Path.Combine(_stateDir, "retired-val");
        Directory.CreateDirectory(runDir);

        // 1. Retired dev.show-hidden-files: exact historical HKCU target passes.
        var validRetiredHidden = new AppliedItemRecord
        {
            Id = "dev.show-hidden-files",
            Title = "Show hidden files",
            Category = "dev",
            Kind = "registry",
            Scope = "CurrentUser",
            Status = "Applied",
            Changed = true,
            Operations =
            [
                new AppliedRegistryOpRecord
                {
                    Hive = "HKCU",
                    SubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                    FullPath = @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\Hidden",
                    ValueName = "Hidden",
                    Status = "Applied",
                    Changed = true,
                    KeyExistedBefore = true,
                    ExistingAncestorSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                    ValueExistedBefore = true,
                    OriginalKind = "DWord",
                    OriginalValue = "2",
                    AppliedKind = "DWord",
                    AppliedValue = "1"
                }
            ]
        };
        SnapshotValidation.Validate([validRetiredHidden], catalog, runDir);

        // 2. Retired dev.show-hidden-files with arbitrary/synthetic subKey MUST be rejected.
        var arbitraryRetiredHidden = new AppliedItemRecord
        {
            Id = "dev.show-hidden-files",
            Title = "Show hidden files",
            Category = "dev",
            Kind = "registry",
            Scope = "CurrentUser",
            Status = "Applied",
            Changed = true,
            Operations =
            [
                new AppliedRegistryOpRecord
                {
                    Hive = "HKCU",
                    SubKey = @"Software\JettisonTest\Fake\Advanced",
                    FullPath = @"HKCU:\Software\JettisonTest\Fake\Advanced\Hidden",
                    ValueName = "Hidden",
                    Status = "Applied",
                    Changed = true,
                    KeyExistedBefore = true,
                    ExistingAncestorSubKey = @"Software\JettisonTest\Fake\Advanced",
                    ValueExistedBefore = true,
                    OriginalKind = "DWord",
                    OriginalValue = "2",
                    AppliedKind = "DWord",
                    AppliedValue = "1"
                }
            ]
        };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([arbitraryRetiredHidden], catalog, runDir));

        // 3. Retired tasks.disable-edge-update-tasks: matching wildcard-expanded EdgeUpdate tasks pass.
        var validRetiredEdgeTasks = new AppliedItemRecord
        {
            Id = "tasks.disable-edge-update-tasks",
            Title = "Disable Edge update tasks",
            Category = "tasks",
            Kind = "scheduled-task",
            Scope = "Machine",
            Status = "Applied",
            Changed = true,
            TaskOperations =
            [
                new AppliedTaskOpRecord
                {
                    TaskPath = @"\",
                    TaskName = "MicrosoftEdgeUpdateTaskMachineCore{1234}",
                    FullPath = @"\MicrosoftEdgeUpdateTaskMachineCore{1234}",
                    Status = "Applied",
                    Changed = true,
                    ExistedBefore = true,
                    OriginalState = "Ready",
                    AppliedState = "Disabled"
                },
                new AppliedTaskOpRecord
                {
                    TaskPath = @"\",
                    TaskName = "MicrosoftEdgeUpdateTaskMachineUA",
                    FullPath = @"\MicrosoftEdgeUpdateTaskMachineUA",
                    Status = "Applied",
                    Changed = true,
                    ExistedBefore = true,
                    OriginalState = "Ready",
                    AppliedState = "Disabled"
                }
            ]
        };
        SnapshotValidation.Validate([validRetiredEdgeTasks], catalog, runDir);

        // 4. Retired tasks.disable-edge-update-tasks with unrelated task MUST be rejected.
        var tamperedRetiredEdgeTasks = new AppliedItemRecord
        {
            Id = "tasks.disable-edge-update-tasks",
            Title = "Disable Edge update tasks",
            Category = "tasks",
            Kind = "scheduled-task",
            Scope = "Machine",
            Status = "Applied",
            Changed = true,
            TaskOperations =
            [
                new AppliedTaskOpRecord
                {
                    TaskPath = @"\Microsoft\Windows\Windows Defender\",
                    TaskName = "Windows Defender Scheduled Scan",
                    FullPath = @"\Microsoft\Windows\Windows Defender\Windows Defender Scheduled Scan",
                    Status = "Applied",
                    Changed = true,
                    ExistedBefore = true,
                    OriginalState = "Ready",
                    AppliedState = "Disabled"
                }
            ]
        };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([tamperedRetiredEdgeTasks], catalog, runDir));

        // 5. Historical removed EdgeUpdate ops on active edge.disable-telemetry-and-update-checks pass, unrelated HKLM fails.
        var historicalEdgeOp = new AppliedItemRecord
        {
            Id = "edge.disable-telemetry-and-update-checks",
            Title = "Disable Edge telemetry",
            Category = "edge",
            Kind = "registry",
            Scope = "Machine",
            Status = "Applied",
            Changed = true,
            Operations =
            [
                new AppliedRegistryOpRecord
                {
                    Hive = "HKLM",
                    SubKey = @"SOFTWARE\Policies\Microsoft\EdgeUpdate",
                    FullPath = @"HKLM:\SOFTWARE\Policies\Microsoft\EdgeUpdate\AutoUpdateCheckPeriodMinutes",
                    ValueName = "AutoUpdateCheckPeriodMinutes",
                    Status = "Applied",
                    Changed = true,
                    KeyExistedBefore = false,
                    ExistingAncestorSubKey = @"SOFTWARE\Policies\Microsoft",
                    ValueExistedBefore = false,
                    AppliedKind = "DWord",
                    AppliedValue = "0"
                },
                new AppliedRegistryOpRecord
                {
                    Hive = "HKLM",
                    SubKey = @"SYSTEM\CurrentControlSet\Services\edgeupdate",
                    FullPath = @"HKLM:\SYSTEM\CurrentControlSet\Services\edgeupdate\Start",
                    ValueName = "Start",
                    Status = "Applied",
                    Changed = true,
                    KeyExistedBefore = true,
                    ExistingAncestorSubKey = @"SYSTEM\CurrentControlSet\Services\edgeupdate",
                    ValueExistedBefore = true,
                    OriginalKind = "DWord",
                    OriginalValue = "3",
                    AppliedKind = "DWord",
                    AppliedValue = "4"
                }
            ]
        };
        SnapshotValidation.Validate([historicalEdgeOp], catalog, runDir);

        // 6. Unknown arbitrary ID with Changed=true fails; unknown ID with Changed=false and no changed ops is allowed.
        var unknownChanged = new AppliedItemRecord
        {
            Id = "unknown.fake.item",
            Kind = "registry",
            Changed = true,
            Operations =
            [
                new AppliedRegistryOpRecord
                {
                    Hive = "HKCU",
                    SubKey = @"Software\Fake",
                    FullPath = @"HKCU:\Software\Fake\X",
                    ValueName = "X",
                    Changed = true,
                    AppliedKind = "DWord",
                    AppliedValue = "1"
                }
            ]
        };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([unknownChanged], catalog, runDir));

        var unknownUnchanged = new AppliedItemRecord
        {
            Id = "unknown.fake.item",
            Kind = "registry",
            Changed = false,
            Operations = []
        };
        SnapshotValidation.Validate([unknownUnchanged], catalog, runDir);
    }

    [Fact]
    public void TaskFeatureSystemFolderAndAccessibilityTargets_ValidatedBeforeRollback()
    {
        var catalog = CatalogLoader.LoadCatalog().Items;
        var runDir = Path.Combine(_stateDir, "other-kinds");
        Directory.CreateDirectory(runDir);

        // Scheduled-task: mismatched FullPath, wildcard TaskName, and LocalSystem scope tampering fail.
        var clickToDoValid = new AppliedItemRecord
        {
            Id = "tasks.disable-click-to-do-caching",
            Kind = "scheduled-task",
            Scope = "LocalSystem",
            Changed = true,
            TaskOperations =
            [
                new AppliedTaskOpRecord
                {
                    TaskPath = @"\Microsoft\Windows\WindowsAI\ClickToDo\",
                    TaskName = "ModelCachingIdle",
                    FullPath = @"\Microsoft\Windows\WindowsAI\ClickToDo\ModelCachingIdle",
                    Changed = true,
                    ExistedBefore = true,
                    OriginalState = "Ready",
                    AppliedState = "Disabled"
                }
            ]
        };
        SnapshotValidation.Validate([clickToDoValid], catalog, runDir);

        // Tampering LocalSystem -> Machine must fail.
        var clickToDoWrongScope = new AppliedItemRecord
        {
            Id = clickToDoValid.Id,
            Kind = "scheduled-task",
            Scope = "Machine",
            Changed = true,
            TaskOperations = clickToDoValid.TaskOperations
        };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([clickToDoWrongScope], catalog, runDir));

        // Mismatched FullPath vs TaskPath+TaskName must fail.
        var taskMismatchFullPath = new AppliedItemRecord
        {
            Id = "tasks.disable-click-to-do-caching",
            Kind = "scheduled-task",
            Scope = "LocalSystem",
            Changed = true,
            TaskOperations =
            [
                new AppliedTaskOpRecord
                {
                    TaskPath = @"\Microsoft\Windows\WindowsAI\ClickToDo\",
                    TaskName = "ModelCachingIdle",
                    FullPath = @"\Microsoft\Windows\WindowsAI\ClickToDo\ModelCachingUpdate",
                    Changed = true
                }
            ]
        };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([taskMismatchFullPath], catalog, runDir));

        // Optional-feature: valid catalog feature passes, unauthorized feature fails.
        var validFeature = new AppliedItemRecord
        {
            Id = "features.disable-recall",
            Kind = "optional-feature",
            Scope = "Machine",
            Changed = true,
            FeatureOperations =
            [
                new AppliedFeatureOpRecord
                {
                    FeatureName = "Recall",
                    Changed = true,
                    ExistedBefore = true,
                    OriginalState = "Enabled",
                    AppliedState = "Disabled"
                }
            ]
        };
        SnapshotValidation.Validate([validFeature], catalog, runDir);

        var wrongFeature = new AppliedItemRecord
        {
            Id = "features.disable-recall",
            Kind = "optional-feature",
            Scope = "Machine",
            Changed = true,
            FeatureOperations =
            [
                new AppliedFeatureOpRecord
                {
                    FeatureName = "Microsoft-Hyper-V",
                    Changed = true,
                    ExistedBefore = true,
                    OriginalState = "Enabled",
                    AppliedState = "Disabled"
                }
            ]
        };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([wrongFeature], catalog, runDir));

        // System-folder: valid passes, wrong delta or missing FileId fails.
        var validFolder = new AppliedItemRecord
        {
            Id = "dev.hide-inetpub",
            Kind = "system-folder",
            Scope = "Machine",
            Changed = true,
            SystemFolderRecord = new AppliedSystemFolderRecord
            {
                Changed = true,
                BeforeAttributes = (uint)FileAttributes.Directory,
                AfterAttributes = (uint)(FileAttributes.Directory | FileAttributes.Hidden),
                VolumeSerialNumber = "ABCD1234",
                FileId = "00010002",
                CreationTimeUtcTicks = 123456
            }
        };
        SnapshotValidation.Validate([validFolder], catalog, runDir);

        var badFolderDelta = new AppliedItemRecord
        {
            Id = "dev.hide-inetpub",
            Kind = "system-folder",
            Scope = "Machine",
            Changed = true,
            SystemFolderRecord = new AppliedSystemFolderRecord
            {
                Changed = true,
                BeforeAttributes = (uint)(FileAttributes.Directory | FileAttributes.System),
                AfterAttributes = (uint)(FileAttributes.Directory | FileAttributes.Hidden),
                VolumeSerialNumber = "ABCD1234",
                FileId = "00010002",
                CreationTimeUtcTicks = 123456
            }
        };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([badFolderDelta], catalog, runDir));

        // Accessibility-shortcuts: canonical entry passes, traversal/unknown/duplicate/bad-delta fail.
        var validSha = new string('a', 64);
        var validAcc = new AppliedItemRecord
        {
            Id = AccessibilityShortcutsEngine.ItemId,
            Kind = AccessibilityShortcutsEngine.ItemKind,
            Scope = "CurrentUser",
            Changed = true,
            AccessibilityShortcutsRecord = new AppliedAccessibilityShortcutsRecord
            {
                Changed = true,
                HiddenCount = 1,
                Files =
                [
                    new AppliedAccessibilityShortcutEntry
                    {
                        FileName = "Narrator.lnk",
                        ExistedBefore = true,
                        Modified = true,
                        Sha256 = validSha,
                        BeforeAttributes = 0x20,
                        AfterAttributes = 0x22
                    }
                ]
            }
        };
        SnapshotValidation.Validate([validAcc], catalog, runDir);

        var traversalAcc = new AppliedItemRecord
        {
            Id = AccessibilityShortcutsEngine.ItemId,
            Kind = AccessibilityShortcutsEngine.ItemKind,
            Scope = "CurrentUser",
            Changed = true,
            AccessibilityShortcutsRecord = new AppliedAccessibilityShortcutsRecord
            {
                Changed = true,
                HiddenCount = 1,
                Files =
                [
                    new AppliedAccessibilityShortcutEntry
                    {
                        FileName = @"..\evil.lnk",
                        ExistedBefore = true,
                        Modified = true,
                        Sha256 = validSha,
                        BeforeAttributes = 0x20,
                        AfterAttributes = 0x22
                    }
                ]
            }
        };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([traversalAcc], catalog, runDir));

        // Kind mismatch (claiming an Appx item ID is a registry item) fails.
        var appxCatalogItem = catalog.First(i => i.Kind == "appx");
        var kindMismatch = new AppliedItemRecord
        {
            Id = appxCatalogItem.Id,
            Kind = "registry",
            Scope = "CurrentUser",
            Changed = true,
            Operations =
            [
                new AppliedRegistryOpRecord
                {
                    Hive = "HKCU",
                    SubKey = @"Software\Fake",
                    FullPath = @"HKCU:\Software\Fake\X",
                    ValueName = "X",
                    Changed = true,
                    AppliedKind = "DWord",
                    AppliedValue = "1"
                }
            ]
        };
        Assert.Throws<InvalidDataException>(() => SnapshotValidation.Validate([kindMismatch], catalog, runDir));
    }

    private void WriteTestCatalog(string json) => File.WriteAllText(_catalogPath, json);

    private void SaveSnapshot(string runId, List<AppliedItemRecord> items)
    {
        var runDir = Path.Combine(_stateDir, runId);
        Directory.CreateDirectory(runDir);
        var snapPath = Path.Combine(runDir, ApplyJournal.SnapshotFileName);
        var snap = new ApplyReport
        {
            SchemaVersion = 1,
            Action = "Apply",
            RunId = runId,
            Timestamp = DateTimeOffset.Now.ToString("o"),
            OS = DebloatEngine.GetOsInfo(),
            AnyChanged = items.Any(i => i.Changed),
            SnapshotPath = snapPath,
            SnapshotAction = "Created",
            Items = items
        };
        File.WriteAllText(snapPath, DebloatEngine.SerializeJson(snap));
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
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), 0xA0000003u);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4, 2), reparseDataLength);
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
