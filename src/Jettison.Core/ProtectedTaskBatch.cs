using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Jettison.Core;

public static class ProtectedTaskBatch
{
    private const string ClickToDoItemId = "tasks.disable-click-to-do-caching";
    private const string ClickToDoTaskPath = @"\Microsoft\Windows\WindowsAI\ClickToDo\";
    private const string UsageInsightsItemId = "tasks.disable-usage-insights-maintenance";
    private const string UsageInsightsTaskPath = @"\Microsoft\Windows\UsageAndQualityInsights\";

    private const int TaskExecutionTimeLimitSeconds = 60;
    private const int WaitCompletionTimeoutSeconds = 30;
    private const int VerifyTimeoutSeconds = 5;
    private const int PowerShellApplyTimeoutMs = 60_000;
    private const int PowerShellVerifyTimeoutMs = 30_000;
    private const int PowerShellCleanupTimeoutMs = 15_000;

    private sealed record AllowedTask(
        string TaskPath,
        string TaskName,
        string FullTaskName,
        string EnableArguments,
        string DisableArguments,
        string EndArguments);

    private sealed record AllowedItemSpec(string ItemId, AllowedTask[] Tasks);

    private readonly record struct ResolvedChange(AllowedTask Task, bool Enable);

    private static readonly Dictionary<string, AllowedItemSpec> AllowedItemsById =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [ClickToDoItemId] = new AllowedItemSpec(
                ClickToDoItemId,
                [
                    new AllowedTask(
                        ClickToDoTaskPath,
                        "ModelCachingIdle",
                        @"\Microsoft\Windows\WindowsAI\ClickToDo\ModelCachingIdle",
                        "/Change /TN \"\\Microsoft\\Windows\\WindowsAI\\ClickToDo\\ModelCachingIdle\" /Enable",
                        "/Change /TN \"\\Microsoft\\Windows\\WindowsAI\\ClickToDo\\ModelCachingIdle\" /Disable",
                        "/End /TN \"\\Microsoft\\Windows\\WindowsAI\\ClickToDo\\ModelCachingIdle\""),
                    new AllowedTask(
                        ClickToDoTaskPath,
                        "ModelCachingLimit",
                        @"\Microsoft\Windows\WindowsAI\ClickToDo\ModelCachingLimit",
                        "/Change /TN \"\\Microsoft\\Windows\\WindowsAI\\ClickToDo\\ModelCachingLimit\" /Enable",
                        "/Change /TN \"\\Microsoft\\Windows\\WindowsAI\\ClickToDo\\ModelCachingLimit\" /Disable",
                        "/End /TN \"\\Microsoft\\Windows\\WindowsAI\\ClickToDo\\ModelCachingLimit\""),
                    new AllowedTask(
                        ClickToDoTaskPath,
                        "ModelCachingUpdate",
                        @"\Microsoft\Windows\WindowsAI\ClickToDo\ModelCachingUpdate",
                        "/Change /TN \"\\Microsoft\\Windows\\WindowsAI\\ClickToDo\\ModelCachingUpdate\" /Enable",
                        "/Change /TN \"\\Microsoft\\Windows\\WindowsAI\\ClickToDo\\ModelCachingUpdate\" /Disable",
                        "/End /TN \"\\Microsoft\\Windows\\WindowsAI\\ClickToDo\\ModelCachingUpdate\"")
                ]),
            [UsageInsightsItemId] = new AllowedItemSpec(
                UsageInsightsItemId,
                [
                    new AllowedTask(
                        UsageInsightsTaskPath,
                        "UsageAndQualityInsights-MaintenanceTask",
                        @"\Microsoft\Windows\UsageAndQualityInsights\UsageAndQualityInsights-MaintenanceTask",
                        "/Change /TN \"\\Microsoft\\Windows\\UsageAndQualityInsights\\UsageAndQualityInsights-MaintenanceTask\" /Enable",
                        "/Change /TN \"\\Microsoft\\Windows\\UsageAndQualityInsights\\UsageAndQualityInsights-MaintenanceTask\" /Disable",
                        "/End /TN \"\\Microsoft\\Windows\\UsageAndQualityInsights\\UsageAndQualityInsights-MaintenanceTask\"")
                ])
        };

    public static bool Supports(CatalogItem? item)
    {
        if (item is null)
            return false;

        if (!string.Equals(item.Kind, "scheduled-task", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.Equals(item.Scope, "LocalSystem", StringComparison.OrdinalIgnoreCase))
            return false;

        if (item.Operations is { Count: > 0 }
            || item.FeatureOperations is { Count: > 0 }
            || item.CapabilityOperations is { Count: > 0 }
            || !string.IsNullOrWhiteSpace(item.PackageName))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(item.Id) || !AllowedItemsById.TryGetValue(item.Id, out var spec))
            return false;

        if (item.TaskOperations is null || item.TaskOperations.Count != spec.Tasks.Length)
            return false;

        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var op in item.TaskOperations)
        {
            if (op is null)
                return false;

            if (!string.Equals(op.DesiredState, "Disabled", StringComparison.OrdinalIgnoreCase))
                return false;

            if (string.IsNullOrWhiteSpace(op.TaskPath)
                || string.IsNullOrWhiteSpace(op.TaskName)
                || ContainsWildcard(op.TaskPath)
                || ContainsWildcard(op.TaskName))
            {
                return false;
            }

            var allowed = FindExactAllowedTask(spec, op.TaskPath, op.TaskName);
            if (allowed is null || !matched.Add(allowed.FullTaskName))
                return false;
        }

        return matched.Count == spec.Tasks.Length;
    }

    public static void Apply(string itemId, IEnumerable<(string TaskPath, string TaskName, bool Enable)> changes)
    {
        var (canonicalItemId, resolvedChanges) = ValidateAndResolveChanges(itemId, changes);

        EnsureWindowsElevatedAdministrator();

        if (resolvedChanges.Count == 0)
            return;

        var schtasksPath = Path.Combine(Path.GetFullPath(Environment.SystemDirectory), "schtasks.exe");
        if (!File.Exists(schtasksPath))
            throw new FileNotFoundException($"Trusted Windows System32 schtasks.exe was not found at '{schtasksPath}'.", schtasksPath);

        var jobName = $"Jettison-ProtectedTask-{Convert.ToHexString(RandomNumberGenerator.GetBytes(12))}";
        var applyScript = BuildTransientTaskScript(jobName, resolvedChanges);

        try
        {
            var (exitCode, stdout, stderr) = ScheduledTaskEngine.RunPowerShell(
                applyScript,
                timeoutMs: PowerShellApplyTimeoutMs,
                contextLabel: $"Protected scheduled task update ({canonicalItemId})");

            if (exitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Protected scheduled task update failed for '{canonicalItemId}' (exit {exitCode}): {FormatProcessError(stdout, stderr)}");
            }
        }
        catch (TimeoutException)
        {
            TryCleanupTransientTaskBestEffort(jobName);
            throw;
        }

        VerifyTargetStates(canonicalItemId, resolvedChanges);
    }

    private static (string CanonicalItemId, List<ResolvedChange> Changes) ValidateAndResolveChanges(
        string itemId,
        IEnumerable<(string TaskPath, string TaskName, bool Enable)> changes)
    {
        if (string.IsNullOrWhiteSpace(itemId))
            throw new ArgumentException("Catalog item id is required.", nameof(itemId));

        if (!AllowedItemsById.TryGetValue(itemId, out var spec))
            throw new ArgumentException(
                $"Catalog item '{itemId}' is not an allowed built-in LocalSystem scheduled-task item.",
                nameof(itemId));

        ArgumentNullException.ThrowIfNull(changes);

        var resolved = new List<ResolvedChange>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (taskPath, taskName, enable) in changes)
        {
            if (string.IsNullOrWhiteSpace(taskPath))
                throw new ArgumentException($"Scheduled task path is required for '{spec.ItemId}'.", nameof(changes));

            if (string.IsNullOrWhiteSpace(taskName))
                throw new ArgumentException($"Scheduled task name is required for '{spec.ItemId}'.", nameof(changes));

            if (ContainsWildcard(taskPath) || ContainsWildcard(taskName))
            {
                throw new ArgumentException(
                    $"Wildcard scheduled task targets are not allowed for '{spec.ItemId}': '{taskPath}{taskName}'.",
                    nameof(changes));
            }

            var allowed = FindExactAllowedTask(spec, taskPath, taskName);
            if (allowed is null)
            {
                throw new ArgumentException(
                    $"Scheduled task target '{taskPath}{taskName}' is not in the exact allowlist for '{spec.ItemId}'.",
                    nameof(changes));
            }

            if (!seenTargets.Add(allowed.FullTaskName))
            {
                throw new ArgumentException(
                    $"Duplicate scheduled task target '{allowed.FullTaskName}' in batch for '{spec.ItemId}'.",
                    nameof(changes));
            }

            resolved.Add(new ResolvedChange(allowed, enable));
        }

        return (spec.ItemId, resolved);
    }

    private static void EnsureWindowsElevatedAdministrator()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Protected scheduled task management is only supported on Windows.");

        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new UnauthorizedAccessException(
                "Managing protected LocalSystem scheduled tasks requires an elevated Administrator session.");
        }
    }

    private static string BuildTransientTaskScript(string jobName, IReadOnlyList<ResolvedChange> changes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine("$schtasks = [System.IO.Path]::Combine([System.Environment]::SystemDirectory, 'schtasks.exe')");
        sb.AppendLine("if (-not [System.IO.File]::Exists($schtasks)) {");
        sb.AppendLine("    throw \"Trusted Windows System32 schtasks.exe was not found at '$schtasks'.\"");
        sb.AppendLine("}");
        sb.AppendLine($"$jobName = '{jobName}'");
        sb.AppendLine("$actions = @()");

        foreach (var change in changes)
        {
            var task = change.Task;
            if (change.Enable)
            {
                sb.AppendLine($"$null = Get-ScheduledTask -TaskPath '{task.TaskPath}' -TaskName '{task.TaskName}' -ErrorAction Stop");
                sb.AppendLine($"$actions += New-ScheduledTaskAction -Execute $schtasks -Argument '{task.EnableArguments}'");
            }
            else
            {
                sb.AppendLine($"$targetTask = Get-ScheduledTask -TaskPath '{task.TaskPath}' -TaskName '{task.TaskName}' -ErrorAction Stop");
                sb.AppendLine($"$actions += New-ScheduledTaskAction -Execute $schtasks -Argument '{task.DisableArguments}'");
                sb.AppendLine("if ($targetTask.State.ToString() -eq 'Running') {");
                sb.AppendLine($"    $actions += New-ScheduledTaskAction -Execute $schtasks -Argument '{task.EndArguments}'");
                sb.AppendLine("}");
            }
        }

        sb.AppendLine("$primaryError = $null");
        sb.AppendLine("try {");
        sb.AppendLine("    $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\\SYSTEM' -LogonType ServiceAccount -RunLevel Highest");
        sb.AppendLine($"    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable:$false -ExecutionTimeLimit (New-TimeSpan -Seconds {TaskExecutionTimeLimitSeconds}) -MultipleInstances IgnoreNew");
        sb.AppendLine("    $taskDef = New-ScheduledTask -Action $actions -Principal $principal -Settings $settings -Description 'Jettison transient on-demand protected task update'");
        sb.AppendLine("    Register-ScheduledTask -TaskPath '\\' -TaskName $jobName -InputObject $taskDef -ErrorAction Stop | Out-Null");
        sb.AppendLine("    Start-ScheduledTask -TaskPath '\\' -TaskName $jobName -ErrorAction Stop");
        sb.AppendLine($"    $deadline = [DateTime]::UtcNow.AddSeconds({WaitCompletionTimeoutSeconds})");
        sb.AppendLine("    $completed = $false");
        sb.AppendLine("    $lastState = 'Unknown'");
        sb.AppendLine("    [uint32]$lastResult = 267011");
        sb.AppendLine("    while ([DateTime]::UtcNow -lt $deadline) {");
        sb.AppendLine("        $liveJob = Get-ScheduledTask -TaskPath '\\' -TaskName $jobName -ErrorAction Stop");
        sb.AppendLine("        $info = Get-ScheduledTaskInfo -TaskPath '\\' -TaskName $jobName -ErrorAction Stop");
        sb.AppendLine("        $lastState = $liveJob.State.ToString()");
        sb.AppendLine("        $rawResult = [int64]$info.LastTaskResult");
        sb.AppendLine("        if ($rawResult -lt 0) { $rawResult = $rawResult + 4294967296 }");
        sb.AppendLine("        $lastResult = [uint32]$rawResult");
        sb.AppendLine("        $hasRun = ($null -ne $info.LastRunTime) -and ($info.LastRunTime.Year -ge 2000)");
        sb.AppendLine("        if ($hasRun -and ($lastState -ne 'Running') -and ($lastState -ne 'Queued') -and ($lastResult -ne 267009) -and ($lastResult -ne 267011) -and ($lastResult -ne 267045)) {");
        sb.AppendLine("            $completed = $true");
        sb.AppendLine("            break");
        sb.AppendLine("        }");
        sb.AppendLine("        Start-Sleep -Milliseconds 150");
        sb.AppendLine("    }");
        sb.AppendLine("    if (-not $completed) {");
        sb.AppendLine($"        throw (\"Transient LocalSystem task '\\{{0}}' did not complete within {WaitCompletionTimeoutSeconds}s (state: {{1}}, LastTaskResult: 0x{{2:X8}}).\" -f $jobName, $lastState, $lastResult)");
        sb.AppendLine("    }");
        sb.AppendLine("    if ($lastResult -ne 0) {");
        sb.AppendLine("        throw (\"Transient LocalSystem task '\\{0}' failed with LastTaskResult 0x{1:X8} ({2}).\" -f $jobName, $lastResult, $lastResult)");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine("catch {");
        sb.AppendLine("    $primaryError = $_");
        sb.AppendLine("}");
        sb.AppendLine("finally {");
        sb.AppendLine("    $existing = Get-ScheduledTask -TaskPath '\\' -TaskName $jobName -ErrorAction SilentlyContinue");
        sb.AppendLine("    if ($null -ne $existing) {");
        sb.AppendLine("        try {");
        sb.AppendLine("            Stop-ScheduledTask -TaskPath '\\' -TaskName $jobName -ErrorAction SilentlyContinue | Out-Null");
        sb.AppendLine("        }");
        sb.AppendLine("        catch {");
        sb.AppendLine("        }");
        sb.AppendLine("        try {");
        sb.AppendLine("            Unregister-ScheduledTask -TaskPath '\\' -TaskName $jobName -Confirm:$false -ErrorAction Stop | Out-Null");
        sb.AppendLine("        }");
        sb.AppendLine("        catch {");
        sb.AppendLine("            if ($null -eq $primaryError) {");
        sb.AppendLine("                $primaryError = $_");
        sb.AppendLine("            }");
        sb.AppendLine("            else {");
        sb.AppendLine("                [Console]::Error.WriteLine(\"Cleanup warning: failed to unregister transient task '\\$jobName': $($_.Exception.Message)\")");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine("if ($null -ne $primaryError) {");
        sb.AppendLine("    throw $primaryError");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void VerifyTargetStates(string canonicalItemId, IReadOnlyList<ResolvedChange> changes)
    {
        var verifyScript = BuildVerifyScript(changes);
        var (exitCode, stdout, stderr) = ScheduledTaskEngine.RunPowerShell(
            verifyScript,
            timeoutMs: PowerShellVerifyTimeoutMs,
            contextLabel: $"Protected scheduled task verification ({canonicalItemId})");

        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            throw new InvalidOperationException(
                $"Protected scheduled task verification failed for '{canonicalItemId}' (exit {exitCode}): {FormatProcessError(stdout, stderr)}");
        }

        var trimmed = stdout.Trim();
        if (!trimmed.StartsWith('['))
            trimmed = "[" + trimmed + "]";

        var observed = JsonSerializer.Deserialize(trimmed, JettisonJsonContext.Default.ListScheduledTaskLiveInfo)
            ?? throw new InvalidOperationException(
                $"Protected scheduled task verification returned unreadable output for '{canonicalItemId}'.");

        var byFullName = observed.ToDictionary(
            t => t.TaskPath + t.TaskName,
            t => t.State,
            StringComparer.OrdinalIgnoreCase);

        var mismatches = new List<string>();
        foreach (var change in changes)
        {
            var expectedState = change.Enable ? "Enabled" : "Disabled";
            if (!byFullName.TryGetValue(change.Task.FullTaskName, out var actualState)
                || string.IsNullOrWhiteSpace(actualState))
            {
                mismatches.Add($"{change.Task.FullTaskName}: expected {expectedState}, actual Missing");
                continue;
            }

            bool ok = !actualState.Equals("Missing", StringComparison.OrdinalIgnoreCase)
                && !actualState.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                && ScheduledTaskEngine.StatesEquivalent(actualState, expectedState);

            if (!ok)
                mismatches.Add($"{change.Task.FullTaskName}: expected {expectedState}, actual {actualState}");
        }

        if (mismatches.Count > 0)
        {
            throw new InvalidOperationException(
                $"Protected scheduled task state verification failed for '{canonicalItemId}': {string.Join("; ", mismatches)}");
        }
    }

    private static string BuildVerifyScript(IReadOnlyList<ResolvedChange> changes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine($"$deadline = [DateTime]::UtcNow.AddSeconds({VerifyTimeoutSeconds})");
        sb.AppendLine("while ($true) {");
        sb.AppendLine("    $results = @()");
        sb.AppendLine("    $needsWait = $false");

        foreach (var change in changes)
        {
            var task = change.Task;
            sb.AppendLine($"    $t = Get-ScheduledTask -TaskPath '{task.TaskPath}' -TaskName '{task.TaskName}' -ErrorAction SilentlyContinue");
            sb.AppendLine("    $state = if ($null -eq $t) { 'Missing' } else { $t.State.ToString() }");
            if (!change.Enable)
            {
                sb.AppendLine("    if ($state -eq 'Running') { $needsWait = $true }");
            }
            sb.AppendLine("    $results += [pscustomobject]@{");
            sb.AppendLine($"        TaskPath = '{task.TaskPath}'");
            sb.AppendLine($"        TaskName = '{task.TaskName}'");
            sb.AppendLine("        State    = $state");
            sb.AppendLine("    }");
        }

        sb.AppendLine("    if (-not $needsWait -or ([DateTime]::UtcNow -ge $deadline)) {");
        sb.AppendLine("        $results | ConvertTo-Json -Depth 3 -Compress");
        sb.AppendLine("        break");
        sb.AppendLine("    }");
        sb.AppendLine("    Start-Sleep -Milliseconds 150");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void TryCleanupTransientTaskBestEffort(string jobName)
    {
        try
        {
            var cleanupScript = $"""
                $ProgressPreference = 'SilentlyContinue'
                $ErrorActionPreference = 'SilentlyContinue'
                $jobName = '{jobName}'
                Stop-ScheduledTask -TaskPath '\' -TaskName $jobName -ErrorAction SilentlyContinue | Out-Null
                Unregister-ScheduledTask -TaskPath '\' -TaskName $jobName -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
                """;
            ScheduledTaskEngine.RunPowerShell(cleanupScript, PowerShellCleanupTimeoutMs, "Protected scheduled task cleanup");
        }
        catch
        {
            // Preserve the primary TimeoutException.
        }
    }

    private static AllowedTask? FindExactAllowedTask(AllowedItemSpec spec, string taskPath, string taskName)
    {
        foreach (var task in spec.Tasks)
        {
            if (string.Equals(task.TaskPath, taskPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(task.TaskName, taskName, StringComparison.OrdinalIgnoreCase))
            {
                return task;
            }
        }
        return null;
    }

    private static bool ContainsWildcard(string value)
        => value.Contains('*') || value.Contains('?');

    private static string FormatProcessError(string stdout, string stderr)
    {
        var err = stderr.Trim();
        if (!string.IsNullOrEmpty(err))
            return err;
        var outText = stdout.Trim();
        return string.IsNullOrEmpty(outText) ? "No error output returned." : outText;
    }
}
