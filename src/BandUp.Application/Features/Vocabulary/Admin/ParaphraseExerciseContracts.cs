using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;

namespace BandUp.Application.Features.Vocabulary.Admin;

public sealed record ParaphraseExerciseInput(
    string SourceSentence, string EquivalentSentence, string DistractorOne, string DistractorTwo,
    string ExerciseExplanation, Guid? QuestionId = null, Guid? LessonId = null);

public sealed record ParaphraseExerciseDetails(
    Guid Id, string SourceSentence, string EquivalentSentence, string? DistractorOne, string? DistractorTwo,
    string? ExerciseExplanation, Guid? QuestionId, Guid? LessonId, ParaphrasePairStatus Status, Guid CreatedBy,
    Guid? TrainerApprovedBy, DateTimeOffset? TrainerApprovedAt,
    Guid? TrainerWithdrawnBy, DateTimeOffset? TrainerWithdrawnAt, bool IsTrainerEligible);

public sealed record ParaphraseExerciseLinks(bool? QuestionPublished, bool? LessonPublished);

public interface IAdminParaphraseExerciseStore
{
    Task<PagedResult<ParaphraseExerciseDetails>> ListAsync(
        PageRequest page, ParaphrasePairStatus? status, CancellationToken cancellationToken);
    Task<ParaphraseExerciseDetails?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<ParaphrasePair?> LoadForUpdateAsync(Guid id, CancellationToken cancellationToken);
    Task<ParaphraseExerciseLinks> LockLinksAsync(Guid? questionId, Guid? lessonId, CancellationToken cancellationToken);
    void Add(ParaphrasePair pair);
}
