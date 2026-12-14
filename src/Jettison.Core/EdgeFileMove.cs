using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Jettison.Core;

internal static class EdgeFileMove
{
    private const string PolicyFile = "IntegratedServicesRegionPolicySet.json";
    private const string BackupFile = "IntegratedServicesRegionPolicySet.json.JettisonOriginal";
    private const uint TokenAccess = 0x0028; // TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY
    private const uint SePrivilegeEnabled = 0x00000002;
    private const uint DeleteAndReadAttr = 0x00010080; // DELETE | FILE_READ_ATTRIBUTES
    private const uint ShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint BackupNoReparse = 0x02200000; // FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT
    private const uint DisallowedAttrs = 0x00000450; // DIRECTORY | DEVICE | REPARSE_POINT
    private const int ErrorAccessDenied = 5;
    private const int ErrorAlreadyExists = 183;

    internal static void Rename(bool restore)
    {
        string sysDir = Environment.SystemDirectory;
        string src = Path.Combine(sysDir, restore ? BackupFile : PolicyFile);
        string dst = Path.Combine(sysDir, restore ? PolicyFile : BackupFile);
        if (Path.Exists(dst))
            throw new Win32Exception(ErrorAlreadyExists);

        if (!OpenProcessToken(GetCurrentProcess(), TokenAccess, out IntPtr token))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        TokenPrivileges2 prev = default;
        bool adjusted = false;
        try
        {
            if (!LookupPrivilegeValueW(null, "SeBackupPrivilege", out Luid backupLuid) ||
                !LookupPrivilegeValueW(null, "SeRestorePrivilege", out Luid restoreLuid))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var desired = new TokenPrivileges2
            {
                PrivilegeCount = 2,
                P0 = new LuidAndAttributes { Luid = backupLuid, Attributes = SePrivilegeEnabled },
                P1 = new LuidAndAttributes { Luid = restoreLuid, Attributes = SePrivilegeEnabled }
            };

            adjusted = AdjustTokenPrivileges(token, false, ref desired, 28, out prev, out _);
            int privErr = Marshal.GetLastWin32Error();
            if (!adjusted || privErr != 0)
                throw new Win32Exception(privErr);

            using SafeFileHandle handle = CreateFileW(
                src, DeleteAndReadAttr, ShareAll, IntPtr.Zero, OpenExisting, BackupNoReparse, IntPtr.Zero);
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            uint fileType = GetFileType(handle);
            if (fileType != 1)
                throw new Win32Exception(fileType == 0 && Marshal.GetLastWin32Error() is int e && e != 0 ? e : ErrorAccessDenied);

            if (!GetFileInformationByHandleEx(handle, 0, out FileBasicInfo info, 40))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((info.FileAttributes & DisallowedAttrs) != 0)
                throw new Win32Exception(ErrorAccessDenied);

            int nameBytes = dst.Length * 2;
            int lenOffset = IntPtr.Size * 2;
            int nameOffset = lenOffset + 4;
            byte[] renameInfo = new byte[nameOffset + nameBytes + 2];
            BitConverter.TryWriteBytes(renameInfo.AsSpan(lenOffset), nameBytes);
            Encoding.Unicode.GetBytes(dst.AsSpan(), renameInfo.AsSpan(nameOffset));

            if (!SetFileInformationByHandle(handle, 3, renameInfo, (uint)renameInfo.Length))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            if (adjusted && prev.PrivilegeCount > 0)
                AdjustTokenPrivileges(token, false, ref prev, 28, out _, out _);
            CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint LowPart; public int HighPart; }
    [StructLayout(LayoutKind.Sequential)] private struct LuidAndAttributes { public Luid Luid; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct TokenPrivileges2 { public uint PrivilegeCount; public LuidAndAttributes P0, P1; }
    [StructLayout(LayoutKind.Sequential)] private struct FileBasicInfo { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint FileAttributes; }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFileType(SafeFileHandle hFile);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass, out FileBasicInfo lpFileInformation, uint dwBufferSize);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle hFile, int fileInformationClass, byte[] lpFileInformation, uint dwBufferSize);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);
    [DllImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out Luid lpLuid);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges, ref TokenPrivileges2 newState, uint bufferLength, out TokenPrivileges2 previousState, out uint returnLength);
}
