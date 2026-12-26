using BandUp.Infrastructure.Listening;
using BandUp.Application.Features.Listening.Admin;
using Newtonsoft.Json.Linq;
using Shouldly;
namespace BandUp.UnitTests.Features.Listening;

public sealed class ListeningAudioStorageTests
{
    [Fact]
    public void Retry_Requests_Private_Video_Resource_With_Actual_Media_Metadata()
    {
        var request = new ListeningAudioResourceParams("bandup/listening/test");
        request.Type.ShouldBe("authenticated"); request.ResourceType.ShouldBe(CloudinaryDotNet.Actions.ResourceType.Video);
        request.ToParamsDictionary()["media_metadata"].ShouldBe(true);
    }
    [Fact]
    public void Empty_Video_Metadata_Object_Is_Valid_For_Audio_Only_M4a()
    {
        var info = CloudinaryListeningAudioStorage.ReadInspection(JObject.Parse("""
            { "format": "m4a", "bytes": 12000, "duration": 3.540146,
              "is_audio": true, "audio": { "codec": "aac" }, "video": {} }
            """));
        info.Format.ShouldBe("m4a"); info.DurationMs.ShouldBe(3541); info.SizeBytes.ShouldBe(12000);
    }
    [Theory]
    [InlineData("{}")]
    [InlineData("{ 'format': 'mp3', 'bytes': 10, 'duration': 1, 'is_audio': true }")]
    [InlineData("{ 'format': 'm4a', 'bytes': 10, 'duration': 1, 'audio': { 'codec': 'aac' }, 'video': { 'codec': 'h264' } }")]
    [InlineData("{ 'format': 'm4a', 'bytes': 10, 'duration': 901, 'audio': { 'codec': 'aac' }, 'video': {} }")]
    public void Incomplete_Or_Video_Metadata_Cannot_Pass_Audio_Reinspection(string json) =>
        Should.Throw<ListeningStorageException>(() => CloudinaryListeningAudioStorage.ReadInspection(JObject.Parse(json)));
}
