using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Jettison.Core;
using Microsoft.Win32;
using Xunit;

namespace Jettison.Tests;

public sealed class ReinstallSafetyTests
{
    [Fact]
    public void OneDriveRollback_InterruptedResidueCleanupCheckpoint_ReportsUnknownProgressWithoutWinGet()
    {
        var root = Directory.CreateTempSubdirectory("jettison-reinstall-od-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var versionDir = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", OneDriveResidueEngine.ResidueVersion);
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(versionDir);

            byte[] adalBytes = Encoding.UTF8.GetBytes("interrupted-residue-cleanup-payload");
            var manifest = new List<OneDriveResidueManifestEntry>
            {
                new(Convert.ToHexString(SHA256.HashData(adalBytes)), adalBytes.Length, "adal.dll")
            };
            File.WriteAllBytes(Path.Combine(versionDir, "adal.dll"), adalBytes);

            AppliedOneDriveRecord? checkpoint = null;
            Assert.Throws<IOException>(() => OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => throw new InvalidOperationException("OneDriveSetup must not run when OneDrive is absent."),
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 500,
                pollIntervalMs: 10,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest,
                beforeChange: pending =>
                {
                    checkpoint = pending;
                    throw new IOException("simulated crash after PendingVerification checkpoint");
                }));

            Assert.NotNull(checkpoint);
            Assert.True(checkpoint!.Changed);
            Assert.Equal("PendingVerification", checkpoint.Status);
            Assert.NotNull(checkpoint.Before);
            Assert.False(checkpoint.Before!.Installed);
            Assert.False(checkpoint.Uninstalled);
            Assert.False(checkpoint.ResidueCleaned);
            Assert.Equal(0, checkpoint.ResidueRemovedFileCount);
            Assert.Equal(0, checkpoint.ResidueRemovedBytes);

            // Verify both a fresh interrupted checkpoint and a legacy checkpoint with empty ResidueDirPath.
            var legacyCheckpoint = new AppliedOneDriveRecord
            {
                Changed = true,
                Status = "PendingVerification",
                Before = checkpoint.Before,
                ResidueDirPath = ""
            };

            foreach (var (recStatus, odRecord) in new[]
            {
                ("PendingVerification", checkpoint),
                ("Failed", legacyCheckpoint)
            })
            {
                var rec = new AppliedItemRecord
                {
                    Id = "onedrive.uninstall-onedrive",
                    Title = "Uninstall Microsoft OneDrive",
                    Category = "onedrive",
                    Kind = "onedrive-uninstall",
                    Scope = "CurrentUser",
                    Status = recStatus,
                    Changed = true,
                    WinGetId = OneDriveEngine.DefaultWinGetId,
                    OneDriveRecord = odRecord
                };

                var rb = OneDriveEngine.Rollback(
                    rec,
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: fakeLocalAppData,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false,
                    residueManifestOverride: manifest);

                Assert.Equal("NotReversible", rb.Status);
                Assert.Equal(OneDriveEngine.IrreversibleCacheRollbackMethod, rb.RollbackMethod);
                Assert.False(rb.CurrentUserRemoved);
                Assert.False(rb.CurrentUserInstalledNow);
                Assert.Null(rb.WinGetId);
                Assert.Null(rb.ReinstallCommand);
                Assert.Contains("unknown", rb.Note ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains("irreversible", rb.Note ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains("reinstall is not required", rb.Note ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("winget", rb.Note ?? "", StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void OneDriveRollback_InterruptedSetupLogsCheckpoint_ReportsUnknownSetupLogProgressWithoutWinGet()
    {
        var root = Directory.CreateTempSubdirectory("jettison-reinstall-odlogs-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var setupLogsDir = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", "setup", "logs");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(setupLogsDir);

            File.WriteAllText(Path.Combine(setupLogsDir, "Install-2026-12-15.1200.1234.1.odl"), "odl-log");

            AppliedOneDriveRecord? checkpoint = null;
            Assert.Throws<IOException>(() => OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => throw new InvalidOperationException("OneDriveSetup must not run when OneDrive is absent."),
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 500,
                pollIntervalMs: 10,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                beforeChange: pending =>
                {
                    checkpoint = pending;
                    throw new IOException("simulated interruption during setup log cleanup");
                }));

            Assert.NotNull(checkpoint);
            Assert.True(OneDriveEngine.IsSetupLogsDirPath(checkpoint!.ResidueDirPath));
            Assert.NotNull(checkpoint.Before);
            Assert.False(checkpoint.Before!.Installed);

            var rec = new AppliedItemRecord
            {
                Id = "onedrive.uninstall-onedrive",
                Title = "Uninstall Microsoft OneDrive",
                Category = "onedrive",
                Kind = "onedrive-uninstall",
                Scope = "CurrentUser",
                Status = "PendingVerification",
                Changed = true,
                WinGetId = OneDriveEngine.DefaultWinGetId,
                OneDriveRecord = checkpoint
            };

            var rb = OneDriveEngine.Rollback(
                rec,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false);

            Assert.Equal("NotReversible", rb.Status);
            Assert.Equal(OneDriveEngine.IrreversibleCacheRollbackMethod, rb.RollbackMethod);
            Assert.False(rb.CurrentUserRemoved);
            Assert.False(rb.CurrentUserInstalledNow);
            Assert.Null(rb.WinGetId);
            Assert.Null(rb.ReinstallCommand);
            Assert.Contains("setup log", rb.Note ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Contains("unknown", rb.Note ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("winget", rb.Note ?? "", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void OneDriveRollback_InterruptedUninstallCheckpoint_StillReportsReinstallRequiredWhenAbsent()
    {
        var root = Directory.CreateTempSubdirectory("jettison-reinstall-oduninst-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(fakeLocalAppData);

            var rec = new AppliedItemRecord
            {
                Id = "onedrive.uninstall-onedrive",
                Title = "Uninstall Microsoft OneDrive",
                Category = "onedrive",
                Kind = "onedrive-uninstall",
                Scope = "CurrentUser",
                Status = "PendingVerification",
                Changed = true,
                WinGetId = OneDriveEngine.DefaultWinGetId,
                OneDriveRecord = new AppliedOneDriveRecord
                {
                    Changed = true,
                    Status = "PendingVerification",
                    Before = new OneDriveState { Installed = true }
                }
            };

            var rb = OneDriveEngine.Rollback(
                rec,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false);

            Assert.Equal("ReinstallRequired", rb.Status);
            Assert.Equal("ReinstallRequired", rb.RollbackMethod);
            Assert.True(rb.CurrentUserRemoved);
            Assert.False(rb.CurrentUserInstalledNow);
            Assert.Equal(OneDriveEngine.DefaultWinGetId, rb.WinGetId);
            Assert.Equal(OneDriveEngine.DefaultReinstallCommand, rb.ReinstallCommand);
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void WinGetReinstall_BuildStartInfo_UsesArgumentListAndRedirectsStreams()
    {
        var psi = AppxEngine.BuildWinGetReinstallStartInfo(" 9NKSQGP7F2NH ");

        Assert.Equal("winget.exe", psi.FileName);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.RedirectStandardOutput);
        Assert.True(psi.RedirectStandardError);
        Assert.True(psi.CreateNoWindow);
        Assert.Equal(
            ["install", "--id", "9NKSQGP7F2NH", "--source", "msstore", "--accept-package-agreements", "--accept-source-agreements", "--silent"],
            psi.ArgumentList.ToArray());

        Assert.Throws<ArgumentException>(() => AppxEngine.BuildWinGetReinstallStartInfo("   "));
    }

    [Fact]
    public void RunCombinedOutputProcess_LargeStdErrBeforeStdOut_DrainsConcurrentlyWithoutDeadlock()
    {
        const int errorPayloadLength = 65_536;
        var script = $"[Console]::Error.WriteLine('E' * {errorPayloadLength}); [Console]::Out.WriteLine('STDOUT_OK')";
        var psi = CreateHarmlessPowerShellStartInfo(script);

        var (exitCode, output) = AppxEngine.RunCombinedOutputProcess(psi, timeoutMs: 20_000, contextLabel: "WinGet Appx reinstall");

        Assert.Equal(0, exitCode);
        Assert.Contains("STDOUT_OK", output, StringComparison.Ordinal);
        Assert.Contains(new string('E', errorPayloadLength), output, StringComparison.Ordinal);
    }

    [Fact]
    public void RunCombinedOutputProcess_ChildThatNeverExits_ThrowsTimeoutAndKillsChild()
    {
        var root = Directory.CreateTempSubdirectory("jettison-reinstall-timeout-");
        var pidFile = Path.Combine(root.FullName, "child.pid");
        try
        {
            var escapedPidFile = pidFile.Replace("'", "''");
            var script = $"[System.IO.File]::WriteAllText('{escapedPidFile}', $PID.ToString()); Start-Sleep -Seconds 60";
            var psi = CreateHarmlessPowerShellStartInfo(script);

            var sw = Stopwatch.StartNew();
            var ex = Assert.Throws<TimeoutException>(() =>
                AppxEngine.RunCombinedOutputProcess(psi, timeoutMs: 1_000, contextLabel: "WinGet Appx reinstall"));
            sw.Stop();

            Assert.Contains("WinGet Appx reinstall", ex.Message, StringComparison.Ordinal);
            Assert.Contains("1s", ex.Message, StringComparison.Ordinal);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"Expected bounded timeout, elapsed={sw.Elapsed}");

            if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out int pid))
            {
                bool stillRunning = false;
                try
                {
                    using var p = Process.GetProcessById(pid);
                    stillRunning = !p.HasExited;
                }
                catch (Exception lookupError) when (lookupError is ArgumentException or InvalidOperationException)
                {
                    stillRunning = false;
                }
                Assert.False(stillRunning, $"Child process {pid} should have been terminated on timeout.");
            }
        }
        finally
        {
            try { if (root.Exists) root.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void RunCombinedOutputProcess_GrandchildHoldingStreamsOpenAfterChildExit_ThrowsBoundedTimeout()
    {
        var root = Directory.CreateTempSubdirectory("jettison-reinstall-streams-");
        var pidFile = Path.Combine(root.FullName, "grandchild.pid");
        try
        {
            var psPath = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var escapedPs = psPath.Replace("'", "''");
            var escapedPidFile = pidFile.Replace("'", "''");
            var script = $$"""
                $psi = New-Object System.Diagnostics.ProcessStartInfo
                $psi.FileName = '{{escapedPs}}'
                $psi.Arguments = '-NoProfile -NonInteractive -Command "Start-Sleep -Seconds 5"'
                $psi.UseShellExecute = $false
                $psi.CreateNoWindow = $true
                $child = [System.Diagnostics.Process]::Start($psi)
                [System.IO.File]::WriteAllText('{{escapedPidFile}}', $child.Id.ToString())
                """;
            var psi = CreateHarmlessPowerShellStartInfo(script);

            var sw = Stopwatch.StartNew();
            var ex = Assert.Throws<TimeoutException>(() =>
                AppxEngine.RunCombinedOutputProcess(psi, timeoutMs: 2_500, contextLabel: "WinGet Appx reinstall"));
            sw.Stop();

            Assert.Contains("WinGet Appx reinstall", ex.Message, StringComparison.Ordinal);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(12), $"Expected bounded stream timeout, elapsed={sw.Elapsed}");
        }
        finally
        {
            try { if (root.Exists) root.Delete(recursive: true); } catch { }
        }
    }

    private static ProcessStartInfo CreateHarmlessPowerShellStartInfo(string script)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
    }

    private static void CleanupTestRegistryAndDirectory(string testUninstallBase, DirectoryInfo root)
    {
        try
        {
            using var rootKey = Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            var guidSegment = testUninstallBase.Split('\\')[2];
            rootKey?.DeleteSubKeyTree(guidSegment, throwOnMissingSubKey: false);
        }
        catch { }

        try
        {
            if (root.Exists)
                root.Delete(recursive: true);
        }
        catch { }
    }
}
