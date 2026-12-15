using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jettison.Core;

public sealed class ScheduledTaskQueryResult
{
    public List<ScheduledTaskLiveInfo> Tasks { get; init; } = [];
    public InventorySourceStatus Query { get; init; } = new() { Status = InventoryQueryStatus.Skipped };
    public bool Unavailable => !Query.IsSucceeded;
}

public static class ScheduledTaskEngine
{
    private const int VerifyTimeoutSeconds = 5;

    public static List<ScheduledTaskLiveInfo> QueryAll()
        => QueryAllDetailed(throwOnError: true).Tasks;

    public static ScheduledTaskQueryResult QueryAllDetailed(bool throwOnError = true)
        => QueryAllInternal(throwOnError, runPowerShell: null);

    internal static ScheduledTaskQueryResult QueryAllInternal(
        bool throwOnError,
        Func<string, int, string, (int ExitCode, string StdOut, string StdErr)>? runPowerShell)
    {
        var runner = runPowerShell ?? RunPowerShell;
        try
        {
            var script = BuildQueryAllScript();
            var (exitCode, stdout, stderr) = runner(script, 60_000, "ScheduledTask query");
            if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                throw new InvalidOperationException($"ScheduledTask batch query failed (exit {exitCode}): {FormatProcessError(stdout, stderr)}");

            var tasks = ParseTaskEnvelope(stdout, "ScheduledTask batch query");
            return new ScheduledTaskQueryResult
            {
                Tasks = tasks,
                Query = new InventorySourceStatus { Status = InventoryQueryStatus.Succeeded }
            };
        }
        catch (Exception ex) when (!throwOnError && ex is InvalidOperationException or TimeoutException)
        {
            return new ScheduledTaskQueryResult
            {
                Tasks = [],
                Query = new InventorySourceStatus
                {
                    Status = InventoryQueryStatus.Failed,
                    Error = ex.Message
                }
            };
        }
    }

    internal static string BuildQueryAllScript() => """
        $ProgressPreference = 'SilentlyContinue'
        $WarningPreference = 'SilentlyContinue'
        $InformationPreference = 'SilentlyContinue'
        $ErrorActionPreference = 'Stop'
        $rawTasks = Get-ScheduledTask -ErrorAction Stop
        $tasks = New-Object System.Collections.ArrayList
        if ($null -ne $rawTasks) {
            foreach ($t in @($rawTasks)) {
                if ($null -eq $t) { continue }
                [void]$tasks.Add([pscustomobject]@{
                    TaskPath = [string]$t.TaskPath
                    TaskName = [string]$t.TaskName
                    State    = if ($null -ne $t.State) { $t.State.ToString() } else { '' }
                })
            }
        }
        $envelope = [pscustomobject]@{
            Status = 'Succeeded'
            Error  = $null
            Tasks  = $tasks.ToArray()
        }
        $envelope | ConvertTo-Json -Depth 4 -Compress
        """;

    public static List<ScheduledTaskScanResult> EvaluateOperations(
        IEnumerable<ScheduledTaskOperationSpec> specs,
        IReadOnlyList<ScheduledTaskLiveInfo> allTasks)
        => EvaluateOperations(specs, allTasks, queryUnavailable: false);

    public static List<ScheduledTaskScanResult> EvaluateOperations(
        IEnumerable<ScheduledTaskOperationSpec> specs,
        IReadOnlyList<ScheduledTaskLiveInfo> allTasks,
        bool queryUnavailable)
    {
        ArgumentNullException.ThrowIfNull(specs);
        ArgumentNullException.ThrowIfNull(allTasks);

        var results = new List<ScheduledTaskScanResult>();
        foreach (var spec in specs)
        {
            var normPath = NormalizeTaskPath(spec.TaskPath);
            if (queryUnavailable)
            {
                results.Add(new ScheduledTaskScanResult
                {
                    TaskPath = normPath,
                    TaskName = spec.TaskName,
                    FullPath = normPath + spec.TaskName,
                    Exists = false,
                    CurrentState = "Unknown",
                    DesiredState = spec.DesiredState,
                    Compliant = false
                });
                continue;
            }

            var desiredDisabled = spec.DesiredState.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
            var matches = allTasks
                .Where(t => NormalizeTaskPath(t.TaskPath).Equals(normPath, StringComparison.OrdinalIgnoreCase)
                         && WildcardMatch(t.TaskName, spec.TaskName))
                .ToList();

            if (matches.Count == 0)
            {
                // Absent task is already compliant when desired state is Disabled (e.g. optional OS/Edge task).
                results.Add(new ScheduledTaskScanResult
                {
                    TaskPath = normPath,
                    TaskName = spec.TaskName,
                    FullPath = normPath + spec.TaskName,
                    Exists = false,
                    CurrentState = "Missing",
                    DesiredState = spec.DesiredState,
                    Compliant = desiredDisabled
                });
                continue;
            }

            foreach (var m in matches)
            {
                bool compliant = StatesEquivalent(m.State, spec.DesiredState);
                results.Add(new ScheduledTaskScanResult
                {
                    TaskPath = NormalizeTaskPath(m.TaskPath),
                    TaskName = m.TaskName,
                    FullPath = NormalizeTaskPath(m.TaskPath) + m.TaskName,
                    Exists = true,
                    CurrentState = m.State,
                    DesiredState = spec.DesiredState,
                    Compliant = compliant
                });
            }
        }
        return results;
    }

    public static void SetTaskStatesBatch(IEnumerable<(string TaskPath, string TaskName, bool Enable)> changes)
        => SetTaskStatesBatchInternal(changes, runPowerShell: null);

    internal static void SetTaskStatesBatchInternal(
        IEnumerable<(string TaskPath, string TaskName, bool Enable)> changes,
        Func<string, int, string, (int ExitCode, string StdOut, string StdErr)>? runPowerShell)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var list = changes.ToList();
        if (list.Count == 0) return;

        var expectedByFullPath = new Dictionary<string, (string TaskPath, string TaskName, bool Enable)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, name, enable) in list)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Scheduled task name is required.", nameof(changes));

            var normPath = NormalizeTaskPath(path);
            expectedByFullPath[normPath + name] = (normPath, name, enable);
        }

        var script = BuildSetTaskStatesScript(list, expectedByFullPath.Values.ToList());
        var runner = runPowerShell ?? RunPowerShell;
        var (exitCode, stdout, stderr) = runner(script, 60_000, "ScheduledTask update");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"ScheduledTask update failed (exit {exitCode}): {FormatProcessError(stdout, stderr)}");

        var observed = ParseTaskEnvelope(stdout, "ScheduledTask update verification");
        var observedByFullPath = new Dictionary<string, ScheduledTaskLiveInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in observed)
        {
            var fullPath = NormalizeTaskPath(task.TaskPath) + task.TaskName;
            if (!observedByFullPath.TryAdd(fullPath, task))
                throw new InvalidOperationException($"ScheduledTask update verification returned duplicate task '{fullPath}'.");
        }

        var mismatches = new List<string>();
        foreach (var (fullPath, expected) in expectedByFullPath)
        {
            var expectedState = expected.Enable ? "Enabled" : "Disabled";
            if (!observedByFullPath.TryGetValue(fullPath, out var live))
            {
                mismatches.Add($"{fullPath}: expected {expectedState}, omitted from verification output");
                continue;
            }

            if (!StatesEquivalent(live.State, expectedState))
                mismatches.Add($"{fullPath}: expected {expectedState}, actual {live.State}");
        }

        if (mismatches.Count > 0)
            throw new InvalidOperationException($"ScheduledTask update verification failed: {string.Join("; ", mismatches)}");
    }

    internal static string BuildSetTaskStatesScript(
        IReadOnlyList<(string TaskPath, string TaskName, bool Enable)> changes,
        IReadOnlyList<(string TaskPath, string TaskName, bool Enable)> verifyTargets)
    {
        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("$WarningPreference = 'SilentlyContinue'");
        sb.AppendLine("$InformationPreference = 'SilentlyContinue'");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        // Keep the encoded command small for multi-task batches. Retry a failed
        // lookup once, only if the exact task still exists in a known state.
        sb.AppendLine("""
            function Invoke-TaskUpdate($path, $name, $enable, $update) {
                try { & $update } catch {
                    if ($_.FullyQualifiedErrorId -notlike 'HRESULT 0x80070002,*') { throw }
                    Start-Sleep -Milliseconds 250
                    $found = @(Get-ScheduledTask -TaskPath $path -TaskName $name -ErrorAction Stop)
                    if ($found.Count -ne 1 -or $found[0].TaskPath -ne $path -or $found[0].TaskName -ne $name) { throw }
                    $current = [string]$found[0].State
                    if ($current -notin 'Ready','Queued','Running','Disabled') { throw }
                    if (($current -eq 'Disabled') -eq $enable) { & $update }
                }
            }
            """);
        foreach (var (path, name, enable) in changes)
        {
            var ep = EscapePs(NormalizeTaskPath(path));
            var en = EscapePs(name);
            var cmd = enable ? "Enable-ScheduledTask" : "Disable-ScheduledTask";
            sb.AppendLine($"Invoke-TaskUpdate '{ep}' '{en}' ${enable} {{ {cmd} -TaskPath '{ep}' -TaskName '{en}' -ErrorAction Stop | Out-Null }}");
            if (!enable)
                sb.AppendLine($"Stop-ScheduledTask -TaskPath '{ep}' -TaskName '{en}' -ErrorAction SilentlyContinue | Out-Null");
        }

        sb.AppendLine($"$deadline = [DateTime]::UtcNow.AddSeconds({VerifyTimeoutSeconds})");
        sb.AppendLine("while ($true) {");
        sb.AppendLine("    $verified = New-Object System.Collections.ArrayList");
        sb.AppendLine("    $needsWait = $false");
        foreach (var (normPath, name, enable) in verifyTargets)
        {
            var ep = EscapePs(normPath);
            var en = EscapePs(name);
            sb.AppendLine($"    $live = @(Get-ScheduledTask -TaskPath '{ep}' -TaskName '{en}' -ErrorAction Stop)");
            sb.AppendLine($"    if ($live.Count -ne 1 -or $null -eq $live[0]) {{ throw 'ScheduledTask verification did not find unique task {ep}{en}.' }}");
            sb.AppendLine("    $t = $live[0]");
            sb.AppendLine("    $st = if ($null -ne $t.State) { $t.State.ToString() } else { '' }");
            if (!enable)
                sb.AppendLine("    if ($st -eq 'Running') { $needsWait = $true }");
            sb.AppendLine("    [void]$verified.Add([pscustomobject]@{");
            sb.AppendLine("        TaskPath = [string]$t.TaskPath");
            sb.AppendLine("        TaskName = [string]$t.TaskName");
            sb.AppendLine("        State    = $st");
            sb.AppendLine("    })");
        }
        sb.AppendLine("    if (-not $needsWait -or ([DateTime]::UtcNow -ge $deadline)) {");
        sb.AppendLine("        [pscustomobject]@{ Status = 'Succeeded'; Error = $null; Tasks = $verified.ToArray() } | ConvertTo-Json -Depth 4 -Compress");
        sb.AppendLine("        break");
        sb.AppendLine("    }");
        sb.AppendLine("    Start-Sleep -Milliseconds 150");
        sb.AppendLine("}");
        return sb.ToString();
    }

    internal static List<ScheduledTaskLiveInfo> ParseTaskEnvelope(string stdout, string context)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(stdout.Trim());
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{context} returned malformed JSON: {ex.Message}", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException($"{context} returned malformed JSON: expected a root object envelope.");

            var status = ReadRequiredString(root, "Status", context);
            var error = ReadOptionalString(root, "Error", context);
            if (status.Equals("Failed", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{context} failed: {(string.IsNullOrWhiteSpace(error) ? "no details" : error.Trim())}");
            if (!status.Equals("Succeeded", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{context} returned unexpected status '{status}'.");

            if (!TryGetPropertyIgnoreCase(root, "Tasks", out var tasksElement) || tasksElement.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException($"{context} returned malformed JSON: missing 'Tasks' array.");

            var tasks = new List<ScheduledTaskLiveInfo>();
            foreach (var entry in tasksElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException($"{context} returned malformed JSON: task entry must be an object.");

                var taskPath = ReadRequiredString(entry, "TaskPath", $"{context} entry");
                var taskName = ReadRequiredString(entry, "TaskName", $"{context} entry");
                var state = ReadRequiredString(entry, "State", $"{context} entry");
                if (!IsValidObservedTaskState(state))
                    throw new InvalidOperationException($"{context} returned unrecognized task state '{state}' for '{NormalizeTaskPath(taskPath)}{taskName}'.");

                tasks.Add(new ScheduledTaskLiveInfo
                {
                    TaskPath = taskPath,
                    TaskName = taskName,
                    State = state
                });
            }

            return tasks;
        }
    }

    public static bool StatesEquivalent(string liveState, string targetState)
    {
        if (string.IsNullOrWhiteSpace(liveState) || string.IsNullOrWhiteSpace(targetState))
            return false;

        if (liveState.Equals("Missing", StringComparison.OrdinalIgnoreCase))
            return targetState.Equals("Missing", StringComparison.OrdinalIgnoreCase);

        if (liveState.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
            return targetState.Equals("Disabled", StringComparison.OrdinalIgnoreCase);

        if (IsEnabledState(liveState))
            return IsEnabledState(targetState);

        // Unknown, Unavailable, Error, or unrecognized states never match a target state.
        return false;
    }

    internal static bool HasKnownState(string state) => StatesEquivalent(state, "Disabled") || StatesEquivalent(state, "Ready");

    private static bool IsEnabledState(string state) =>
        state.Equals("Ready", StringComparison.OrdinalIgnoreCase)
        || state.Equals("Running", StringComparison.OrdinalIgnoreCase)
        || state.Equals("Queued", StringComparison.OrdinalIgnoreCase)
        || state.Equals("Enabled", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidObservedTaskState(string state) =>
        state.Equals("Disabled", StringComparison.OrdinalIgnoreCase)
        || state.Equals("Ready", StringComparison.OrdinalIgnoreCase)
        || state.Equals("Running", StringComparison.OrdinalIgnoreCase)
        || state.Equals("Queued", StringComparison.OrdinalIgnoreCase)
        || state.Equals("Unknown", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeTaskPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "\\";
        var p = path.Replace('/', '\\');
        if (!p.StartsWith('\\')) p = "\\" + p;
        if (!p.EndsWith('\\')) p += "\\";
        return p;
    }

    public static bool WildcardMatch(string input, string pattern)
    {
        if (!pattern.Contains('*') && !pattern.Contains('?'))
            return input.Equals(pattern, StringComparison.OrdinalIgnoreCase);

        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(input, regex, RegexOptions.IgnoreCase);
    }

    internal static (int ExitCode, string StdOut, string StdErr) RunPowerShell(string script, int timeoutMs, string contextLabel)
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

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start powershell.exe.");
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"{contextLabel} timed out after {timeoutMs / 1000}s.");
        }
        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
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

    private static string FormatProcessError(string stdout, string stderr)
    {
        var err = stderr.Trim();
        if (!string.IsNullOrEmpty(err))
            return err;
        var outText = stdout.Trim();
        return string.IsNullOrEmpty(outText) ? "No error output returned." : outText;
    }

    private static string EscapePs(string s) => s.Replace("'", "''");
}
