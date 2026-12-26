using System.Text.Json;
using System.Text.Json.Serialization;
using BandUp.Application;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Learner;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;

namespace BandUp.UnitTests.Features.Listening;

public sealed class ListeningCatalogTests
{
    private readonly ICurrentUser _actor = Substitute.For<ICurrentUser>();
    private readonly IListeningContentReader _content = Substitute.For<IListeningContentReader>();

    public ListeningCatalogTests()
    {
        _actor.IsAuthenticated.Returns(true);
        _actor.UserId.Returns(Guid.NewGuid());
    }

    [Fact]
    public async Task LST_01_Published_Catalog_Uses_The_Shared_Read_Contract_And_Filter()
    {
        var recording = ListeningTestContent.Create();
        var page = new PageRequest(2, PageRequest.MaxPageSize);
        ListeningRecordingSummary summary = new(recording.RecordingId, recording.RecordingVersionId,
            recording.Title, recording.Part, recording.CoverImageId, recording.Audio.DurationMs, recording.Questions.Count);
        var expected = PagedResult<ListeningRecordingSummary>.Create([summary], page, 101);
        _content.ListPublishedAsync(page, 2, CancellationToken.None).Returns(expected);

        var result = await new ListListeningRecordingsHandler(_actor, _content)
            .HandleAsync(new(2, 999, 2), CancellationToken.None);

        result.Value.ShouldBe(expected);
        await _content.Received(1).ListPublishedAsync(page, 2, CancellationToken.None);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(null, true)]
    public void LST_01_Part_Filter_Is_Optional_But_Must_Be_Valid(int? part, bool expected) =>
        new ListListeningRecordingsValidator().Validate(new ListListeningRecordingsQuery(Part: part)).IsValid.ShouldBe(expected);

    [Fact]
    public async Task LST_01_Preparation_Dto_Contains_Only_Exam_Visible_Question_Data()
    {
        var source = ListeningTestContent.Create();
        _content.GetPublishedAsync(source.RecordingVersionId, CancellationToken.None)
            .Returns(source with { Questions = source.Questions.Reverse().ToArray() });

        var result = await new GetListeningRecordingHandler(_actor, _content)
            .HandleAsync(new(source.RecordingVersionId), CancellationToken.None);

        result.Value.Questions.Select(question => question.Number).ShouldBe(Enumerable.Range(1, 10));
        result.Value.Questions[0].Options.Count.ShouldBe(3);
        result.Value.Questions[1].Instruction.ShouldBe("Write ONE NUMBER ONLY.");
        result.Value.DurationMs.ShouldBe(source.Audio.DurationMs);

        var settings = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        settings.Converters.Add(new JsonStringEnumConverter());
        string json = JsonSerializer.Serialize(result.Value, settings);
        using var document = JsonDocument.Parse(json);
        document.RootElement.TryGetProperty("transcript", out _).ShouldBeFalse();
        document.RootElement.TryGetProperty("audio", out _).ShouldBeFalse();
        foreach (var question in document.RootElement.GetProperty("questions").EnumerateArray())
        {
            question.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
                .ShouldBe(new[] { "answerSlotId", "instruction", "number", "options", "prompt", "type", "wordLimit" });
        }

        json.ShouldNotContain(source.Questions[0].Explanation);
    }

    [Theory]
    [InlineData(ListeningRecordingStatus.Draft)]
    [InlineData(ListeningRecordingStatus.Archived)]
    public async Task LST_01_Nonpublished_Content_Cannot_Be_Used_For_Preparation(ListeningRecordingStatus status)
    {
        var source = ListeningTestContent.Create();
        _content.GetPublishedAsync(source.RecordingVersionId, CancellationToken.None).Returns(source with { Status = status });
        var result = await new GetListeningRecordingHandler(_actor, _content)
            .HandleAsync(new(source.RecordingVersionId), CancellationToken.None);
        result.Error!.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task LST_01_Unwired_Content_Reports_Unavailable_And_Anonymous_Callers_Are_Rejected()
    {
        var result = await new ListListeningRecordingsHandler(_actor).HandleAsync(new(), CancellationToken.None);
        result.Error!.Code.ShouldBe("LISTENING_CONTENT_UNAVAILABLE");
        _actor.IsAuthenticated.Returns(false);
        (await new ListListeningRecordingsHandler(_actor, _content).HandleAsync(new(), CancellationToken.None))
            .Error!.Type.ShouldBe(ErrorType.Unauthorized);
        (await new GetListeningRecordingHandler(_actor, _content).HandleAsync(new(Guid.NewGuid()), CancellationToken.None))
            .Error!.Type.ShouldBe(ErrorType.Unauthorized);
        _content.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task LST_01_Handler_Scan_Resolves_Catalog_Before_Admin_Registers_Its_Reader()
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped<ICurrentUser>(_ => _actor);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var handler = scope.ServiceProvider.GetRequiredService<
            IQueryHandler<ListListeningRecordingsQuery, PagedResult<ListeningRecordingSummary>>>();
        var result = await handler.HandleAsync(new(), CancellationToken.None);

        result.Error!.Code.ShouldBe("LISTENING_CONTENT_UNAVAILABLE");
    }
}
