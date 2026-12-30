using System.Linq.Expressions;
using BandUp.Application.Features.Media.Learner;
using BandUp.Application.Common;
using BandUp.Application.Features.Reading;
using BandUp.Domain.Content;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Queries.Reading;

/// <summary>
/// Projects straight into learner DTOs. The answer key, explanation and evidence columns are
/// never selected, so they cannot leak through a serializer or a future field.
/// </summary>
internal sealed class ReadingQueries(BandUpDbContext context) : IReadingQueries
{
    public Task<PassageSummaryDto?> FindRecommendedPassageAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        context.Passages.AsNoTracking()
            .Where(passage => passage.Status == PassageStatus.Published && passage.PublishedAt <= now)
            .OrderByDescending(passage => passage.PublishedAt).ThenBy(passage => passage.Title).ThenBy(passage => passage.Id)
            .Select(passage => new PassageSummaryDto(passage.Id, passage.Title, passage.Version, passage.PublishedAt,
                context.Questions.Count(question => question.PassageId == passage.Id
                    && question.Status == QuestionStatus.Published))
            {
                Photo = context.MediaImages.Where(image => image.Id == passage.PhotoId)
                    .Select(image => new ContentPhotoDto(image.Id, "/api/reading/passages/" + passage.Id + "/photo", image.ContentType, image.SizeBytes))
                    .SingleOrDefault(),
            })
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<PagedResult<PassageSummaryDto>> ListPublishedPassagesAsync(
        PageRequest page,
        CancellationToken cancellationToken)
    {
        IQueryable<Passage> published = context.Passages
            .AsNoTracking()
            .Where(passage => passage.Status == PassageStatus.Published);

        int totalCount = await published.CountAsync(cancellationToken);

        List<PassageSummaryDto> items = await published
            .OrderByDescending(passage => passage.PublishedAt)
            .ThenBy(passage => passage.Title)
            .ThenBy(passage => passage.Id)
            .Skip(page.Skip)
            .Take(page.PageSize)
            .Select(passage => new PassageSummaryDto(
                passage.Id,
                passage.Title,
                passage.Version,
                passage.PublishedAt,
                context.Questions.Count(question =>
                    question.PassageId == passage.Id && question.Status == QuestionStatus.Published))
            {
                Photo = context.MediaImages.Where(image => image.Id == passage.PhotoId)
                    .Select(image => new ContentPhotoDto(image.Id, "/api/reading/passages/" + passage.Id + "/photo", image.ContentType, image.SizeBytes))
                    .SingleOrDefault(),
            })
            .ToListAsync(cancellationToken);

        return PagedResult<PassageSummaryDto>.Create(items, page, totalCount);
    }

    public Task<PassageDto?> GetPublishedPassageAsync(Guid passageId, CancellationToken cancellationToken) =>
        GetPassageAsync(passageId, allowArchived: false, cancellationToken);

    public Task<PassageDto?> GetAttemptPassageAsync(Guid passageId, CancellationToken cancellationToken) =>
        GetPassageAsync(passageId, allowArchived: true, cancellationToken);

    private async Task<PassageDto?> GetPassageAsync(Guid passageId, bool allowArchived, CancellationToken cancellationToken)
    {
        var header = await context.Passages
            .AsNoTracking()
            .Where(passage => passage.Id == passageId && (passage.Status == PassageStatus.Published
                || (allowArchived && passage.Status == PassageStatus.Archived)))
            .Select(passage => new
            {
                passage.Id,
                passage.Title,
                passage.Body,
                passage.HeadingLayout,
                passage.Version,
                passage.PublishedAt,
                Photo = context.MediaImages.Where(image => passage.Status == PassageStatus.Published && image.Id == passage.PhotoId)
                    .Select(image => new ContentPhotoDto(image.Id, "/api/reading/passages/" + passage.Id + "/photo", image.ContentType, image.SizeBytes))
                    .SingleOrDefault(),
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return null;
        }

        var questions = await PublishedQuestions(passageId)
            .OrderBy(question => question.SortOrder)
            .ThenBy(question => question.Id)
            .Select(QuestionProjection)
            .ToListAsync(cancellationToken);

        return new PassageDto(header.Id, header.Title, header.Body, header.Version, header.PublishedAt,
            questions.Select(ToDto).ToArray()) { Photo = header.Photo, HeadingLayout = header.HeadingLayout };
    }

    public async Task<IReadOnlyList<ReadingAnswerSlot>> GetAttemptAnswerSlotsAsync(Guid passageId, CancellationToken cancellationToken)
    {
        var rows = await PublishedQuestions(passageId)
            .Select(question => new { question.Id, question.Type, question.Settings }).ToListAsync(cancellationToken);
        HeadingLayout? layout = rows.Any(row => row.Type == QuestionType.MatchingHeadings)
            ? await context.Passages.AsNoTracking().Where(passage => passage.Id == passageId)
                .Select(passage => passage.HeadingLayout).SingleAsync(cancellationToken)
            : null;
        return rows.Select(row => new ReadingAnswerSlot(row.Id, row.Type,
            layout?.FindGroup(row.Settings?.HeadingGroupId)?.Headings ?? row.Settings?.Options,
            row.Settings?.HeadingGroupId)).ToArray();
    }

    private IQueryable<Question> PublishedQuestions(Guid passageId) => context.Questions
        .AsNoTracking()
        .Where(question => question.PassageId == passageId && question.Status == QuestionStatus.Published);

    private static readonly Expression<Func<Question, QuestionRow>> QuestionProjection = question =>
        new QuestionRow(question.Id, question.Type, question.Prompt, question.SortOrder, question.Settings);

    private static QuestionDto ToDto(QuestionRow row) => new(row.Id, row.Type, row.Prompt, row.SortOrder, null)
    {
        Options = row.Settings?.Options,
        WordLimit = row.Settings?.WordLimit,
        HeadingGroupId = row.Settings?.HeadingGroupId,
        ParagraphId = row.Settings?.ParagraphId,
    };

    private sealed record QuestionRow(Guid Id, QuestionType Type, string Prompt, int SortOrder, ReadingQuestionSettings? Settings);
}
