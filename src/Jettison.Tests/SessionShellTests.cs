using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class SessionShellTests
{
    [Fact]
    public void CurrentProcessTokenMatchesOwnerAndSelfTerminationIsRefused()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        Assert.Equal(identity.User!.Value, SessionShell.OwnerSid(process));
        Assert.False(SessionShell.TryStop(process.Id, process.ProcessName, process.SessionId, identity.User.Value));
    }

    private const string UserASid = "S-1-5-21-1000-2000-3000-1001";
    private const string UserBSid = "S-1-5-21-1000-2000-3000-1002";

    [Theory]
    [InlineData(1, UserASid, 1, UserASid)]
    [InlineData(1, "s-1-5-21-1000-2000-3000-1001", 1, UserASid)]
    [InlineData(0, UserASid, 0, UserASid)]
    public void IsMatchingProcess_SameSessionAndOwner_ReturnsTrue(
        int candidateSessionId,
        string candidateOwnerSid,
        int currentSessionId,
        string currentUserSid)
    {
        var candidate = new SessionShell.ProcessScope(4242, candidateSessionId, candidateOwnerSid);

        Assert.True(SessionShell.IsMatchingProcess(candidate, currentSessionId, currentUserSid));
    }

    [Theory]
    [InlineData(100, 2, UserASid, 1, UserASid)]
    [InlineData(100, 1, UserBSid, 1, UserASid)]
    [InlineData(100, 2, UserBSid, 1, UserASid)]
    [InlineData(100, null, UserASid, 1, UserASid)]
    [InlineData(100, 1, null, 1, UserASid)]
    [InlineData(100, 1, "", 1, UserASid)]
    [InlineData(100, 1, "   ", 1, UserASid)]
    [InlineData(100, 1, UserASid, 1, null)]
    [InlineData(100, 1, UserASid, 1, "")]
    [InlineData(0, 1, UserASid, 1, UserASid)]
    [InlineData(-1, 1, UserASid, 1, UserASid)]
    [InlineData(100, 1, UserASid, -1, UserASid)]
    public void IsMatchingProcess_MismatchOrAccessFailure_ReturnsFalse(
        int pid,
        int? candidateSessionId,
        string? candidateOwnerSid,
        int currentSessionId,
        string? currentUserSid)
    {
        var candidate = new SessionShell.ProcessScope(pid, candidateSessionId, candidateOwnerSid);

        Assert.False(SessionShell.IsMatchingProcess(candidate, currentSessionId, currentUserSid));
    }

    [Fact]
    public void ShouldStartExplorer_OnlyForeignOrInaccessibleExplorersRemaining_ReturnsTrue()
    {
        SessionShell.ProcessScope[] remaining =
        [
            new(201, 2, UserASid),
            new(202, 2, UserBSid),
            new(203, 1, UserBSid),
            new(204, 1, null),
            new(205, null, null)
        ];

        Assert.True(SessionShell.ShouldStartExplorer([], 1, UserASid));
        Assert.True(SessionShell.ShouldStartExplorer(remaining, 1, UserASid));
    }

    [Fact]
    public void ShouldStartExplorer_MatchingExplorerRemainingOrInvalidCurrentScope_ReturnsFalse()
    {
        SessionShell.ProcessScope[] remaining =
        [
            new(201, 2, UserBSid),
            new(202, 1, UserASid)
        ];

        Assert.False(SessionShell.ShouldStartExplorer(remaining, 1, UserASid));
        Assert.False(SessionShell.ShouldStartExplorer([], 1, null));
        Assert.False(SessionShell.ShouldStartExplorer([], -1, UserASid));
    }

    [Fact]
    public void RestartExplorerCore_TwoSessionsAndInaccessibleProcess_StopsOnlyOwnAndRestartsShell()
    {
        var stoppedPids = new List<int>();
        int waitCalls = 0;
        int startCalls = 0;
        int enumCalls = 0;

        SessionShell.ProcessScope[] initial =
        [
            new(101, 1, UserASid),
            new(102, 1, UserBSid),
            new(103, 1, null),
            new(201, 2, UserBSid),
            new(202, 2, UserASid),
            new(301, null, null)
        ];

        SessionShell.ProcessScope[] afterStop =
        [
            new(102, 1, UserBSid),
            new(103, 1, null),
            new(201, 2, UserBSid),
            new(202, 2, UserASid),
            new(301, null, null)
        ];

        SessionShell.RestartExplorerCore(
            currentSessionId: 1,
            currentUserSid: UserASid,
            enumerateExplorers: () => ++enumCalls == 1 ? initial : afterStop,
            stopProcess: pid => stoppedPids.Add(pid),
            waitAfterStop: () => waitCalls++,
            startExplorer: () => startCalls++);

        Assert.Equal<int>(new[] { 101 }, stoppedPids);
        Assert.Equal(1, waitCalls);
        Assert.Equal(1, startCalls);
    }

    [Fact]
    public void RestartExplorerCore_MatchingExplorerSurvivesOrAutoRestarts_DoesNotStartDuplicate()
    {
        var stoppedPids = new List<int>();
        int waitCalls = 0;
        int startCalls = 0;

        SessionShell.ProcessScope[] processes =
        [
            new(101, 1, UserASid),
            new(201, 2, UserBSid)
        ];

        SessionShell.RestartExplorerCore(
            currentSessionId: 1,
            currentUserSid: UserASid,
            enumerateExplorers: () => processes,
            stopProcess: pid =>
            {
                stoppedPids.Add(pid);
                throw new UnauthorizedAccessException("Cannot terminate Explorer");
            },
            waitAfterStop: () => waitCalls++,
            startExplorer: () => startCalls++);

        Assert.Equal<int>(new[] { 101 }, stoppedPids);
        Assert.Equal(1, waitCalls);
        Assert.Equal(0, startCalls);
    }

    [Fact]
    public void RestartExplorerCore_OnlyForeignExplorerRunningInitially_DoesNotStopOrWaitAndStartsCurrentShell()
    {
        var stoppedPids = new List<int>();
        int waitCalls = 0;
        int startCalls = 0;

        SessionShell.ProcessScope[] foreignOnly =
        [
            new(201, 2, UserBSid),
            new(202, 1, null)
        ];

        SessionShell.RestartExplorerCore(
            currentSessionId: 1,
            currentUserSid: UserASid,
            enumerateExplorers: () => foreignOnly,
            stopProcess: pid => stoppedPids.Add(pid),
            waitAfterStop: () => waitCalls++,
            startExplorer: () => startCalls++);

        Assert.Empty(stoppedPids);
        Assert.Equal(0, waitCalls);
        Assert.Equal(1, startCalls);
    }

    [Fact]
    public void RestartExplorerCore_UnknownCurrentUserOrEnumerationFailure_DoesNotStopOrStart()
    {
        int enumCalls = 0;
        int stopCalls = 0;
        int waitCalls = 0;
        int startCalls = 0;

        SessionShell.RestartExplorerCore(
            currentSessionId: 1,
            currentUserSid: null,
            enumerateExplorers: () =>
            {
                enumCalls++;
                return new SessionShell.ProcessScope[] { new(101, 1, UserASid) };
            },
            stopProcess: _ => stopCalls++,
            waitAfterStop: () => waitCalls++,
            startExplorer: () => startCalls++);

        Assert.Equal(0, enumCalls);
        Assert.Equal(0, stopCalls);
        Assert.Equal(0, waitCalls);
        Assert.Equal(0, startCalls);

        SessionShell.RestartExplorerCore(
            currentSessionId: 1,
            currentUserSid: UserASid,
            enumerateExplorers: () => null,
            stopProcess: _ => stopCalls++,
            waitAfterStop: () => waitCalls++,
            startExplorer: () => startCalls++);

        Assert.Equal(0, stopCalls);
        Assert.Equal(0, waitCalls);
        Assert.Equal(0, startCalls);
    }
}
