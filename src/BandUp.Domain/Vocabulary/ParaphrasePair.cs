using BandUp.Domain.Common;
using BandUp.Domain.Exams;

namespace BandUp.Domain.Vocabulary;

public sealed class ParaphrasePair : Entity
{
    public const int MaxExerciseSentenceLength = 1000;
    public const int MaxExerciseExplanationLength = 4000;

    private ParaphrasePair()
    {
    }

    public Guid? QuestionId { get; private set; }
    public string SourceSentence { get; private set; } = null!;
    public string EquivalentSentence { get; private set; } = null!;
    public ParaphrasePairStatus Status { get; private set; } = ParaphrasePairStatus.Draft;
    public Guid CreatedBy { get; private set; }
    public Guid? LessonId { get; private set; }
    public string? DistractorOne { get; private set; }
    public string? DistractorTwo { get; private set; }
    public string? ExerciseExplanation { get; private set; }
    public Guid? TrainerApprovedBy { get; private set; }
    public DateTimeOffset? TrainerApprovedAt { get; private set; }
    public Guid? TrainerWithdrawnBy { get; private set; }
    public DateTimeOffset? TrainerWithdrawnAt { get; private set; }

    public bool HasExerciseContent =>
        DistractorOne is not null && DistractorTwo is not null && ExerciseExplanation is not null;

    public bool IsTrainerEligible => HasExerciseContent && Status == ParaphrasePairStatus.Approved
        && TrainerApprovedAt.HasValue && !TrainerWithdrawnAt.HasValue;

    public static ParaphrasePair CreateDraft(
        string sourceSentence,
        string equivalentSentence,
        Guid createdBy,
        Guid? questionId = null)
    {
        if (createdBy == Guid.Empty || questionId == Guid.Empty)
        {
            throw new DomainException("A paraphrase pair requires a creator and a valid question ID when linked.");
        }

        ParaphrasePair pair = new() { CreatedBy = createdBy, QuestionId = questionId };
        pair.Edit(sourceSentence, equivalentSentence);
        return pair;
    }

    public void Edit(string sourceSentence, string equivalentSentence)
    {
        if (HasExerciseContent)
        {
            throw new DomainException("Use the exercise draft editor for exercise content.");
        }

        if (string.IsNullOrWhiteSpace(sourceSentence) || string.IsNullOrWhiteSpace(equivalentSentence))
        {
            throw new DomainException("A paraphrase pair requires a source sentence and an equivalent sentence.");
        }

        if (SourceSentence == sourceSentence && EquivalentSentence == equivalentSentence)
        {
            return;
        }

        SourceSentence = sourceSentence;
        EquivalentSentence = equivalentSentence;
        Status = ParaphrasePairStatus.Draft;
    }

    public void Approve()
    {
        if (HasExerciseContent)
        {
            throw new DomainException("Exercise content requires Trainer approval.");
        }

        Status = ParaphrasePairStatus.Approved;
    }

    public static ParaphrasePair CreateExerciseDraft(
        Guid creator, string source, string equivalent, string distractorOne, string distractorTwo,
        string explanation, Guid? questionId, Guid? lessonId)
    {
        if (creator == Guid.Empty)
        {
            throw new DomainException("An exercise requires a creator.");
        }

        ParaphrasePair pair = new() { CreatedBy = creator };
        pair.EditExercise(source, equivalent, distractorOne, distractorTwo, explanation, questionId, lessonId);
        return pair;
    }

    public void EditExercise(
        string source, string equivalent, string distractorOne, string distractorTwo,
        string explanation, Guid? questionId, Guid? lessonId)
    {
        if (Status != ParaphrasePairStatus.Draft)
        {
            throw new DomainException("Only a draft exercise can be edited. Create a new draft for a replacement.");
        }

        if (questionId == Guid.Empty || lessonId == Guid.Empty)
        {
            throw new DomainException("Linked question and lesson IDs must be valid.");
        }

        if (!HasValidText(source, equivalent, distractorOne, distractorTwo, explanation))
        {
            throw new DomainException("An exercise requires a source, three options and an explanation within the text limits.");
        }

        if (!HasDistinctOptions(equivalent, distractorOne, distractorTwo))
        {
            throw new DomainException("The three exercise options must be distinct.");
        }

        SourceSentence = source.Trim();
        EquivalentSentence = equivalent.Trim();
        DistractorOne = distractorOne.Trim();
        DistractorTwo = distractorTwo.Trim();
        ExerciseExplanation = explanation.Trim();
        QuestionId = questionId;
        LessonId = lessonId;
    }

    public void ApproveExercise(Guid reviewer, DateTimeOffset reviewedAt)
    {
        if (reviewer == Guid.Empty || TrainerWithdrawnAt.HasValue ||
            !HasValidText(SourceSentence, EquivalentSentence, DistractorOne, DistractorTwo, ExerciseExplanation) ||
            !HasDistinctOptions(EquivalentSentence, DistractorOne, DistractorTwo))
        {
            throw new DomainException("Only complete exercises that have not been withdrawn can be approved.");
        }

        if (TrainerApprovedAt.HasValue)
        {
            return;
        }

        if (Status != ParaphrasePairStatus.Draft)
        {
            throw new DomainException("Trainer approval requires a draft exercise.");
        }

        Status = ParaphrasePairStatus.Approved;
        TrainerApprovedBy = reviewer;
        TrainerApprovedAt = reviewedAt.ToUniversalTime();
    }

    public void WithdrawExercise(Guid actor, DateTimeOffset withdrawnAt)
    {
        if (actor == Guid.Empty || !TrainerApprovedAt.HasValue)
        {
            throw new DomainException("Only a Trainer-approved exercise can be withdrawn.");
        }

        if (TrainerWithdrawnAt.HasValue)
        {
            return;
        }

        // Keep the approved pair available to Reading Review.
        TrainerWithdrawnBy = actor;
        TrainerWithdrawnAt = withdrawnAt.ToUniversalTime();
    }

    public static bool IsValidExerciseText(string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit && !value.Contains('\0');

    private static bool HasValidText(string? source, string? equivalent, string? first, string? second, string? explanation) =>
        IsValidExerciseText(source, MaxExerciseSentenceLength) &&
        IsValidExerciseText(equivalent, MaxExerciseSentenceLength) &&
        IsValidExerciseText(first, MaxExerciseSentenceLength) &&
        IsValidExerciseText(second, MaxExerciseSentenceLength) &&
        IsValidExerciseText(explanation, MaxExerciseExplanationLength);

    public static bool HasDistinctOptions(string? equivalent, string? distractorOne, string? distractorTwo)
    {
        string correct = AnswerMatcher.Normalize(equivalent);
        string first = AnswerMatcher.Normalize(distractorOne);
        string second = AnswerMatcher.Normalize(distractorTwo);
        return correct != first && correct != second && first != second;
    }
}
