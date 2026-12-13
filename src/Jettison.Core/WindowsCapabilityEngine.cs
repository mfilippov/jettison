using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Jettison.Core;

public static class WindowsCapabilityEngine
{
    public static List<WindowsCapabilityLiveInfo> QueryAll()
    {
        const string script = """
            $ProgressPreference = 'SilentlyContinue'
            $ErrorActionPreference = 'Stop'
            $caps = @(Get-WindowsCapability -Online | ForEach-Object {
                [pscustomobject]@{
                    Name  = [string]$_.Name
                    State = $_.State.ToString()
                }
            })
            if ($caps.Count -eq 0) { '[]' } else { $caps | ConvertTo-Json -Depth 3 -Compress }
            """;

        var (exitCode, stdout, stderr) = RunPowerShell(script, timeoutMs: 90_000, "WindowsCapability query");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"WindowsCapability batch query failed (exit {exitCode}): {stderr.Trim()}");

        var trimmed = stdout.Trim();
        if (!trimmed.StartsWith('[')) trimmed = "[" + trimmed + "]";
        return JsonSerializer.Deserialize(trimmed, JettisonJsonContext.Default.ListWindowsCapabilityLiveInfo) ?? [];
    }

    public static List<WindowsCapabilityScanResult> EvaluateOperations(
        IEnumerable<WindowsCapabilityOperationSpec> specs,
        IReadOnlyList<WindowsCapabilityLiveInfo> allCapabilities,
        bool queryUnavailable = false)
    {
        var results = new List<WindowsCapabilityScanResult>();

        foreach (var spec in specs)
        {
            if (queryUnavailable)
            {
                results.Add(new WindowsCapabilityScanResult
                {
                    CapabilityPattern = spec.CapabilityPattern,
                    FullName = spec.CapabilityPattern,
                    Exists = false,
                    CurrentState = "RequiresAdmin",
                    DesiredState = spec.DesiredState,
                    Compliant = false
                });
                continue;
            }

            var matches = allCapabilities
                .Where(c => ScheduledTaskEngine.WildcardMatch(c.Name, spec.CapabilityPattern))
                .ToList();

            if (matches.Count == 0)
            {
                bool desiredRemoved = IsNotPresentState(spec.DesiredState);
                results.Add(new WindowsCapabilityScanResult
                {
                    CapabilityPattern = spec.CapabilityPattern,
                    FullName = spec.CapabilityPattern,
                    Exists = false,
                    CurrentState = "NotPresent",
                    DesiredState = spec.DesiredState,
                    Compliant = desiredRemoved
                });
                continue;
            }

            foreach (var m in matches)
            {
                results.Add(new WindowsCapabilityScanResult
                {
                    CapabilityPattern = spec.CapabilityPattern,
                    FullName = m.Name,
                    Exists = true,
                    CurrentState = m.State,
                    DesiredState = spec.DesiredState,
                    Compliant = StatesEquivalent(m.State, spec.DesiredState)
                });
            }
        }

        return results;
    }

    public static void RemoveCapabilitiesBatch(IEnumerable<string> exactNames)
    {
        var list = exactNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return;

        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        foreach (var name in list)
        {
            sb.AppendLine($"Remove-WindowsCapability -Online -Name '{EscapePs(name)}' -ErrorAction Stop | Out-Null");
        }

        var (exitCode, _, stderr) = RunPowerShell(sb.ToString(), timeoutMs: 300_000, "WindowsCapability removal");
        if (exitCode != 0)
            throw new InvalidOperationException($"WindowsCapability removal failed (exit {exitCode}): {stderr.Trim()}");
    }

    public static bool IsNotPresentState(string state) =>
        state.Equals("NotPresent", StringComparison.OrdinalIgnoreCase)
        || state.Equals("UninstallPending", StringComparison.OrdinalIgnoreCase)
        || state.Equals("Staged", StringComparison.OrdinalIgnoreCase);

    public static bool IsInstalledState(string state) =>
        state.Equals("Installed", StringComparison.OrdinalIgnoreCase)
        || state.Equals("InstallPending", StringComparison.OrdinalIgnoreCase);

    public static bool StatesEquivalent(string liveState, string targetState)
    {
        if (liveState.Equals("RequiresAdmin", StringComparison.OrdinalIgnoreCase))
            return false;
        if (IsNotPresentState(targetState))
            return IsNotPresentState(liveState);
        if (IsInstalledState(targetState))
            return IsInstalledState(liveState);
        return liveState.Equals(targetState, StringComparison.OrdinalIgnoreCase);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPowerShell(string script, int timeoutMs, string contextLabel)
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
