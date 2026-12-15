using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Jettison.Core;

public static class OptionalFeatureEngine
{
    public static List<OptionalFeatureLiveInfo> QueryAll()
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $feats = @(Get-WindowsOptionalFeature -Online | ForEach-Object {
                [pscustomobject]@{
                    FeatureName = [string]$_.FeatureName
                    State       = $_.State.ToString()
                }
            })
            if ($feats.Count -eq 0) { '[]' } else { $feats | ConvertTo-Json -Depth 3 -Compress }
            """;

        var (exitCode, stdout, stderr) = RunPowerShell(script, timeoutMs: 90_000, "OptionalFeature query");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"OptionalFeature batch query failed (exit {exitCode}): {stderr.Trim()}");

        var trimmed = stdout.Trim();
        if (!trimmed.StartsWith('[')) trimmed = "[" + trimmed + "]";
        return JsonSerializer.Deserialize(trimmed, JettisonJsonContext.Default.ListOptionalFeatureLiveInfo) ?? [];
    }

    public static List<OptionalFeatureScanResult> EvaluateOperations(
        IEnumerable<OptionalFeatureOperationSpec> specs,
        IReadOnlyList<OptionalFeatureLiveInfo> allFeatures,
        bool queryUnavailable = false)
    {
        var map = allFeatures.ToDictionary(f => f.FeatureName, f => f.State, StringComparer.OrdinalIgnoreCase);
        var results = new List<OptionalFeatureScanResult>();

        foreach (var spec in specs)
        {
            if (queryUnavailable)
            {
                results.Add(new OptionalFeatureScanResult
                {
                    FeatureName = spec.FeatureName,
                    Exists = false,
                    CurrentState = "RequiresAdmin",
                    DesiredState = spec.DesiredState,
                    Compliant = false
                });
                continue;
            }

            if (!map.TryGetValue(spec.FeatureName, out var liveState))
            {
                bool desiredDisabled = IsDisabledState(spec.DesiredState);
                results.Add(new OptionalFeatureScanResult
                {
                    FeatureName = spec.FeatureName,
                    Exists = false,
                    CurrentState = "NotPresent",
                    DesiredState = spec.DesiredState,
                    Compliant = desiredDisabled
                });
                continue;
            }

            results.Add(new OptionalFeatureScanResult
            {
                FeatureName = spec.FeatureName,
                Exists = true,
                CurrentState = liveState,
                DesiredState = spec.DesiredState,
                Compliant = StatesEquivalent(liveState, spec.DesiredState)
            });
        }

        return results;
    }

    public static void SetFeatureStatesBatch(IEnumerable<(string FeatureName, bool Enable)> changes)
    {
        var list = changes.ToList();
        if (list.Count == 0) return;

        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        foreach (var (name, enable) in list)
        {
            if (enable)
                sb.AppendLine($"Enable-WindowsOptionalFeature -Online -FeatureName '{EscapePs(name)}' -All -NoRestart -ErrorAction Stop | Out-Null");
            else
                sb.AppendLine($"Disable-WindowsOptionalFeature -Online -FeatureName '{EscapePs(name)}' -NoRestart -ErrorAction Stop | Out-Null");
        }

        var (exitCode, _, stderr) = RunPowerShell(sb.ToString(), timeoutMs: 240_000, "OptionalFeature update");
        if (exitCode != 0)
            throw new InvalidOperationException($"OptionalFeature update failed (exit {exitCode}): {stderr.Trim()}");
    }

    public static bool IsDisabledState(string state) =>
        state.Equals("Disabled", StringComparison.OrdinalIgnoreCase)
        || state.Equals("DisabledWithPayloadRemoved", StringComparison.OrdinalIgnoreCase)
        || state.Equals("DisablePending", StringComparison.OrdinalIgnoreCase)
        || state.Equals("NotPresent", StringComparison.OrdinalIgnoreCase);

    public static bool IsDisabledWithPayloadState(string state) =>
        state.Equals("Disabled", StringComparison.OrdinalIgnoreCase)
        || state.Equals("DisablePending", StringComparison.OrdinalIgnoreCase);

    public static bool IsPayloadRemovedState(string state) =>
        state.Equals("DisabledWithPayloadRemoved", StringComparison.OrdinalIgnoreCase);

    public static bool IsEnabledState(string state) =>
        state.Equals("Enabled", StringComparison.OrdinalIgnoreCase)
        || state.Equals("EnablePending", StringComparison.OrdinalIgnoreCase);

    public static bool StatesEquivalent(string liveState, string targetState)
    {
        if (liveState.Equals("RequiresAdmin", StringComparison.OrdinalIgnoreCase))
            return false;
        if (IsDisabledState(targetState))
            return IsDisabledState(liveState);
        if (IsEnabledState(targetState))
            return IsEnabledState(liveState);
        return liveState.Equals(targetState, StringComparison.OrdinalIgnoreCase);
    }

    public static bool StatesMatchForRollback(string liveState, string expectedState)
    {
        if (liveState.Equals("RequiresAdmin", StringComparison.OrdinalIgnoreCase))
            return false;
        if (IsPayloadRemovedState(expectedState) || IsPayloadRemovedState(liveState))
            return IsPayloadRemovedState(liveState) && IsPayloadRemovedState(expectedState);
        if (IsDisabledWithPayloadState(expectedState))
            return IsDisabledWithPayloadState(liveState);
        if (IsEnabledState(expectedState))
            return IsEnabledState(liveState);
        return liveState.Equals(expectedState, StringComparison.OrdinalIgnoreCase);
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
