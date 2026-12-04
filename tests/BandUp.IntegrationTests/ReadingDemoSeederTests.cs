using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class ReadingDemoSeederTests(BandUpTestEnvironment environment)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dry_Run_Leaves_No_Rows_And_Repeat_Import_Preserves_All_Draft_Records()
    {
        string connection = await CreateDemoDatabaseAsync();
        Assert.Equal(11, (await ImportAsync(connection, dryRun: true)).NewRows);
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        Assert.False(await db.Passages.AnyAsync(Ct));
        Assert.False(await db.Users.AnyAsync(user => user.Email == ReadingDemoSeeder.AuthorEmail, Ct));

        var result = await ImportAsync(connection);
        Assert.Equal(new ReadingDemoSeedReport(1, 2, 1, 1, 1, 2, 11), result);
        var passage = await db.Passages.Include(item => item.Questions).ThenInclude(item => item.AnswerKey).SingleAsync(Ct);
        var question = Assert.Single(passage.Questions, item => item.Type == QuestionType.SentenceCompletion);
        var notGiven = Assert.Single(passage.Questions, item => item.Type == QuestionType.TrueFalseNotGiven);
        var author = await db.Users.SingleAsync(user => user.Id == passage.CreatedBy, Ct);
        var lesson = await db.Lessons.Include(item => item.Examples).SingleAsync(Ct);
        var maps = await db.LessonMaps.ToListAsync(Ct);
        var pair = await db.ParaphrasePairs.SingleAsync(Ct);
        Assert.False(author.IsActive);
        Assert.Equal(ReadingDemoSeeder.AuthorEmail, author.Email);
        Assert.Equal(PassageStatus.Draft, passage.Status);
        Assert.Equal(Passage.DefaultDurationMinutes, passage.DurationMinutes);
        Assert.Null(passage.PhotoId);
        Assert.Equal("nests", question.AnswerKey!.CorrectAnswer);
        Assert.Equal("a nest", Assert.Single(question.AnswerKey.AcceptedVariants));
        Assert.Equal("The text names what birds build.", question.Explanation);
        Assert.Equal("Birds build nests.", question.EvidenceSentence);
        Assert.False(question.AnswerKey.IsVerified);
        Assert.Equal("Not Given", notGiven.AnswerKey!.CorrectAnswer);
        Assert.Equal("The size of the nests.", notGiven.UnspecifiedPart);
        Assert.Equal("Birds build nests.", notGiven.MisleadingSentence);
        Assert.Null(notGiven.EvidenceSentence);
        Assert.Equal(LessonStatus.Draft, lesson.Status);
        Assert.Null(lesson.PhotoId);
        Assert.Equal("Birds make nests.", Assert.Single(lesson.Examples).Paraphrase);
        Assert.All(maps, map => Assert.Equal(lesson.Id, map.LessonId));
        Assert.Single(maps, map => map.ErrorPattern == "IncorrectCompletion");
        Assert.Equal(question.Id, pair.QuestionId);
        Assert.Equal(lesson.Id, pair.LessonId);
        Assert.Equal(ParaphrasePairStatus.Draft, pair.Status);
        Assert.Null(pair.TrainerApprovedBy);
        Assert.False(await db.ReviewItems.AnyAsync(Ct));

        Assert.Equal(result with { NewRows = 0 }, await ImportAsync(connection));
        Assert.Equal(passage.Id, await db.Passages.Select(item => item.Id).SingleAsync(Ct));
        Assert.Equal(pair.Id, await db.ParaphrasePairs.Select(item => item.Id).SingleAsync(Ct));
    }

    [Fact]
    public async Task Conflicting_Content_Is_Preserved()
    {
        string connection = await CreateDemoDatabaseAsync();
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        var existing = Lesson.CreateDraft("Bird vocabulary", "An unrelated lesson.", QuestionType.SentenceCompletion, 1);
        db.Lessons.Add(existing);
        await db.SaveChangesAsync(Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ImportAsync(connection));
        Assert.Contains("L1", error.Message);
        Assert.Equal("An unrelated lesson.", await db.Lessons.Select(item => item.Body).SingleAsync(Ct));
        Assert.False(await db.Passages.AnyAsync(Ct));
        Assert.False(await db.Users.AnyAsync(user => user.Email == ReadingDemoSeeder.AuthorEmail, Ct));
    }

    [Fact]
    public async Task An_Occupied_Mapping_Is_Not_Replaced()
    {
        string connection = await CreateDemoDatabaseAsync();
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        var unrelated = Lesson.CreateDraft("Existing mapped lesson", "Preserve this content.",
            QuestionType.SentenceCompletion, 1);
        unrelated.AddExample("Birds build nests.", "Birds make nests.", 1);
        unrelated.Publish();
        db.AddRange(unrelated, LessonMap.Create(unrelated));
        await db.SaveChangesAsync(Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ImportAsync(connection));
        Assert.Contains("mapping SentenceCompletion", error.Message);
        Assert.Equal(unrelated.Id, await db.LessonMaps.Select(map => map.LessonId).SingleAsync(Ct));
        Assert.False(await db.Passages.AnyAsync(Ct));
        Assert.False(await db.Users.AnyAsync(user => user.Email == ReadingDemoSeeder.AuthorEmail, Ct));
    }

    [Fact]
    public async Task Commit_Failure_Rolls_Back_The_Entire_Import()
    {
        string connection = await CreateDemoDatabaseAsync();
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE FUNCTION public.reject_demo_seed() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'fixture commit failure' USING ERRCODE = '23514';
            END;
            $$;
            CREATE CONSTRAINT TRIGGER reject_demo_seed AFTER INSERT ON learning.lesson_map
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.reject_demo_seed();
            """, Ct);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => ImportAsync(connection));
        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.False(await db.Users.AnyAsync(user => user.Email == ReadingDemoSeeder.AuthorEmail, Ct));
        Assert.False(await db.Passages.AnyAsync(Ct));
        Assert.False(await db.Questions.AnyAsync(Ct));
        Assert.False(await db.AnswerKeys.AnyAsync(Ct));
        Assert.False(await db.Lessons.AnyAsync(Ct));
        Assert.False(await db.LessonExamples.AnyAsync(Ct));
        Assert.False(await db.LessonMaps.AnyAsync(Ct));
        Assert.False(await db.ParaphrasePairs.AnyAsync(Ct));
    }

    [Theory]
    [InlineData("Production", true, "127.0.0.1", "bandup_demo_test")]
    [InlineData("Staging", true, "127.0.0.1", "bandup_demo_test")]
    [InlineData("Development", false, "127.0.0.1", "bandup_demo_test")]
    [InlineData("Development", true, "192.0.2.1", "bandup_demo_test")]
    [InlineData("Development", true, "localhost,example.test", "bandup_demo_test")]
    [InlineData("Development", true, "127.0.0.1", "bandup")]
    public async Task Target_Guard_Rejects_Ineligible_Configurations(
        string hostingEnvironment, bool optedIn, string host, string database)
    {
        var connection = new NpgsqlConnectionStringBuilder { Host = host, Database = database, Username = "test" };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ReadingDemoSeeder.RunAsync(hostingEnvironment, optedIn, connection.ConnectionString, Fixture, false, Ct));
    }

    private static Task<ReadingDemoSeedReport> ImportAsync(string connection, bool dryRun = false) =>
        ReadingDemoSeeder.RunAsync("Development", optedIn: true, connection, Fixture, dryRun, Ct);

    private async Task<string> CreateDemoDatabaseAsync()
    {
        string database = $"bandup_demo_test_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(environment.MigratedConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync(Ct);
        }

        string connection = new NpgsqlConnectionStringBuilder(environment.MigratedConnectionString)
        {
            Database = database,
        }.ConnectionString;
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        await db.Database.MigrateAsync(Ct);
        return connection;
    }

    private const string Fixture =
        """
        {
          "schemaVersion": "bandup-authoring-1.0",
          "packId": "bandup-reading-core-v1",
          "reviewStatus": "AI_DRAFT_NOT_HUMAN_REVIEWED",
          "passages": [{
            "ref": "P01", "title": "Birds", "body": "Birds build nests.",
            "sourceNote": "Fictional practice.", "usageBasis": "Original",
            "questions": [{
              "ref": "P01-Q01", "type": "SentenceCompletion", "prompt": "Birds build _____.", "sortOrder": 1,
              "correctAnswer": "nests", "acceptedVariants": ["a nest"], "explanation": "The text names what birds build.",
              "evidenceSentence": "Birds build nests."
            }, {
              "ref": "P01-Q02", "type": "TrueFalseNotGiven", "prompt": "The nests are small.", "sortOrder": 2,
              "correctAnswer": "Not Given", "acceptedVariants": [], "explanation": "The text omits size.",
              "unspecifiedPart": "The size of the nests.", "misleadingSentence": "Birds build nests."
            }]
          }],
          "lessons": [{
            "ref": "L1", "title": "Bird vocabulary", "body": "Compare the phrases.",
            "questionType": "SentenceCompletion", "sortOrder": 1,
            "examples": [{"sortOrder": 1, "evidenceSentence": "Birds build nests.", "paraphrase": "Birds make nests."}]
          }],
          "lessonMappings": {
            "defaultMappings": [{"questionType": "SentenceCompletion", "lessonRef": "L1"}],
            "patternMappings": [{"questionType": "SentenceCompletion", "lessonRef": "L1", "errorPattern": "IncorrectCompletion"}]
          },
          "paraphraseExercises": [{
            "ref": "T1", "questionRef": "P01-Q01", "lessonRef": "L1", "sourceSentence": "Birds build nests.",
            "equivalentSentence": "Birds make nests.", "distractorOne": "Birds abandon nests.",
            "distractorTwo": "Birds build boats.", "exerciseExplanation": "Build means make here."
          }]
        }
        """;
}
