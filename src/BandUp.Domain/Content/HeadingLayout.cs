using BandUp.Domain.Common;
using BandUp.Domain.Exams;

namespace BandUp.Domain.Content;

public sealed record HeadingParagraph(Guid Id, int Start, int Length)
{
    internal bool IsWithin(string body) =>
        Start >= 0 && Start < body.Length && Length > 0 && Length <= body.Length - Start
        && !char.IsLowSurrogate(body[Start])
        && !char.IsHighSurrogate(body[Start + Length - 1])
        && !body.AsSpan(Start, Length).IsWhiteSpace();
}

public sealed class HeadingGroup
{
    public HeadingGroup(Guid id, string instructions, IReadOnlyList<QuestionOption>? headings)
    {
        Id = id;
        Instructions = instructions;
        Headings = Array.AsReadOnly(headings?.ToArray() ?? []);
    }

    public Guid Id { get; }
    public string Instructions { get; }
    public IReadOnlyList<QuestionOption> Headings { get; }
}

public sealed class HeadingLayout
{
    public HeadingLayout(IReadOnlyList<HeadingParagraph>? paragraphs, IReadOnlyList<HeadingGroup>? headingGroups)
    {
        Paragraphs = Array.AsReadOnly(paragraphs?.ToArray() ?? []);
        HeadingGroups = Array.AsReadOnly(headingGroups?.ToArray() ?? []);
    }

    public IReadOnlyList<HeadingParagraph> Paragraphs { get; }
    public IReadOnlyList<HeadingGroup> HeadingGroups { get; }
    internal bool IsEmpty => Paragraphs.Count == 0 && HeadingGroups.Count == 0;

    public HeadingGroup? FindGroup(Guid? id) => HeadingGroups.FirstOrDefault(group => group.Id == id);
    public HeadingParagraph? FindParagraph(Guid? id) => Paragraphs.FirstOrDefault(paragraph => paragraph.Id == id);

    internal void Validate(string body)
    {
        if (Paragraphs.Count == 0 || HeadingGroups.Count == 0)
        {
            throw new DomainException("A heading layout requires paragraphs and heading groups.");
        }

        int previousEnd = 0;
        HashSet<Guid> paragraphIds = [];
        foreach (var paragraph in Paragraphs)
        {
            if (paragraph is null || paragraph.Id == Guid.Empty || !paragraphIds.Add(paragraph.Id)
                || !paragraph.IsWithin(body) || paragraph.Start < previousEnd)
            {
                throw new DomainException("Supply unique paragraph IDs and ordered, non-overlapping UTF-16 ranges within the passage.");
            }

            previousEnd = paragraph.Start + paragraph.Length;
        }

        HashSet<Guid> groupIds = [];
        foreach (var group in HeadingGroups)
        {
            if (group is null || group.Id == Guid.Empty || !groupIds.Add(group.Id)
                || string.IsNullOrWhiteSpace(group.Instructions) || group.Instructions.Contains('\0'))
            {
                throw new DomainException("Supply unique heading group IDs and nonblank instructions.");
            }

            if (group.Headings.Any(option => option is null || option.Id == Guid.Empty
                || string.IsNullOrWhiteSpace(option.Text) || option.Text.Contains('\0'))
                || group.Headings.Select(option => option.Id).Distinct().Count() != group.Headings.Count
                || group.Headings.Select(option => AnswerMatcher.Normalize(option.Text)).Distinct().Count() != group.Headings.Count)
            {
                throw new DomainException("Supply nonblank, distinct headings with IDs unique within each group.");
            }
        }
    }

    internal bool HasSameContent(HeadingLayout other) =>
        Paragraphs.SequenceEqual(other.Paragraphs) && HeadingGroups.Count == other.HeadingGroups.Count
        && HeadingGroups.Zip(other.HeadingGroups).All(pair => pair.First.Id == pair.Second.Id
            && pair.First.Instructions == pair.Second.Instructions
            && pair.First.Headings.SequenceEqual(pair.Second.Headings));
}
