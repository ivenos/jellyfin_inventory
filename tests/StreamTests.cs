using System.Text.RegularExpressions;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<LargerReading>]
public sealed partial class StreamTests(Larger larger)
{
    private readonly Server _server = larger.Server;

    [Fact]
    public async Task AnInterlacedEpisodeIsInAClassOfItsOwnWhichItsShowTakesAsTheLowest()
    {
        var page = await _server.Items("mediaType=Series&search=Field Order", ["name", "quality"]);
        Assert.Equal(
            [
                "Field Order: 1080i+", "Field Order S01E01: 1080p", "Field Order S01E02: 1080i", "Field Order S01E03: 1080p",
                "Field Order S01E04: 1080p", "Field Order S01E05: 1080p", "Season 1: 1080i+"
            ],
            page.Rows.Select(r => $"{r.Name}: {r.Text("quality")}"));
    }

    [Fact]
    public async Task ADolbyVisionRangeHasTheNamePeopleKnowInTheTableAFilterAndAnExport()
    {
        string[] names = ["Dolby Vision (HDR10)", "Dolby Vision (HLG)", "Dolby Vision"];
        var query = "mediaType=Series&level=Episode" + Filter.Of(("videoRange", "contains", "dolby vision"));
        var page = await _server.Items(query, ["name", "videoRange", "dolbyVision"]);
        Assert.Equal(["Field Order S01E03", "Field Order S01E04", "Field Order S01E05"], page.Names);
        Assert.Equal(names, page.Rows.Select(r => r.Text("videoRange")));
        Assert.All(page.Rows, r => Assert.StartsWith("Dolby Vision", r.Text("dolbyVision"), StringComparison.Ordinal));

        var csv = await _server.Csv(query, ["name", "videoRange"]);
        Assert.Equal(["HDR", .. names], csv.Select(r => r[1]));
    }

    [Fact]
    public async Task ARuntimePastADayIsWrittenInHoursPast24InAnOds()
    {
        var ods = await _server.Ods("mediaType=Series&level=Episode&search=Overnight", ["name", "duration"]);
        var cell = ods.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "time-value"));
        Assert.Equal("PT25H", Hours().Match(cell.Attributes().Single(a => a.Name.LocalName == "time-value").Value).Value);
        Assert.Equal("25:00:00", cell.Value);
    }

    [Fact]
    public async Task AContainerIsTheOneNameTheFileGoesBy()
    {
        var page = await _server.Items("mediaType=Movie&search=Late Arrival", ["name", "container"]);
        Assert.Equal(["mkv", "mp4", "m4v"], page.Rows.Select(r => r.Text("container")));
    }

    [Fact]
    public async Task AStrmWeighsNothingSinceItsFileIsOnlyAnAddress()
    {
        var page = await _server.Items("mediaType=Movie&search=Late Stream", ["name", "size"]);
        Assert.True(page["Late Stream (2025)"].Empty("size"));
    }

    [Fact]
    public async Task ADvdFolderWeighsEveryFileOfTheDiscAndTakesNoRateFromTheRuntimeOfOne()
    {
        var disc = (await _server.Items("mediaType=Movie", ["name", "size", "duration", "sizePerHour", "quality"]))["Disc Rip (2001)"];
        Assert.Equal("576p", disc.Text("quality"));
        Assert.Equal(_server.Bytes("movies/Disc Rip (2001)/VIDEO_TS", "*"), disc.Number("size"));
        Assert.False(disc.Empty("duration"));
        Assert.True(disc.Empty("sizePerHour"));
    }

    [Fact]
    public async Task ABluRayFolderWeighsEveryFileOfTheDisc()
        => Assert.Equal(_server.Bytes("movies/Blue Rip (2002)", "*"), (await _server.Items("mediaType=Movie", ["name", "size"]))["Blue Rip (2002)"].Number("size"));

    [Fact]
    public async Task AFilmWithoutAPictureStillCountsItsSubtitles()
    {
        var film = (await _server.Items("mediaType=Movie&search=Radio Play", ["name", "videoCodec", "subtitleTracks", "subtitleLanguages"])).Rows.Single();
        Assert.True(film.Empty("videoCodec"));
        Assert.Equal(1, film.Number("subtitleTracks"));
        Assert.Equal("eng", film.Text("subtitleLanguages"));
    }

    [GeneratedRegex("^PT[0-9]+H")]
    private static partial Regex Hours();
}
