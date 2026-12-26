using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Listening;
using FluentValidation;
namespace BandUp.Application.Features.Listening.Admin;

public sealed record CreateListeningRecordingCommand(ListeningDetailsInput Details) : ICommand<Guid>;
public sealed record EditListeningRecordingCommand(Guid VersionId, ListeningDetailsInput Details) : ICommand<bool>;
public enum ListeningRecordingAction { Delete, Publish, Archive, Revise, ConfirmReview, RevokeReview, DeleteAudio }
public sealed record ChangeListeningRecordingCommand(Guid VersionId, ListeningRecordingAction Action) : ICommand<Guid>;
public sealed record UpsertListeningQuestionCommand(Guid VersionId, Guid? AnswerSlotId, ListeningQuestionInput Question) : ICommand<Guid>;
public sealed record DeleteListeningQuestionCommand(Guid VersionId, Guid AnswerSlotId) : ICommand<bool>;
public sealed record VerifyListeningQuestionCommand(Guid VersionId, Guid AnswerSlotId, bool Verified) : ICommand<bool>;
public sealed record SetListeningTranscriptCommand(Guid VersionId, IReadOnlyList<ListeningTranscriptInput> Segments) : ICommand<bool>;
public sealed record GetAdminListeningQuery(Guid VersionId) : IQuery<AdminListeningDetails>;
public sealed record ListAdminListeningQuery(int Page = 1, int PageSize = 20, string? Search = null, string? Status = null, int? Part = null) : IQuery<PagedResult<AdminListeningSummary>>;

public sealed class CreateListeningRecordingValidator : AbstractValidator<CreateListeningRecordingCommand>
{
    public CreateListeningRecordingValidator() => RuleFor(c => c.Details).NotNull().SetValidator(new ListeningDetailsValidator());
}
public sealed class EditListeningRecordingValidator : AbstractValidator<EditListeningRecordingCommand>
{
    public EditListeningRecordingValidator() { RuleFor(c => c.VersionId).NotEmpty(); RuleFor(c => c.Details).NotNull().SetValidator(new ListeningDetailsValidator()); }
}
public sealed class ListeningDetailsValidator : AbstractValidator<ListeningDetailsInput>
{
    public ListeningDetailsValidator()
    {
        RuleFor(c => c.Title).NotEmpty().MaximumLength(200); RuleFor(c => c.Part).InclusiveBetween(1, 4);
        RuleFor(c => c.SourceNote).NotNull().MaximumLength(2000); RuleFor(c => c.Context).MaximumLength(10000);
        RuleFor(c => c.UsageBasis).MaximumLength(2000); RuleFor(c => c.CoverImageId).Must(id => id != Guid.Empty);
    }
}
public sealed class ListAdminListeningValidator : AbstractValidator<ListAdminListeningQuery>
{
    public ListAdminListeningValidator()
    {
        RuleFor(c => c.Status).Must(s => s is null or "Draft" or "Published" or "Archived");
        RuleFor(c => c.Part).Must(p => p is null or >= 1 and <= 4); RuleFor(c => c.Search).MaximumLength(200);
    }
}

public sealed class ListeningAdminHandler(IAdminListeningStore store, ICurrentUser actor, TimeProvider clock, IUnitOfWork work)
    : ICommandHandler<CreateListeningRecordingCommand, Guid>, ICommandHandler<EditListeningRecordingCommand, bool>,
      ICommandHandler<ChangeListeningRecordingCommand, Guid>, ICommandHandler<UpsertListeningQuestionCommand, Guid>,
      ICommandHandler<DeleteListeningQuestionCommand, bool>, ICommandHandler<VerifyListeningQuestionCommand, bool>,
      ICommandHandler<SetListeningTranscriptCommand, bool>, IQueryHandler<GetAdminListeningQuery, AdminListeningDetails>,
      IQueryHandler<ListAdminListeningQuery, PagedResult<AdminListeningSummary>>
{
    public async Task<Result<Guid>> HandleAsync(CreateListeningRecordingCommand c, CancellationToken ct)
    {
        if (actor.UserId is not { } userId || !actor.IsAuthenticated)
        {
            return Result<Guid>.Failure(Error.Unauthorized("Sign in as an administrator."));
        }

        if (!await CoverValid(c.Details, ct))
        {
            return Result<Guid>.Failure(Invalid("coverImageId", "The cover image does not exist."));
        }

        var row = ListeningRecording.Create(userId, clock.GetUtcNow()); Apply(row, c.Details); store.Add(row);
        return Result<Guid>.Success(row.Id);
    }
    public async Task<Result<bool>> HandleAsync(EditListeningRecordingCommand c, CancellationToken ct)
    {
        var row = await store.LockAsync(c.VersionId, ct);
        if (row is null)
        {
            return Result<bool>.Failure(Missing());
        }

        if (row.Status != "Draft")
        {
            return Result<bool>.Failure(ReadOnly());
        }

        if (!await CoverValid(c.Details, ct))
        {
            return Result<bool>.Failure(Invalid("coverImageId", "The cover image does not exist."));
        }

        Apply(row, c.Details); return Result<bool>.Success(true);
    }
    public async Task<Result<Guid>> HandleAsync(ChangeListeningRecordingCommand c, CancellationToken ct)
    {
        var row = await store.LockAsync(c.VersionId, ct);
        if (row is null)
        {
            return Result<Guid>.Failure(Missing());
        }

        var now = clock.GetUtcNow();
        if (c.Action == ListeningRecordingAction.Archive)
        {
            if (row.Status == "Archived")
            {
                return Result<Guid>.Success(row.Id);
            }

            if (row.Status != "Published")
            {
                return Result<Guid>.Failure(Error.Conflict("Only a Published recording can be archived."));
            }

            row.Archive(now); return Result<Guid>.Success(row.Id);
        }
        if (c.Action == ListeningRecordingAction.Revise)
        {
            if (row.Status == "Draft")
            {
                return Result<Guid>.Failure(Error.Conflict("Create a revision from a Published or Archived version."));
            }

            var versions = await store.VersionsForUpdateAsync(row.RecordingId, ct);
            var existing = versions.FirstOrDefault(v => v.Status == "Draft");
            if (existing is not null)
            {
                return Result<Guid>.Success(existing.Id);
            }

            var draft = ListeningRecording.Create(actor.UserId!.Value, now, row.RecordingId, versions.Max(v => v.Version) + 1);
            draft.Edit(row.Title, row.Part, row.Context, row.SourceNote, row.UsageBasis, row.CoverImageId, now);
            draft.SetAudio(row.AudioAssetId, now);
            foreach (var segment in row.Transcript)
            {
                draft.Transcript.Add(ListeningContentSegment.Create(draft.Id, null, segment.Order, segment.Text, segment.StartMs, segment.EndMs));
            }

            foreach (var old in row.Questions)
            {
                var q = ListeningContentQuestion.Create(draft.Id);
                var definition = ListeningContentProjection.Question(old) with { AnswerSlotId = q.Id, IsVerified = false };
                q.Edit(old.Number, JsonSerializer.Serialize(definition)); draft.Questions.Add(q);
            }
            store.Add(draft); return Result<Guid>.Success(draft.Id);
        }
        if (row.Status != "Draft")
        {
            return Result<Guid>.Failure(ReadOnly());
        }

        switch (c.Action)
        {
            case ListeningRecordingAction.Delete: store.Remove(row); break;
            case ListeningRecordingAction.DeleteAudio: row.SetAudio(null, now); break;
            case ListeningRecordingAction.ConfirmReview: row.ConfirmReview(true); break;
            case ListeningRecordingAction.RevokeReview: row.ConfirmReview(false); break;
            case ListeningRecordingAction.Publish:
                var audio = row.AudioAssetId is { } id ? await store.AudioAsync(id, ct) : null;
                var readiness = ListeningPublication.Check(row, audio);
                if (!readiness.CanPublish)
                {
                    return Result<Guid>.Failure(Issues(readiness.Issues));
                }
                // Persist archival before the new Published row reaches the filtered unique index.
                foreach (var previous in await store.VersionsForUpdateAsync(row.RecordingId, ct))
                {
                    if (previous.Status == "Published")
                    {
                        previous.Archive(now);
                    }
                }

                await work.SaveChangesAsync(ct);
                row.Publish(now); break;
            default: return Result<Guid>.Failure(Invalid("action", "Unsupported action."));
        }
        return Result<Guid>.Success(row.Id);
    }
    public async Task<Result<Guid>> HandleAsync(UpsertListeningQuestionCommand c, CancellationToken ct)
    {
        var row = await store.LockAsync(c.VersionId, ct);
        if (row is null)
        {
            return Result<Guid>.Failure(Missing());
        }

        if (row.Status != "Draft")
        {
            return Result<Guid>.Failure(ReadOnly());
        }

        var input = c.Question;
        if (input is null || input.Number is < 1 or > 10 || !Enum.IsDefined(input.Type) || input.Prompt is null || input.Explanation is null
            || input.Prompt.Length > 10000 || input.Explanation.Length > 10000 || input.Options?.Count > 4 || input.AcceptedAnswers?.Count > 50
            || input.Options?.Any(o => o is null || o.Text is null || o.Text.Length > 2000) == true || input.AcceptedAnswers?.Any(a => a is null || a.Length > ListeningAttempt.MaxAnswerLength) == true)
        {
            return Result<Guid>.Failure(Invalid("question", "Invalid question shape or field length."));
        }

        var question = c.AnswerSlotId is { } slot ? row.Questions.SingleOrDefault(q => q.Id == slot) : ListeningContentQuestion.Create(row.Id);
        if (question is null)
        {
            return Result<Guid>.Failure(Error.NotFound("Question not found in this version."));
        }

        if (row.Questions.Any(q => q.Id != question.Id && q.Number == input.Number))
        {
            return Result<Guid>.Failure(Invalid("number", "A question already uses this number."));
        }

        var options = (input.Options ?? []).Select(o => o.Id == Guid.Empty ? o with { Id = Guid.CreateVersion7() } : o).ToArray();
        var definition = new ListeningQuestionDefinition(question.Id, input.Number, input.Type, input.Prompt.Trim(), options,
            input.CorrectOptionId, input.WordLimit, input.AcceptedAnswers ?? [], input.Explanation.Trim(), input.Evidence ?? new(0, 0), false);
        question.Edit(input.Number, JsonSerializer.Serialize(definition));
        if (c.AnswerSlotId is null)
        {
            row.Questions.Add(question);
        }

        row.Touch(clock.GetUtcNow()); return Result<Guid>.Success(question.Id);
    }
    public async Task<Result<bool>> HandleAsync(DeleteListeningQuestionCommand c, CancellationToken ct)
    {
        var row = await store.LockAsync(c.VersionId, ct);
        if (row is null)
        {
            return Result<bool>.Failure(Missing());
        }

        if (row.Status != "Draft")
        {
            return Result<bool>.Failure(ReadOnly());
        }

        var q = row.Questions.SingleOrDefault(q => q.Id == c.AnswerSlotId);
        if (q is null)
        {
            return Result<bool>.Failure(Error.NotFound("Question not found."));
        }

        row.Questions.Remove(q); store.RemoveQuestion(q); row.Touch(clock.GetUtcNow()); return Result<bool>.Success(true);
    }
    public async Task<Result<bool>> HandleAsync(VerifyListeningQuestionCommand c, CancellationToken ct)
    {
        var row = await store.LockAsync(c.VersionId, ct);
        if (row is null)
        {
            return Result<bool>.Failure(Missing());
        }

        if (row.Status != "Draft")
        {
            return Result<bool>.Failure(ReadOnly());
        }

        var question = row.Questions.SingleOrDefault(q => q.Id == c.AnswerSlotId);
        if (question is null)
        {
            return Result<bool>.Failure(Error.NotFound("Question not found."));
        }

        if (c.Verified)
        {
            var audio = row.AudioAssetId is { } id ? await store.AudioAsync(id, ct) : null;
            var issues = ListeningPublication.QuestionIssues(ListeningContentProjection.Question(question), row.Transcript.Select(ListeningContentProjection.Segment).ToArray(), audio?.Status == "Ready" ? audio.DurationMs : 0);
            if (issues.Count > 0)
            {
                return Result<bool>.Failure(Issues(issues));
            }
        }
        row.Touch(clock.GetUtcNow()); question.Verify(c.Verified); return Result<bool>.Success(true);
    }
    public async Task<Result<bool>> HandleAsync(SetListeningTranscriptCommand c, CancellationToken ct)
    {
        var row = await store.LockAsync(c.VersionId, ct);
        if (row is null)
        {
            return Result<bool>.Failure(Missing());
        }

        if (row.Status != "Draft")
        {
            return Result<bool>.Failure(ReadOnly());
        }

        if (c.Segments is null || c.Segments.Count > 1000 || c.Segments.Any(s => s is null || s.Id == Guid.Empty || s.Order < 1 || string.IsNullOrWhiteSpace(s.Text) || s.Text.Length > 10000 || s.StartMs < 0 || s.EndMs <= s.StartMs || s.EndMs > ListeningAttempt.MaxAudioDurationMs)
            || c.Segments.Select(s => s.Order).Distinct().Count() != c.Segments.Count || c.Segments.Where(s => s.Id != null).Select(s => s.Id).Distinct().Count() != c.Segments.Count(s => s.Id != null))
        {
            return Result<bool>.Failure(Invalid("segments", "Use unique IDs and positive orders, text and valid millisecond intervals."));
        }

        if (c.Segments.Any(s => s.Id is { } id && row.Transcript.All(old => old.Id != id)))
        {
            return Result<bool>.Failure(Invalid("segments", "Existing segment IDs must belong to this version; omit IDs for new segments."));
        }

        var ordered = c.Segments.OrderBy(s => s.Order).ToArray();
        if (ordered.Zip(ordered.Skip(1)).Any(pair => pair.First.EndMs > pair.Second.StartMs))
        {
            return Result<bool>.Failure(Invalid("segments", "Transcript segments must be ordered in time and cannot overlap."));
        }

        store.ReplaceTranscript(row, ordered.Select(s => ListeningContentSegment.Create(row.Id, s.Id, s.Order, s.Text.Trim(), s.StartMs, s.EndMs)).ToArray());
        row.InvalidateQuestions(clock.GetUtcNow()); return Result<bool>.Success(true);
    }
    public async Task<Result<AdminListeningDetails>> HandleAsync(GetAdminListeningQuery q, CancellationToken ct)
    {
        var row = await store.GetAsync(q.VersionId, ct);
        if (row is null)
        {
            return Result<AdminListeningDetails>.Failure(Missing());
        }

        var audio = row.AudioAssetId is { } id ? await store.AudioAsync(id, ct) : null;
        return Result<AdminListeningDetails>.Success(new(row.RecordingId, row.Id, row.Version, row.Title, row.Part, row.Context, row.SourceNote, row.UsageBasis, row.CoverImageId,
            row.Status, row.CreatedAt, row.UpdatedAt, row.PublishedAt, row.FinalReviewConfirmed, audio is null ? null : ListeningContentProjection.Audio(audio),
            row.Transcript.OrderBy(s => s.Order).Select(ListeningContentProjection.Segment).ToArray(), row.Questions.OrderBy(q => q.Number).Select(ListeningContentProjection.Question).ToArray(), ListeningPublication.Check(row, audio)));
    }
    public async Task<Result<PagedResult<AdminListeningSummary>>> HandleAsync(ListAdminListeningQuery q, CancellationToken ct) =>
        Result<PagedResult<AdminListeningSummary>>.Success(await store.ListAsync(new(q.Page, q.PageSize), q.Search, q.Status, q.Part, ct));
    private void Apply(ListeningRecording row, ListeningDetailsInput d) => row.Edit(d.Title, d.Part, d.Context, d.SourceNote, d.UsageBasis, d.CoverImageId, clock.GetUtcNow());
    private Task<bool> CoverValid(ListeningDetailsInput d, CancellationToken ct) => d.CoverImageId is { } id ? store.CoverExistsAsync(id, ct) : Task.FromResult(true);
    internal static Error Invalid(string field, string message) => Error.Validation(new Dictionary<string, string[]> { [field] = [message] });
    internal static Error Issues(IReadOnlyList<ListeningReadinessIssue> issues) => Error.Validation(issues.GroupBy(i => i.Field).ToDictionary(g => g.Key, g => g.Select(i => i.Message).ToArray()));
    private static Error Missing() => Error.NotFound("Listening recording version not found.");
    private static Error ReadOnly() => Error.Conflict("Published and Archived versions are immutable. Create a new draft revision.");
}
