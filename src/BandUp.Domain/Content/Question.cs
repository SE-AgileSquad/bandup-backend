using System.Text.RegularExpressions;
using BandUp.Domain.Common;
using BandUp.Domain.Exams;

namespace BandUp.Domain.Content;

public sealed class Question : Entity
{
    private readonly List<QuestionVocabulary> _vocabularyLinks = [];
    public IReadOnlyCollection<QuestionVocabulary> VocabularyLinks => _vocabularyLinks.AsReadOnly();

    private Question()
    {
    }

    internal Question(Guid passageId, QuestionType type, string prompt, int sortOrder)
    {
        if (!Enum.IsDefined(type))
        {
            throw new DomainException("The question type is invalid.");
        }

        PassageId = passageId;
        Type = type;
        EditDraft(prompt, sortOrder);
    }

    public Guid? LessonId { get; private set; }
    public void SetLesson(Guid? lessonId)
    {
        EnsureDraft();
        if (lessonId == Guid.Empty)
        {
            throw new DomainException("A lesson ID cannot be empty.");
        }
        if (LessonId != lessonId)
        {
            LessonId = lessonId;
            InvalidateAnswerKeyVerification();
        }
    }

    public Guid PassageId { get; private set; }
    public QuestionType Type { get; private set; }
    public string Prompt { get; private set; } = null!;
    public int SortOrder { get; private set; }
    public string? Explanation { get; private set; }
    public string? EvidenceSentence { get; private set; }
    public string? MisleadingSentence { get; private set; }
    public string? UnspecifiedPart { get; private set; }
    public QuestionStatus Status { get; private set; } = QuestionStatus.Draft;
    public AnswerKey? AnswerKey { get; private set; }
    public ReadingQuestionSettings? Settings { get; private set; }

    public void SetSettings(IReadOnlyList<QuestionOption>? options, AnswerWordLimit? wordLimit,
        Guid? headingGroupId = null, Guid? paragraphId = null)
    {
        EnsureDraft();

        if (options is not null && (Type != QuestionType.SingleChoice || options.Count > 4
            || options.Any(option => option is null || option.Id == Guid.Empty || string.IsNullOrWhiteSpace(option.Text)
                || option.Text.Contains('\0'))
            || options.Select(option => option.Id).Distinct().Count() != options.Count
            || options.Select(option => AnswerMatcher.Normalize(option.Text)).Distinct().Count() != options.Count))
        {
            throw new DomainException("Supply up to four nonblank, distinct options with unique IDs for Single Choice.");
        }

        if (wordLimit is not null && (Type is not (QuestionType.SentenceCompletion or QuestionType.ShortAnswer)
            || !wordLimit.IsValid()))
        {
            throw new DomainException("Specify 0–3 words and 0–1 numbers with at least one positive limit.");
        }

        if (Type == QuestionType.SentenceCompletion && Settings?.WordLimit is not null && wordLimit is null)
        {
            throw new DomainException("Include the existing word limit when editing this question.");
        }

        if (Type == QuestionType.MatchingHeadings
            ? headingGroupId is null || headingGroupId == Guid.Empty || paragraphId is null || paragraphId == Guid.Empty
            : headingGroupId.HasValue || paragraphId.HasValue)
        {
            throw new DomainException("Matching Headings requires a heading group and target paragraph.");
        }

        if (Settings?.WordLimit == wordLimit && (Settings?.Options ?? []).SequenceEqual(options ?? [])
            && Settings?.HeadingGroupId == headingGroupId && Settings?.ParagraphId == paragraphId)
        {
            return;
        }

        Settings = options is null && wordLimit is null && headingGroupId is null
            ? null : new(options, wordLimit, headingGroupId, paragraphId);
        InvalidateAnswerKeyVerification();
    }

    public void SetVocabulary(IEnumerable<Guid> vocabularyIds)
    {
        EnsureDraft();
        HashSet<Guid> requested = vocabularyIds.ToHashSet();
        if (requested.Contains(Guid.Empty))
        {
            throw new DomainException("Vocabulary IDs must be valid.");
        }
        if (requested.SetEquals(_vocabularyLinks.Select(link => link.VocabularyId)))
        {
            return;
        }
        _vocabularyLinks.RemoveAll(link => !requested.Contains(link.VocabularyId));
        HashSet<Guid> retained = _vocabularyLinks.Select(link => link.VocabularyId).ToHashSet();
        foreach (Guid id in requested.Except(retained))
        {
            _vocabularyLinks.Add(new QuestionVocabulary(Id, id));
        }
        InvalidateAnswerKeyVerification();
    }

    public void EditDraft(string prompt, int sortOrder)
    {
        EnsureDraft();

        if (string.IsNullOrWhiteSpace(prompt))
        {
            throw new DomainException("A question requires a prompt.");
        }

        if (!string.Equals(Prompt, prompt, StringComparison.Ordinal))
        {
            InvalidateAnswerKeyVerification();
        }

        Prompt = prompt;
        SortOrder = sortOrder;
    }

    public void SetExplanation(
        string? explanation,
        string? evidenceSentence = null,
        string? misleadingSentence = null,
        string? unspecifiedPart = null)
    {
        EnsureDraft();

        explanation = NormalizeOptional(explanation);
        evidenceSentence = NormalizeOptional(evidenceSentence);
        misleadingSentence = NormalizeOptional(misleadingSentence);
        unspecifiedPart = NormalizeOptional(unspecifiedPart);

        if (Explanation == explanation && EvidenceSentence == evidenceSentence
            && MisleadingSentence == misleadingSentence && UnspecifiedPart == unspecifiedPart)
        {
            return;
        }

        Explanation = explanation;
        EvidenceSentence = evidenceSentence;
        MisleadingSentence = misleadingSentence;
        UnspecifiedPart = unspecifiedPart;
        InvalidateAnswerKeyVerification();
    }

    public void SetAnswerKey(string correctAnswer, IEnumerable<string>? acceptedVariants = null, HeadingLayout? headingLayout = null)
    {
        EnsureDraft();

        if (Type.UsesOptionId() && QuestionOption.Find(GetOptions(headingLayout), correctAnswer) is null)
        {
            throw new DomainException("The correct option must belong to this question or its heading group.");
        }

        if (AnswerKey is null)
        {
            AnswerKey = new AnswerKey(Id, Type, correctAnswer, acceptedVariants);
            return;
        }

        AnswerKey.SetAnswer(Type, correctAnswer, acceptedVariants);
    }

    public void VerifyAnswerKey(Guid verifiedBy, DateTimeOffset verifiedAt, string? passageBody = null,
        HeadingLayout? headingLayout = null)
    {
        EnsureDraft();

        PublicationIssue? issue = GetPublicationIssues(requireVerification: false, passageBody, headingLayout).FirstOrDefault();
        if (issue is not null)
        {
            throw new DomainException(issue.Message);
        }

        AnswerKey!.Verify(verifiedBy, verifiedAt);
    }

    public void ClearAnswerKey()
    {
        EnsureDraft();
        AnswerKey = null;
    }

    public void ClearAnswerKeyVerification()
    {
        EnsureDraft();
        InvalidateAnswerKeyVerification();
    }

    public IReadOnlyList<PublicationIssue> GetPublicationIssues(bool requireVerification = true, string? passageBody = null,
        HeadingLayout? headingLayout = null)
    {
        List<PublicationIssue> issues = [];
        if (Status != QuestionStatus.Draft)
        {
            issues.Add(new("status", "Only a draft question can be published or verified.", Id));
        }

        if (AnswerKey is null)
        {
            issues.Add(Type.UsesOptionId()
                ? new("correctOptionId", "A correct option is required.", Id)
                : new("answerKey.correctAnswer", "An answer key is required.", Id));
        }

        if (string.IsNullOrWhiteSpace(Explanation))
        {
            issues.Add(new("explanation", "An explanation is required.", Id));
        }

        if (AnswerKey is not null)
        {
            if (AnswerKey.IsNotGiven(Type))
            {
                if (UnspecifiedPart is null)
                {
                    issues.Add(new("unspecifiedPart", "Identify the information not stated in the passage for Not Given.", Id));
                }

                if (EvidenceSentence is not null)
                {
                    issues.Add(new("evidenceSentence", "Use the unspecified part instead of evidence for Not Given.", Id));
                }
            }
            else
            {
                if (EvidenceSentence is null && Type != QuestionType.MatchingHeadings)
                {
                    issues.Add(new("evidenceSentence", "An evidence sentence from the passage is required.", Id));
                }

                if (UnspecifiedPart is not null)
                {
                    issues.Add(new("unspecifiedPart", "The unspecified part is only allowed for Not Given.", Id));
                }
            }
        }

        AddTypePublicationIssues(issues, passageBody, headingLayout);

        if (requireVerification && AnswerKey is not { IsVerified: true })
        {
            issues.Add(new("answerKey.isVerified", "The answer, explanation and evidence must be checked before publication.", Id));
        }

        return issues;
    }

    private void AddTypePublicationIssues(List<PublicationIssue> issues, string? passageBody, HeadingLayout? headingLayout)
    {
        if (Type == QuestionType.SingleChoice && Settings?.Options?.Count != 4)
        {
            issues.Add(new("options", "Exactly four options are required.", Id));
        }

        if (Type.UsesOptionId() && AnswerKey is { } choiceKey
            && QuestionOption.Find(GetOptions(headingLayout), choiceKey.CorrectAnswer) is null)
        {
            issues.Add(new("correctOptionId", "The correct option must belong to this question or its heading group.", Id));
        }

        if (Type == QuestionType.MatchingHeadings)
        {
            if (headingLayout?.FindGroup(Settings?.HeadingGroupId) is null)
            {
                issues.Add(new("headingGroupId", "Select an existing heading group on the passage.", Id));
            }

            var paragraph = headingLayout?.FindParagraph(Settings?.ParagraphId);
            if (paragraph is null || passageBody is null || !paragraph.IsWithin(passageBody))
            {
                issues.Add(new("paragraphId", "Select a valid target paragraph on the passage.", Id));
            }
            else if (EvidenceSentence is { } excerpt
                && !passageBody.AsSpan(paragraph.Start, paragraph.Length).Contains(excerpt, StringComparison.Ordinal))
            {
                issues.Add(new("evidenceSentence", "Optional evidence must occur in the target paragraph.", Id));
            }

            return;
        }

        AnswerWordLimit? limit = Settings?.WordLimit;
        if (Type == QuestionType.ShortAnswer && limit is null)
        {
            issues.Add(new("wordLimit", "A word and number limit is required for Short Answer.", Id));
        }

        if (Type is QuestionType.SingleChoice or QuestionType.ShortAnswer && EvidenceSentence is { } evidence
            && (passageBody is null || !passageBody.Contains(evidence, StringComparison.Ordinal)))
        {
            issues.Add(new("evidenceSentence", "The evidence must occur in the passage.", Id));
        }

        if (AnswerKey is not { } key || (limit is null && Type != QuestionType.ShortAnswer))
        {
            return;
        }

        string[] answers = [key.CorrectAnswer, .. key.AcceptedVariants];
        if (answers.Any(answer => answer.Length > Attempt.MaxAnswerLength))
        {
            issues.Add(new("answerKey.correctAnswer", $"An accepted answer cannot exceed {Attempt.MaxAnswerLength} characters.", Id));
        }

        if (limit is not null && answers.Any(answer => !limit.Allows(answer)))
        {
            issues.Add(new("wordLimit", "Every accepted answer must obey the word and number limit.", Id));
        }

        if (answers.Select(AnswerMatcher.Normalize).Distinct().Count() != answers.Length)
        {
            issues.Add(new("acceptedVariants", "Accepted answers must be distinct after normalization.", Id));
        }

        if (Type == QuestionType.ShortAnswer && EvidenceSentence is { } source && passageBody is not null
            && answers.Any(answer => !ContainsSourcePhrase(passageBody, source, answer)))
        {
            issues.Add(new("answerKey.correctAnswer", "The correct answer and all variants must occur as whole phrases in the evidence.", Id));
        }
    }

    private static bool ContainsSourcePhrase(string passage, string evidence, string answer)
    {
        int evidenceStart = passage.IndexOf(evidence, StringComparison.Ordinal);
        if (evidenceStart < 0)
        {
            return false;
        }

        string[] tokens = AnswerMatcher.Normalize(answer).Split(' ');
        string phrase = string.Join(@"\s+", tokens.Select(Regex.Escape));
        string separator = AnswerWordLimit.NumberSeparatorPattern;
        string numberStart = AnswerWordLimit.IsNumber(tokens[0]) ? $@"(?<![0-9]{separator})" : "";
        string lastToken = tokens[^1];
        string magnitude = lastToken[0] is '+' or '-' or '\u2212' ? lastToken[1..] : lastToken;
        string numberEnd = AnswerWordLimit.IsNumber(magnitude) ? $@"(?!{separator}[0-9])" : "";
        const string wordCharacter = @"[\p{L}\p{M}\p{N}_]";
        const string letterOrDigit = @"[\p{L}\p{Nd}]";
        const string hyphen = @"[-\u2010\u2011]";
        const string signedNumberStart = @"(?!(?<=[+\-\u2212])[0-9])";
        string hyphenStart = $@"(?!(?<={letterOrDigit}{hyphen}){letterOrDigit})";
        string hyphenEnd = $@"(?!(?<={letterOrDigit}){hyphen}{letterOrDigit})";
        var pattern = new Regex(
            $@"(?<!{wordCharacter}){hyphenStart}{signedNumberStart}{numberStart}{phrase}{numberEnd}{hyphenEnd}(?!{wordCharacter})",
            RegexOptions.CultureInvariant);

        // Keep the passage offsets so that the boundary checks see text outside the cited excerpt.
        string normalizedCase = passage.ToUpperInvariant();
        for (Match match = pattern.Match(normalizedCase, evidenceStart); match.Success;
            match = pattern.Match(normalizedCase, match.Index + 1))
        {
            int matchEnd = match.Index + match.Length;
            while (evidenceStart >= 0 && evidenceStart + evidence.Length < matchEnd)
            {
                evidenceStart = passage.IndexOf(evidence, evidenceStart + 1, StringComparison.Ordinal);
            }

            if (evidenceStart < 0)
            {
                break;
            }

            if (evidenceStart <= match.Index)
            {
                return true;
            }
        }

        return false;
    }

    internal void MarkPublished() => Status = QuestionStatus.Published;

    internal void InvalidateAnswerKeyVerification() => AnswerKey?.InvalidateVerification();

    private IReadOnlyList<QuestionOption>? GetOptions(HeadingLayout? layout) =>
        Type == QuestionType.MatchingHeadings ? layout?.FindGroup(Settings?.HeadingGroupId)?.Headings : Settings?.Options;

    internal Question CopyTo(Guid passageId, HeadingLayout? headingLayout)
    {
        Question copy = new(passageId, Type, Prompt, SortOrder)
        {
            Explanation = Explanation,
            EvidenceSentence = EvidenceSentence,
            MisleadingSentence = MisleadingSentence,
            UnspecifiedPart = UnspecifiedPart,
            Settings = Settings,
        };

        if (AnswerKey is { } answerKey)
        {
            copy.SetAnswerKey(answerKey.CorrectAnswer, answerKey.AcceptedVariants, headingLayout);
        }

        copy.SetVocabulary(_vocabularyLinks.Select(link => link.VocabularyId));
        copy.SetLesson(LessonId);
        return copy;
    }

    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private void EnsureDraft()
    {
        if (Status != QuestionStatus.Draft)
        {
            throw new DomainException("Only a draft question can be changed.");
        }
    }
}
