using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Jettison.Core;

public enum InventoryQueryStatus
{
    Succeeded,
    Skipped,
    RequiresAdmin,
    Failed
}

public sealed class InventorySourceStatus
{
    public InventoryQueryStatus Status { get; init; }
    public string? Error { get; init; }

    public bool IsSucceeded => Status == InventoryQueryStatus.Succeeded;
    public bool IsUnavailable => Status != InventoryQueryStatus.Succeeded;
}

public sealed class AppxQueryOptions
{
    public bool QueryCurrentUser { get; init; } = true;
    public bool RequireCurrentUser { get; init; } = true;
    public bool QueryProvisioned { get; init; } = true;
    public bool RequireProvisioned { get; init; }
    public bool QueryAllUsers { get; init; } = true;
    public bool RequireAllUsers { get; init; }

    public static AppxQueryOptions CreateDefault(bool isElevated) => new()
    {
        QueryCurrentUser = true,
        RequireCurrentUser = true,
        QueryProvisioned = true,
        RequireProvisioned = isElevated,
        QueryAllUsers = true,
        RequireAllUsers = isElevated
    };
}

public sealed class AppxBatchQueryResult
{
    public Dictionary<string, AppxItemState> Items { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public InventorySourceStatus CurrentUserQuery { get; init; } = new() { Status = InventoryQueryStatus.Skipped };
    public InventorySourceStatus ProvisionedQuery { get; init; } = new() { Status = InventoryQueryStatus.Skipped };
    public InventorySourceStatus AllUsersQuery { get; init; } = new() { Status = InventoryQueryStatus.Skipped };

    public bool CurrentUserUnavailable => !CurrentUserQuery.IsSucceeded;
    public bool ProvisionedUnavailable => !ProvisionedQuery.IsSucceeded;
    public bool AllUsersUnavailable => !AllUsersQuery.IsSucceeded;
}

public static class AppxEngine
{
    internal readonly record struct PreStopProcessInfo(int ProcessId, string ProcessName, int SessionId, string? OwnerSid);

    public static Dictionary<string, AppxItemState> QueryBatch(
        IEnumerable<string> packageNames,
        IReadOnlyDictionary<string, string?>? knownFamilyNames = null)
        => QueryBatchDetailed(packageNames, knownFamilyNames).Items;

    public static AppxBatchQueryResult QueryBatchDetailed(
        IEnumerable<string> packageNames,
        IReadOnlyDictionary<string, string?>? knownFamilyNames = null,
        AppxQueryOptions? options = null)
        => QueryBatchInternal(packageNames, knownFamilyNames, options, isElevatedOverride: null, runPowerShell: null);

    internal static AppxBatchQueryResult QueryBatchInternal(
        IEnumerable<string> packageNames,
        IReadOnlyDictionary<string, string?>? knownFamilyNames,
        AppxQueryOptions? options,
        bool? isElevatedOverride,
        Func<string, int, string, (int ExitCode, string StdOut, string StdErr)>? runPowerShell)
    {
        ArgumentNullException.ThrowIfNull(packageNames);

        var names = packageNames
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0)
            return new AppxBatchQueryResult();

        bool isElevated = isElevatedOverride ?? IsCurrentProcessElevated();
        var effectiveOptions = options ?? AppxQueryOptions.CreateDefault(isElevated);

        bool wantUser = effectiveOptions.QueryCurrentUser || effectiveOptions.RequireCurrentUser;
        bool wantProv = effectiveOptions.QueryProvisioned || effectiveOptions.RequireProvisioned;
        bool wantAll = effectiveOptions.QueryAllUsers || effectiveOptions.RequireAllUsers;

        if (effectiveOptions.RequireProvisioned && !isElevated)
            throw new InvalidOperationException("Appx provisioned package query requires an elevated Administrator session.");
        if (effectiveOptions.RequireAllUsers && !isElevated)
            throw new InvalidOperationException("Appx all-users package query requires an elevated Administrator session.");

        bool runUser = wantUser;
        bool runProv = wantProv && isElevated;
        bool runAll = wantAll && isElevated;

        var expectedUserWhenNotRun = InventoryQueryStatus.Skipped;
        var expectedProvWhenNotRun = wantProv ? InventoryQueryStatus.RequiresAdmin : InventoryQueryStatus.Skipped;
        var expectedAllWhenNotRun = wantAll ? InventoryQueryStatus.RequiresAdmin : InventoryQueryStatus.Skipped;

        if (!runUser && !runProv && !runAll)
        {
            var emptyItems = new Dictionary<string, AppxItemState>(StringComparer.OrdinalIgnoreCase);
            var localAppDataSkipped = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var n in names)
            {
                string? knownPfn = null;
                if (knownFamilyNames is not null)
                    knownFamilyNames.TryGetValue(n, out knownPfn);
                string? appDataPath = !string.IsNullOrEmpty(knownPfn)
                    ? Path.Combine(localAppDataSkipped, "Packages", knownPfn)
                    : null;
                emptyItems[n] = new AppxItemState
                {
                    ProvisioningUnknown = true,
                    PackageName = n,
                    CurrentUserFamilyName = knownPfn,
                    AppDataPath = appDataPath,
                    AppDataExists = appDataPath is not null && Directory.Exists(appDataPath)
                };
            }

            return new AppxBatchQueryResult
            {
                Items = emptyItems,
                CurrentUserQuery = new InventorySourceStatus { Status = expectedUserWhenNotRun },
                ProvisionedQuery = new InventorySourceStatus
                {
                    Status = expectedProvWhenNotRun,
                    Error = expectedProvWhenNotRun == InventoryQueryStatus.RequiresAdmin
                        ? "Administrator elevation is required to query provisioned Appx packages."
                        : null
                },
                AllUsersQuery = new InventorySourceStatus
                {
                    Status = expectedAllWhenNotRun,
                    Error = expectedAllWhenNotRun == InventoryQueryStatus.RequiresAdmin
                        ? "Administrator elevation is required to query all-users Appx packages."
                        : null
                }
            };
        }

        var script = BuildQueryBatchScript(names, runUser, runProv, runAll, expectedProvWhenNotRun, expectedAllWhenNotRun);
        var runner = runPowerShell ?? RunPowerShell;
        var (exitCode, stdout, stderr) = runner(script, 120_000, "Appx batch query");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"Appx batch query failed (exit {exitCode}): {FormatProcessError(stdout, stderr)}");

        return ParseQueryBatchEnvelope(
            stdout,
            names,
            knownFamilyNames,
            effectiveOptions,
            runUser,
            runProv,
            runAll,
            expectedUserWhenNotRun,
            expectedProvWhenNotRun,
            expectedAllWhenNotRun);
    }

    internal static string BuildQueryBatchScript(
        IReadOnlyList<string> names,
        bool runUser,
        bool runProv,
        bool runAll,
        InventoryQueryStatus expectedProvWhenNotRun,
        InventoryQueryStatus expectedAllWhenNotRun)
    {
        var quoted = string.Join(",", names.Select(n => $"'{EscapePs(n)}'"));
        var psRunUser = runUser ? "$true" : "$false";
        var psRunProv = runProv ? "$true" : "$false";
        var psRunAll = runAll ? "$true" : "$false";
        var psProvInitStatus = runProv ? "'Skipped'" : $"'{expectedProvWhenNotRun}'";
        var psProvInitError = !runProv && expectedProvWhenNotRun == InventoryQueryStatus.RequiresAdmin
            ? "'Administrator elevation is required to query provisioned Appx packages.'"
            : "$null";
        var psAllInitStatus = runAll ? "'Skipped'" : $"'{expectedAllWhenNotRun}'";
        var psAllInitError = !runAll && expectedAllWhenNotRun == InventoryQueryStatus.RequiresAdmin
            ? "'Administrator elevation is required to query all-users Appx packages.'"
            : "$null";

        return $$"""
            $ProgressPreference = 'SilentlyContinue'
            $WarningPreference = 'SilentlyContinue'
            $InformationPreference = 'SilentlyContinue'
            $ErrorActionPreference = 'Stop'
            $names = @({{quoted}})
            $runUser = {{psRunUser}}
            $runProv = {{psRunProv}}
            $runAll = {{psRunAll}}

            $userStatus = 'Skipped'
            $userError = $null
            $userMap = @{}
            if ($runUser) {
                $userOk = $false
                for ($try = 0; $try -lt 3; $try++) {
                    try {
                        $userMap = @{}
                        $pkgs = Get-AppxPackage -ErrorAction Stop
                        if ($null -ne $pkgs) {
                            foreach ($p in @($pkgs)) {
                                if ($null -ne $p -and -not [string]::IsNullOrEmpty($p.Name) -and -not $userMap.ContainsKey($p.Name)) {
                                    $userMap[$p.Name] = $p
                                }
                            }
                        }
                        $userOk = $true
                        $userError = $null
                        break
                    } catch {
                        $errMsg = if ($_.Exception -and -not [string]::IsNullOrWhiteSpace($_.Exception.Message)) { $_.Exception.Message } else { ($_ | Out-String).Trim() }
                        $userError = if ([string]::IsNullOrWhiteSpace($errMsg)) { 'Current-user Appx query failed.' } else { $errMsg }
                        if ($try -lt 2) { Start-Sleep -Milliseconds 500 }
                    }
                }
                $userStatus = if ($userOk) { 'Succeeded' } else { 'Failed' }
            }

            $provStatus = {{psProvInitStatus}}
            $provError = {{psProvInitError}}
            $provMap = @{}
            if ($runProv) {
                $provOk = $false
                for ($try = 0; $try -lt 3; $try++) {
                    try {
                        $provMap = @{}
                        $provPkgs = Get-AppxProvisionedPackage -Online -ErrorAction Stop
                        if ($null -ne $provPkgs) {
                            foreach ($pr in @($provPkgs)) {
                                if ($null -ne $pr -and -not [string]::IsNullOrEmpty($pr.DisplayName) -and -not $provMap.ContainsKey($pr.DisplayName)) {
                                    $provMap[$pr.DisplayName] = $pr
                                }
                            }
                        }
                        $provOk = $true
                        $provError = $null
                        break
                    } catch {
                        $errMsg = if ($_.Exception -and -not [string]::IsNullOrWhiteSpace($_.Exception.Message)) { $_.Exception.Message } else { ($_ | Out-String).Trim() }
                        $provError = if ([string]::IsNullOrWhiteSpace($errMsg)) { 'Provisioned Appx query failed.' } else { $errMsg }
                        if ($try -lt 2) { Start-Sleep -Milliseconds 500 }
                    }
                }
                $provStatus = if ($provOk) { 'Succeeded' } else { 'Failed' }
            }

            $allStatus = {{psAllInitStatus}}
            $allError = {{psAllInitError}}
            $allMap = @{}
            if ($runAll) {
                $allOk = $false
                for ($try = 0; $try -lt 3; $try++) {
                    try {
                        $allMap = @{}
                        $allPkgs = Get-AppxPackage -AllUsers -ErrorAction Stop
                        if ($null -ne $allPkgs) {
                            foreach ($a in @($allPkgs)) {
                                if ($null -ne $a -and -not [string]::IsNullOrEmpty($a.Name) -and -not $allMap.ContainsKey($a.Name)) {
                                    $allMap[$a.Name] = $a
                                }
                            }
                        }
                        $allOk = $true
                        $allError = $null
                        break
                    } catch {
                        $errMsg = if ($_.Exception -and -not [string]::IsNullOrWhiteSpace($_.Exception.Message)) { $_.Exception.Message } else { ($_ | Out-String).Trim() }
                        $allError = if ([string]::IsNullOrWhiteSpace($errMsg)) { 'All-users Appx query failed.' } else { $errMsg }
                        if ($try -lt 2) { Start-Sleep -Milliseconds 500 }
                    }
                }
                $allStatus = if ($allOk) { 'Succeeded' } else { 'Failed' }
            }

            $items = New-Object System.Collections.ArrayList
            foreach ($n in $names) {
                $u = if ($userStatus -eq 'Succeeded') { $userMap[$n] } else { $null }
                $pr = if ($provStatus -eq 'Succeeded') { $provMap[$n] } else { $null }
                $a = if ($allStatus -eq 'Succeeded') { $allMap[$n] } else { $null }
                $pfn = if ($u -and -not [string]::IsNullOrEmpty($u.PackageFamilyName)) {
                    [string]$u.PackageFamilyName
                } elseif ($a -and -not [string]::IsNullOrEmpty($a.PackageFamilyName)) {
                    [string]$a.PackageFamilyName
                } else {
                    $null
                }
                [void]$items.Add([pscustomobject]@{
                    PackageName = $n
                    CurrentUserInstalled = [bool]$u
                    CurrentUserFullName = if ($u) { [string]$u.PackageFullName } else { $null }
                    CurrentUserFamilyName = $pfn
                    CurrentUserVersion = if ($u) { [string]$u.Version } else { $null }
                    CurrentUserLocation = if ($u) { [string]$u.InstallLocation } else { $null }
                    ProvisionedInstalled = [bool]$pr
                    ProvisionedPackageName = if ($pr) { [string]$pr.PackageName } else { $null }
                    ProvisionedVersion = if ($pr) { [string]$pr.Version } else { $null }
                    StagedForAllUsers = [bool]$a
                })
            }

            $envelope = [pscustomobject]@{
                CurrentUser = [pscustomobject]@{ Status = $userStatus; Error = $userError }
                Provisioned = [pscustomobject]@{ Status = $provStatus; Error = $provError }
                AllUsers = [pscustomobject]@{ Status = $allStatus; Error = $allError }
                Items = $items.ToArray()
            }
            $envelope | ConvertTo-Json -Depth 5 -Compress
            """;
    }

    internal static AppxBatchQueryResult ParseQueryBatchEnvelope(
        string stdout,
        IReadOnlyList<string> requestedNames,
        IReadOnlyDictionary<string, string?>? knownFamilyNames,
        AppxQueryOptions options,
        bool runUser,
        bool runProv,
        bool runAll,
        InventoryQueryStatus expectedUserWhenNotRun,
        InventoryQueryStatus expectedProvWhenNotRun,
        InventoryQueryStatus expectedAllWhenNotRun)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(stdout.Trim());
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Appx batch query returned malformed JSON: {ex.Message}", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Appx batch query returned malformed JSON: expected a root object envelope.");

            var userStatus = ReadSourceStatus(root, "CurrentUser", runUser, expectedUserWhenNotRun);
            var provStatus = ReadSourceStatus(root, "Provisioned", runProv, expectedProvWhenNotRun);
            var allStatus = ReadSourceStatus(root, "AllUsers", runAll, expectedAllWhenNotRun);

            if (options.RequireCurrentUser && !userStatus.IsSucceeded)
                throw new InvalidOperationException($"Appx current-user package query failed ({userStatus.Status}): {userStatus.Error ?? "no details"}");
            if (options.RequireProvisioned && !provStatus.IsSucceeded)
                throw new InvalidOperationException($"Appx provisioned package query failed ({provStatus.Status}): {provStatus.Error ?? "no details"}");
            if (options.RequireAllUsers && !allStatus.IsSucceeded)
                throw new InvalidOperationException($"Appx all-users package query failed ({allStatus.Status}): {allStatus.Error ?? "no details"}");

            if (!TryGetPropertyIgnoreCase(root, "Items", out var itemsElement) || itemsElement.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Appx batch query returned malformed JSON: missing 'Items' array.");

            var requestedSet = new HashSet<string>(requestedNames, StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, AppxItemState>(StringComparer.OrdinalIgnoreCase);
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            foreach (var entry in itemsElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("Appx batch query returned malformed JSON: item entry must be an object.");

                var pkgName = ReadRequiredString(entry, "PackageName", "Appx batch query item");
                if (!requestedSet.Contains(pkgName))
                    throw new InvalidOperationException($"Appx batch query returned unexpected package '{pkgName}'.");
                if (result.ContainsKey(pkgName))
                    throw new InvalidOperationException($"Appx batch query returned duplicate package '{pkgName}'.");

                bool currentUserInstalled = ReadRequiredBoolean(entry, "CurrentUserInstalled", $"Appx batch query ({pkgName})");
                bool provisionedInstalled = ReadRequiredBoolean(entry, "ProvisionedInstalled", $"Appx batch query ({pkgName})");
                bool stagedForAllUsers = ReadRequiredBoolean(entry, "StagedForAllUsers", $"Appx batch query ({pkgName})");

                if (currentUserInstalled && !userStatus.IsSucceeded)
                    throw new InvalidOperationException($"Appx batch query returned inconsistent CurrentUserInstalled=true while CurrentUser status is '{userStatus.Status}'.");
                if (provisionedInstalled && !provStatus.IsSucceeded)
                    throw new InvalidOperationException($"Appx batch query returned inconsistent ProvisionedInstalled=true while Provisioned status is '{provStatus.Status}'.");
                if (stagedForAllUsers && !allStatus.IsSucceeded)
                    throw new InvalidOperationException($"Appx batch query returned inconsistent StagedForAllUsers=true while AllUsers status is '{allStatus.Status}'.");

                var currentUserFullName = ReadOptionalString(entry, "CurrentUserFullName", $"Appx batch query ({pkgName})");
                var currentUserFamilyName = ReadOptionalString(entry, "CurrentUserFamilyName", $"Appx batch query ({pkgName})");
                var currentUserVersion = ReadOptionalString(entry, "CurrentUserVersion", $"Appx batch query ({pkgName})");
                var currentUserLocation = ReadOptionalString(entry, "CurrentUserLocation", $"Appx batch query ({pkgName})");
                var provisionedPackageName = ReadOptionalString(entry, "ProvisionedPackageName", $"Appx batch query ({pkgName})");
                var provisionedVersion = ReadOptionalString(entry, "ProvisionedVersion", $"Appx batch query ({pkgName})");

                string? pfn = currentUserFamilyName;
                if (string.IsNullOrEmpty(pfn) && knownFamilyNames is not null && knownFamilyNames.TryGetValue(pkgName, out var known))
                    pfn = known;

                string? appDataPath = !string.IsNullOrEmpty(pfn)
                    ? Path.Combine(localAppData, "Packages", pfn)
                    : null;
                bool appDataExists = appDataPath is not null && Directory.Exists(appDataPath);

                result[pkgName] = new AppxItemState
                {
                    PackageName = pkgName,
                    CurrentUserInstalled = currentUserInstalled,
                    CurrentUserFullName = currentUserFullName,
                    CurrentUserFamilyName = pfn,
                    CurrentUserVersion = currentUserVersion,
                    CurrentUserLocation = currentUserLocation,
                    ProvisionedInstalled = provisionedInstalled,
                    ProvisioningUnknown = !provStatus.IsSucceeded,
                    ProvisionedPackageName = provisionedPackageName,
                    ProvisionedVersion = provisionedVersion,
                    StagedForAllUsers = stagedForAllUsers,
                    AppDataPath = appDataPath,
                    AppDataExists = appDataExists
                };
            }

            foreach (var name in requestedNames)
            {
                if (!result.ContainsKey(name))
                    throw new InvalidOperationException($"Appx batch query response omitted requested package '{name}'.");
            }

            return new AppxBatchQueryResult
            {
                Items = result,
                CurrentUserQuery = userStatus,
                ProvisionedQuery = provStatus,
                AllUsersQuery = allStatus
            };
        }
    }

    public static void RemovePackage(string packageName, bool removeCurrentUser, bool removeProvisioned)
        => RemovePackageInternal(packageName, removeCurrentUser, removeProvisioned, runPowerShell: null, preStopAction: null);

    internal static void RemovePackageInternal(
        string packageName,
        bool removeCurrentUser,
        bool removeProvisioned,
        Func<string, int, string, (int ExitCode, string StdOut, string StdErr)>? runPowerShell,
        Action<string, bool>? preStopAction)
    {
        if (!removeCurrentUser && !removeProvisioned) return;
        if (string.IsNullOrWhiteSpace(packageName))
            throw new ArgumentException("Package name is required.", nameof(packageName));

        if (removeCurrentUser)
        {
            if (preStopAction is not null)
                preStopAction(packageName, removeCurrentUser);
            else
                StopScopedProcessesForCurrentContext(packageName, removeCurrentUser);
        }

        var script = BuildRemovePackageScript(packageName, removeCurrentUser, removeProvisioned);
        var runner = runPowerShell ?? RunPowerShell;
        var (exitCode, stdout, stderr) = runner(script, 240_000, $"Appx removal ({packageName})");
        if (exitCode != 0)
            throw new InvalidOperationException($"Appx removal for '{packageName}' failed (exit {exitCode}): {FormatProcessError(stdout, stderr)}");
    }

    internal static string BuildRemovePackageScript(string packageName, bool removeCurrentUser, bool removeProvisioned)
    {
        var esc = EscapePs(packageName);
        var rmUser = removeCurrentUser ? "$true" : "$false";
        var rmProv = removeProvisioned ? "$true" : "$false";

        // Live re-lookup avoids stale PackageFullName if Microsoft Store auto-updated the package
        // between Scan and Apply, and retries transient AppXSVC/DISM deployment lock contention.
        // Lookup errors must fail closed (ErrorAction Stop) rather than silently treating failure as absent.
        return $$"""
            $ProgressPreference = 'SilentlyContinue'
            $WarningPreference = 'SilentlyContinue'
            $InformationPreference = 'SilentlyContinue'
            $ErrorActionPreference = 'Stop'
            $pkgName = '{{esc}}'
            for ($attempt = 1; $attempt -le 3; $attempt++) {
                try {
                    if ({{rmProv}}) {
                        $provPkgs = Get-AppxProvisionedPackage -Online -ErrorAction Stop
                        if ($null -ne $provPkgs) {
                            foreach ($pr in @($provPkgs | Where-Object { $null -ne $_ -and $_.DisplayName -eq $pkgName })) {
                                Remove-AppxProvisionedPackage -Online -PackageName $pr.PackageName -ErrorAction Stop | Out-Null
                            }
                        }
                    }
                    if ({{rmUser}}) {
                        $userPkgs = Get-AppxPackage -Name $pkgName -ErrorAction Stop
                        if ($null -ne $userPkgs) {
                            foreach ($p in @($userPkgs)) {
                                if ($null -ne $p -and -not [string]::IsNullOrEmpty($p.PackageFullName)) {
                                    Remove-AppxPackage -Package $p.PackageFullName -ErrorAction Stop
                                }
                            }
                        }
                    }
                    break
                } catch {
                    if ($attempt -eq 3) { throw }
                    Start-Sleep -Seconds 5
                }
            }
            """;
    }

    internal static IReadOnlyList<string> GetPreStopProcessNames(string packageName, bool removeCurrentUser)
    {
        if (!removeCurrentUser || string.IsNullOrWhiteSpace(packageName))
            return [];

        return packageName.Trim().ToLowerInvariant() switch
        {
            "microsoftwindows.client.webexperience" => ["Widgets", "WidgetService"],
            "msteams" => ["ms-teams"],
            "microsoft.outlookforwindows" => ["olk"],
            _ => []
        };
    }

    internal static bool ShouldStopProcess(
        PreStopProcessInfo candidate,
        int initiatingSessionId,
        string? initiatingOwnerSid,
        int initiatingProcessId)
    {
        if (candidate.ProcessId <= 0 || candidate.ProcessId == initiatingProcessId)
            return false;
        if (candidate.SessionId != initiatingSessionId)
            return false;
        if (string.IsNullOrWhiteSpace(initiatingOwnerSid) || string.IsNullOrWhiteSpace(candidate.OwnerSid))
            return false;

        return string.Equals(candidate.OwnerSid, initiatingOwnerSid, StringComparison.OrdinalIgnoreCase);
    }

    internal static List<int> StopScopedProcesses(
        string packageName,
        bool removeCurrentUser,
        int initiatingSessionId,
        string? initiatingOwnerSid,
        int initiatingProcessId,
        Func<string, IReadOnlyList<PreStopProcessInfo>> enumerateProcesses,
        Func<int, string, bool> stopProcess)
    {
        var stopped = new List<int>();
        var targetNames = GetPreStopProcessNames(packageName, removeCurrentUser);
        if (targetNames.Count == 0 || string.IsNullOrWhiteSpace(initiatingOwnerSid))
            return stopped;

        var attemptedPids = new HashSet<int>();
        foreach (var procName in targetNames)
        {
            IReadOnlyList<PreStopProcessInfo> candidates;
            try
            {
                candidates = enumerateProcesses(procName);
            }
            catch
            {
                continue;
            }

            foreach (var candidate in candidates)
            {
                if (!ShouldStopProcess(candidate, initiatingSessionId, initiatingOwnerSid, initiatingProcessId))
                    continue;
                if (!attemptedPids.Add(candidate.ProcessId))
                    continue;

                try
                {
                    if (stopProcess(candidate.ProcessId, procName))
                        stopped.Add(candidate.ProcessId);
                }
                catch
                {
                    // Process may have exited or caller cannot stop it; continue with remaining candidates.
                }
            }
        }

        return stopped;
    }

    private static void StopScopedProcessesForCurrentContext(string packageName, bool removeCurrentUser)
    {
        var targetNames = GetPreStopProcessNames(packageName, removeCurrentUser);
        if (targetNames.Count == 0)
            return;

        string? initiatingOwnerSid = TryGetCurrentUserSid();
        if (string.IsNullOrWhiteSpace(initiatingOwnerSid))
            return;

        using var current = Process.GetCurrentProcess();
        int initiatingSessionId = current.SessionId;
        int initiatingProcessId = current.Id;

        _ = StopScopedProcesses(
            packageName,
            removeCurrentUser,
            initiatingSessionId,
            initiatingOwnerSid,
            initiatingProcessId,
            EnumerateLiveProcessCandidates,
            (pid, name) => SessionShell.TryStop(pid, name, initiatingSessionId, initiatingOwnerSid));
    }

    private static IReadOnlyList<PreStopProcessInfo> EnumerateLiveProcessCandidates(string processName)
    {
        var list = new List<PreStopProcessInfo>();
        Process[] procs;
        try
        {
            procs = Process.GetProcessesByName(processName);
        }
        catch
        {
            return list;
        }

        try
        {
            foreach (var p in procs)
            {
                try
                {
                    int pid = p.Id;
                    int sessionId = p.SessionId;
                    string? ownerSid = SessionShell.OwnerSid(p);
                    list.Add(new PreStopProcessInfo(pid, processName, sessionId, ownerSid));
                }
                catch
                {
                    // Process exited or cannot be inspected; skip safely.
                }
            }
        }
        finally
        {
            foreach (var p in procs)
                p.Dispose();
        }

        return list;
    }

    private static bool IsCurrentProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string? TryGetCurrentUserSid()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value;
        }
        catch
        {
            return null;
        }
    }

    private static InventorySourceStatus ReadSourceStatus(
        JsonElement root,
        string propertyName,
        bool wasRun,
        InventoryQueryStatus expectedWhenNotRun)
    {
        if (!TryGetPropertyIgnoreCase(root, propertyName, out var el) || el.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Appx batch query returned malformed JSON: missing '{propertyName}' status object.");

        var rawStatus = ReadRequiredString(el, "Status", $"Appx batch query ({propertyName})");
        var status = rawStatus switch
        {
            var s when s.Equals("Succeeded", StringComparison.OrdinalIgnoreCase) => InventoryQueryStatus.Succeeded,
            var s when s.Equals("Skipped", StringComparison.OrdinalIgnoreCase) => InventoryQueryStatus.Skipped,
            var s when s.Equals("RequiresAdmin", StringComparison.OrdinalIgnoreCase) => InventoryQueryStatus.RequiresAdmin,
            var s when s.Equals("Failed", StringComparison.OrdinalIgnoreCase) => InventoryQueryStatus.Failed,
            _ => throw new InvalidOperationException($"Appx batch query returned unrecognized {propertyName} status '{rawStatus}'.")
        };

        var error = ReadOptionalString(el, "Error", $"Appx batch query ({propertyName})");

        if (wasRun)
        {
            if (status is not (InventoryQueryStatus.Succeeded or InventoryQueryStatus.Failed))
                throw new InvalidOperationException($"Appx batch query returned unexpected status '{status}' for executed query '{propertyName}'.");
        }
        else if (status != expectedWhenNotRun)
        {
            throw new InvalidOperationException($"Appx batch query returned unexpected status '{status}' for unexecuted query '{propertyName}' (expected '{expectedWhenNotRun}').");
        }

        return new InventorySourceStatus
        {
            Status = status,
            Error = string.IsNullOrWhiteSpace(error) ? null : error.Trim()
        };
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string ReadRequiredString(JsonElement obj, string propertyName, string context)
    {
        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var el) || el.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException($"{context} returned malformed JSON: missing string property '{propertyName}'.");

        var s = el.GetString();
        if (string.IsNullOrWhiteSpace(s))
            throw new InvalidOperationException($"{context} returned malformed JSON: empty property '{propertyName}'.");

        return s;
    }

    private static string? ReadOptionalString(JsonElement obj, string propertyName, string context)
    {
        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;

        if (el.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException($"{context} returned malformed JSON: property '{propertyName}' must be string or null.");

        return el.GetString();
    }

    private static bool ReadRequiredBoolean(JsonElement obj, string propertyName, string context)
    {
        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var el)
            || (el.ValueKind != JsonValueKind.True && el.ValueKind != JsonValueKind.False))
        {
            throw new InvalidOperationException($"{context} returned malformed JSON: missing boolean property '{propertyName}'.");
        }

        return el.GetBoolean();
    }

    private static string FormatProcessError(string stdout, string stderr)
    {
        var err = stderr.Trim();
        if (!string.IsNullOrEmpty(err))
            return err;
        var outText = stdout.Trim();
        return string.IsNullOrEmpty(outText) ? "No error output returned." : outText;
    }

    public static (int ExitCode, string Output) ReinstallViaWinGet(string wingetId)
        => RunCombinedOutputProcess(BuildWinGetReinstallStartInfo(wingetId), 240_000, "WinGet Appx reinstall");

    internal static ProcessStartInfo BuildWinGetReinstallStartInfo(string wingetId)
    {
        if (string.IsNullOrWhiteSpace(wingetId))
            throw new ArgumentException("WinGet ID is required.", nameof(wingetId));

        var psi = new ProcessStartInfo
        {
            FileName = "winget.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("install");
        psi.ArgumentList.Add("--id");
        psi.ArgumentList.Add(wingetId.Trim());
        psi.ArgumentList.Add("--source");
        psi.ArgumentList.Add("msstore");
        psi.ArgumentList.Add("--accept-package-agreements");
        psi.ArgumentList.Add("--accept-source-agreements");
        psi.ArgumentList.Add("--silent");
        return psi;
    }

    internal static (int ExitCode, string Output) RunCombinedOutputProcess(
        ProcessStartInfo psi,
        int timeoutMs,
        string contextLabel)
    {
        var (exitCode, stdout, stderr) = RunProcess(psi, timeoutMs, contextLabel);
        return (exitCode, (stdout + "\n" + stderr).Trim());
    }

    internal static (int ExitCode, string StdOut, string StdErr) RunProcess(
        ProcessStartInfo psi,
        int timeoutMs,
        string contextLabel)
    {
        ArgumentNullException.ThrowIfNull(psi);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);

        var sw = Stopwatch.StartNew();
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start {psi.FileName}.");
        using var cts = new CancellationTokenSource();

        var outTask = psi.RedirectStandardOutput
            ? proc.StandardOutput.ReadToEndAsync(cts.Token)
            : Task.FromResult(string.Empty);
        var errTask = psi.RedirectStandardError
            ? proc.StandardError.ReadToEndAsync(cts.Token)
            : Task.FromResult(string.Empty);
        var streamsTask = Task.WhenAll(outTask, errTask);

        if (!proc.WaitForExit(timeoutMs))
        {
            cts.Cancel();
            try { proc.Kill(entireProcessTree: true); } catch { }
            try { proc.WaitForExit(1_000); } catch { }
            ObserveStreamCleanup(streamsTask);
            try { streamsTask.Wait(250); } catch { }
            throw new TimeoutException(FormatTimeoutMessage(contextLabel, timeoutMs));
        }

        long remainingMs = Math.Max(0L, timeoutMs - sw.ElapsedMilliseconds);
        int waitMs = (int)Math.Min(remainingMs, int.MaxValue);
        if (!streamsTask.Wait(waitMs))
        {
            cts.Cancel();
            try { proc.Kill(entireProcessTree: true); } catch { }
            ObserveStreamCleanup(streamsTask);
            throw new TimeoutException(FormatTimeoutMessage(contextLabel, timeoutMs));
        }

        return (proc.ExitCode, outTask.Result, errTask.Result);
    }

    private static void ObserveStreamCleanup(Task streamsTask)
    {
        _ = streamsTask.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static string FormatTimeoutMessage(string contextLabel, int timeoutMs)
    {
        var duration = timeoutMs >= 1_000 && timeoutMs % 1_000 == 0
            ? $"{timeoutMs / 1_000}s"
            : $"{timeoutMs}ms";
        return $"{contextLabel} timed out after {duration}.";
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPowerShell(string script, int timeoutMs, string contextLabel = "Appx helper")
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };

        return RunProcess(psi, timeoutMs, contextLabel);
    }

    private static string EscapePs(string s) => s.Replace("'", "''");

}
