using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Writing.Finalization;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.Application.Features.Writing.Evaluation;

internal sealed class WritingEvaluation(IServiceScopeFactory scopes, WritingProcessingOptions options, TimeProvider clock)
    : IWritingEvaluation, IDisposable
{
    private readonly SemaphoreSlim _capacity = new(options.Concurrency, options.Concurrency);

    public async Task<WritingDeliveryOutcome> EvaluateAsync(Guid submissionId, CancellationToken ct)
    {
        await _capacity.WaitAsync(ct);
        try
        {
            var claim = await SendAsync<ClaimWriting, WritingProcessingClaim>(new(submissionId), ct);
            if (claim.IsFailure)
            {
                return await ResolveUnclaimedAsync(submissionId, claim.Error!.Code, ct);
            }

            var attempt = claim.Value;
            // The claim scope has committed and been disposed. The client scope has no database work.
            LanguageModelResult response;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var client = scope.ServiceProvider.GetRequiredService<ILanguageModelClient>();
                var request = WritingEvaluationPrompt.Create(attempt.Prompt.PromptText, attempt.EssayText);
                var stopAt = attempt.LeaseExpiresAt < attempt.Deadline ? attempt.LeaseExpiresAt : attempt.Deadline;
                var available = stopAt - clock.GetUtcNow() - WritingProcessingOptions.SettlementMargin;
                var budget = available < options.RequestTimeout ? available : options.RequestTimeout;
                ct.ThrowIfCancellationRequested();
                if (budget <= TimeSpan.Zero)
                {
                    return WritingDeliveryOutcome.Durable;
                }
                response = await client.GenerateAsync(request, budget, ct);
            }

            ct.ThrowIfCancellationRequested();
            if (response.Failure == LanguageModelFailure.Cancelled)
            {
                return WritingDeliveryOutcome.Deferred;
            }
            if (response.Failure == LanguageModelFailure.Terminal)
            {
                await SendAsync<FailWriting, bool>(new(submissionId, attempt.LeaseId), ct);
            }
            else if (response.Json is { } json &&
                WritingFeedbackValidator.TryValidate(submissionId, attempt.EssayText, json, out var feedback))
            {
                await SendAsync<CompleteWriting, bool>(new(submissionId, attempt.LeaseId, feedback), ct);
            }
            else
            {
                var retryAfter = response.Failure is LanguageModelFailure.RateLimited or LanguageModelFailure.Retryable
                    ? response.RetryAfter : null;
                await SendAsync<RetryWriting, bool>(new(submissionId, attempt.LeaseId, retryAfter), ct);
            }

            // A rejected settlement may mean another owner won. The committed claim is already recoverable.
            // An exception, including an uncertain commit, escapes for redelivery without retrying this lease.
            return WritingDeliveryOutcome.Durable;
        }
        finally
        {
            _capacity.Release();
        }
    }

    public async Task<bool> RecoverOrCheckAttemptAsync(Guid submissionId, CancellationToken ct)
    {
        var result = await SendAsync<RecoverWriting, bool>(new(submissionId), ct);
        return result.Error?.Code == WritingExecutionErrors.RecoveryAttemptAvailable;
    }

    private async Task<WritingDeliveryOutcome> ResolveUnclaimedAsync(Guid id, string code, CancellationToken ct)
    {
        if (code is Error.NotFoundCode or WritingExecutionErrors.AlreadyDurable)
        {
            return WritingDeliveryOutcome.Durable;
        }
        if (code == WritingExecutionErrors.QueueDeadlineElapsed)
        {
            var expiry = await SendAsync<ExpireWriting, bool>(new(id), ct);
            if (expiry.IsSuccess || expiry.Error?.Code == Error.NotFoundCode)
            {
                return WritingDeliveryOutcome.Durable;
            }
        }
        return WritingDeliveryOutcome.Deferred;
    }

    private async Task<Result<TResult>> SendAsync<TCommand, TResult>(TCommand command, CancellationToken ct)
        where TCommand : ICommand<TResult>
    {
        ct.ThrowIfCancellationRequested();
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync<TCommand, TResult>(command, ct);
    }

    public void Dispose() => _capacity.Dispose();
}
