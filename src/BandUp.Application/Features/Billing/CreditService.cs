using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Billing;
using BandUp.Domain.Common;
using BandUp.Application.Features.Billing.Admin;
using BandUp.Application.Features.Billing.Purchases;

namespace BandUp.Application.Features.Billing;

/// <summary>
/// Opens credit accounts and keeps the ledger paired with every balance change. The signup
/// path runs inside register's transaction: it adds rows and lets the transaction behavior
/// save and commit, so a failed register never leaves an orphaned account.
/// </summary>
public sealed class CreditService(
    ICreditAccountRepository accountRepository,
    ICreditLedgerRepository ledgerRepository,
    TimeProvider timeProvider) : ICreditService
{
    public const int SignupBonus = 3;

    public async Task<Result> OpenSignupAccountAsync(Guid userId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();

        // Open at zero, then record the signup bonus as a transaction so the entry exists
        // in the same atomic boundary as the balance (CRD-02).
        CreditAccount account = CreditAccount.Open(userId, 0, now);
        CreditLedgerEntry entry = account.RecordTransaction(
            SignupBonus,
            CreditDelta.Grant,
            CreditLedgerEntry.SignupBonusReason,
            now);

        await accountRepository.AddAsync(account, cancellationToken);
        await ledgerRepository.AddAsync(entry, cancellationToken);

        return Result.Success();
    }

    public async Task<int?> GetBalanceAsync(Guid userId, CancellationToken cancellationToken)
    {
        CreditAccount? account = await accountRepository.FindByUserIdAsync(userId, cancellationToken);

        return account?.Balance;
    }

    public async Task<Result> FulfillPurchaseAsync(PurchaseOrder order, CancellationToken cancellationToken)
    {
        if (order.PaymentStatus != PurchasePaymentStatus.Succeeded)
        {
            return Result.Failure(PurchaseErrors.PaymentUnverified());
        }
        CreditAccount? account = await accountRepository.FindByUserIdForUpdateAsync(order.UserId, cancellationToken);
        if (account is null) { return Result.Failure(PurchaseErrors.CreditAccountNotFound()); }

        DateTimeOffset now = PurchaseClock.Read(timeProvider);
        CreditLedgerEntry? previous = await ledgerRepository.FindPurchaseGrantAsync(order.Id, cancellationToken);
        if (previous is not null)
        {
            // Domain validates the exact owner, quantity, reason, reference and ledger link.
            // An existing grant is never added to the balance a second time, even after later spending.
            order.MarkFulfilled(previous, now);
            return Result.Success();
        }
        if (order.IsFulfilled)
        {
            throw new InvalidOperationException("A fulfilled purchase has no matching ledger entry.");
        }
        if ((long)account.Balance + order.Credits > int.MaxValue)
        {
            return Result.Failure(PurchaseErrors.CreditBalanceLimit());
        }

        CreditLedgerEntry entry = account.RecordTransaction(order.Credits, CreditDelta.Grant,
            CreditLedgerEntry.PurchaseGrantReason, now, order.Id);
        await ledgerRepository.AddAsync(entry, cancellationToken);
        order.MarkFulfilled(entry, now);
        return Result.Success();
    }

    public async Task<Result<CreditAdjustmentResult>> AdjustAsync(Guid userId, int delta, Guid actorId,
        Guid requestId, string? note, CancellationToken cancellationToken)
    {
        if (delta is 0 or int.MinValue || actorId == Guid.Empty || requestId == Guid.Empty)
        {
            return Result<CreditAdjustmentResult>.Failure(Error.Validation(
                new Dictionary<string, string[]> { ["delta"] = ["A supported non-zero delta and valid actor/request IDs are required."] }));
        }

        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        CreditAccount? account = await accountRepository.FindByUserIdForUpdateAsync(userId, cancellationToken);
        if (account is null)
        {
            return Result<CreditAdjustmentResult>.Failure(Error.Conflict("The user has no credit account."));
        }

        CreditLedgerEntry? previous = await ledgerRepository.FindAdminAdjustmentAsync(requestId, cancellationToken);
        if (previous is not null)
        {
            if (previous.UserId != userId || previous.CreatedByAdminId != actorId
                || previous.Delta != delta || previous.Note != note)
            {
                return Result<CreditAdjustmentResult>.Failure(Error.Conflict("The request ID was already used for a different adjustment."));
            }

            return Result<CreditAdjustmentResult>.Success(new(previous.Id, userId, previous.Delta,
                previous.Note, account.Balance, previous.CreatedAt, true));
        }

        CreditLedgerEntry entry;
        try
        {
            entry = account.RecordTransaction(Math.Abs(delta), delta > 0 ? CreditDelta.Grant : CreditDelta.Charge,
                CreditLedgerEntry.AdminAdjustReason, timeProvider.GetUtcNow(), requestId, actorId, note);
        }
        catch (DomainException exception)
        {
            return Result<CreditAdjustmentResult>.Failure(Error.Conflict(exception.Message) with
            {
                ValidationErrors = new Dictionary<string, string[]> { ["delta"] = [exception.Message] },
            });
        }

        await ledgerRepository.AddAsync(entry, cancellationToken);
        return Result<CreditAdjustmentResult>.Success(new(entry.Id, userId, entry.Delta,
            entry.Note, account.Balance, entry.CreatedAt, false));
    }
}
