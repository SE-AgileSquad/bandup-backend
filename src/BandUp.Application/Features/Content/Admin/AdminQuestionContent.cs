using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Common;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Content.Admin;

public interface IQuestionContentInput
{
    string Prompt { get; }
    int SortOrder { get; }
    string? CorrectAnswer { get; }
    string[]? AcceptedVariants { get; }
    string? Explanation { get; }
    string? EvidenceSentence { get; }
    string? MisleadingSentence { get; }
    string? UnspecifiedPart { get; }
    bool IsVerified { get; }
    Guid[]? VocabularyIds { get; }
    Guid? LessonId { get; }
    QuestionOption[]? Options { get; }
    Guid? CorrectOptionId { get; }
    AnswerWordLimit? WordLimit { get; }
    Guid? HeadingGroupId { get; }
    Guid? ParagraphId { get; }
}

internal static class AdminQuestionContent
{
    internal static Result<bool> Apply(Passage passage, Question question, IQuestionContentInput input,
        ICurrentUser actor, TimeProvider clock)
    {
        if (input.IsVerified && (!actor.IsAuthenticated || actor.UserId is null || actor.UserId == Guid.Empty))
        {
            return Result<bool>.Failure(Error.Unauthorized("An authenticated reviewer is required."));
        }

        bool isChoice = question.Type.UsesOptionId();
        bool isHeadings = question.Type == QuestionType.MatchingHeadings;
        if (isHeadings)
        {
            if (passage.HeadingLayout?.FindGroup(input.HeadingGroupId) is null)
            {
                return Invalid("headingGroupId", "Select a heading group on the passage.");
            }

            if (passage.HeadingLayout.FindParagraph(input.ParagraphId) is null
                || passage.Questions.Any(other => other.Id != question.Id && other.Settings?.ParagraphId == input.ParagraphId))
            {
                return Invalid("paragraphId", "Select an existing paragraph without another matching slot.");
            }
        }
        else if (input.HeadingGroupId.HasValue || input.ParagraphId.HasValue)
        {
            return Invalid(input.HeadingGroupId.HasValue ? "headingGroupId" : "paragraphId",
                "Only Matching Headings uses group and paragraph references.");
        }

        if (input.AcceptedVariants is { Length: > 0 }
            && (string.IsNullOrWhiteSpace(input.CorrectAnswer) || question.Type is not (QuestionType.SentenceCompletion or QuestionType.ShortAnswer)))
        {
            return Invalid("acceptedVariants", "Variants require a Sentence Completion or Short Answer key.");
        }

        if (isChoice && input.CorrectAnswer is not null)
        {
            return Invalid("correctAnswer", "Supply correctOptionId for choice-based questions.");
        }

        if (input.CorrectOptionId.HasValue && !isChoice)
        {
            return Invalid("correctOptionId", "Only choice-based questions use an option ID.");
        }

        if (input.Options is not null && question.Type != QuestionType.SingleChoice)
        {
            return Invalid("options", "Only Single Choice uses options.");
        }

        if (input.WordLimit is not null && question.Type is not (QuestionType.SentenceCompletion or QuestionType.ShortAnswer))
        {
            return Invalid("wordLimit", "Only Sentence Completion and Short Answer use word limits.");
        }

        try
        {
            question.SetSettings(input.Options, input.WordLimit, input.HeadingGroupId, input.ParagraphId);
        }
        catch (DomainException exception)
        {
            return Invalid(isChoice ? "options" : "wordLimit", exception.Message);
        }

        string? correctAnswer = isChoice ? input.CorrectOptionId?.ToString("D") : input.CorrectAnswer;
        try
        {
            if (string.IsNullOrWhiteSpace(correctAnswer))
            {
                question.ClearAnswerKey();
            }
            else
            {
                question.SetAnswerKey(correctAnswer, input.AcceptedVariants, passage.HeadingLayout);
            }
        }
        catch (DomainException exception)
        {
            return Invalid(isChoice ? "correctOptionId" : "correctAnswer", exception.Message);
        }

        question.EditDraft(input.Prompt, input.SortOrder);
        question.SetExplanation(input.Explanation, input.EvidenceSentence, input.MisleadingSentence, input.UnspecifiedPart);
        if (!input.IsVerified)
        {
            question.ClearAnswerKeyVerification();
            return Result<bool>.Success(true);
        }

        List<PublicationIssue> issues = [.. question.GetPublicationIssues(false, passage.Body, passage.HeadingLayout)];
        if (isHeadings && question.AnswerKey is { } key && passage.Questions.Any(other =>
            other.Id != question.Id && other.Settings?.HeadingGroupId == input.HeadingGroupId
            && other.AnswerKey?.CorrectAnswer == key.CorrectAnswer))
        {
            issues.Add(new("correctOptionId", "A correct heading can only be used once in its group.", question.Id));
        }

        PassagePublicationReadiness readiness = PassagePublicationReadiness.FromIssues(issues);
        if (!readiness.IsReady)
        {
            return Result<bool>.Failure(Error.Conflict("Complete the answer and explanation before verifying the question.")
                with { ValidationErrors = readiness.Errors });
        }

        if (question.AnswerKey is not { IsVerified: true })
        {
            question.VerifyAnswerKey(actor.UserId!.Value, clock.GetUtcNow(), passage.Body, passage.HeadingLayout);
        }
        return Result<bool>.Success(true);
    }

    private static Result<bool> Invalid(string field, string message) =>
        Result<bool>.Failure(Error.Validation(new Dictionary<string, string[]> { [field] = [message] }));
}
