using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed class UserTests(Known library) : IClassFixture<Known>
{
    private readonly Server _server = library.Server;

    [Fact]
    public async Task ASeriesTotalsThePlaysOfAllUsersAndCountsThoseWhoPlayedEveryEpisode()
    {
        var other = await _server.AddUser("other");
        foreach (var episode in new[] { "Harbour Lights S01E01", "Harbour Lights S01E02", "Harbour Lights S01E03", "Long Run S01E01" })
        {
            await _server.Play(library[episode]);
        }

        await _server.Play(library["Long Run S02E01"], other);
        var series = await Series(other);
        Assert.Equal((3, 0, 1), Plays(series["Harbour Lights"]));
        Assert.Equal((2, 1, 0), Plays(series["Long Run"]));
    }

    // Nothing tells a plugin that an account is gone, so the totals have to notice by themselves.
    [Fact]
    public async Task ADeletedAccountStopsCountingTowardTheTotals()
    {
        var leaver = await _server.AddUser("leaver");
        await _server.Play(library["Night Signal (2023)"]);
        await _server.Play(library["Night Signal (2023)"], leaver);
        Assert.Equal((2, 1, 2), Plays((await Films())["Night Signal (2023)"]));
        Assert.Equal(204, await _server.Status(HttpMethod.Delete, "Users/" + leaver.Id));
        Assert.Equal((1, 1, 1), Plays((await Films())["Night Signal (2023)"]));
    }

    // The count was a bitmask once and stopped at sixty-four.
    [Fact]
    public async Task AFilmIsCountedPastSixtyFourAccountsAndASeriesOnlyForThoseWhoPlayedAllOfIt()
    {
        await _server.Play(library["Blue Harbour (2021)"]);

        // One after the other, since Jellyfin gives accounts made at the same time the same internal id.
        var crowd = new List<string>();
        for (var n = 0; n < 65; n++)
        {
            crowd.Add((await _server.Post("Users/New", new { Name = $"crowd{n}" })).GetProperty("Id").GetString()!);
            await Played("Blue Harbour (2021)", crowd[n]);
        }

        await Played("Patchy S01E05", crowd[0]);
        await Played("Patchy S01E05", crowd[^1]);
        await Played("Patchy S01E06", crowd[^1]);
        Assert.Equal((66, 1, 66), Plays((await Films())["Blue Harbour (2021)"]));
        Assert.Equal((3, 0, 1), Plays((await Series())["Patchy"]));

        Task Played(string item, string user) => _server.Post($"UserPlayedItems/{library[item]}?userId={user}");
    }

    [Fact]
    public async Task APlayByAnotherAccountReachesTotalsTheCallerHadAlreadyRead()
    {
        var other = await _server.AddUser("later");
        Assert.Equal((0, 0, 0), Plays((await Films())["Two Part Feature (2019)"]));
        await _server.Play(library["Two Part Feature (2019)"], other);
        Assert.Equal((1, 0, 1), Plays((await Films())["Two Part Feature (2019)"]));
    }

    private static (double Everyone, double Own, double Watchers) Plays(Row row)
        => (row.Number("everyonePlayCount"), row.Number("playCount"), row.Number("everyonePlayed"));

    private Task<Page> Films() => Rows("Movie");

    private Task<Page> Series(User? user = null) => Rows("Series", user);

    private Task<Page> Rows(string mediaType, User? user = null)
        => _server.Items("mediaType=" + mediaType, ["name", "playCount", "everyonePlayCount", "everyonePlayed"], user);
}
