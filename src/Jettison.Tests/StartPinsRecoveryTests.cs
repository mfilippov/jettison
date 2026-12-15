using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class StartPinsRecoveryTests
{
    private sealed class SimulatedInterruptException(string step) : Exception($"Interrupted after {step}.");

    private sealed class FakeRegistry
    {
        private readonly Dictionary<string, (string Kind, string? Value)> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Operations { get; } = [];

        private static string KeyId(string hive, string subKey)
            => $"{hive.ToUpperInvariant()}:\\{subKey.Trim('\\')}";

        private static string ValId(string hive, string subKey, string valueName)
            => $"{KeyId(hive, subKey)}\\{valueName}";

        public void SeedValue(string hive, string subKey, string valueName, string kind, string? value)
        {
            _keys.Add(KeyId(hive, subKey));
            _values[ValId(hive, subKey, valueName)] = (kind, value);
        }

        public bool KeyExists(string hive, string subKey) => _keys.Contains(KeyId(hive, subKey));

        public RegistryValueSnapshot Read(string hive, string subKey, string valueName)
        {
            var keyId = KeyId(hive, subKey);
            if (!_keys.Contains(keyId))
            {
                return new RegistryValueSnapshot
                {
                    Hive = hive,
                    SubKey = subKey,
                    FullPath = keyId,
                    ValueName = valueName,
                    KeyExists = false,
                    ExistingAncestorSubKey = "",
                    ValueExists = false,
                    Kind = "None",
                    ValueSerialized = null
                };
            }

            if (!_values.TryGetValue(ValId(hive, subKey, valueName), out var entry))
            {
                return new RegistryValueSnapshot
                {
                    Hive = hive,
                    SubKey = subKey,
                    FullPath = keyId,
                    ValueName = valueName,
                    KeyExists = true,
                    ExistingAncestorSubKey = subKey,
                    ValueExists = false,
                    Kind = "None",
                    ValueSerialized = null
                };
            }

            return new RegistryValueSnapshot
            {
                Hive = hive,
                SubKey = subKey,
                FullPath = keyId,
                ValueName = valueName,
                KeyExists = true,
                ExistingAncestorSubKey = subKey,
                ValueExists = true,
                Kind = entry.Kind,
                ValueSerialized = entry.Value
            };
        }

        public void Write(string hive, string subKey, string valueName, string kind, string? value)
        {
            Operations.Add($"write:{valueName}");
            SeedValue(hive, subKey, valueName, kind, value);
        }

        public void Remove(string hive, string subKey, string valueName, bool pruneCreatedKeys, string? stopAtAncestor)
        {
            Operations.Add($"remove:{valueName}");
            _values.Remove(ValId(hive, subKey, valueName));
            if (pruneCreatedKeys)
            {
                var keyId = KeyId(hive, subKey);
                var prefix = keyId + "\\";
                if (!_values.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    _keys.Remove(keyId);
            }
        }
    }

    private static AppliedItemRecord Wrap(AppliedStartPinsRecord record) => new()
    {
        Id = "hardening.clear-start-menu-pins",
        Title = "Clear Start Menu pins",
        Category = "hardening",
        Kind = "start-pins",
        Scope = "CurrentUser+Machine",
        Status = record.Status,
        Changed = record.Changed,
        StartPinsRecord = record
    };

    private static StartMenuPinsEngine.TestHooks MakeHooks(
        FakeRegistry reg,
        Func<string, bool>? isEmpty = null,
        Action<string>? afterStep = null) => new()
    {
        ReadRegistry = reg.Read,
        WriteRegistry = reg.Write,
        RemoveRegistry = reg.Remove,
        IsCurrentLayoutEmpty = isEmpty ?? (_ => false),
        AfterStep = afterStep
    };

    [Theory]
    [InlineData("apply-checkpoint", "AlreadyRestored", new string[0])]
    [InlineData("apply-default", "Restored", new[] { "rollback-default" })]
    [InlineData("apply-user", "Restored", new[] { "rollback-user", "rollback-default" })]
    [InlineData("apply-policy", "Restored", new[] { "rollback-user", "rollback-default", "rollback-policy" })]
    [InlineData("apply-marker", "Restored", new[] { "rollback-user", "rollback-default", "rollback-policy", "rollback-marker" })]
    public void ApplyInterruptedBetweenWrites_RecoversCleanlyAndRepeatRollbackIsIdempotent(
        string interruptAfter,
        string expectedRollbackStatus,
        string[] expectedRollbackSteps)
    {
        var root = Directory.CreateTempSubdirectory("jettison-startpins-recovery-");
        try
        {
            var runDir = Path.Combine(root.FullName, "run");
            var userBin = Path.Combine(root.FullName, "user", "start2.bin");
            var defaultBin = Path.Combine(root.FullName, "default", "start2.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(userBin)!);
            Directory.CreateDirectory(Path.GetDirectoryName(defaultBin)!);

            var origUser = "original-user-layout"u8.ToArray();
            var origDefault = "original-default-layout"u8.ToArray();
            File.WriteAllBytes(userBin, origUser);
            File.WriteAllBytes(defaultBin, origDefault);

            var reg = new FakeRegistry();
            AppliedStartPinsRecord? checkpoint = null;

            var applyHooks = MakeHooks(reg, afterStep: step =>
            {
                if (step == interruptAfter && interruptAfter != "apply-marker")
                    throw new SimulatedInterruptException(step);
            });

            if (interruptAfter == "apply-marker")
            {
                checkpoint = StartMenuPinsEngine.ApplyInternal(
                    runDir, isElevated: true, userBinOverride: userBin, defaultBinOverride: defaultBin,
                    skipProcessRestart: true, skipRegistry: false, hooks: applyHooks);
            }
            else
            {
                Assert.Throws<SimulatedInterruptException>(() => StartMenuPinsEngine.ApplyInternal(
                    runDir, isElevated: true, userBinOverride: userBin, defaultBinOverride: defaultBin,
                    skipProcessRestart: true, skipRegistry: false,
                    beforeChange: pending => checkpoint = pending,
                    hooks: applyHooks));
            }

            Assert.NotNull(checkpoint);
            var item = Wrap(checkpoint!);

            reg.Operations.Clear();
            var drySteps = new List<string>();
            var dry = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: true, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, afterStep: drySteps.Add));
            Assert.Equal(expectedRollbackSteps.Length == 0 ? "AlreadyRestored" : "WillRestore", dry.Status);
            Assert.Empty(drySteps);
            Assert.Empty(reg.Operations);

            var rollbackSteps = new List<string>();
            var rb = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, afterStep: rollbackSteps.Add));
            Assert.Equal(expectedRollbackStatus, rb.Status);
            Assert.Equal(expectedRollbackSteps, rollbackSteps.ToArray());

            Assert.Equal(origUser, File.ReadAllBytes(userBin));
            Assert.Equal(origDefault, File.ReadAllBytes(defaultBin));
            Assert.False(reg.Read(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName).ValueExists);
            Assert.False(reg.Read(StartMenuPinsEngine.MarkerHive, StartMenuPinsEngine.MarkerSubKey, StartMenuPinsEngine.MarkerValueName).ValueExists);
            Assert.False(reg.KeyExists(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey));
            Assert.False(reg.KeyExists(StartMenuPinsEngine.MarkerHive, StartMenuPinsEngine.MarkerSubKey));

            // Repeat rollback (both dry-run and real) must be idempotent with no writes.
            reg.Operations.Clear();
            var repeatSteps = new List<string>();
            var repeatDry = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: true, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, afterStep: repeatSteps.Add));
            var repeatReal = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, afterStep: repeatSteps.Add));
            Assert.Equal("AlreadyRestored", repeatDry.Status);
            Assert.Equal("AlreadyRestored", repeatReal.Status);
            Assert.Empty(repeatSteps);
            Assert.Empty(reg.Operations);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("rollback-user", new[] { "rollback-default", "rollback-policy", "rollback-marker" })]
    [InlineData("rollback-default", new[] { "rollback-policy", "rollback-marker" })]
    [InlineData("rollback-policy", new[] { "rollback-marker" })]
    public void RollbackInterruptedBetweenWrites_RetryCompletesWithoutConflictAndRepeatIsIdempotent(
        string interruptAfter,
        string[] remainingSteps)
    {
        var root = Directory.CreateTempSubdirectory("jettison-startpins-rb-retry-");
        try
        {
            var runDir = Path.Combine(root.FullName, "run");
            var userBin = Path.Combine(root.FullName, "user", "start2.bin");
            var defaultBin = Path.Combine(root.FullName, "default", "start2.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(userBin)!);
            Directory.CreateDirectory(Path.GetDirectoryName(defaultBin)!);

            var origUser = "user-before"u8.ToArray();
            var origDefault = "default-before"u8.ToArray();
            File.WriteAllBytes(userBin, origUser);
            File.WriteAllBytes(defaultBin, origDefault);

            const string origPolicy = "{\"pinnedList\":[{\"packagedAppId\":\"OriginalApp\"}]}";
            var reg = new FakeRegistry();
            reg.SeedValue(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName, "String", origPolicy);
            reg.SeedValue(StartMenuPinsEngine.MarkerHive, StartMenuPinsEngine.MarkerSubKey, StartMenuPinsEngine.MarkerValueName, "DWord", "0");

            var applied = StartMenuPinsEngine.ApplyInternal(
                runDir, isElevated: true, userBinOverride: userBin, defaultBinOverride: defaultBin,
                skipProcessRestart: true, skipRegistry: false, hooks: MakeHooks(reg));
            var item = Wrap(applied);

            Assert.Throws<SimulatedInterruptException>(() => StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, afterStep: step =>
                {
                    if (step == interruptAfter)
                        throw new SimulatedInterruptException(step);
                })));

            var preview = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: true, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg));
            Assert.Equal("WillRestore", preview.Status);

            var retrySteps = new List<string>();
            var retry = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, afterStep: retrySteps.Add));
            Assert.Equal("Restored", retry.Status);
            Assert.Equal(remainingSteps, retrySteps.ToArray());

            Assert.Equal(origUser, File.ReadAllBytes(userBin));
            Assert.Equal(origDefault, File.ReadAllBytes(defaultBin));
            var pol = reg.Read(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName);
            var mrk = reg.Read(StartMenuPinsEngine.MarkerHive, StartMenuPinsEngine.MarkerSubKey, StartMenuPinsEngine.MarkerValueName);
            Assert.True(pol.ValueExists);
            Assert.Equal(origPolicy, pol.ValueSerialized);
            Assert.True(mrk.ValueExists);
            Assert.Equal("0", mrk.ValueSerialized);

            reg.Operations.Clear();
            var againSteps = new List<string>();
            var again = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, afterStep: againSteps.Add));
            Assert.Equal("AlreadyRestored", again.Status);
            Assert.Empty(againSteps);
            Assert.Empty(reg.Operations);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void NormalizedEmptyUserLayout_AllowsRecoveryAfterPartialApplyAndRejectsNonEmptyEdit()
    {
        var root = Directory.CreateTempSubdirectory("jettison-startpins-norm-");
        try
        {
            var runDir = Path.Combine(root.FullName, "run");
            var userBin = Path.Combine(root.FullName, "user", "start2.bin");
            var defaultBin = Path.Combine(root.FullName, "default", "start2.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(userBin)!);
            Directory.CreateDirectory(Path.GetDirectoryName(defaultBin)!);

            var origUser = "original-user-pins"u8.ToArray();
            var origDefault = "original-default-pins"u8.ToArray();
            File.WriteAllBytes(userBin, origUser);
            File.WriteAllBytes(defaultBin, origDefault);

            var reg = new FakeRegistry();
            AppliedStartPinsRecord? checkpoint = null;
            Assert.Throws<SimulatedInterruptException>(() => StartMenuPinsEngine.ApplyInternal(
                runDir, isElevated: true, userBinOverride: userBin, defaultBinOverride: defaultBin,
                skipProcessRestart: true, skipRegistry: false,
                beforeChange: pending => checkpoint = pending,
                hooks: MakeHooks(reg, afterStep: step =>
                {
                    if (step == "apply-policy")
                        throw new SimulatedInterruptException(step);
                })));

            var item = Wrap(checkpoint!);

            // Simulate Windows normalizing the blank 972-byte template into a larger empty layout file.
            var normalizedBytes = new byte[5596];
            Array.Fill(normalizedBytes, (byte)0x42);
            File.WriteAllBytes(userBin, normalizedBytes);

            // When Start layout is NOT empty, rollback must report Conflict and leave everything untouched.
            var nonEmptyConflict = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, isEmpty: _ => false));
            Assert.Equal("Conflict", nonEmptyConflict.Status);
            Assert.Equal(normalizedBytes, File.ReadAllBytes(userBin));
            Assert.True(reg.Read(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName).ValueExists);

            // When Start layout IS verified empty, rollback recovers cleanly even though Marker was never written.
            var emptyPreview = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: true, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, isEmpty: path => string.Equals(path, userBin, StringComparison.OrdinalIgnoreCase)));
            Assert.Equal("WillRestore", emptyPreview.Status);

            var steps = new List<string>();
            var emptyRestore = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, isEmpty: path => string.Equals(path, userBin, StringComparison.OrdinalIgnoreCase), afterStep: steps.Add));
            Assert.Equal("Restored", emptyRestore.Status);
            Assert.Equal(new[] { "rollback-user", "rollback-default", "rollback-policy" }, steps.ToArray());
            Assert.Equal(origUser, File.ReadAllBytes(userBin));
            Assert.Equal(origDefault, File.ReadAllBytes(defaultBin));
            Assert.False(reg.Read(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName).ValueExists);

            var repeat = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, isEmpty: _ => throw new InvalidOperationException("Should not query layout when already original.")));
            Assert.Equal("AlreadyRestored", repeat.Status);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("user")]
    [InlineData("default")]
    [InlineData("policy")]
    [InlineData("marker")]
    public void UnexpectedExternalEdit_FlagsConflictPerTargetWithoutModifyingAnyState_UntilForced(string editedTarget)
    {
        var root = Directory.CreateTempSubdirectory("jettison-startpins-edit-");
        try
        {
            var runDir = Path.Combine(root.FullName, "run");
            var userBin = Path.Combine(root.FullName, "user", "start2.bin");
            var defaultBin = Path.Combine(root.FullName, "default", "start2.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(userBin)!);
            Directory.CreateDirectory(Path.GetDirectoryName(defaultBin)!);

            var origUser = "user-orig"u8.ToArray();
            var origDefault = "default-orig"u8.ToArray();
            File.WriteAllBytes(userBin, origUser);
            File.WriteAllBytes(defaultBin, origDefault);

            var reg = new FakeRegistry();
            var applied = StartMenuPinsEngine.ApplyInternal(
                runDir, isElevated: true, userBinOverride: userBin, defaultBinOverride: defaultBin,
                skipProcessRestart: true, skipRegistry: false, hooks: MakeHooks(reg));
            var item = Wrap(applied);

            switch (editedTarget)
            {
                case "user":
                    File.WriteAllText(userBin, "external-user-edit");
                    break;
                case "default":
                    File.WriteAllText(defaultBin, "external-default-edit");
                    break;
                case "policy":
                    reg.SeedValue(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName, "String", "{\"pinnedList\":[{\"packagedAppId\":\"Custom\"}]}");
                    break;
                case "marker":
                    reg.SeedValue(StartMenuPinsEngine.MarkerHive, StartMenuPinsEngine.MarkerSubKey, StartMenuPinsEngine.MarkerValueName, "DWord", "2");
                    break;
            }

            var userSnap = File.ReadAllBytes(userBin);
            var defaultSnap = File.ReadAllBytes(defaultBin);
            var policySnap = reg.Read(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName).ValueSerialized;
            var markerSnap = reg.Read(StartMenuPinsEngine.MarkerHive, StartMenuPinsEngine.MarkerSubKey, StartMenuPinsEngine.MarkerValueName).ValueSerialized;

            foreach (bool dryRun in new[] { true, false })
            {
                reg.Operations.Clear();
                var res = StartMenuPinsEngine.RollbackInternal(
                    item, dryRun: dryRun, skipRegistry: false, skipProcessRestart: true,
                    hooks: MakeHooks(reg));
                Assert.Equal("Conflict", res.Status);
                Assert.Empty(reg.Operations);
                Assert.Equal(userSnap, File.ReadAllBytes(userBin));
                Assert.Equal(defaultSnap, File.ReadAllBytes(defaultBin));
                Assert.Equal(policySnap, reg.Read(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName).ValueSerialized);
                Assert.Equal(markerSnap, reg.Read(StartMenuPinsEngine.MarkerHive, StartMenuPinsEngine.MarkerSubKey, StartMenuPinsEngine.MarkerValueName).ValueSerialized);
            }

            var forced = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true, force: true,
                hooks: MakeHooks(reg));
            Assert.Equal("Restored", forced.Status);
            Assert.Equal(origUser, File.ReadAllBytes(userBin));
            Assert.Equal(origDefault, File.ReadAllBytes(defaultBin));
            Assert.False(reg.Read(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName).ValueExists);
            Assert.False(reg.Read(StartMenuPinsEngine.MarkerHive, StartMenuPinsEngine.MarkerSubKey, StartMenuPinsEngine.MarkerValueName).ValueExists);

            var repeat = StartMenuPinsEngine.RollbackInternal(
                item, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg));
            Assert.Equal("AlreadyRestored", repeat.Status);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void AbsentOriginals_PartialAndFullApply_DeletesOnlyCreatedFilesAndIsIdempotent()
    {
        var root = Directory.CreateTempSubdirectory("jettison-startpins-absent-");
        try
        {
            var run1 = Path.Combine(root.FullName, "run1");
            var run2 = Path.Combine(root.FullName, "run2");
            var userBin = Path.Combine(root.FullName, "user", "start2.bin");
            var defaultBin = Path.Combine(root.FullName, "default", "start2.bin");
            var reg = new FakeRegistry();

            AppliedStartPinsRecord? partial = null;
            Assert.Throws<SimulatedInterruptException>(() => StartMenuPinsEngine.ApplyInternal(
                run1, isElevated: true, userBinOverride: userBin, defaultBinOverride: defaultBin,
                skipProcessRestart: true, skipRegistry: false,
                beforeChange: pending => partial = pending,
                hooks: MakeHooks(reg, afterStep: step =>
                {
                    if (step == "apply-default")
                        throw new SimulatedInterruptException(step);
                })));

            Assert.True(File.Exists(defaultBin));
            Assert.False(File.Exists(userBin));

            var partialItem = Wrap(partial!);
            var partialSteps = new List<string>();
            var rbPartial = StartMenuPinsEngine.RollbackInternal(
                partialItem, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg, afterStep: partialSteps.Add));
            Assert.Equal("Restored", rbPartial.Status);
            Assert.Equal(new[] { "rollback-default" }, partialSteps.ToArray());
            Assert.False(File.Exists(defaultBin));
            Assert.False(File.Exists(userBin));
            Assert.Equal("AlreadyRestored", StartMenuPinsEngine.RollbackInternal(
                partialItem, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg)).Status);

            var full = StartMenuPinsEngine.ApplyInternal(
                run2, isElevated: true, userBinOverride: userBin, defaultBinOverride: defaultBin,
                skipProcessRestart: true, skipRegistry: false, hooks: MakeHooks(reg));
            Assert.True(File.Exists(userBin));
            Assert.True(File.Exists(defaultBin));

            var fullItem = Wrap(full);
            var rbFull = StartMenuPinsEngine.RollbackInternal(
                fullItem, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg));
            Assert.Equal("Restored", rbFull.Status);
            Assert.False(File.Exists(userBin));
            Assert.False(File.Exists(defaultBin));
            Assert.False(reg.Read(StartMenuPinsEngine.PolicyHive, StartMenuPinsEngine.PolicySubKey, StartMenuPinsEngine.PolicyValueName).ValueExists);
            Assert.False(reg.Read(StartMenuPinsEngine.MarkerHive, StartMenuPinsEngine.MarkerSubKey, StartMenuPinsEngine.MarkerValueName).ValueExists);
            Assert.Equal("AlreadyRestored", StartMenuPinsEngine.RollbackInternal(
                fullItem, dryRun: false, skipRegistry: false, skipProcessRestart: true,
                hooks: MakeHooks(reg)).Status);
        }
        finally { root.Delete(true); }
    }
}
