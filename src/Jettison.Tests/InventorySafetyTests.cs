using System.ComponentModel;
using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class InventorySafetyTests
{
    private const string OwnerSidA = "S-1-5-21-1000000001-1000000002-1000000003-1001";
    private const string OwnerSidB = "S-1-5-21-1000000001-1000000002-1000000003-1002";

    [Fact]
    public void PreStop_ScopesToInitiatingSessionAndOwner_AndContinuesPastUnstoppableProcess()
    {
        var candidatesByName = new Dictionary<string, IReadOnlyList<AppxEngine.PreStopProcessInfo>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Widgets"] =
            [
                new(100, "Widgets", SessionId: 1, OwnerSid: OwnerSidA),          // initiating process itself -> skip
                new(101, "Widgets", SessionId: 1, OwnerSid: OwnerSidA),          // same session + owner, unstoppable -> catch & continue
                new(102, "Widgets", SessionId: 1, OwnerSid: OwnerSidA),          // same session + owner -> stop
                new(103, "Widgets", SessionId: 1, OwnerSid: OwnerSidB),          // same session, different owner -> skip
                new(104, "Widgets", SessionId: 1, OwnerSid: null),               // same session, unknown owner -> skip (fail closed)
                new(201, "Widgets", SessionId: 2, OwnerSid: OwnerSidA),          // other interactive session, same owner -> skip
                new(202, "Widgets", SessionId: 2, OwnerSid: OwnerSidB)           // other interactive session, other owner -> skip
            ],
            ["WidgetService"] =
            [
                new(105, "WidgetService", SessionId: 1, OwnerSid: OwnerSidA.ToLowerInvariant()), // case-insensitive SID match -> stop
                new(205, "WidgetService", SessionId: 2, OwnerSid: OwnerSidA)                     // other interactive session -> skip
            ]
        };

        var attempted = new List<int>();
        var stopped = AppxEngine.StopScopedProcesses(
            packageName: "MicrosoftWindows.Client.WebExperience",
            removeCurrentUser: true,
            initiatingSessionId: 1,
            initiatingOwnerSid: OwnerSidA,
            initiatingProcessId: 100,
            enumerateProcesses: name => candidatesByName.TryGetValue(name, out var list) ? list : [],
            stopProcess: (pid, _) =>
            {
                attempted.Add(pid);
                if (pid == 101)
                    throw new Win32Exception(5, "Access is denied.");
                return true;
            });

        Assert.Equal(new[] { 101, 102, 105 }, attempted);
        Assert.Equal(new[] { 102, 105 }, stopped);
    }

    [Fact]
    public void RemovePackage_ProvisioningOnly_SkipsPreStop_AndUsesFailClosedLookups()
    {
        Assert.Empty(AppxEngine.GetPreStopProcessNames("MSTeams", removeCurrentUser: false));
        Assert.Equal(new[] { "ms-teams" }, AppxEngine.GetPreStopProcessNames("MSTeams", removeCurrentUser: true));

        bool preStopCalled = false;
        string? capturedScript = null;

        AppxEngine.RemovePackageInternal(
            packageName: "MSTeams",
            removeCurrentUser: false,
            removeProvisioned: true,
            runPowerShell: (script, _, _) =>
            {
                capturedScript = script;
                return (0, "", "");
            },
            preStopAction: (_, _) => preStopCalled = true);

        Assert.False(preStopCalled);
        Assert.NotNull(capturedScript);
        Assert.DoesNotContain("Stop-Process", capturedScript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Get-AppxProvisionedPackage -Online -ErrorAction Stop", capturedScript, StringComparison.Ordinal);
        Assert.Contains("Get-AppxPackage -Name $pkgName -ErrorAction Stop", capturedScript, StringComparison.Ordinal);
        Assert.DoesNotContain("Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue", capturedScript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue", capturedScript, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RemovePackage_CurrentUser_InvokesPreStop_AndFailsClosedOnNonZeroExit()
    {
        string? preStopPkg = null;
        bool? preStopRemoveUser = null;

        var ex = Assert.Throws<InvalidOperationException>(() =>
            AppxEngine.RemovePackageInternal(
                packageName: "Microsoft.OutlookForWindows",
                removeCurrentUser: true,
                removeProvisioned: false,
                runPowerShell: (_, _, _) => (1, "", "AppX deployment lookup failed"),
                preStopAction: (pkg, rmUser) =>
                {
                    preStopPkg = pkg;
                    preStopRemoveUser = rmUser;
                }));

        Assert.Equal("Microsoft.OutlookForWindows", preStopPkg);
        Assert.True(preStopRemoveUser);
        Assert.Contains("AppX deployment lookup failed", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AppxQuery_NonElevatedDefault_PreservesScan_AndDistinguishesRequiresAdminSources()
    {
        string? capturedScript = null;
        const string response = """
            {
              "CurrentUser": { "Status": "Succeeded", "Error": null },
              "Provisioned": { "Status": "RequiresAdmin", "Error": "Administrator elevation is required to query provisioned Appx packages." },
              "AllUsers": { "Status": "RequiresAdmin", "Error": "Administrator elevation is required to query all-users Appx packages." },
              "Items": [
                {
                  "PackageName": "MSTeams",
                  "CurrentUserInstalled": true,
                  "CurrentUserFullName": "MSTeams_24000.1.0.0_arm64__8wekyb3d8bbwe",
                  "CurrentUserFamilyName": "MSTeams_8wekyb3d8bbwe",
                  "CurrentUserVersion": "24000.1.0.0",
                  "CurrentUserLocation": "C:\\Program Files\\WindowsApps\\MSTeams",
                  "ProvisionedInstalled": false,
                  "ProvisionedPackageName": null,
                  "ProvisionedVersion": null,
                  "StagedForAllUsers": false
                }
              ]
            }
            """;

        var result = AppxEngine.QueryBatchInternal(
            packageNames: ["MSTeams"],
            knownFamilyNames: null,
            options: null,
            isElevatedOverride: false,
            runPowerShell: (script, _, _) =>
            {
                capturedScript = script;
                return (0, response, "");
            });

        Assert.NotNull(capturedScript);
        Assert.Contains("$runUser = $true", capturedScript, StringComparison.Ordinal);
        Assert.Contains("$runProv = $false", capturedScript, StringComparison.Ordinal);
        Assert.Contains("$runAll = $false", capturedScript, StringComparison.Ordinal);
        Assert.Contains("Get-AppxPackage -ErrorAction Stop", capturedScript, StringComparison.Ordinal);
        Assert.DoesNotContain("-ErrorAction SilentlyContinue", capturedScript, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(InventoryQueryStatus.Succeeded, result.CurrentUserQuery.Status);
        Assert.False(result.CurrentUserUnavailable);
        Assert.Equal(InventoryQueryStatus.RequiresAdmin, result.ProvisionedQuery.Status);
        Assert.True(result.ProvisionedUnavailable);
        Assert.Equal(InventoryQueryStatus.RequiresAdmin, result.AllUsersQuery.Status);
        Assert.True(result.AllUsersUnavailable);

        var item = Assert.Single(result.Items).Value;
        Assert.True(item.ProvisioningUnknown);
        Assert.Equal("MSTeams", item.PackageName);
        Assert.True(item.CurrentUserInstalled);
        Assert.False(item.ProvisionedInstalled);
        Assert.False(item.StagedForAllUsers);
    }

    [Fact]
    public void AppxQuery_NonElevated_FailsClosedWhenRequiredCurrentUserFails_OrAdminSourceRequired()
    {
        const string userFailedResponse = """
            {
              "CurrentUser": { "Status": "Failed", "Error": "AppXSVC RPC unavailable" },
              "Provisioned": { "Status": "RequiresAdmin", "Error": "Requires admin" },
              "AllUsers": { "Status": "RequiresAdmin", "Error": "Requires admin" },
              "Items": [
                {
                  "PackageName": "MSTeams",
                  "CurrentUserInstalled": false,
                  "ProvisionedInstalled": false,
                  "StagedForAllUsers": false
                }
              ]
            }
            """;

        var userEx = Assert.Throws<InvalidOperationException>(() =>
            AppxEngine.QueryBatchInternal(
                packageNames: ["MSTeams"],
                knownFamilyNames: null,
                options: null,
                isElevatedOverride: false,
                runPowerShell: (_, _, _) => (0, userFailedResponse, "")));
        Assert.Contains("AppXSVC RPC unavailable", userEx.Message, StringComparison.Ordinal);

        bool psInvoked = false;
        var provEx = Assert.Throws<InvalidOperationException>(() =>
            AppxEngine.QueryBatchInternal(
                packageNames: ["MSTeams"],
                knownFamilyNames: null,
                options: new AppxQueryOptions { RequireProvisioned = true },
                isElevatedOverride: false,
                runPowerShell: (_, _, _) =>
                {
                    psInvoked = true;
                    return (0, "", "");
                }));
        Assert.False(psInvoked);
        Assert.Contains("Administrator", provEx.Message, StringComparison.OrdinalIgnoreCase);

        var allEx = Assert.Throws<InvalidOperationException>(() =>
            AppxEngine.QueryBatchInternal(
                packageNames: ["MSTeams"],
                knownFamilyNames: null,
                options: new AppxQueryOptions { RequireAllUsers = true },
                isElevatedOverride: false,
                runPowerShell: (_, _, _) =>
                {
                    psInvoked = true;
                    return (0, "", "");
                }));
        Assert.False(psInvoked);
        Assert.Contains("Administrator", allEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("CurrentUser")]
    [InlineData("Provisioned")]
    [InlineData("AllUsers")]
    public void AppxQuery_ElevatedDefault_FailsClosedOnEachInventorySourceSeparately(string failedSource)
    {
        string StatusJson(string source) =>
            source == failedSource
                ? """{ "Status": "Failed", "Error": "simulated inventory error" }"""
                : """{ "Status": "Succeeded", "Error": null }""";

        var response = $$"""
            {
              "CurrentUser": {{StatusJson("CurrentUser")}},
              "Provisioned": {{StatusJson("Provisioned")}},
              "AllUsers": {{StatusJson("AllUsers")}},
              "Items": [
                {
                  "PackageName": "MSTeams",
                  "CurrentUserInstalled": false,
                  "ProvisionedInstalled": false,
                  "StagedForAllUsers": false
                }
              ]
            }
            """;

        var ex = Assert.Throws<InvalidOperationException>(() =>
            AppxEngine.QueryBatchInternal(
                packageNames: ["MSTeams"],
                knownFamilyNames: null,
                options: null,
                isElevatedOverride: true,
                runPowerShell: (_, _, _) => (0, response, "")));

        Assert.Contains("simulated inventory error", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AppxQuery_Elevated_OptionalSourceFailureReportsFailedStatusExplicitly()
    {
        const string response = """
            {
              "CurrentUser": { "Status": "Succeeded", "Error": null },
              "Provisioned": { "Status": "Failed", "Error": "DISM offline image busy" },
              "AllUsers": { "Status": "Succeeded", "Error": null },
              "Items": [
                {
                  "PackageName": "MSTeams",
                  "CurrentUserInstalled": false,
                  "ProvisionedInstalled": false,
                  "StagedForAllUsers": true
                }
              ]
            }
            """;

        var result = AppxEngine.QueryBatchInternal(
            packageNames: ["MSTeams"],
            knownFamilyNames: null,
            options: new AppxQueryOptions
            {
                QueryCurrentUser = true,
                RequireCurrentUser = true,
                QueryProvisioned = true,
                RequireProvisioned = false,
                QueryAllUsers = true,
                RequireAllUsers = false
            },
            isElevatedOverride: true,
            runPowerShell: (_, _, _) => (0, response, ""));

        Assert.Equal(InventoryQueryStatus.Succeeded, result.CurrentUserQuery.Status);
        Assert.Equal(InventoryQueryStatus.Failed, result.ProvisionedQuery.Status);
        Assert.Equal("DISM offline image busy", result.ProvisionedQuery.Error);
        Assert.True(result.ProvisionedUnavailable);
        Assert.Equal(InventoryQueryStatus.Succeeded, result.AllUsersQuery.Status);
        Assert.True(result.Items["MSTeams"].StagedForAllUsers);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{"CurrentUser":{"Status":"Succeeded"},"Provisioned":{"Status":"Succeeded"},"Items":[]}""")]
    [InlineData("""{"CurrentUser":{"Status":"0"},"Provisioned":{"Status":"Succeeded"},"AllUsers":{"Status":"Succeeded"},"Items":[]}""")]
    [InlineData("""{"CurrentUser":{"Status":"RequiresAdmin"},"Provisioned":{"Status":"Succeeded"},"AllUsers":{"Status":"Succeeded"},"Items":[]}""")]
    [InlineData("""{"CurrentUser":{"Status":"Succeeded"},"Provisioned":{"Status":"Succeeded"},"AllUsers":{"Status":"Succeeded"},"Items":[]}""")]
    [InlineData("""{"CurrentUser":{"Status":"Succeeded"},"Provisioned":{"Status":"Succeeded"},"AllUsers":{"Status":"Succeeded"},"Items":[{"PackageName":"OtherPkg","CurrentUserInstalled":false,"ProvisionedInstalled":false,"StagedForAllUsers":false}]}""")]
    [InlineData("""{"CurrentUser":{"Status":"Succeeded"},"Provisioned":{"Status":"Succeeded"},"AllUsers":{"Status":"Succeeded"},"Items":[{"PackageName":"MSTeams","CurrentUserInstalled":"false","ProvisionedInstalled":false,"StagedForAllUsers":false}]}""")]
    [InlineData("""{"CurrentUser":{"Status":"Succeeded"},"Provisioned":{"Status":"Succeeded"},"AllUsers":{"Status":"Succeeded"},"Items":[{"PackageName":"MSTeams","CurrentUserInstalled":false,"ProvisionedInstalled":false,"StagedForAllUsers":false},{"PackageName":"msteams","CurrentUserInstalled":false,"ProvisionedInstalled":false,"StagedForAllUsers":false}]}""")]
    public void AppxQuery_FailsClosedOnMalformedOrIncompleteOutput(string badStdout)
    {
        Assert.Throws<InvalidOperationException>(() =>
            AppxEngine.QueryBatchInternal(
                packageNames: ["MSTeams"],
                knownFamilyNames: null,
                options: null,
                isElevatedOverride: true,
                runPowerShell: (_, _, _) => (0, badStdout, "")));
    }

    [Fact]
    public void AppxQuery_FailsClosedOnInconsistentInstalledFlagForUnavailableSource()
    {
        const string inconsistentResponse = """
            {
              "CurrentUser": { "Status": "Succeeded", "Error": null },
              "Provisioned": { "Status": "RequiresAdmin", "Error": "Requires admin" },
              "AllUsers": { "Status": "RequiresAdmin", "Error": "Requires admin" },
              "Items": [
                {
                  "PackageName": "MSTeams",
                  "CurrentUserInstalled": false,
                  "ProvisionedInstalled": true,
                  "StagedForAllUsers": false
                }
              ]
            }
            """;

        Assert.Throws<InvalidOperationException>(() =>
            AppxEngine.QueryBatchInternal(
                packageNames: ["MSTeams"],
                knownFamilyNames: null,
                options: null,
                isElevatedOverride: false,
                runPowerShell: (_, _, _) => (0, inconsistentResponse, "")));
    }

    [Fact]
    public void ScheduledTaskQuery_ScriptDoesNotSuppressErrors_AndFailsClosedOnErrorOrMalformedOutput()
    {
        var script = ScheduledTaskEngine.BuildQueryAllScript();
        Assert.Contains("$ErrorActionPreference = 'Stop'", script, StringComparison.Ordinal);
        Assert.Contains("Get-ScheduledTask -ErrorAction Stop", script, StringComparison.Ordinal);
        Assert.DoesNotContain("$ErrorActionPreference = 'SilentlyContinue'", script, StringComparison.OrdinalIgnoreCase);

        var exitEx = Assert.Throws<InvalidOperationException>(() =>
            ScheduledTaskEngine.QueryAllInternal(
                throwOnError: true,
                runPowerShell: (_, _, _) => (1, "", "Task Scheduler CIM query failed")));
        Assert.Contains("Task Scheduler CIM query failed", exitEx.Message, StringComparison.Ordinal);

        string[] badOutputs =
        [
            "",
            "not-json",
            "[]",
            "{}",
            """{"Status":"Failed","Error":"Access denied","Tasks":[]}""",
            """{"Status":"Succeeded"}""",
            """{"Status":"Succeeded","Tasks":[null]}""",
            """{"Status":"Succeeded","Tasks":[{"TaskPath":"\\","TaskName":"","State":"Ready"}]}""",
            """{"Status":"Succeeded","Tasks":[{"TaskPath":"\\","TaskName":"TaskA","State":"CorruptState"}]}"""
        ];

        foreach (var bad in badOutputs)
        {
            Assert.Throws<InvalidOperationException>(() =>
                ScheduledTaskEngine.QueryAllInternal(
                    throwOnError: true,
                    runPowerShell: (_, _, _) => (0, bad, "")));
        }

        var detailedFailure = ScheduledTaskEngine.QueryAllInternal(
            throwOnError: false,
            runPowerShell: (_, _, _) => (1, "", "CIM provider unavailable"));
        Assert.True(detailedFailure.Unavailable);
        Assert.Equal(InventoryQueryStatus.Failed, detailedFailure.Query.Status);
        Assert.Contains("CIM provider unavailable", detailedFailure.Query.Error ?? "", StringComparison.Ordinal);
        Assert.Empty(detailedFailure.Tasks);
    }

    [Fact]
    public void ScheduledTaskEvaluateAndStatesEquivalent_NeverTreatUnavailableOrUnknownAsCompliant()
    {
        var specs = new[]
        {
            new ScheduledTaskOperationSpec
            {
                TaskPath = @"\Microsoft\Windows\Application Experience\",
                TaskName = "Microsoft Compatibility Appraiser",
                DesiredState = "Disabled"
            }
        };

        var unavailable = ScheduledTaskEngine.EvaluateOperations(specs, [], queryUnavailable: true);
        var unavailableItem = Assert.Single(unavailable);
        Assert.False(unavailableItem.Exists);
        Assert.Equal("Unknown", unavailableItem.CurrentState);
        Assert.False(unavailableItem.Compliant);

        var unknownLive = ScheduledTaskEngine.EvaluateOperations(
            specs,
            [new ScheduledTaskLiveInfo
            {
                TaskPath = @"\Microsoft\Windows\Application Experience\",
                TaskName = "Microsoft Compatibility Appraiser",
                State = "Unknown"
            }],
            queryUnavailable: false);
        var unknownItem = Assert.Single(unknownLive);
        Assert.True(unknownItem.Exists);
        Assert.Equal("Unknown", unknownItem.CurrentState);
        Assert.False(unknownItem.Compliant);

        Assert.False(ScheduledTaskEngine.StatesEquivalent("Unknown", "Disabled"));
        Assert.False(ScheduledTaskEngine.StatesEquivalent("Unknown", "Enabled"));
        Assert.False(ScheduledTaskEngine.StatesEquivalent("Unknown", "Ready"));
        Assert.False(ScheduledTaskEngine.StatesEquivalent("Unknown", "Unknown"));
        Assert.False(ScheduledTaskEngine.StatesEquivalent("", "Enabled"));
        Assert.True(ScheduledTaskEngine.StatesEquivalent("Ready", "Enabled"));
        Assert.True(ScheduledTaskEngine.StatesEquivalent("Running", "Enabled"));
        Assert.True(ScheduledTaskEngine.StatesEquivalent("Queued", "Ready"));
        Assert.True(ScheduledTaskEngine.StatesEquivalent("Disabled", "Disabled"));
        Assert.True(ScheduledTaskEngine.StatesEquivalent("Missing", "Missing"));
        Assert.False(ScheduledTaskEngine.StatesEquivalent("Missing", "Disabled"));
    }

    [Theory]
    [InlineData("Ready", true)]
    [InlineData("Unknown", false)]
    [InlineData("Missing", false)]
    public void TaskLookupRetryRequiresKnownExactTarget(string state, bool succeeds)
    {
        void Execute() => ScheduledTaskEngine.SetTaskStatesBatchInternal(
            [(@"\JettisonSynthetic\", "FakeTask", false)],
            runPowerShell: (script, timeout, context) =>
            {
                var mocks = $$"""
                    $script:calls = 0
                    function Disable-ScheduledTask {
                        [CmdletBinding()] param($TaskPath, $TaskName)
                        $script:calls++
                        if ($script:calls -eq 1) {
                            $PSCmdlet.ThrowTerminatingError([System.Management.Automation.ErrorRecord]::new(
                                [Exception]::new('lookup failed'), 'HRESULT 0x80070002',
                                [System.Management.Automation.ErrorCategory]::ObjectNotFound, $null))
                        }
                    }
                    function Stop-ScheduledTask {}
                    function Get-ScheduledTask($TaskPath, $TaskName) {
                        if ($script:calls -eq 1 -and '{{state}}' -eq 'Missing') { return }
                        $live = if ($script:calls -eq 1) { '{{state}}' } else { 'Disabled' }
                        [pscustomobject]@{TaskPath=$TaskPath;TaskName=$TaskName;State=$live}
                    }
                    """;
                return ScheduledTaskEngine.RunPowerShell(mocks + Environment.NewLine + script, timeout, context);
            });

        if (succeeds) Execute();
        else Assert.Throws<InvalidOperationException>(Execute);
    }

    [Fact]
    public void ScheduledTaskSetTaskStatesBatch_FailsClosedOnMalformedVerificationOrStateMismatch()
    {
        var changes = new[] { (@"\Microsoft\Windows\Test\", "SampleTask", false) };

        const string validVerify = """
            {"Status":"Succeeded","Error":null,"Tasks":[{"TaskPath":"\\Microsoft\\Windows\\Test\\","TaskName":"SampleTask","State":"Disabled"}]}
            """;
        ScheduledTaskEngine.SetTaskStatesBatchInternal(
            changes,
            runPowerShell: (script, _, _) =>
            {
                Assert.Contains("Disable-ScheduledTask -TaskPath '\\Microsoft\\Windows\\Test\\' -TaskName 'SampleTask' -ErrorAction Stop", script, StringComparison.Ordinal);
                Assert.Contains("Get-ScheduledTask -TaskPath '\\Microsoft\\Windows\\Test\\' -TaskName 'SampleTask' -ErrorAction Stop", script, StringComparison.Ordinal);
                return (0, validVerify, "");
            });

        string[] failingVerifyPayloads =
        [
            "",
            "malformed-json",
            """{"Status":"Succeeded","Error":null,"Tasks":[]}""",
            """{"Status":"Succeeded","Error":null,"Tasks":[{"TaskPath":"\\Microsoft\\Windows\\Test\\","TaskName":"SampleTask","State":"Ready"}]}""",
            """{"Status":"Succeeded","Error":null,"Tasks":[{"TaskPath":"\\Microsoft\\Windows\\Test\\","TaskName":"SampleTask","State":"Unknown"}]}""",
            """{"Status":"Succeeded","Error":null,"Tasks":[{"TaskPath":"\\Microsoft\\Windows\\Test\\","TaskName":"SampleTask","State":"Disabled"},{"TaskPath":"\\Microsoft\\Windows\\Test\\","TaskName":"SampleTask","State":"Disabled"}]}"""
        ];

        foreach (var payload in failingVerifyPayloads)
        {
            Assert.Throws<InvalidOperationException>(() =>
                ScheduledTaskEngine.SetTaskStatesBatchInternal(
                    changes,
                    runPowerShell: (_, _, _) => (0, payload, "")));
        }
    }
}
