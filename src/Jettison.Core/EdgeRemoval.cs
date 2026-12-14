using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32;

namespace Jettison.Core;

public sealed record EdgeInfo(
    bool Installed,
    bool CanPrepare,
    bool NeedsOverride,
    bool RecoveryPending,
    string Region,
    string Version,
    string Reason);

public static class EdgeRemoval
{
    private const string DeviceRegionSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\DeviceRegion";
    private const string EdgeUpdatePoliciesSubKey = @"SOFTWARE\Policies\Microsoft\EdgeUpdate";
    private const string CloudDomainJoinSubKey = @"SYSTEM\CurrentControlSet\Control\CloudDomainJoin\JoinInfo";
    private const string EdgeStableAppId = "{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}";

    private const int GeoIso2 = 0x0004;
    private const int DsregDeviceJoin = 1;

    private static readonly string[] EdgeUpdateInstallUninstallPolicies =
    [
        "InstallDefault",
        "Install" + EdgeStableAppId,
        "UninstallDefault",
        "Uninstall" + EdgeStableAppId,
        "AllowUninstall"
    ];

    public static bool RecoveryPending => EdgeTransaction.Pending;
    public static EdgeInfo Inspect() => InspectCore().Info;

    public static void Prepare()
    {
        if (!IsElevated())
            throw new UnauthorizedAccessException("Preparing Microsoft Edge removal requires Administrator privileges.");

        var (info, policyBytes) = InspectCore();

        if (info.RecoveryPending)
            throw new InvalidOperationException("A temporary Microsoft Edge override is already pending restoration.");

        if (!info.Installed)
            throw new InvalidOperationException(info.Reason);

        if (!info.NeedsOverride)
            return;

        if (!info.CanPrepare || policyBytes is null)
            throw new InvalidOperationException(info.Reason);

        EdgeTransaction.Start(policyBytes, info.Region, info.Version);
    }

    public static void Restore()
    {
        if (!EdgeTransaction.Pending)
            return;

        if (!IsElevated())
            throw new UnauthorizedAccessException("Restoring Microsoft Edge policy requires Administrator privileges.");

        EdgeTransaction.Recover();
    }

    private static (EdgeInfo Info, byte[]? PolicyBytes) InspectCore()
    {
        bool recoveryPending = EdgeTransaction.Pending;
        string region = ReadDeviceRegionCode();

        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string msedgePath = string.IsNullOrWhiteSpace(programFilesX86)
            ? ""
            : Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe");

        if (string.IsNullOrEmpty(msedgePath) || !File.Exists(msedgePath))
        {
            string reason = recoveryPending
                ? "Microsoft Edge is not installed, and a temporary override is pending restoration."
                : "Microsoft Edge is not installed in Program Files (x86).";
            return (new EdgeInfo(false, false, false, recoveryPending, region, "", reason), null);
        }

        string exeVersion = ReadFileVersion(msedgePath);
        var (uninstallKeyExists, regVersion, noRemoveState) = ReadUninstallEntry(exeVersion);
        string version = !string.IsNullOrEmpty(exeVersion) ? exeVersion : regVersion;

        if (recoveryPending)
        {
            return (new EdgeInfo(
                true,
                false,
                true,
                true,
                region,
                version,
                "A temporary Microsoft Edge override is pending restoration."), null);
        }

        byte[]? policyBytes = TryReadPolicyBytes();
        bool listed = false;
        if (policyBytes is not null && !string.IsNullOrEmpty(region))
        {
            try
            {
                listed = EdgePolicy.Listed(policyBytes, region);
            }
            catch
            {
                listed = false;
            }
        }

        if (listed && uninstallKeyExists && noRemoveState is NoRemoveState.Absent or NoRemoveState.Zero)
        {
            return (new EdgeInfo(
                true,
                false,
                false,
                false,
                region,
                version,
                $"Device region {region} allows native Microsoft Edge uninstall in Windows Settings."), policyBytes);
        }

        if (!uninstallKeyExists)
            return (Blocked(region, version, "Unable to identify a unique Microsoft Edge uninstall entry."), null);

        if (noRemoveState != NoRemoveState.OneDWord)
            return (Blocked(region, version, "Expected HKLM 32-bit Microsoft Edge NoRemove=1 (REG_DWORD)."), null);

        if (string.IsNullOrEmpty(exeVersion))
            return (Blocked(region, version, "Unable to determine Microsoft Edge executable version."), null);

        if (!Version.TryParse(exeVersion, out var parsed) || parsed.Revision < 0 || !string.Equals(exeVersion, regVersion, StringComparison.Ordinal))
            return (Blocked(region, version, $"Microsoft Edge version mismatch between msedge.exe ({exeVersion}) and uninstall entry ({regVersion})."), null);

        if (string.IsNullOrEmpty(region))
            return (Blocked(region, exeVersion, "Unable to determine device region from DeviceRegion."), null);

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ||
            RuntimeInformation.OSArchitecture is not (Architecture.Arm64 or Architecture.X64) ||
            RuntimeInformation.ProcessArchitecture != RuntimeInformation.OSArchitecture)
            return (Blocked(region, exeVersion, "Run the native ARM64 or x64 build on Windows 11."), null);

        if (policyBytes is null || listed)
            return (Blocked(region, exeVersion, "Missing regional policy or conflicting Edge uninstall status."), null);

        try { _ = EdgePolicy.Prepare(policyBytes, region); }
        catch (InvalidOperationException ex) { return (Blocked(region, exeVersion, ex.Message), null); }

        if (!IsWebView2Present(programFilesX86))
            return (Blocked(region, exeVersion, "Microsoft Edge WebView2 Runtime was not detected."), null);

        if (IsDomainOrEntraManaged(out string domainReason))
            return (Blocked(region, exeVersion, domainReason), null);

        if (HasExplicitEdgeUpdateInstallUninstallPolicy(out string policyReason))
            return (Blocked(region, exeVersion, policyReason), null);

        return (new EdgeInfo(
            true,
            true,
            true,
            false,
            region,
            exeVersion,
            "Regional policy recognized. The Edge installer decides whether removal is allowed."), policyBytes);
    }

    private static EdgeInfo Blocked(string region, string version, string reason)
        => new(true, false, true, false, region, version, reason);

    private static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string ReadFileVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var product = info.ProductVersion?.Trim();
            if (!string.IsNullOrEmpty(product))
                return product;
            return info.FileVersion?.Trim() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private enum NoRemoveState
    {
        KeyMissing,
        Absent,
        Zero,
        OneDWord,
        Other,
        Unreadable
    }

    private static (bool KeyExists, string DisplayVersion, NoRemoveState NoRemove) ReadUninstallEntry(string version)
    {
        try
        {
            using var key = EdgeRegistration.Find(version)?.Open(writable: false);
            if (key is null)
                return (false, "", NoRemoveState.KeyMissing);

            string displayVersion = (key.GetValue("DisplayVersion", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?.Trim() ?? "";
            object? raw = key.GetValue("NoRemove", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is null)
                return (true, displayVersion, NoRemoveState.Absent);

            if (key.GetValueKind("NoRemove") != RegistryValueKind.DWord)
                return (true, displayVersion, NoRemoveState.Other);

            int value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            var state = value switch
            {
                0 => NoRemoveState.Zero,
                1 => NoRemoveState.OneDWord,
                _ => NoRemoveState.Other
            };
            return (true, displayVersion, state);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return (false, "", NoRemoveState.Unreadable);
        }
    }

    private static string ReadDeviceRegionCode()
    {
        try
        {
            using var hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm64.OpenSubKey(DeviceRegionSubKey, writable: false);
            if (key is null)
                return "";

            object? raw = key.GetValue("DeviceRegion", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is null)
                return "";

            int geoId;
            if (raw is int i)
            {
                geoId = i;
            }
            else if (!int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out geoId))
            {
                return "";
            }

            if (geoId <= 0)
                return "";

            return ResolveGeoIdToIso2(geoId);
        }
        catch
        {
            return "";
        }
    }

    private static string ResolveGeoIdToIso2(int geoId)
    {
        var buffer = new char[16];
        int len = GetGeoInfoW(geoId, GeoIso2, buffer, buffer.Length, 0);
        if (len <= 0)
            return "";

        int count = Math.Min(len, buffer.Length);
        while (count > 0 && buffer[count - 1] == '\0')
            count--;

        string code = new string(buffer, 0, count).Trim().ToUpperInvariant();
        return code.Length == 2 && char.IsAsciiLetter(code[0]) && char.IsAsciiLetter(code[1])
            ? code
            : "";
    }

    private static byte[]? TryReadPolicyBytes()
    {
        try
        {
            string path = Path.Combine(Environment.SystemDirectory, "IntegratedServicesRegionPolicySet.json");
            if (!File.Exists(path) || new FileInfo(path).Length > 4 * 1024 * 1024)
                return null;
            return File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static bool IsWebView2Present(string programFilesX86)
    {
        if (HasWebView2InRoot(programFilesX86))
            return true;

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return !string.IsNullOrWhiteSpace(programFiles)
            && !string.Equals(programFiles, programFilesX86, StringComparison.OrdinalIgnoreCase)
            && HasWebView2InRoot(programFiles);
    }

    private static bool HasWebView2InRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return false;

        try
        {
            string baseDir = Path.Combine(root, "Microsoft", "EdgeWebView", "Application");
            if (!Directory.Exists(baseDir))
                return false;

            foreach (string dir in Directory.EnumerateDirectories(baseDir))
            {
                string name = Path.GetFileName(dir);
                if (Version.TryParse(name, out _) && File.Exists(Path.Combine(dir, "msedgewebview2.exe")))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }

        return false;
    }

    private static bool IsDomainOrEntraManaged(out string reason)
    {
        IntPtr nameBuffer = IntPtr.Zero;
        try
        {
            int status = NetGetJoinInformation(null, out nameBuffer, out var joinStatus);
            if (status != 0)
            {
                reason = $"Unable to verify domain join status (error {status}).";
                return true;
            }

            if (joinStatus == NetSetupJoinStatus.DomainName)
            {
                reason = "Device is joined to an Active Directory domain.";
                return true;
            }

            if (joinStatus != NetSetupJoinStatus.Unjoined && joinStatus != NetSetupJoinStatus.WorkgroupName)
            {
                reason = "Device domain join status is unknown.";
                return true;
            }
        }
        finally
        {
            if (nameBuffer != IntPtr.Zero)
                NetApiBufferFree(nameBuffer);
        }

        IntPtr aadInfo = IntPtr.Zero;
        try
        {
            int hr = NetGetAadJoinInformation(null, out aadInfo);
            if (hr == 0)
            {
                if (aadInfo != IntPtr.Zero && Marshal.ReadInt32(aadInfo) == DsregDeviceJoin)
                {
                    reason = "Device is joined to Microsoft Entra ID.";
                    return true;
                }
            }
            else if (HasCloudDomainJoinRegistryEntry())
            {
                reason = "Device appears joined to Microsoft Entra ID.";
                return true;
            }
        }
        catch (EntryPointNotFoundException)
        {
            if (HasCloudDomainJoinRegistryEntry())
            {
                reason = "Device appears joined to Microsoft Entra ID.";
                return true;
            }
        }
        finally
        {
            if (aadInfo != IntPtr.Zero)
                NetFreeAadJoinInformation(aadInfo);
        }

        reason = "";
        return false;
    }

    private static bool HasCloudDomainJoinRegistryEntry()
    {
        try
        {
            using var hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm64.OpenSubKey(CloudDomainJoinSubKey, writable: false);
            return key is not null && key.SubKeyCount > 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return true;
        }
    }

    private static bool HasExplicitEdgeUpdateInstallUninstallPolicy(out string reason)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = hklm.OpenSubKey(EdgeUpdatePoliciesSubKey, writable: false);
                if (key is null)
                    continue;

                foreach (string valueName in key.GetValueNames())
                {
                    foreach (string policyName in EdgeUpdateInstallUninstallPolicies)
                    {
                        if (string.Equals(valueName, policyName, StringComparison.OrdinalIgnoreCase))
                        {
                            reason = $"Explicit EdgeUpdate policy '{valueName}' is configured.";
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                reason = "Unable to inspect EdgeUpdate install/uninstall policies.";
                return true;
            }
        }

        reason = "";
        return false;
    }

    private enum NetSetupJoinStatus
    {
        UnknownStatus = 0,
        Unjoined = 1,
        WorkgroupName = 2,
        DomainName = 3
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetGeoInfoW(int location, int geoType, [Out] char[] lpGeoData, int cchData, ushort langId);

    [DllImport("netapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr nameBuffer, out NetSetupJoinStatus bufferType);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern int NetApiBufferFree(IntPtr buffer);

    [DllImport("netapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int NetGetAadJoinInformation(string? pcszTenantId, out IntPtr ppJoinInfo);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern void NetFreeAadJoinInformation(IntPtr pJoinInfo);
}
