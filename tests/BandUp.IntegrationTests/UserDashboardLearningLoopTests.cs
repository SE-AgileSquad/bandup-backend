using System.Net;
using System.Net.Http.Json;
using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Exams.Mistakes;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.Trainer;
using BandUp.Domain.Vocabulary;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.IntegrationTests;

public sealed partial class UserDashboardTests
{
    [Fact]
    public async Task Dashboard_And_Trainer_Share_Eligibility_And_Use_Separate_Calendars()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        DateTimeOffset boundary = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        DateOnly due = new(2026, 12, 2);
        TestClock clock = new();
        clock.Advance(boundary.AddSeconds(-1) - clock.GetUtcNow());

        await using var db = Db();
        var archivedPassage = PublishedPassage(owner.Id, "Archived", boundary.AddDays(-4));
        archivedPassage.Archive();
        var unpublishedPassage = BandUp.Domain.Content.Passage.CreateDraft(
            "Draft", "A word appears here.", "Original", "Original", owner.Id);
        var draftQuestion = unpublishedPassage.AddQuestion(
            BandUp.Domain.Content.QuestionType.SentenceCompletion, "A ____ appears here.", 1);
        ParaphrasePair eligible = Exercise("Eligible");
        ParaphrasePair withdrawn = Exercise("Withdrawn");
        withdrawn.WithdrawExercise(owner.Id, boundary.AddDays(-2));
        ParaphrasePair archived = Exercise("Archived link", archivedPassage.Questions.Single().Id);
        ParaphrasePair unpublished = Exercise("Unpublished link", draftQuestion.Id);
        ParaphrasePair legacy = ParaphrasePair.CreateDraft("Legacy", "Original equivalent", owner.Id);
        legacy.Approve();
        ParaphrasePair incomplete = ParaphrasePair.CreateDraft("Incomplete", "Former equivalent", owner.Id);
        incomplete.Approve();
        ReviewItem incompleteReview = ReviewItem.ScheduleParaphrase(owner.Id, incomplete, due.AddDays(-1));
        incomplete.Edit("Incomplete draft", "New equivalent");
        VocabCard card = VocabCard.Create(owner.Id, "word", "A word appears here.", boundary.AddDays(-2));

        db.AddRange(archivedPassage, unpublishedPassage, incomplete, incompleteReview, card,
            ReviewItem.ScheduleVocabulary(card, due.AddDays(-1)), ReviewItem.ScheduleParaphrase(other.Id, eligible, due.AddDays(-1)));
        foreach (var pair in new[] { eligible, withdrawn, archived, unpublished, legacy })
        {
            db.AddRange(pair, ReviewItem.ScheduleParaphrase(owner.Id, pair, due.AddDays(-1)));
        }
        await db.SaveChangesAsync(Ct);

        await using var factory = Factory(configure: services => services.AddSingleton<TimeProvider>(clock));
        using HttpClient client = Client(factory, owner);
        using HttpClient foreign = Client(factory, other);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        const string positive = "?timeZone=Pacific%2FKiritimati";
        const string negative = "?timeZone=Etc%2FGMT%2B12";

        var before = (await ReviewsAsync(client, positive)).Reviews.Data!;
        Assert.Equal((1, 0, 1), Counts(before));
        Assert.Equal(1, before.DueCount);
        Assert.Single(before.PreviewItems);
        Assert.Equal(DashboardWidgetState.Empty, (await ReviewsAsync(client, negative)).Reviews.State);
        Assert.Equal(TrainerSessionStatus.Empty, (await StartDueAsync("Pacific/Kiritimati")).Status);
        Assert.DoesNotContain((await SummaryAsync(client, Url + positive)).NextActions,
            action => action.Kind == DashboardActionKind.ReviewParaphrases);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal((1, 1, 2), Counts((await ReviewsAsync(client, positive)).Reviews.Data!));
        Assert.Equal((0, 1, 1), Counts((await ReviewsAsync(client, negative)).Reviews.Data!));
        Assert.Equal((0, 1, 1), Counts((await ReviewsAsync(foreign, positive)).Reviews.Data!));
        TrainerSessionDto trainer = await StartDueAsync("Etc/GMT+12");
        Assert.Equal(TrainerSessionStatus.Active, trainer.Status);
        Assert.Equal(eligible.SourceSentence, Assert.Single(trainer.Exercises).SourceSentence);

        var summary = await SummaryAsync(client, Url + positive);
        Assert.True(summary.Capabilities.ReviewSummary);
        Assert.True(summary.Capabilities.ParaphraseReviews);
        Assert.True(summary.Capabilities.ReviewHistory);
        Assert.Equal(new[] { DashboardActionKind.ReviewParaphrases, DashboardActionKind.ReviewVocabulary },
            summary.NextActions.Select(action => action.Kind));

        TrainerExerciseDto exercise = Assert.Single(trainer.Exercises);
        var option = Assert.Single(exercise.Options, item => item.Text == "Equivalent");
        string trainerPath = $"/api/me/paraphrase-trainer/sessions/{trainer.Id}/answers";
        string vocabularyPath = $"/api/vocabulary/reviews/{Assert.Single(before.PreviewItems).ReviewId}/complete{positive}";
        await CompleteAsync(trainerPath, new { exerciseId = exercise.Id, optionId = option.Id });
        await CompleteAsync(vocabularyPath, new { isCorrect = false });
        var historyOnly = await ReviewsAsync(client, positive, "reviews-ready-history-only");
        Assert.Equal(DashboardWidgetState.Ready, historyOnly.Reviews.State);
        Assert.Equal((0, 0, 0), Counts(historyOnly.Reviews.Data!));
        Assert.Equal(2, historyOnly.Reviews.Data!.ReviewedThisWeek);
        Assert.Equal(0, (await ReviewsAsync(foreign, positive)).Reviews.Data!.ReviewedThisWeek);

        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/vocabulary/cards/{card.Id}")
        {
            Content = JsonContent.Create(new { }),
        };
        using var deleted = await client.SendAsync(delete, Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(2, (await ReviewsAsync(client, positive)).Reviews.Data!.ReviewedThisWeek);
        var afterDeletion = await SummaryAsync(client, Url + positive);
        Assert.Equal(DashboardExperienceState.Active, afterDeletion.ExperienceState);
        Assert.DoesNotContain(afterDeletion.NextActions,
            action => action.Kind is DashboardActionKind.ReviewVocabulary or DashboardActionKind.ReviewParaphrases);

        async Task CompleteAsync(string path, object payload)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using HttpRequestMessage request = new(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
                request.Headers.Add("Idempotency-Key", "shared-key-value");
                using HttpResponseMessage response = await client.SendAsync(request, Ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
        }

        ParaphrasePair Exercise(string source, Guid? questionId = null)
        {
            var pair = ParaphrasePair.CreateExerciseDraft(owner.Id, source, "Equivalent", "Wrong one", "Wrong two",
                "Only the equivalent preserves the meaning.", questionId, null);
            pair.ApproveExercise(owner.Id, boundary.AddDays(-3));
            return pair;
        }

        async Task<TrainerSessionDto> StartDueAsync(string zone)
        {
            using var response = await client.PostAsJsonAsync("/api/me/paraphrase-trainer/sessions",
                new { mode = "DueReviews", timeZone = zone }, Ct);
            Assert.True(response.IsSuccessStatusCode);
            return await ReadExampleAsync<TrainerSessionDto>(response, null);
        }

        static (int, int, int) Counts(VocabularyDashboardReviewsDto data) =>
            (data.DueVocabularyCount, data.DueParaphraseCount, data.TotalDueCount);
    }

    [Fact]
    public async Task Dashboard_Counts_Historical_Mistake_Occurrences_Until_Their_Latest_Retry_Is_Correct()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        var passage = PublishedPassage(owner.Id, "Historical passage");
        var attempt = Submitted(owner.Id, passage, _now.AddHours(-2), false);
        var foreignAttempt = Submitted(other.Id, passage, _now.AddHours(-2), false);
        passage.Archive();
        await using (var db = Db())
        {
            db.AddRange(passage, attempt, foreignAttempt);
            await db.SaveChangesAsync(Ct);
        }
        await using var factory = Factory();
        using HttpClient client = Client(factory, owner);
        using HttpClient foreign = Client(factory, other);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        string retryPath = $"/api/me/mistakes/{attempt.Id}/{passage.Questions.Single().Id}/retry";

        await CheckAsync(MistakePracticeStatus.NotPracticed, 1);
        await RetryAsync("wrong", "wrong", HttpStatusCode.OK, client);
        await CheckAsync(MistakePracticeStatus.NeedsPractice, 1);
        await RetryAsync("word", "correct", HttpStatusCode.OK, client);
        await CheckAsync(MistakePracticeStatus.AnsweredCorrectly, 0);
        foreign.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        await RetryAsync("word", "foreign", HttpStatusCode.NotFound, foreign);
        Assert.Equal(1, (await SummaryAsync(foreign)).MistakesNeedingPracticeCount);

        async Task CheckAsync(MistakePracticeStatus status, int count)
        {
            var summary = await SummaryAsync(client);
            Assert.Equal(count, summary.MistakesNeedingPracticeCount);
            Assert.Equal(count == 1, summary.NextActions.Any(action => action.Kind == DashboardActionKind.PracticeMistakes));
            using var response = await client.GetAsync($"/api/me/mistakes?practiceStatus={status}", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = await ReadExampleAsync<PagedResult<MistakeItem>>(response, null);
            Assert.Equal(attempt.Id, Assert.Single(page.Items).AttemptId);
        }

        async Task RetryAsync(string answer, string key, HttpStatusCode expected, HttpClient caller)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, retryPath)
            {
                Content = JsonContent.Create(new { selectedAnswer = answer }),
            };
            request.Headers.Add("Idempotency-Key", key);
            using var response = await caller.SendAsync(request, Ct);
            Assert.Equal(expected, response.StatusCode);
        }
    }
}
