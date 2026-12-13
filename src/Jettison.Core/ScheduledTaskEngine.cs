using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jettison.Core;

public static class ScheduledTaskEngine
{
    public static List<ScheduledTaskLiveInfo> QueryAll()
    {
        const string script = """
            $ErrorActionPreference = 'SilentlyContinue'
            $tasks = @(Get-ScheduledTask | ForEach-Object {
                [pscustomobject]@{
                    TaskPath = [string]$_.TaskPath
                    TaskName = [string]$_.TaskName
                    State    = $_.State.ToString()
                }
            })
            if ($tasks.Count -eq 0) { '[]' } else { $tasks | ConvertTo-Json -Depth 3 -Compress }
            """;

        var (exitCode, stdout, stderr) = RunPowerShell(script, timeoutMs: 60_000, "ScheduledTask query");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"ScheduledTask batch query failed (exit {exitCode}): {stderr.Trim()}");

        var trimmed = stdout.Trim();
        if (!trimmed.StartsWith('[')) trimmed = "[" + trimmed + "]";
        return JsonSerializer.Deserialize(trimmed, JettisonJsonContext.Default.ListScheduledTaskLiveInfo) ?? [];
    }

    public static List<ScheduledTaskScanResult> EvaluateOperations(
        IEnumerable<ScheduledTaskOperationSpec> specs,
        IReadOnlyList<ScheduledTaskLiveInfo> allTasks)
    {
        var results = new List<ScheduledTaskScanResult>();
        foreach (var spec in specs)
        {
            var normPath = NormalizeTaskPath(spec.TaskPath);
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
    {
        var list = changes.ToList();
        if (list.Count == 0) return;

        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        foreach (var (path, name, enable) in list)
        {
            var ep = EscapePs(NormalizeTaskPath(path));
            var en = EscapePs(name);
            var cmd = enable ? "Enable-ScheduledTask" : "Disable-ScheduledTask";
            sb.AppendLine($"{cmd} -TaskPath '{ep}' -TaskName '{en}' -ErrorAction Stop | Out-Null");
            if (!enable)
                sb.AppendLine($"Stop-ScheduledTask -TaskPath '{ep}' -TaskName '{en}' -ErrorAction SilentlyContinue | Out-Null");
        }

        var (exitCode, _, stderr) = RunPowerShell(sb.ToString(), timeoutMs: 60_000, "ScheduledTask update");
        if (exitCode != 0)
            throw new InvalidOperationException($"ScheduledTask update failed (exit {exitCode}): {stderr.Trim()}");
    }

    public static bool StatesEquivalent(string liveState, string targetState)
    {
        bool liveDisabled = liveState.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
        bool targetDisabled = targetState.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
        if (liveState.Equals("Missing", StringComparison.OrdinalIgnoreCase))
            return targetState.Equals("Missing", StringComparison.OrdinalIgnoreCase);
        // Treat Ready, Running, Queued as enabled; Disabled as disabled.
        return liveDisabled == targetDisabled;
    }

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

    private static string EscapePs(string s) => s.Replace("'", "''");
}
