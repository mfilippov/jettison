using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class InboxSshGuardTests
{
    private const string DefaultSystemDir = @"C:\Windows\System32";

    [Fact]
    public void Evaluate_ServiceKeyAbsent_ReturnsNull()
    {
        var reason = InboxSshGuard.Evaluate(
            serviceKeyExists: false,
            imagePath: null,
            systemDirectory: DefaultSystemDir);

        Assert.Null(reason);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"""C:\Windows\System32\OpenSSH\ssh-agent.exe""")]
    [InlineData(@"  ""C:\Windows\System32\OpenSSH\ssh-agent.exe""  ")]
    [InlineData(@"c:\windows\system32\openssh\SSH-AGENT.EXE")]
    [InlineData(@"C:\WINDOWS\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"C:/Windows/System32/OpenSSH/ssh-agent.exe")]
    [InlineData(@"C:\Windows\System32\\OpenSSH\ssh-agent.exe")]
    [InlineData(@"%SystemRoot%\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"""%SystemRoot%\System32\OpenSSH\ssh-agent.exe""")]
    [InlineData(@"%SYSTEMROOT%\system32\openssh\ssh-agent.exe")]
    [InlineData(@"%systemroot%/System32/OpenSSH/ssh-agent.exe")]
    [InlineData(@"\SystemRoot\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"""\SystemRoot\System32\OpenSSH\ssh-agent.exe""")]
    [InlineData(@"\SYSTEMROOT\system32\OpenSSH\SSH-AGENT.EXE")]
    public void Evaluate_ExactInboxPathVariants_ReturnsNull(string imagePath)
    {
        var reason = InboxSshGuard.Evaluate(
            serviceKeyExists: true,
            imagePath: imagePath,
            systemDirectory: DefaultSystemDir);

        Assert.Null(reason);
    }

    [Theory]
    [InlineData(@"D:\CustomWin\System32", @"D:\CustomWin\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"D:\CustomWin\System32\", @"%SystemRoot%\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"D:\CustomWin\System32", @"\SystemRoot\System32\OpenSSH\ssh-agent.exe")]
    public void Evaluate_CustomSystemDirectoryExactMatch_ReturnsNull(string systemDir, string imagePath)
    {
        var reason = InboxSshGuard.Evaluate(
            serviceKeyExists: true,
            imagePath: imagePath,
            systemDirectory: systemDir);

        Assert.Null(reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Evaluate_ExistingServiceMissingImagePath_ReturnsBlockReason(string? imagePath)
    {
        var reason = InboxSshGuard.Evaluate(
            serviceKeyExists: true,
            imagePath: imagePath,
            systemDirectory: DefaultSystemDir);

        Assert.NotNull(reason);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Contains("ssh-agent", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Evaluate_RegistryAccessError_ReturnsBlockReason()
    {
        var reason = InboxSshGuard.Evaluate(
            serviceKeyExists: false,
            imagePath: null,
            systemDirectory: DefaultSystemDir,
            registryAccessError: true);

        Assert.NotNull(reason);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Contains("ssh-agent", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"C:\Program Files\OpenSSH-Win64\ssh-agent.exe")]
    [InlineData(@"""C:\Program Files\OpenSSH-Win64\ssh-agent.exe""")]
    [InlineData(@"C:\Program Files\OpenSSH\ssh-agent.exe")]
    [InlineData(@"C:\Users\dev\scoop\apps\openssh\current\ssh-agent.exe")]
    [InlineData(@"D:\Windows\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"C:\Windows\SysWOW64\OpenSSH\ssh-agent.exe")]
    [InlineData(@"C:\Windows\Sysnative\OpenSSH\ssh-agent.exe")]
    public void Evaluate_DifferentAgentPaths_ReturnsBlockReason(string imagePath)
    {
        var reason = InboxSshGuard.Evaluate(
            serviceKeyExists: true,
            imagePath: imagePath,
            systemDirectory: DefaultSystemDir);

        Assert.NotNull(reason);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Contains("ssh-agent", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"C:\Fake\Windows\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"C:\Windows\System32\OpenSSH2\ssh-agent.exe")]
    [InlineData(@"C:\Windows\System32\OpenSSH\sub\ssh-agent.exe")]
    [InlineData(@"C:\Windows\System32\OpenSSH\ssh-agent.exe.bak")]
    [InlineData(@"C:\Windows\System32\OpenSSH\ssh-agent.exe\evil.exe")]
    [InlineData(@"C:\Windows\System32\OpenSSH\ssh-agent")]
    [InlineData(@"C:\Windows\System32\OpenSSH\..\Other\ssh-agent.exe")]
    [InlineData(@"%SystemRoot%\System32\OpenSSH\..\..\Temp\ssh-agent.exe")]
    [InlineData(@"ssh-agent.exe")]
    [InlineData(@"OpenSSH\ssh-agent.exe")]
    [InlineData(@"System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"\Windows\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"C:Windows\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"\\SystemRoot\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"\\evil\C$\Windows\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"\\?\C:\Windows\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"%SystemRoot%Evil\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"\SystemRootEvil\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"C:\Fake\%SystemRoot%\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"""C:\Windows\System32\OpenSSH\ssh-agent.exe"" --custom")]
    [InlineData(@"C:\Windows\System32\OpenSSH\ssh-agent.exe --custom")]
    [InlineData(@"""C:\Windows\System32\OpenSSH\ssh-agent.exe"" ""extra""")]
    [InlineData(@"""C:\Windows\System32\OpenSSH\ssh-agent.exe")]
    [InlineData(@"""""C:\Windows\System32\OpenSSH\ssh-agent.exe""""")]
    [InlineData(@""" C:\Windows\System32\OpenSSH\ssh-agent.exe""")]
    [InlineData(@"""C:\Windows\System32\OpenSSH\ssh-agent.exe """)]
    [InlineData(@"""""")]
    [InlineData(@"C:\Windows\System32\OpenSSH\ssh-agent.exe\")]
    [InlineData(@"C:\Windows\System32\OpenSSH\ssh-agent.exe.")]
    [InlineData(@"C:\Windows\System32\OpenSSH\ssh-agent.exe:stream")]
    public void Evaluate_PathSpoofsAndMalformedPaths_ReturnsBlockReason(string imagePath)
    {
        var reason = InboxSshGuard.Evaluate(
            serviceKeyExists: true,
            imagePath: imagePath,
            systemDirectory: DefaultSystemDir);

        Assert.NotNull(reason);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Contains("ssh-agent", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Evaluate_NulByteSpoof_ReturnsBlockReason()
    {
        var reason = InboxSshGuard.Evaluate(
            serviceKeyExists: true,
            imagePath: "C:\\Windows\\System32\\OpenSSH\\ssh-agent.exe\0evil",
            systemDirectory: DefaultSystemDir);

        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void Evaluate_DefaultCDrivePathDoesNotMatchCustomSystemDirectory_ReturnsBlockReason()
    {
        var reason = InboxSshGuard.Evaluate(
            serviceKeyExists: true,
            imagePath: @"C:\Windows\System32\OpenSSH\ssh-agent.exe",
            systemDirectory: @"D:\CustomWin\System32");

        Assert.False(string.IsNullOrWhiteSpace(reason));
    }
}
