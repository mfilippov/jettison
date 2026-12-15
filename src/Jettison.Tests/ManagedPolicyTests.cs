using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Jettison.Core;
using Microsoft.Win32;
using Xunit;

namespace Jettison.Tests;

public sealed class ManagedPolicyTests
{
    private const string TestSid = "S-1-5-21-1001-2002-3003-1001";
    private const string PolicyValueName = "DisableCrossDeviceResume";

    [Fact]
    public void UnmanagedTarget_WithNoProvidersOrDefaultAndUnrelatedProviders_ReturnsFalse()
    {
        using var tree = new TempPolicyManagerTree();
        var targetSubKey = tree.CreateCurrentValue(TestSid, "Connectivity", PolicyValueName, 0);

        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out var providerId));
        Assert.Null(providerId);

        tree.CreateProviderValue("default", TestSid, "Connectivity", PolicyValueName, 1);
        tree.CreateProviderValue("MDM-Other", TestSid, "Connectivity", "DifferentPolicy", 1);

        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out providerId));
        Assert.Null(providerId);
        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, $"{PolicyValueName}_ProviderSet", out providerId));
        Assert.Null(providerId);
    }

    [Fact]
    public void ManagedTarget_WinningProviderAndProviderScopes_ReturnsProviderId()
    {
        using var tree = new TempPolicyManagerTree();
        var targetSubKey = tree.CreateCurrentValue(TestSid, "Connectivity", PolicyValueName, 1);

        // 1. User-scoped provider value
        tree.CreateProviderValue("MDM-UserScope", TestSid, "Connectivity", PolicyValueName, 1);
        Assert.True(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, $"{PolicyValueName}_ProviderSet", out var providerId));
        Assert.Equal("MDM-UserScope", providerId);

        // 2. Default-scoped provider fallback on nested area
        var nestedTarget = tree.CreateCurrentValue(TestSid, @"Connectivity\SubArea", PolicyValueName, 1);
        tree.CreateProviderValue("MDM-DefaultScope", "default", @"Connectivity\SubArea", PolicyValueName, 1);
        Assert.True(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, nestedTarget, PolicyValueName, out providerId));
        Assert.Equal("MDM-DefaultScope", providerId);

        // 3. Explicit _WinningProvider metadata on current key
        tree.SetValue(targetSubKey, $"{PolicyValueName}_WinningProvider", "  MDM-Winner  ", RegistryValueKind.String);
        Assert.True(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out providerId));
        Assert.Equal("MDM-Winner", providerId);
    }

    [Fact]
    public void NonPolicyManagerOrNonHklmOrMalformedPaths_ReturnFalse()
    {
        using var tree = new TempPolicyManagerTree();
        var targetSubKey = tree.CreateCurrentValue(TestSid, "Connectivity", PolicyValueName, 0);

        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(
            "HKCU", $@"{RegistryEngine.DefaultPolicyManagerRoot}\current\{TestSid}\Connectivity", PolicyValueName, out var providerId));
        Assert.Null(providerId);

        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(
            "HKLM", @"SOFTWARE\Policies\Microsoft\Edge", "DiagnosticData", out providerId));
        Assert.Null(providerId);

        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, $@"{tree.PolicyManagerRoot}\current\{TestSid}", PolicyValueName, out providerId));
        Assert.Null(providerId);

        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, "_ProviderSet", out providerId));
        Assert.Null(providerId);

        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, "", out providerId));
        Assert.Null(providerId);
    }

    [Theory]
    [InlineData(RegistryRights.ReadKey)]
    [InlineData(RegistryRights.EnumerateSubKeys)]
    public void ReadableWritableTarget_DeniedProvidersRoot_ThrowsUnauthorizedAccessException(RegistryRights deniedRights)
    {
        using var tree = new TempPolicyManagerTree();
        var targetSubKey = tree.CreateCurrentValue(TestSid, "Connectivity", PolicyValueName, 0);
        var providersSubKey = tree.EnsureSubKey("providers");

        tree.DenyCurrentUser(providersSubKey, deniedRights);
        AssertTargetReadableAndWritable(targetSubKey, PolicyValueName, 0);

        string? providerId = "sentinel";
        var ex = Assert.Throws<UnauthorizedAccessException>(() =>
            RegistryEngine.TryGetMdmPolicyManagerProvider(
                Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out providerId));
        Assert.Null(providerId);
        Assert.IsType<SecurityException>(ex.InnerException);

        string? providerSetId = "sentinel";
        Assert.Throws<UnauthorizedAccessException>(() =>
            RegistryEngine.TryGetMdmPolicyManagerProvider(
                Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, $"{PolicyValueName}_ProviderSet", out providerSetId));
        Assert.Null(providerSetId);
    }

    [Fact]
    public void ReadableWritableTarget_DeniedProviderWithoutNestedChildren_ThrowsUnauthorizedAccessException()
    {
        using var tree = new TempPolicyManagerTree();
        var targetSubKey = tree.CreateCurrentValue(TestSid, "Connectivity", PolicyValueName, 0);
        var lockedProvider = tree.EnsureSubKey(@"providers\MDM-LockedEmpty");

        // Even with no nested scope/area keys under MDM-LockedEmpty, stepwise probing must fail closed
        // instead of letting bypass-traverse return null as if the policy were unmanaged.
        tree.DenyCurrentUser(lockedProvider, RegistryRights.ReadKey);
        AssertTargetReadableAndWritable(targetSubKey, PolicyValueName, 0);

        string? providerId = "sentinel";
        var ex = Assert.Throws<UnauthorizedAccessException>(() =>
            RegistryEngine.TryGetMdmPolicyManagerProvider(
                Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out providerId));
        Assert.Null(providerId);
        Assert.IsType<SecurityException>(ex.InnerException);
    }

    [Theory]
    [InlineData("provider", @"providers\MDM-Locked", false, RegistryRights.ReadKey)]
    [InlineData("scope", $@"providers\MDM-Locked\{TestSid}", false, RegistryRights.ReadKey)]
    [InlineData("area-parent", $@"providers\MDM-Locked\{TestSid}\Connectivity", false, RegistryRights.ReadKey)]
    [InlineData("area-leaf", $@"providers\MDM-Locked\{TestSid}\Connectivity\SubArea", false, RegistryRights.ReadKey)]
    [InlineData("area-leaf-query", $@"providers\MDM-Locked\{TestSid}\Connectivity\SubArea", false, RegistryRights.QueryValues)]
    [InlineData("default-scope", @"providers\MDM-Locked\default", true, RegistryRights.ReadKey)]
    [InlineData("default-area-parent", @"providers\MDM-Locked\default\Connectivity", true, RegistryRights.ReadKey)]
    [InlineData("default-area-leaf", @"providers\MDM-Locked\default\Connectivity\SubArea", true, RegistryRights.ReadKey)]
    public void ReadableWritableTarget_DeniedNestedProviderProbe_ThrowsUnauthorizedAccessException(
        string _,
        string relativeKeyToDeny,
        bool defaultScopeFallback,
        RegistryRights deniedRights)
    {
        using var tree = new TempPolicyManagerTree();
        var targetSubKey = tree.CreateCurrentValue(TestSid, @"Connectivity\SubArea", PolicyValueName, 0);
        tree.CreateProviderValue(
            "MDM-Locked",
            defaultScopeFallback ? "default" : TestSid,
            @"Connectivity\SubArea",
            PolicyValueName,
            1);

        tree.DenyCurrentUser(tree.RelativePath(relativeKeyToDeny), deniedRights);
        AssertTargetReadableAndWritable(targetSubKey, PolicyValueName, 0);

        string? providerId = "sentinel";
        var ex = Assert.Throws<UnauthorizedAccessException>(() =>
            RegistryEngine.TryGetMdmPolicyManagerProvider(
                Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out providerId));
        Assert.Null(providerId);
        Assert.IsType<SecurityException>(ex.InnerException);
    }

    [Fact]
    public void ReadableWritableTarget_UnrelatedReadableProviderThenDeniedProvider_ThrowsUnauthorizedAccessException()
    {
        using var tree = new TempPolicyManagerTree();
        var targetSubKey = tree.CreateCurrentValue(TestSid, "Connectivity", PolicyValueName, 0);
        tree.CreateProviderValue("AAA-Unrelated", TestSid, "Connectivity", "OtherPolicy", 1);
        var deniedLeaf = tree.CreateProviderValue("ZZZ-Locked", TestSid, "Connectivity", PolicyValueName, 1);

        tree.DenyCurrentUser(deniedLeaf, RegistryRights.ReadKey);
        AssertTargetReadableAndWritable(targetSubKey, PolicyValueName, 0);

        string? providerId = "sentinel";
        Assert.Throws<UnauthorizedAccessException>(() =>
            RegistryEngine.TryGetMdmPolicyManagerProvider(
                Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out providerId));
        Assert.Null(providerId);
    }

    [Fact]
    public void DeniedCurrentKeyOrPolicyManagerRoot_ThrowsUnauthorizedAccessException()
    {
        // A. Target current\<scope>\<area> itself denies read
        using (var tree = new TempPolicyManagerTree())
        {
            var targetSubKey = tree.CreateCurrentValue(TestSid, "Connectivity", PolicyValueName, 0);
            tree.DenyCurrentUser(targetSubKey, RegistryRights.ReadKey);

            string? providerId = "sentinel";
            Assert.Throws<UnauthorizedAccessException>(() =>
                RegistryEngine.TryGetMdmPolicyManagerProvider(
                    Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out providerId));
            Assert.Null(providerId);
        }

        // B. PolicyManager root denies read while providers does not exist
        using (var tree = new TempPolicyManagerTree())
        {
            var targetSubKey = tree.CreateCurrentValue(TestSid, "Connectivity", PolicyValueName, 0);
            tree.DenyCurrentUser(tree.PolicyManagerRoot, RegistryRights.ReadKey);

            string? providerId = "sentinel";
            Assert.Throws<UnauthorizedAccessException>(() =>
                RegistryEngine.TryGetMdmPolicyManagerProvider(
                    Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out providerId));
            Assert.Null(providerId);
        }

        // C. Target area does not exist yet, while current\<scope> denies read
        using (var tree = new TempPolicyManagerTree())
        {
            var scopeKey = tree.EnsureSubKey($@"current\{TestSid}");
            var missingTarget = $@"{scopeKey}\Connectivity";
            tree.DenyCurrentUser(scopeKey, RegistryRights.ReadKey);

            string? providerId = "sentinel";
            Assert.Throws<UnauthorizedAccessException>(() =>
                RegistryEngine.TryGetMdmPolicyManagerProvider(
                    Registry.CurrentUser, tree.PolicyManagerRoot, missingTarget, PolicyValueName, out providerId));
            Assert.Null(providerId);
        }
    }

    [Fact]
    public void WinningProviderOnCurrentKey_ReturnsTrueEvenWhenProvidersDenied()
    {
        using var tree = new TempPolicyManagerTree();
        var targetSubKey = tree.CreateCurrentValue(TestSid, "Connectivity", PolicyValueName, 1);
        tree.SetValue(targetSubKey, $"{PolicyValueName}_WinningProvider", "MDM-Explicit", RegistryValueKind.String);
        var providersSubKey = tree.EnsureSubKey("providers");

        tree.DenyCurrentUser(providersSubKey, RegistryRights.ReadKey);

        Assert.True(RegistryEngine.TryGetMdmPolicyManagerProvider(
            Registry.CurrentUser, tree.PolicyManagerRoot, targetSubKey, PolicyValueName, out var providerId));
        Assert.Equal("MDM-Explicit", providerId);
    }

    private static void AssertTargetReadableAndWritable(string targetSubKey, string valueName, int expectedValue)
    {
        using var key = Registry.CurrentUser.OpenSubKey(targetSubKey, writable: true);
        Assert.NotNull(key);
        Assert.Equal(expectedValue, key!.GetValue(valueName));
        key.SetValue("JettisonWriteProbe", 1, RegistryValueKind.DWord);
        Assert.Equal(1, key.GetValue("JettisonWriteProbe"));
        key.DeleteValue("JettisonWriteProbe", throwOnMissingValue: false);
    }

    private sealed class TempPolicyManagerTree : IDisposable
    {
        private readonly string _guid = Guid.NewGuid().ToString("N");
        private readonly SecurityIdentifier _currentUserSid;
        private readonly List<(RegistryKey Handle, RegistryAccessRule Rule)> _locks = [];

        public string BaseSubKey => $@"Software\JettisonTest\{_guid}";
        public string PolicyManagerRoot => $@"{BaseSubKey}\PolicyManager";

        public TempPolicyManagerTree()
        {
            using var id = WindowsIdentity.GetCurrent();
            _currentUserSid = id.User ?? throw new InvalidOperationException("Current user SID unavailable.");
            using var key = Registry.CurrentUser.CreateSubKey(PolicyManagerRoot, writable: true);
            Assert.NotNull(key);
        }

        public string RelativePath(string relativeSubKey) => $@"{PolicyManagerRoot}\{relativeSubKey.Trim('\\')}";

        public string EnsureSubKey(string relativeSubKey)
        {
            var full = RelativePath(relativeSubKey);
            using var key = Registry.CurrentUser.CreateSubKey(full, writable: true);
            Assert.NotNull(key);
            return full;
        }

        public string CreateCurrentValue(string scope, string area, string valueName, int value)
        {
            var subKey = RelativePath($@"current\{scope}\{area}");
            SetValue(subKey, valueName, value, RegistryValueKind.DWord);
            return subKey;
        }

        public string CreateProviderValue(string providerId, string scope, string area, string valueName, int value)
        {
            var subKey = RelativePath($@"providers\{providerId}\{scope}\{area}");
            SetValue(subKey, valueName, value, RegistryValueKind.DWord);
            return subKey;
        }

        public void SetValue(string fullSubKey, string valueName, object value, RegistryValueKind kind)
        {
            using var key = Registry.CurrentUser.CreateSubKey(fullSubKey, writable: true);
            Assert.NotNull(key);
            key!.SetValue(valueName, value, kind);
        }

        public void DenyCurrentUser(string fullSubKey, RegistryRights rights)
        {
            var handle = Registry.CurrentUser.OpenSubKey(
                fullSubKey,
                RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ReadPermissions | RegistryRights.ChangePermissions)
                ?? throw new InvalidOperationException($"Unable to open '{fullSubKey}' for ACL modification.");

            var rule = new RegistryAccessRule(
                _currentUserSid,
                rights,
                InheritanceFlags.None,
                PropagationFlags.None,
                AccessControlType.Deny);

            try
            {
                var acl = handle.GetAccessControl(AccessControlSections.Access);
                acl.AddAccessRule(rule);
                handle.SetAccessControl(acl);
                _locks.Add((handle, rule));
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            for (int i = _locks.Count - 1; i >= 0; i--)
            {
                var (handle, rule) = _locks[i];
                try
                {
                    var acl = handle.GetAccessControl(AccessControlSections.Access);
                    acl.RemoveAccessRule(rule);
                    handle.SetAccessControl(acl);
                }
                finally
                {
                    handle.Dispose();
                }
            }

            _locks.Clear();
            using var testRoot = Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            try { testRoot?.DeleteSubKeyTree(_guid, throwOnMissingSubKey: false); } catch { }
        }
    }
}
