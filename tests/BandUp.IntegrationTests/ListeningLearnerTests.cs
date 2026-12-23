using BandUp.Infrastructure.Listening;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Learner;
using BandUp.Domain.Listening;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class ListeningLearnerTests(BandUpTestEnvironment environment)
{
    private const string BasePath = "/api/listening";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task Development_Sample_Exercises_Real_Content_Reader_Audio_And_Result()
    {
        // Persist the development sample; production reads come from the real content tables.
        var demo = new DevelopmentListeningContent();
        await using var factory = new BandUpApiFactory(environment, configureServices: services =>
        {
            services.RemoveAll<IListeningAudioReader>(); services.AddSingleton<IListeningAudioReader>(demo);
        });
        using var client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "listening-development");
        var sample = (await demo.ListPublishedAsync(new(1, 20), null, CancellationToken.None)).Items.Single();
        await ListeningFixture.SeedAsync(environment.MigratedConnectionString, owner.Id,
            (await demo.GetVersionAsync(sample.RecordingVersionId, CancellationToken.None))!);
        var catalog = await ReadAsync<PagedResult<ListeningRecordingSummary>>(client, ContentTestData.Get($"{BasePath}/recordings", owner));
        var recording = catalog.Items.Single(r => r.RecordingVersionId == sample.RecordingVersionId);
        recording.Title.ShouldBe("Community radio announcement");
        recording.QuestionCount.ShouldBe(10);
        recording.DurationMs.ShouldBeGreaterThan(70_000);

        var preparation = await PrepareAsync(client, owner, recording.RecordingVersionId);
        Guid id = preparation.State.AttemptId;
        preparation.State.Recording.Questions.Count.ShouldBe(10);
        using (var head = new HttpRequestMessage(HttpMethod.Head, $"{AttemptPath(id)}/audio"))
        {
            head.Headers.Add("Cookie", owner.AccessCookie);
            using var response = await client.SendAsync(head);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            response.Content.Headers.ContentLength!.Value.ShouldBeGreaterThan(100_000);
            response.Content.Headers.ContentType!.MediaType.ShouldBe("audio/mpeg");
        }

        await ReadAsync<ListeningAttemptStateDto>(client, ContentTestData.Send(HttpMethod.Post, $"{AttemptPath(id)}/start", owner, new { }));
        using (var audioRequest = ContentTestData.Get($"{AttemptPath(id)}/audio", owner))
        {
            audioRequest.Headers.TryAddWithoutValidation("Range", "bytes=0-127");
            using var audio = await client.SendAsync(audioRequest);
            audio.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
            byte[] bytes = await audio.Content.ReadAsByteArrayAsync();
            bytes.Length.ShouldBe(128);
            // The tagged MP3 is a real encoded audio asset, not the synthetic bytes used by the other tests.
            bytes[..3].ShouldBe("ID3"u8.ToArray());
        }

        var choice = preparation.State.Recording.Questions[0];
        (await SaveAsync(client, owner, id, choice.AnswerSlotId, choice.Options.Single(option => option.Text == "10:00").Id, null))
            .ShouldBe(HttpStatusCode.OK);
        var completion = preparation.State.Recording.Questions[1];
        (await SaveAsync(client, owner, id, completion.AnswerSlotId, null, "bag")).ShouldBe(HttpStatusCode.OK);

        var history = await ReadAsync<PagedResult<ListeningAttemptHistoryItemDto>>(client, ContentTestData.Get($"{BasePath}/attempts", owner));
        history.Items.Single().AnsweredCount.ShouldBe(2);
        var result = await SubmitAsync(client, owner, id);
        result.RawScore.ShouldBe(2);
        result.QuestionTypeBreakdown.ShouldBe(new ListeningQuestionTypeBreakdownDto(new(1, 5), new(1, 5)));
        var review = await ReadAsync<ListeningReviewDto>(client, ContentTestData.Get($"{AttemptPath(id)}/review", owner));
        review.Transcript.Count.ShouldBe(10);
        review.Questions[2].Explanation.ShouldContain("three pounds");
        review.Questions.All(question => question.TranscriptSegmentIds.Count > 0).ShouldBeTrue();

        // A submission stored before the additive migration keeps its result and can derive the breakdown from the old version.
        await using var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE listening.attempts SET single_choice_question_count = NULL, single_choice_correct_count = NULL
            WHERE id = {id}
            """);
        var oldResult = await ReadAsync<ListeningResultDto>(client, ContentTestData.Get($"{AttemptPath(id)}/result", owner));
        oldResult.ShouldBe(result);
    }

    [Fact]
    public async Task LST_08_Authenticated_Learner_Journey_Persists_Result_And_Review_Across_Archival()
    {
        var fixture = new ListeningFixture();
        await using var factory = CreateFactory(fixture);
        using var client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "listening-owner");
        await fixture.SeedAsync(environment.MigratedConnectionString, owner.Id);
        var other = await ContentTestData.RegisterAndLoginAsync(factory, client, "listening-other");
        var recording = fixture.Recording;

        var catalog = await ReadAsync<PagedResult<ListeningRecordingSummary>>(client,
            ContentTestData.Get($"{BasePath}/recordings?part=2", owner));
        catalog.Items.Single().RecordingVersionId.ShouldBe(recording.RecordingVersionId);
        using (var preparation = await client.SendAsync(ContentTestData.Get($"{BasePath}/recordings/{recording.RecordingVersionId}", owner)))
        {
            preparation.StatusCode.ShouldBe(HttpStatusCode.OK);
            string json = await preparation.Content.ReadAsStringAsync();
            json.ShouldNotContain("correctOptionId");
            json.ShouldNotContain("acceptedAnswers");
            json.ShouldNotContain("transcript");
        }

        var prepared = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PrepareAsync(client, owner, recording.RecordingVersionId)));
        prepared.Count(item => item.Status == HttpStatusCode.Created).ShouldBe(1);
        prepared.Select(item => item.State.AttemptId).Distinct().Count().ShouldBe(1);
        Guid id = prepared[0].State.AttemptId;
        prepared[0].State.Status.ShouldBe(ListeningAttemptStatus.Ready);
        prepared[0].State.DeadlineAt.ShouldBeNull();

        await using (var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            (await db.ListeningAttempts.CountAsync(attempt => attempt.UserId == owner.Id &&
                attempt.RecordingVersionId == recording.RecordingVersionId)).ShouldBe(1);
        }

        using (var headRequest = new HttpRequestMessage(HttpMethod.Head, $"{AttemptPath(id)}/audio"))
        {
            headRequest.Headers.Add("Cookie", owner.AccessCookie);
            using var head = await client.SendAsync(headRequest);
            head.StatusCode.ShouldBe(HttpStatusCode.OK);
            head.Content.Headers.ContentLength.ShouldBe(fixture.AudioBytes.Length);
            (await head.Content.ReadAsByteArrayAsync()).ShouldBeEmpty();
        }
        (await StatusAsync(client, ContentTestData.Get($"{AttemptPath(id)}/audio", owner))).ShouldBe(HttpStatusCode.Conflict);
        (await StatusAsync(client, ContentTestData.Get($"{AttemptPath(id)}/review", owner))).ShouldBe(HttpStatusCode.Conflict);

        var starts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            ReadAsync<ListeningAttemptStateDto>(client, ContentTestData.Send(HttpMethod.Post, $"{AttemptPath(id)}/start", owner, new { }))));
        starts.Select(state => state.StartedAt).Distinct().Count().ShouldBe(1);
        starts.Select(state => state.DeadlineAt).Distinct().Count().ShouldBe(1);
        starts[0].DeadlineAt.ShouldBe(starts[0].StartedAt!.Value.AddMilliseconds(recording.Audio.DurationMs).AddSeconds(30));

        var saves = recording.Questions.Take(9).Select((question, index) =>
        {
            bool correct = index < 7;
            Guid? option = question.Type == ListeningQuestionType.SingleChoice
                ? correct ? question.CorrectOptionId : question.Options[0].Id : null;
            string? answer = question.Type == ListeningQuestionType.SentenceCompletion
                ? correct ? $" {question.AcceptedAnswers[0]} " : "three pounds" : null;
            return SaveAsync(client, owner, id, question.AnswerSlotId, option, answer);
        });
        (await Task.WhenAll(saves)).ShouldAllBe(status => status == HttpStatusCode.OK);

        var lastQuestion = recording.Questions[^1];
        (await SaveAsync(client, owner, id, lastQuestion.AnswerSlotId, null, "3")).ShouldBe(HttpStatusCode.OK);
        (await SaveAsync(client, owner, id, lastQuestion.AnswerSlotId, null, null)).ShouldBe(HttpStatusCode.OK);
        var state = await ReadAsync<ListeningAttemptStateDto>(client, ContentTestData.Get(AttemptPath(id), owner));
        state.Answers.Count.ShouldBe(9);
        var inProgressHistory = await ReadAsync<PagedResult<ListeningAttemptHistoryItemDto>>(client,
            ContentTestData.Get($"{BasePath}/attempts?recordingVersionId={recording.RecordingVersionId}", owner));
        inProgressHistory.Items.Single().AnsweredCount.ShouldBe(9);
        state.Recording.RecordingVersionId.ShouldBe(recording.RecordingVersionId);

        (await StatusAsync(client, ContentTestData.Get(AttemptPath(id), other))).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(client, ContentTestData.Get($"{AttemptPath(id)}/audio", other))).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(client, ContentTestData.Send(HttpMethod.Post, $"{AttemptPath(id)}/submit", other, new { })))
            .ShouldBe(HttpStatusCode.NotFound);

        // The actual cookie-session and CSRF pipeline protects mutations.
        using (var noCsrf = new HttpRequestMessage(HttpMethod.Post, $"{AttemptPath(id)}/submit") { Content = JsonContent.Create(new { }) })
        {
            noCsrf.Headers.Add("Cookie", owner.AccessCookie);
            (await StatusAsync(client, noCsrf)).ShouldBe(HttpStatusCode.BadRequest);
        }

        using (var audioRequest = ContentTestData.Get($"{AttemptPath(id)}/audio", owner))
        {
            audioRequest.Headers.TryAddWithoutValidation("Range", "bytes=2-7");
            using var audio = await client.SendAsync(audioRequest);
            audio.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
            audio.Content.Headers.ContentRange!.ToString().ShouldBe($"bytes 2-7/{fixture.AudioBytes.Length}");
            (await audio.Content.ReadAsByteArrayAsync()).ShouldBe(fixture.AudioBytes[2..8]);
            audio.Headers.CacheControl!.NoStore.ShouldBeTrue();
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => SubmitAsync(client, owner, id)));
        results[0].RawScore.ShouldBe(7);
        results[0].IncorrectCount.ShouldBe(2);
        results[0].UnansweredCount.ShouldBe(1);
        results[0].QuestionTypeBreakdown.ShouldBe(new ListeningQuestionTypeBreakdownDto(new(4, 5), new(3, 5)));
        results.ShouldAllBe(result => result == results[0]);
        (await SaveAsync(client, owner, id, lastQuestion.AnswerSlotId, null, "3")).ShouldBe(HttpStatusCode.Conflict);

        fixture.Archive();
        (await ReadAsync<PagedResult<ListeningRecordingSummary>>(client,
            ContentTestData.Get($"{BasePath}/recordings", owner))).Items.ShouldBeEmpty();
        (await StatusAsync(client, ContentTestData.Send(HttpMethod.Post, $"{BasePath}/attempts", owner,
            new { recordingVersionId = recording.RecordingVersionId }))).ShouldBe(HttpStatusCode.Conflict);
        var resultRead = await ReadAsync<ListeningResultDto>(client, ContentTestData.Get($"{AttemptPath(id)}/result", owner));
        resultRead.ShouldBe(results[0]);
        var review = await ReadAsync<ListeningReviewDto>(client, ContentTestData.Get($"{AttemptPath(id)}/review", owner));
        review.Result.ShouldBe(resultRead);
        review.Questions.Count.ShouldBe(10);
        review.Questions[0].CorrectOptionId.ShouldBe(recording.Questions[0].CorrectOptionId);
        review.Questions[0].TranscriptSegmentIds.ShouldBe(new[] { recording.Transcript[0].Id });
        review.Questions[^1].Outcome.ShouldBe(ListeningAnswerOutcome.Unanswered);
        (await StatusAsync(client, ContentTestData.Get($"{AttemptPath(id)}/review", other))).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(client, ContentTestData.Get($"{AttemptPath(id)}/audio", owner))).ShouldBe(HttpStatusCode.OK);

        var history = await ReadAsync<PagedResult<ListeningAttemptHistoryItemDto>>(client,
            ContentTestData.Get($"{BasePath}/attempts?recordingVersionId={recording.RecordingVersionId}&page=1&pageSize=5", owner));
        history.Items.Single().AttemptId.ShouldBe(id);
        history.Items.Single().RawScore.ShouldBe(7);
        history.Items.Single().AnsweredCount.ShouldBe(9);
        (await ReadAsync<PagedResult<ListeningAttemptHistoryItemDto>>(client,
            ContentTestData.Get($"{BasePath}/attempts", other))).Items.ShouldBeEmpty();

        await using var persisted = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        var stored = await persisted.ListeningAttempts.AsNoTracking().Include(attempt => attempt.Answers).SingleAsync(attempt => attempt.Id == id);
        stored.Status.ShouldBe(ListeningAttemptStatus.Submitted);
        stored.CorrectCount.ShouldBe(7);
        stored.Answers.Count.ShouldBe(10);
        stored.Answers.ShouldAllBe(answer => answer.RecordingVersionId == recording.RecordingVersionId && answer.Outcome != null);
    }

    [Fact]
    public async Task LST_08_Concurrent_Answer_And_Submission_Grade_Exactly_The_Committed_Answer()
    {
        var fixture = new ListeningFixture();
        await using var factory = CreateFactory(fixture);
        using var client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "listening-race");
        await fixture.SeedAsync(environment.MigratedConnectionString, owner.Id);
        var recording = fixture.Recording;
        Guid id = (await PrepareAsync(client, owner, recording.RecordingVersionId)).State.AttemptId;
        await ReadAsync<ListeningAttemptStateDto>(client, ContentTestData.Send(HttpMethod.Post, $"{AttemptPath(id)}/start", owner, new { }));

        var question = recording.Questions[0];
        var save = SaveAsync(client, owner, id, question.AnswerSlotId, question.CorrectOptionId, null);
        var submit = SubmitAsync(client, owner, id);
        await Task.WhenAll(save, submit);
        HttpStatusCode saveStatus = await save;
        ListeningResultDto submitted = await submit;
        saveStatus.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
        submitted.RawScore.ShouldBe(saveStatus == HttpStatusCode.OK ? 1 : 0);

        var review = await ReadAsync<ListeningReviewDto>(client, ContentTestData.Get($"{AttemptPath(id)}/review", owner));
        review.Result.ShouldBe(submitted);
        review.Questions[0].Outcome.ShouldBe(saveStatus == HttpStatusCode.OK
            ? ListeningAnswerOutcome.Correct : ListeningAnswerOutcome.Unanswered);
    }

    [Fact]
    public async Task LST_08_Expired_Archived_Attempt_Rejects_Late_Writes_And_Finalizes_On_Recovery()
    {
        var fixture = new ListeningFixture();
        var clock = new ManualListeningClock();
        await using var factory = CreateFactory(fixture, clock);
        using var client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "listening-deadline");
        await fixture.SeedAsync(environment.MigratedConnectionString, owner.Id);
        var recording = fixture.Recording;
        Guid id = (await PrepareAsync(client, owner, recording.RecordingVersionId)).State.AttemptId;
        var active = await ReadAsync<ListeningAttemptStateDto>(client,
            ContentTestData.Send(HttpMethod.Post, $"{AttemptPath(id)}/start", owner, new { }));
        var question = recording.Questions[0];
        (await SaveAsync(client, owner, id, question.AnswerSlotId, question.CorrectOptionId, null)).ShouldBe(HttpStatusCode.OK);

        fixture.Archive();
        clock.Advance(active.DeadlineAt!.Value - clock.GetUtcNow());
        var expired = await ReadAsync<ListeningAttemptStateDto>(client, ContentTestData.Get(AttemptPath(id), owner));
        expired.IsExpired.ShouldBeTrue();
        expired.RemainingMs.ShouldBe(0);
        (await SaveAsync(client, owner, id, question.AnswerSlotId, question.Options[0].Id, null)).ShouldBe(HttpStatusCode.Conflict);
        (await StatusAsync(client, ContentTestData.Get($"{AttemptPath(id)}/audio", owner))).ShouldBe(HttpStatusCode.Conflict);

        var recovered = await PrepareAsync(client, owner, recording.RecordingVersionId);
        recovered.Status.ShouldBe(HttpStatusCode.OK);
        recovered.State.AttemptId.ShouldBe(id);
        recovered.State.Status.ShouldBe(ListeningAttemptStatus.Submitted);
        var result = await SubmitAsync(client, owner, id);
        result.SubmissionReason.ShouldBe(ListeningSubmissionReason.Deadline);
        result.RawScore.ShouldBe(1);
        result.UnansweredCount.ShouldBe(9);
        (await StatusAsync(client, ContentTestData.Get($"{AttemptPath(id)}/audio", owner))).ShouldBe(HttpStatusCode.OK);
    }

    private BandUpApiFactory CreateFactory(ListeningFixture fixture, TimeProvider? clock = null) => new(environment,
        configureServices: services =>
        {
            services.AddSingleton<IListeningContentReader>(fixture);
            services.AddSingleton<IListeningAudioReader>(fixture);
            if (clock is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
            }
        });

    private static string AttemptPath(Guid id) => $"{BasePath}/attempts/{id}";

    private static async Task<(HttpStatusCode Status, ListeningAttemptStateDto State)> PrepareAsync(
        HttpClient client, ContentTestData.TestUser owner, Guid versionId)
    {
        using var request = ContentTestData.Send(HttpMethod.Post, $"{BasePath}/attempts", owner, new { recordingVersionId = versionId });
        using var response = await client.SendAsync(request);
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, (await response.Content.ReadFromJsonAsync<ListeningAttemptStateDto>(JsonOptions))!);
    }

    private static Task<HttpStatusCode> SaveAsync(HttpClient client, ContentTestData.TestUser owner, Guid id,
        Guid slot, Guid? selectedOptionId, string? text) => StatusAsync(client,
        ContentTestData.Send(HttpMethod.Put, $"{AttemptPath(id)}/answers/{slot}", owner, new { selectedOptionId, text }));

    private static Task<ListeningResultDto> SubmitAsync(HttpClient client, ContentTestData.TestUser owner, Guid id) =>
        ReadAsync<ListeningResultDto>(client, ContentTestData.Send(HttpMethod.Post, $"{AttemptPath(id)}/submit", owner, new { }));

    private static async Task<T> ReadAsync<T>(HttpClient client, HttpRequestMessage request)
    {
        using (request)
        using (var response = await client.SendAsync(request))
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
        }
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, HttpRequestMessage request)
    {
        using (request)
        using (var response = await client.SendAsync(request))
        {
            return response.StatusCode;
        }
    }

    private sealed class ManualListeningClock : TimeProvider
    {
        private long _ticks = DateTimeOffset.UtcNow.Ticks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref _ticks, duration.Ticks);
    }
}
