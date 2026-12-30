using BandUp.Domain.Common;

namespace BandUp.Domain.Content;

public sealed class Passage : Entity
{
    public const int DefaultDurationMinutes = 20;
    private readonly List<Question> _questions = [];

    private Passage()
    {
    }

    public string Title { get; private set; } = null!;
    public string Body { get; private set; } = null!;
    public HeadingLayout? HeadingLayout { get; private set; }
    public string SourceNote { get; private set; } = null!;
    public string UsageBasis { get; private set; } = null!;
    public int DurationMinutes { get; private set; } = DefaultDurationMinutes;
    public Guid? PhotoId { get; private set; }

    public void SetPhoto(Guid? photoId)
    {
        EnsureDraft();
        if (photoId == Guid.Empty)
        {
            throw new DomainException("A photo ID cannot be empty.");
        }
        PhotoId = photoId;
    }
    public PassageStatus Status { get; private set; } = PassageStatus.Draft;
    public int Version { get; private set; } = 1;
    public Guid? PreviousVersionId { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }
    public IReadOnlyList<Question> Questions => _questions.AsReadOnly();

    public static Passage CreateDraft(
        string title,
        string body,
        string sourceNote,
        string usageBasis,
        Guid createdBy,
        int durationMinutes = DefaultDurationMinutes,
        HeadingLayout? headingLayout = null)
    {
        if (createdBy == Guid.Empty)
        {
            throw new DomainException("A passage must have a creator.");
        }

        Passage passage = new() { CreatedBy = createdBy };
        passage.EditDraft(title, body, sourceNote, usageBasis, durationMinutes, headingLayout);
        return passage;
    }

    public void EditDraft(string title, string body, string sourceNote, string usageBasis,
        int? durationMinutes = null, HeadingLayout? headingLayout = null)
    {
        EnsureDraft();

        if (durationMinutes is <= 0)
        {
            throw new DomainException("The passage duration must be a positive number of minutes.");
        }

        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(body)
            || string.IsNullOrWhiteSpace(sourceNote) || string.IsNullOrWhiteSpace(usageBasis))
        {
            throw new DomainException("A passage requires a title, body, source note and usage basis.");
        }

        bool bodyChanged = !string.Equals(Body, body, StringComparison.Ordinal);
        if (bodyChanged && HeadingLayout is not null && headingLayout is null)
        {
            throw new DomainException("Send the updated heading layout when changing a passage body with heading paragraphs.");
        }

        if (headingLayout is not null)
        {
            SetHeadingLayout(headingLayout.IsEmpty ? null : headingLayout, body);
        }

        if (bodyChanged)
        {
            foreach (Question question in _questions)
            {
                question.InvalidateAnswerKeyVerification();
            }
        }

        Title = title;
        Body = body;
        SourceNote = sourceNote;
        UsageBasis = usageBasis;
        DurationMinutes = durationMinutes ?? DurationMinutes;
    }

    private void SetHeadingLayout(HeadingLayout? next, string body)
    {
        next?.Validate(body);
        if ((next is null && HeadingLayout is null) || (next is not null && HeadingLayout?.HasSameContent(next) == true))
        {
            return;
        }

        foreach (Question question in _questions.Where(item => item.Type == QuestionType.MatchingHeadings))
        {
            var group = next?.FindGroup(question.Settings?.HeadingGroupId);
            if (group is null || next?.FindParagraph(question.Settings?.ParagraphId) is null
                || (question.AnswerKey is { } key && QuestionOption.Find(group.Headings, key.CorrectAnswer) is null))
            {
                throw new DomainException("Change or clear questions and keys that reference a removed heading, group or paragraph.");
            }
        }

        HeadingLayout = next;
        foreach (Question question in _questions.Where(item => item.Type == QuestionType.MatchingHeadings))
        {
            question.InvalidateAnswerKeyVerification();
        }
    }

    public Question AddQuestion(QuestionType type, string prompt, int sortOrder)
    {
        EnsureDraft();

        Question question = new(Id, type, prompt, sortOrder);
        _questions.Add(question);
        return question;
    }

    public void Publish(DateTimeOffset publishedAt)
    {
        EnsureDraft();

        PublicationIssue? issue = GetPublicationIssues().FirstOrDefault();
        if (issue is not null)
        {
            throw new DomainException(issue.Message);
        }

        foreach (Question question in _questions)
        {
            question.MarkPublished();
        }

        Status = PassageStatus.Published;
        PublishedAt = publishedAt;
    }

    public IReadOnlyList<PublicationIssue> GetPublicationIssues()
    {
        List<PublicationIssue> issues = [];
        if (Status != PassageStatus.Draft)
        {
            issues.Add(new("status", "Only a draft passage can be published."));
        }

        if (_questions.Count == 0)
        {
            issues.Add(new("questions", "A passage must have at least one question to be published."));
        }

        foreach (Question question in _questions)
        {
            issues.AddRange(question.GetPublicationIssues(passageBody: Body, headingLayout: HeadingLayout));
        }

        Question[] matching = _questions.Where(question => question.Type == QuestionType.MatchingHeadings).ToArray();
        foreach (var duplicate in matching.Where(question => question.Settings?.ParagraphId is not null)
            .GroupBy(question => question.Settings!.ParagraphId).Where(group => group.Count() > 1))
        {
            foreach (Question question in duplicate)
            {
                issues.Add(new("paragraphId", "A target paragraph can only have one scored slot.", question.Id));
            }
        }

        foreach (HeadingGroup group in HeadingLayout?.HeadingGroups ?? [])
        {
            string field = $"headingLayout.headingGroups.{group.Id}";
            Question[] slots = matching.Where(question => question.Settings?.HeadingGroupId == group.Id).ToArray();
            if (slots.Length < 2)
            {
                issues.Add(new(field, "A heading group needs at least two scored slots."));
            }

            if (group.Headings.Count <= slots.Length)
            {
                issues.Add(new(field + ".headings", "The heading bank needs more headings than scored slots."));
            }

            var duplicateKeys = slots.Where(question => question.AnswerKey is not null)
                .GroupBy(question => question.AnswerKey!.CorrectAnswer).Where(keys => keys.Count() > 1);
            foreach (var keys in duplicateKeys)
            {
                foreach (Question question in keys)
                {
                    issues.Add(new("correctOptionId", "A correct heading can only be used once in its group.", question.Id));
                }
            }
        }

        return issues;
    }

    public void Archive()
    {
        if (Status != PassageStatus.Published)
        {
            throw new DomainException("Only a published passage can be archived.");
        }

        Status = PassageStatus.Archived;
    }

    public Passage CreateRevision(Guid createdBy)
    {
        if (Status == PassageStatus.Draft)
        {
            throw new DomainException("Only a previously published passage can be revised.");
        }

        Passage revision = CreateDraft(Title, Body, SourceNote, UsageBasis, createdBy, DurationMinutes, HeadingLayout);
        revision.Version = checked(Version + 1);
        revision.PreviousVersionId = Id;
        revision.PhotoId = PhotoId;

        foreach (Question question in _questions)
        {
            revision._questions.Add(question.CopyTo(revision.Id, HeadingLayout));
        }

        return revision;
    }

    private void EnsureDraft()
    {
        if (Status != PassageStatus.Draft)
        {
            throw new DomainException("Only a draft passage can be changed.");
        }
    }
}
