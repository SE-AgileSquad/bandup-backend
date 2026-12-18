using BandUp.Application.Features.Search;
using BandUp.Infrastructure.AI.Retrieval;

namespace BandUp.UnitTests.Features.Search;

public sealed class InferenceAdmissionTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task QueueIsBoundedAndCancelledWorkRetainsItsPermitUntilItExits()
    {
        using var gate = new InferenceAdmission(concurrency: 1, maxPending: 2, () => { });
        using var releaseActive = new ManualResetEventSlim();
        using var caller = new CancellationTokenSource();
        using var queuedCaller = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> active = gate.RunAsync(token =>
        {
            entered.SetResult();
            Assert.True(releaseActive.Wait(TestTimeout));
            token.ThrowIfCancellationRequested();
            return 0;
        }, caller.Token);
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            Task<int> cancelled = gate.RunAsync<int>(_ => throw new InvalidOperationException("Canceled request ran."),
                queuedCaller.Token);
            Task<int> queued = gate.RunAsync(_ => 42, default);
            await Assert.ThrowsAsync<InferenceCapacityExceededException>(() => gate.RunAsync(_ => -1, default));
            caller.Cancel();
            Assert.False(queued.IsCompleted);
            Assert.False(active.IsCompleted);
            await Assert.ThrowsAsync<InferenceCapacityExceededException>(() => gate.RunAsync(_ => -1, default));
            queuedCaller.Cancel();
            var waitingError = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(TestTimeout));
            Assert.Equal(queuedCaller.Token, waitingError.CancellationToken);

            Task<int> replacement = gate.RunAsync(_ => 43, default);
            Assert.False(replacement.IsCompleted);
            releaseActive.Set();
            var activeError = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active.WaitAsync(TestTimeout));
            Assert.Equal(caller.Token, activeError.CancellationToken);
            Assert.Equal(42, await queued.WaitAsync(TestTimeout));
            Assert.Equal(43, await replacement.WaitAsync(TestTimeout));
        }
        finally
        {
            releaseActive.Set();
        }
    }

    [Fact]
    public async Task DisposalCancelsActiveAndQueuedWorkBeforeReleasingResources()
    {
        int releases = 0;
        using var gate = new InferenceAdmission(1, 1, () => Interlocked.Increment(ref releases));
        using var releaseActive = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminationRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> active = gate.RunAsync(token =>
        {
            using var registration = token.Register(() => terminationRequested.TrySetResult());
            entered.SetResult();
            Assert.True(releaseActive.Wait(TestTimeout));
            Assert.Equal(0, Volatile.Read(ref releases));
            token.ThrowIfCancellationRequested();
            return 0;
        }, default);
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            Task<int> queued = gate.RunAsync<int>(_ => throw new InvalidOperationException("Queued request ran."), default);
            Task stopping = Task.Run(gate.Dispose);
            await terminationRequested.Task.WaitAsync(TestTimeout);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(TestTimeout));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => gate.RunAsync(_ => 1, default));
            gate.Dispose();
            Assert.False(stopping.IsCompleted);
            Assert.Equal(0, releases);
            releaseActive.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active.WaitAsync(TestTimeout));
            await stopping.WaitAsync(TestTimeout);
            gate.Dispose();
            Assert.Equal(1, releases);
        }
        finally
        {
            releaseActive.Set();
        }
    }
}
