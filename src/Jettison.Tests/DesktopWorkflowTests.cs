using Jettison.App;
using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class DesktopWorkflowTests
{
    [Fact]
    public void ElevationTransfersAllIdsWithoutLaunchingCliOrApplying()
    {
        var ids = CatalogLoader.LoadCatalog().Items.Select(item => item.Id).ToArray();
        var args = ElevationSelectionTransfer.BuildRelaunchArgs(ids, ids, true, "dark", "ru");
        Assert.False(CliCommandParser.IsCliInvocation(args));
        var parsed = ElevationSelectionTransfer.ParseArgs(args, ids);
        Assert.True(parsed.IsValid);
        Assert.True(parsed.PromptPlan);
        Assert.Equal(ids, parsed.ItemIds);
        Assert.True(ElevationSelectionTransfer.IsUacCancelled(new System.ComponentModel.Win32Exception(1223)));
        Assert.True(ElevationSelectionTransfer.ParseArgs(args, ids.Skip(1).ToArray()).IsInvalid);
        Assert.True(ElevationSelectionTransfer.ParseArgs(["--ui-select", "bad/path"], ids).IsInvalid);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WinGetSuccessRequiresVerifiedCurrentUserInstallation(bool present, bool readable)
    {
        const string name = "Microsoft.Xbox.TCUI";
        var result = ReinstallVerifier.VerifyAppx(name, name, true, 0, "", _ => new()
        {
            CurrentUserQuery = new() { Status = readable ? InventoryQueryStatus.Succeeded : InventoryQueryStatus.Failed },
            Items = { [name] = new() { CurrentUserInstalled = present, ProvisioningUnknown = true } }
        });
        Assert.Equal(present && readable, result.IsConfirmedCurrentUserRecovery);
        Assert.Equal(ProvisioningVerificationStatus.Unverified, result.ProvisioningStatus);
    }

    [Fact]
    public void InstallerExitAloneDoesNotConfirmOneDriveRecovery()
    {
        var result = ReinstallVerifier.VerifyOneDrive("OneDrive", 0, "",
            () => new OneDriveState { Installed = false });
        Assert.False(result.IsConfirmedCurrentUserRecovery);
        foreach (var state in new[] { new OneDriveState { Installed = true },
            new OneDriveState { Installed = true, OneDriveExeExists = true, SetupRunning = true } })
            Assert.False(ReinstallVerifier.VerifyOneDrive("OneDrive", 0, "", () => state).IsConfirmedCurrentUserRecovery);
    }
}
