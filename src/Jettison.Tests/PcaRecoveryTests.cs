using System.ComponentModel;
using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class PcaRecoveryTests
{
    [Fact]
    public void RestoreRunning_ReturnsFalseWithoutStarting_WhenAlreadyRunning()
    {
        int startCalls = 0;

        bool dryRunResult = PcaService.RestoreRunning(
            dryRun: true,
            isRunning: () => true,
            start: () => { startCalls++; return true; });

        bool applyResult = PcaService.RestoreRunning(
            dryRun: false,
            isRunning: () => true,
            start: () => { startCalls++; return true; });

        Assert.False(dryRunResult);
        Assert.False(applyResult);
        Assert.Equal(0, startCalls);
    }

    [Fact]
    public void RestoreRunning_DryRunReturnsTrueWithoutStarting_WhenStopped()
    {
        int startCalls = 0;

        bool neededRestart = PcaService.RestoreRunning(
            dryRun: true,
            isRunning: () => false,
            start: () => { startCalls++; return true; });

        Assert.True(neededRestart);
        Assert.Equal(0, startCalls);
    }

    [Fact]
    public void RestoreRunning_ThrowsOnStartFailure_AndRetriesCleanlyUntilRunning()
    {
        bool running = false;
        int startAttempts = 0;

        bool Probe() => running;
        bool Start()
        {
            startAttempts++;
            if (startAttempts == 1)
                return false; // Transient start failure on first rollback attempt.

            running = true;
            return true;
        }

        // 1. First rollback attempt: service is stopped and start fails.
        Assert.Throws<InvalidOperationException>(() =>
            PcaService.RestoreRunning(dryRun: false, isRunning: Probe, start: Start));
        Assert.False(running);
        Assert.Equal(1, startAttempts);

        // 2. Dry-run retry still reports restart needed rather than already restored.
        Assert.True(PcaService.RestoreRunning(dryRun: true, isRunning: Probe, start: Start));
        Assert.Equal(1, startAttempts);

        // 3. Second rollback attempt succeeds and reports that restart was needed.
        Assert.True(PcaService.RestoreRunning(dryRun: false, isRunning: Probe, start: Start));
        Assert.True(running);
        Assert.Equal(2, startAttempts);

        // 4. Subsequent retry sees running service and does not attempt another start.
        Assert.False(PcaService.RestoreRunning(dryRun: false, isRunning: Probe, start: Start));
        Assert.False(PcaService.RestoreRunning(dryRun: true, isRunning: Probe, start: Start));
        Assert.Equal(2, startAttempts);
    }

    [Fact]
    public void RestoreRunning_RepeatedTransientFailures_RemainRecoverableOnLaterRetry()
    {
        bool running = false;
        int startAttempts = 0;

        bool Start()
        {
            startAttempts++;
            if (startAttempts < 3)
                return false;

            running = true;
            return true;
        }

        Assert.Throws<InvalidOperationException>(() =>
            PcaService.RestoreRunning(dryRun: false, isRunning: () => running, start: Start));
        Assert.Throws<InvalidOperationException>(() =>
            PcaService.RestoreRunning(dryRun: false, isRunning: () => running, start: Start));
        Assert.True(PcaService.RestoreRunning(dryRun: true, isRunning: () => running, start: Start));
        Assert.Equal(2, startAttempts);

        Assert.True(PcaService.RestoreRunning(dryRun: false, isRunning: () => running, start: Start));
        Assert.True(running);
        Assert.Equal(3, startAttempts);

        Assert.False(PcaService.RestoreRunning(dryRun: false, isRunning: () => running, start: Start));
        Assert.Equal(3, startAttempts);
    }

    [Fact]
    public void RestoreRunning_PropagatesProbeFailureWithoutCallingStart()
    {
        int startCalls = 0;

        Assert.Throws<Win32Exception>(() =>
            PcaService.RestoreRunning(
                dryRun: false,
                isRunning: () => throw new Win32Exception(5),
                start: () => { startCalls++; return true; }));

        Assert.Throws<InvalidOperationException>(() =>
            PcaService.RestoreRunning(
                dryRun: true,
                isRunning: () => throw new InvalidOperationException("Timed out"),
                start: () => { startCalls++; return true; }));

        Assert.Equal(0, startCalls);
    }

    [Theory]
    [InlineData(PcaService.SERVICE_RUNNING, true)]
    [InlineData(PcaService.SERVICE_STOPPED, false)]
    [InlineData(PcaService.SERVICE_PAUSED, false)]
    public void WaitForStableRunningState_ReturnsImmediatelyForStableStates(uint state, bool expected)
    {
        int sleeps = 0;

        bool actual = PcaService.WaitForStableRunningState(
            queryState: () => state,
            sleep: _ => sleeps++,
            getElapsedMs: () => 0);

        Assert.Equal(expected, actual);
        Assert.Equal(0, sleeps);
    }

    [Fact]
    public void WaitForStableRunningState_PollsThroughPendingStatesUntilStable()
    {
        var states = new Queue<uint>([
            PcaService.SERVICE_START_PENDING,
            PcaService.SERVICE_START_PENDING,
            PcaService.SERVICE_RUNNING
        ]);
        long elapsed = 0;
        int sleeps = 0;

        bool running = PcaService.WaitForStableRunningState(
            queryState: states.Dequeue,
            timeoutMs: 1_000,
            pollIntervalMs: 100,
            sleep: ms => { sleeps++; elapsed += ms; },
            getElapsedMs: () => elapsed);

        Assert.True(running);
        Assert.Equal(2, sleeps);
        Assert.Empty(states);
    }

    [Fact]
    public void WaitForStableRunningState_PollsStopPendingToStopped()
    {
        var states = new Queue<uint>([
            PcaService.SERVICE_STOP_PENDING,
            PcaService.SERVICE_STOPPED
        ]);
        long elapsed = 0;
        int sleeps = 0;

        bool running = PcaService.WaitForStableRunningState(
            queryState: states.Dequeue,
            timeoutMs: 1_000,
            pollIntervalMs: 100,
            sleep: ms => { sleeps++; elapsed += ms; },
            getElapsedMs: () => elapsed);

        Assert.False(running);
        Assert.Equal(1, sleeps);
        Assert.Empty(states);
    }

    [Fact]
    public void WaitForStableRunningState_ThrowsInvalidOperationExceptionOnTimeout()
    {
        long elapsed = 0;
        int sleeps = 0;

        var ex = Assert.Throws<InvalidOperationException>(() =>
            PcaService.WaitForStableRunningState(
                queryState: () => PcaService.SERVICE_START_PENDING,
                timeoutMs: 300,
                pollIntervalMs: 100,
                sleep: ms => { sleeps++; elapsed += ms; },
                getElapsedMs: () => elapsed));

        Assert.Contains(PcaService.ServiceName, ex.Message, StringComparison.Ordinal);
        Assert.Equal(3, sleeps);
    }

    [Fact]
    public void WaitForStableRunningState_PropagatesWin32ExceptionWhenScmUnavailable()
    {
        var ex = Assert.Throws<Win32Exception>(() =>
            PcaService.WaitForStableRunningState(
                queryState: () => throw new Win32Exception(1060),
                sleep: _ => { },
                getElapsedMs: () => 0));

        Assert.Equal(1060, ex.NativeErrorCode);
    }

    [Fact]
    public void WaitForStableRunningState_ThrowsOnUnexpectedScmState()
    {
        Assert.Throws<InvalidOperationException>(() =>
            PcaService.WaitForStableRunningState(
                queryState: () => 99u,
                sleep: _ => { },
                getElapsedMs: () => 0));
    }
}
