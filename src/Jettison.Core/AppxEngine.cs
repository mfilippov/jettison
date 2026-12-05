using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Jettison.Core;

public static class AppxEngine
{
    public static Dictionary<string, AppxItemState> QueryBatch(
        IEnumerable<string> packageNames,
        IReadOnlyDictionary<string, string?>? knownFamilyNames = null)
    {
        var names = packageNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new Dictionary<string, AppxItemState>(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return result;

        var quoted = string.Join(",", names.Select(n => $"'{EscapePs(n)}'"));
        var script = $$"""
            $ErrorActionPreference = 'Continue'
            $names = @({{quoted}})
            $userMap = @{}
            for ($try = 0; $try -lt 3; $try++) {
                try {
                    foreach ($p in @(Get-AppxPackage -ErrorAction SilentlyContinue)) {
                        if (-not $userMap.ContainsKey($p.Name)) { $userMap[$p.Name] = $p }
                    }
                    break
                } catch { Start-Sleep -Milliseconds 500 }
            }
            $provMap = @{}
            try {
                foreach ($pr in @(Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue)) {
                    if (-not $provMap.ContainsKey($pr.DisplayName)) { $provMap[$pr.DisplayName] = $pr }
                }
            } catch {}
            $allMap = @{}
            try {
                foreach ($a in @(Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue)) {
                    if (-not $allMap.ContainsKey($a.Name)) { $allMap[$a.Name] = $a }
                }
            } catch {}
            $out = @()
            foreach ($n in $names) {
                $u = $userMap[$n]
                $pr = $provMap[$n]
                $a = $allMap[$n]
                $pfn = if ($u) { [string]$u.PackageFamilyName } elseif ($a) { [string]$a.PackageFamilyName } else { $null }
                $out += [pscustomobject]@{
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
                }
            }
            if ($out.Count -eq 0) { '[]' } else { $out | ConvertTo-Json -Depth 4 -Compress }
            """;

        var (exitCode, stdout, stderr) = RunPowerShell(script, timeoutMs: 120_000, contextLabel: "Appx batch query");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"Appx batch query failed (exit {exitCode}): {stderr}");

        var trimmed = stdout.Trim();
        if (!trimmed.StartsWith('[')) trimmed = "[" + trimmed + "]";

        var rawItems = JsonSerializer.Deserialize(trimmed, JettisonJsonContext.Default.ListAppxQueryResultItem) ?? [];
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        foreach (var r in rawItems)
        {
            string? pfn = r.CurrentUserFamilyName;
            if (string.IsNullOrEmpty(pfn) && knownFamilyNames is not null && knownFamilyNames.TryGetValue(r.PackageName, out var known))
                pfn = known;

            string? appDataPath = !string.IsNullOrEmpty(pfn)
                ? Path.Combine(localAppData, "Packages", pfn)
                : null;
            bool appDataExists = appDataPath is not null && Directory.Exists(appDataPath);

            result[r.PackageName] = new AppxItemState
            {
                PackageName = r.PackageName,
                CurrentUserInstalled = r.CurrentUserInstalled,
                CurrentUserFullName = r.CurrentUserFullName,
                CurrentUserFamilyName = pfn,
                CurrentUserVersion = r.CurrentUserVersion,
                CurrentUserLocation = r.CurrentUserLocation,
                ProvisionedInstalled = r.ProvisionedInstalled,
                ProvisionedPackageName = r.ProvisionedPackageName,
                ProvisionedVersion = r.ProvisionedVersion,
                StagedForAllUsers = r.StagedForAllUsers,
                AppDataPath = appDataPath,
                AppDataExists = appDataExists
            };
        }

        return result;
    }

    public static void RemovePackage(string packageName, bool removeCurrentUser, bool removeProvisioned)
    {
        if (!removeCurrentUser && !removeProvisioned) return;

        var preStop = packageName.ToLowerInvariant() switch
        {
            "microsoftwindows.client.webexperience" => "Get-Process -Name Widgets, WidgetService -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue",
            "msteams" => "Get-Process -Name ms-teams -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue",
            "microsoft.outlookforwindows" => "Get-Process -Name olk -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue",
            _ => ""
        };

        var esc = EscapePs(packageName);
        var rmUser = removeCurrentUser ? "$true" : "$false";
        var rmProv = removeProvisioned ? "$true" : "$false";

        // Live re-lookup avoids stale PackageFullName if Microsoft Store auto-updated the package
        // between Scan and Apply, and retries transient AppXSVC/DISM deployment lock contention.
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $pkgName = '{{esc}}'
            {{preStop}}
            for ($attempt = 1; $attempt -le 3; $attempt++) {
                try {
                    if ({{rmProv}}) {
                        foreach ($pr in @(Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -eq $pkgName })) {
                            Remove-AppxProvisionedPackage -Online -PackageName $pr.PackageName -ErrorAction Stop | Out-Null
                        }
                    }
                    if ({{rmUser}}) {
                        foreach ($p in @(Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue)) {
                            Remove-AppxPackage -Package $p.PackageFullName -ErrorAction Stop
                        }
                    }
                    break
                } catch {
                    if ($attempt -eq 3) { throw }
                    Start-Sleep -Seconds 5
                }
            }
            """;

        var (exitCode, _, stderr) = RunPowerShell(script, timeoutMs: 240_000, contextLabel: $"Appx removal ({packageName})");
        if (exitCode != 0)
            throw new InvalidOperationException($"Appx removal for '{packageName}' failed (exit {exitCode}): {stderr.Trim()}");
    }

    public static (int ExitCode, string Output) ReinstallViaWinGet(string wingetId)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "winget.exe",
            Arguments = $"install --id {wingetId} --source msstore --accept-package-agreements --accept-source-agreements --silent",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start winget.exe.");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(240_000);
        return (proc.ExitCode, (stdout + "\n" + stderr).Trim());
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

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start powershell.exe.");
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"{contextLabel} timed out after {timeoutMs / 1000}s.");
        }
        Task.WaitAll(outTask, errTask);
        return (proc.ExitCode, outTask.Result, errTask.Result);
    }

    private static string EscapePs(string s) => s.Replace("'", "''");
}
