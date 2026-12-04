using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BandUp.Application.Features.Learning;
using BandUp.Domain.Common;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BandUp.Infrastructure.Persistence;

public sealed record ReadingDemoSeedReport(
    int Passages, int Questions, int Lessons, int Examples, int Exercises, int Mappings, int NewRows);

public static class ReadingDemoSeeder
{
    internal const string AuthorEmail = "reading-seed@bandup-demo.invalid";
    private const string AuthorName = "BandUp demo content (unreviewed)";
    // Keep recognizing the original disabled seed author in databases already imported.
    private const string PreviousAuthorName = "BandUp AI-assisted demo content (unreviewed)";
    private const string PackId = "bandup-reading-core-v1";

    public static NpgsqlConnectionStringBuilder RequireLocalDemo(
        string environment, bool optedIn, string? connectionString)
    {
        if (!string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase) || !optedIn)
        {
            throw new InvalidOperationException("The seeder requires Development and explicit --local-demo opt-in.");
        }

        NpgsqlConnectionStringBuilder connection;
        try
        {
            connection = new NpgsqlConnectionStringBuilder(connectionString ?? string.Empty);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("Invalid PostgreSQL connection configuration.");
        }

        if (string.Equals(connection.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            connection.Host = "127.0.0.1";
        }

        if (!IPAddress.TryParse(connection.Host, out IPAddress? host) || !IPAddress.IsLoopback(host)
            || connection.Database is not { } database || !database.StartsWith("bandup_demo_", StringComparison.Ordinal)
            || database.Length <= "bandup_demo_".Length
            || database.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
        {
            throw new InvalidOperationException("Use a loopback PostgreSQL host and a database named bandup_demo_<name>.");
        }

        return connection;
    }

    public static async Task<ReadingDemoSeedReport> RunAsync(string environment, bool optedIn,
        string? connectionString, string json, bool dryRun, CancellationToken ct)
    {
        var connection = RequireLocalDemo(environment, optedIn, connectionString);
        var options = new DbContextOptionsBuilder<BandUpDbContext>().UseNpgsql(connection.ConnectionString, npgsql =>
            npgsql.MigrationsHistoryTable(BandUpDbContext.MigrationsHistoryTable, BandUpDbContext.MigrationsHistorySchema))
            .Options;
        await using var db = new BandUpDbContext(options);
        return await ImportAsync(db, json, dryRun, ct);
    }

    private static async Task<ReadingDemoSeedReport> ImportAsync(
        BandUpDbContext db, string json, bool dryRun, CancellationToken ct)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        };
        Pack pack = JsonSerializer.Deserialize<Pack>(json, options)
            ?? throw new InvalidOperationException("The content package is empty.");
        if (pack is not { SchemaVersion: "bandup-authoring-1.0", PackId: PackId, ReviewStatus: "AI_DRAFT_NOT_HUMAN_REVIEWED" })
        {
            throw new InvalidOperationException("Expected the unreviewed BandUp Reading Core v1 authoring package.");
        }
        Require(pack.Passages.Select(item => item.Title.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()
            == pack.Passages.Length, "duplicate passage titles");
        Require(pack.Lessons.Select(item => item.Title.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()
            == pack.Lessons.Length, "duplicate lesson titles");
        Require(pack.ParaphraseExercises.Select(item => item.Ref).Distinct(StringComparer.Ordinal).Count()
            == pack.ParaphraseExercises.Length, "duplicate exercise references");
        Require(pack.LessonMappings.DefaultMappings.All(item => item.ErrorPattern is null)
            && pack.LessonMappings.PatternMappings.All(item => item.ErrorPattern is not null), "mapping groups");

        if ((await db.Database.GetPendingMigrationsAsync(ct)).Any())
        {
            throw new InvalidOperationException("The demonstration database must already have the current migrations.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Protect nonunique titles and references from concurrent edits while comparing and inserting.
        await db.Database.ExecuteSqlRawAsync(
            """
            LOCK TABLE identity.users, content.passages, content.questions, content.answer_keys,
                learning.lessons, learning.lesson_examples, learning.lesson_map, vocabulary.paraphrase_pairs
            IN SHARE ROW EXCLUSIVE MODE
            """, ct);

        Guid authorId = StableId("author");
        User? author = await db.Users.SingleOrDefaultAsync(user => user.Id == authorId || user.Email == AuthorEmail, ct);
        if (author is null)
        {
            author = WithId(db, User.Create(AuthorEmail, AuthorName,
                new BcryptPasswordHasher().Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(24))),
                DateTimeOffset.UtcNow), "author");
            author.Deactivate();
            db.Users.Add(author);
        }
        else
        {
            Require(author.Id == authorId && author.Email == AuthorEmail
                && (author.DisplayName is AuthorName or PreviousAuthorName)
                && !author.IsActive && author.Role == Role.User, "seed author");
        }

        Dictionary<string, Question> questions = new(StringComparer.Ordinal);
        Dictionary<string, Lesson> lessons = new(StringComparer.Ordinal);
        foreach (var source in pack.Passages)
        {
            var passage = WithId(db, Passage.CreateDraft(source.Title, source.Body, source.SourceNote,
                source.UsageBasis, author.Id), $"passage:{source.Ref}");
            foreach (var item in source.Questions)
            {
                var question = WithId(db, passage.AddQuestion(item.Type, item.Prompt, item.SortOrder), $"question:{item.Ref}");
                question.SetAnswerKey(item.CorrectAnswer, item.AcceptedVariants);
                WithId(db, question.AnswerKey!, $"key:{item.Ref}");
                question.SetExplanation(item.Explanation, item.EvidenceSentence, item.MisleadingSentence, item.UnspecifiedPart);
                Require(question.GetPublicationIssues(requireVerification: false).Count == 0, $"question {item.Ref}");
                questions.Add(item.Ref, question);
            }
            Require(passage.Questions.Count > 0, $"passage {source.Ref}");

            var candidates = await db.Passages.Include(row => row.Questions).ThenInclude(row => row.AnswerKey)
                .Where(row => row.Id == passage.Id || row.Title.Trim().ToLower() == passage.Title.Trim().ToLower())
                .ToListAsync(ct);
            AddOrCheck(db.Passages, candidates, passage, source.Ref, SamePassage);
        }

        foreach (var source in pack.Lessons)
        {
            var lesson = WithId(db, Lesson.CreateDraft(source.Title, source.Body, source.QuestionType, source.SortOrder),
                $"lesson:{source.Ref}");
            foreach (var item in source.Examples)
            {
                WithId(db, lesson.AddExample(item.EvidenceSentence, item.Paraphrase, item.SortOrder),
                    $"example:{source.Ref}:{item.SortOrder}");
            }
            Require(lesson.Examples.Count > 0 && lesson.Examples.Select(item => item.Id).Distinct().Count() == lesson.Examples.Count,
                $"lesson {source.Ref}");
            lessons.Add(source.Ref, lesson);
            var candidates = await db.Lessons.Include(row => row.Examples)
                .Where(row => row.Id == lesson.Id || row.Title.Trim().ToLower() == lesson.Title.Trim().ToLower())
                .ToListAsync(ct);
            AddOrCheck(db.Lessons, candidates, lesson, source.Ref, SameLesson);
        }

        foreach (var source in pack.ParaphraseExercises)
        {
            Guid? questionId = source.QuestionRef is { } questionRef ? questions[questionRef].Id : null;
            Guid? lessonId = source.LessonRef is { } lessonRef ? lessons[lessonRef].Id : null;
            var pair = WithId(db, ParaphrasePair.CreateExerciseDraft(author.Id, source.SourceSentence,
                source.EquivalentSentence, source.DistractorOne, source.DistractorTwo, source.ExerciseExplanation,
                questionId, lessonId), $"exercise:{source.Ref}");
            var candidates = await db.ParaphrasePairs.Where(row => row.Id == pair.Id
                    || (questionId != null && row.QuestionId == questionId)
                    || (row.SourceSentence == pair.SourceSentence && row.EquivalentSentence == pair.EquivalentSentence))
                .ToListAsync(ct);
            AddOrCheck(db.ParaphrasePairs, candidates, pair, source.Ref, SamePair);
        }

        var mappings = pack.LessonMappings.DefaultMappings.Concat(pack.LessonMappings.PatternMappings).ToArray();
        Require(mappings.Select(item => (item.QuestionType, item.ErrorPattern)).Distinct().Count() == mappings.Length,
            "duplicate mapping keys");
        foreach (var mapping in mappings)
        {
            var lesson = lessons[mapping.LessonRef];
            string? pattern = mapping.ErrorPattern?.ToString();
            Require(lesson.QuestionType == mapping.QuestionType && (mapping.ErrorPattern is not { } error
                || LessonRecommendationPolicy.SupportsPattern(mapping.QuestionType, error)), "invalid lesson mapping");
            var map = WithId(db, LessonMap.Create(lesson, pattern), $"mapping:{mapping.QuestionType}:{pattern}");
            var candidates = await db.LessonMaps.Where(row => row.Id == map.Id ||
                (row.QuestionType == map.QuestionType && row.ErrorPattern == pattern)).ToListAsync(ct);
            // These rows are inactive until a reviewer publishes their target lessons.
            AddOrCheck(db.LessonMaps, candidates, map, $"mapping {mapping.QuestionType}/{pattern}",
                (current, expected) => current.QuestionType == expected.QuestionType
                    && current.ErrorPattern == expected.ErrorPattern && current.LessonId == expected.LessonId);
        }

        int added = db.ChangeTracker.Entries().Count(entry => entry.State == EntityState.Added);
        if (!dryRun)
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        return new(pack.Passages.Length, questions.Count, lessons.Count, lessons.Values.Sum(lesson => lesson.Examples.Count),
            pack.ParaphraseExercises.Length, mappings.Length, added);
    }

    private static Guid StableId(string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"BandUp:local-demo:{PackId}:{key}")).AsSpan(0, 16));

    private static T WithId<T>(BandUpDbContext db, T entity, string key) where T : Entity
    {
        db.Entry(entity).Property(item => item.Id).CurrentValue = StableId(key);
        return entity;
    }

    private static void AddOrCheck<T>(DbSet<T> set, List<T> candidates, T expected, string reference, Func<T, T, bool> matches)
        where T : Entity
    {
        if (candidates.Count == 0)
        {
            set.Add(expected);
            return;
        }

        Require(candidates.Count == 1 && candidates[0].Id == expected.Id && matches(candidates[0], expected), reference);
    }

    private static bool SamePassage(Passage a, Passage b) =>
        a.CreatedBy == b.CreatedBy && a.Version == b.Version && a.PreviousVersionId == b.PreviousVersionId
        && (a.Title, a.Body, a.SourceNote, a.UsageBasis) == (b.Title, b.Body, b.SourceNote, b.UsageBasis)
        && a.Questions.OrderBy(q => q.Id).Select(QuestionContent)
            .SequenceEqual(b.Questions.OrderBy(q => q.Id).Select(QuestionContent), StringComparer.Ordinal);

    private static string QuestionContent(Question question) => JsonSerializer.Serialize(new
    {
        question.Id,
        question.Type,
        question.Prompt,
        question.SortOrder,
        question.Explanation,
        question.EvidenceSentence,
        question.UnspecifiedPart,
        question.MisleadingSentence,
        KeyId = question.AnswerKey?.Id,
        CorrectAnswer = question.AnswerKey?.CorrectAnswer,
        AcceptedVariants = question.AnswerKey?.AcceptedVariants,
    });

    private static bool SameLesson(Lesson a, Lesson b) =>
        (a.Title, a.Body, a.QuestionType, a.SortOrder) == (b.Title, b.Body, b.QuestionType, b.SortOrder)
        && a.Examples.OrderBy(e => e.Id).Select(ExampleContent)
            .SequenceEqual(b.Examples.OrderBy(e => e.Id).Select(ExampleContent));

    private static (Guid, string, string, int) ExampleContent(LessonExample item) =>
        (item.Id, item.EvidenceSentence, item.Paraphrase, item.SortOrder);

    private static bool SamePair(ParaphrasePair a, ParaphrasePair b) =>
        (a.CreatedBy, a.QuestionId, a.LessonId, a.SourceSentence, a.EquivalentSentence,
            a.DistractorOne, a.DistractorTwo, a.ExerciseExplanation) ==
        (b.CreatedBy, b.QuestionId, b.LessonId, b.SourceSentence, b.EquivalentSentence,
            b.DistractorOne, b.DistractorTwo, b.ExerciseExplanation);

    private static void Require(bool condition, string reference)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Conflicting or invalid seed data for {reference}.");
        }
    }

    private sealed record Pack(string SchemaVersion, string PackId, string ReviewStatus, PassageInput[] Passages,
        LessonInput[] Lessons, ExerciseInput[] ParaphraseExercises, MappingInputs LessonMappings);
    private sealed record PassageInput(string Ref, string Title, string Body, string SourceNote, string UsageBasis,
        QuestionInput[] Questions);
    private sealed record QuestionInput(string Ref, QuestionType Type, string Prompt, int SortOrder, string CorrectAnswer,
        string[] AcceptedVariants, string Explanation, string? EvidenceSentence = null, string? MisleadingSentence = null,
        string? UnspecifiedPart = null);
    private sealed record LessonInput(string Ref, string Title, string Body, QuestionType QuestionType, int SortOrder,
        ExampleInput[] Examples);
    private sealed record ExampleInput(int SortOrder, string EvidenceSentence, string Paraphrase);
    private sealed record ExerciseInput(string Ref, string SourceSentence, string EquivalentSentence, string DistractorOne,
        string DistractorTwo, string ExerciseExplanation, string? QuestionRef = null, string? LessonRef = null);
    private sealed record MappingInputs(MappingInput[] DefaultMappings, MappingInput[] PatternMappings);
    private sealed record MappingInput(QuestionType QuestionType, string LessonRef, ReadingErrorPattern? ErrorPattern = null);
}
