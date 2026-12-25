using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// The library with the kinds of files the shared one lacks, among them music videos and home videos.
/// </summary>
public class Larger(Library library) : Fresh(library)
{
    protected override async Task Arrange()
    {
        const string Hd = "shows/Harbour Lights (2022)/Season 01/Harbour Lights S01E01.mkv";
        const string Small = "movies/Double Cut (2022)/Double Cut (2022).mkv";
        const string Short = "shows/Long Run (2020)/Season 02/Long Run S02E01.mkv";

        Server.Copy(Small, "movies/Late Arrival 2 (2025)/Late Arrival 2 (2025).mkv");
        Server.Copy("spare/Late Arrival 10 (2025)", "movies/Late Arrival 10 (2025)");
        Server.Copy("spare/Late Arrival 11 (2025)", "movies/Late Arrival 11 (2025)");
        Server.Copy("spare/Disc Rip (2001)", "movies/Disc Rip (2001)");
        Server.Copy("spare/Blue Rip (2002)", "movies/Blue Rip (2002)");
        Server.Copy("spare/Radio Play (2003).mkv", "movies/Radio Play (2003)/Radio Play (2003).mkv");
        Server.Write("movies/Radio Play (2003)/Radio Play (2003).en.srt", "1\n00:00:00,000 --> 00:00:02,000\nHello\n\n");
        Server.Write("movies/Late Stream (2025)/Late Stream (2025).strm", "http://127.0.0.1:9/late-stream.mkv\n");

        Server.Copy(Hd, "movies/Late Cut (2025)/Late Cut (2025) - [1080p].mkv");
        Server.Copy(Small, "movies/Late Cut (2025)/Late Cut (2025) - [360p].mkv");
        Server.Copy(Hd, "movies/Other Cut (2025)/Other Cut (2025) - [1080p].mkv");
        Server.Copy(Small, "movies/Other Cut (2025)/Other Cut (2025) - [360p].mkv");
        Server.Write("movies/Other Cut (2025)/movie.nfo", "<movie><title>Renamed Cut</title></movie>");
        foreach (var file in new[] { "1080p - Part 1", "1080p - Part 2", "720p" })
        {
            Server.Copy(Short, $"movies/Film Halves (2022)/Film Halves (2022) - {file}.mkv");
        }

        Server.Copy(Hd, "movies/Letters (2012)/Letters (2012).mkv");
        Server.Copy(Short, "movies/Letters (2012)/Letters (2012) - 720p - part a.mkv");
        Server.Copy(Short, "movies/Letters (2012)/Letters (2012) - 720p - part b.mkv");

        Server.Copy(Hd, "shows/Twin Cut (2024)/Season 01/Twin Cut S01E01.mkv");
        Server.Copy("shows/Long Run (2020)/Season 01/Long Run S01E01.mkv", "shows/Twin Cut (2024)/Season 01/Twin Cut S01E01 - Season 1 Remux.mkv");

        Server.Copy(Hd, "shows/Field Order (2021)/Season 01/Field Order S01E01.mkv");
        foreach (var file in new[] { "S01E02.mkv", "S01E03.mp4", "S01E04.mp4", "S01E05.mp4" })
        {
            Server.Copy("spare/Field Order " + file, "shows/Field Order (2021)/Season 01/Field Order " + file);
        }

        Server.Copy("spare/Overnight Feed S01E01.mkv", "shows/Overnight Feed (2021)/Season 01/Overnight Feed S01E01.mkv");
        for (var episode = 1; episode <= 5; episode++)
        {
            Server.Copy($"spare/Spelled Out S01E0{episode}.mkv", $"shows/Spelled Out (2021)/Season 01/Spelled Out S01E0{episode}.mkv");
        }

        Server.Copy(Hd, "musicvideos/Signal Song/Signal Song - 1080p.mkv");
        Server.Copy(Small, "musicvideos/Signal Song/Signal Song - 360p.mkv");
        Server.Copy(Small, "musicvideos/Echo Song.mkv");
        foreach (var clip in new[] { "Signal Song/Signal Song - 1080p", "Signal Song/Signal Song - 360p", "Echo Song" })
        {
            Server.Write($"musicvideos/{clip}.nfo", "<musicvideo><artist>Test Band</artist><imdbid>tt0000777</imdbid></musicvideo>");
        }

        Server.Copy(Hd, "photos/Harbour Walk.mkv");
        Server.Copy(Small, "photos/Quay Walk.mkv");
        Server.Copy("audiobooks/Ada Author/Disc Book/CD1", "audiobooks/Disc １");
        Server.Copy("music/The Fixtures/Test Pattern", "music/The Fixtures/Two Discs/CD1");
        Server.Copy("music/The Fixtures/Test Pattern", "music/The Fixtures/Two Discs/Part 2");
        Server.Copy("spare/Volume 1 (2001)", "music/The Fixtures/Volume 1 (2001)");

        await Server.AddLibrary("Clips", "musicvideos", "/media/musicvideos");
        await Server.Scan();
        foreach (var walk in (await Server.Items("mediaType=Video")).Rows)
        {
            await Server.Edit(walk.Id, new() { ["ProviderIds"] = new { Imdb = "tt0000888" } });
        }

        foreach (var album in (await Server.Items("mediaType=MusicAlbum")).Rows.Where(r => r.Name == "Test Pattern"))
        {
            await Server.Edit(album.Id, new() { ["ProviderIds"] = new { MusicBrainzAlbum = "5e8c2f6a-0000-4000-8000-000000000008" } });
        }
    }
}

/// <summary>
/// The tests that leave the larger library as it is, which share one server.
/// </summary>
[CollectionDefinition]
public sealed class LargerReading : ICollectionFixture<Larger>;
