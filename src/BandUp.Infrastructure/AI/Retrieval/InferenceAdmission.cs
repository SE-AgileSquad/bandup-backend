using BandUp.Application.Features.Search;

namespace BandUp.Infrastructure.AI.Retrieval;

/// <summary>Bounds queued work and keeps the model's resources alive until admitted calls have exited.</summary>
internal sealed class InferenceAdmission(int concurrency, int maxPending, Action releaseResources) : IDisposable
{
    private readonly object lifetime = new();
    private readonly SemaphoreSlim permits = new(concurrency, concurrency);
    private readonly CancellationTokenSource stopping = new();
    private readonly int capacity = concurrency + maxPending;
    private int activeCalls;
    private bool disposing;

    internal async Task<T> RunAsync<T>(Func<CancellationToken, T> operation, CancellationToken callerToken)
    {
        lock (lifetime)
        {
            callerToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposing, this);
            if (activeCalls == capacity)
            {
                throw new InferenceCapacityExceededException();
            }

            activeCalls++;
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, stopping.Token);
            await permits.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                // Native execution is synchronous and the permit belongs to it until it exits.
                return await Task.Run(() => operation(linked.Token), linked.Token).ConfigureAwait(false);
            }
            finally
            {
                permits.Release();
            }
        }
        catch (OperationCanceledException exception) when (stopping.IsCancellationRequested)
        {
            throw new OperationCanceledException("Local inference is shutting down.", exception, stopping.Token);
        }
        catch (OperationCanceledException exception) when (callerToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Local inference was canceled.", exception, callerToken);
        }
        finally
        {
            lock (lifetime)
            {
                if (--activeCalls == 0)
                {
                    Monitor.PulseAll(lifetime);
                }
            }
        }
    }

    public void Dispose()
    {
        lock (lifetime)
        {
            if (disposing)
            {
                return;
            }

            disposing = true;
        }

        try
        {
            // Cancellation can invoke native termination and resume waiting callers.
            stopping.Cancel();
        }
        finally
        {
            lock (lifetime)
            {
                while (activeCalls != 0)
                {
                    Monitor.Wait(lifetime);
                }
            }

            permits.Dispose();
            stopping.Dispose();
            releaseResources();
        }
    }
}
