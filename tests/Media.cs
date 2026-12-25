using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// Makes the files of the test library with the ffmpeg of the Jellyfin image.
/// </summary>
public sealed class Media(string folder)
{
    private const string Hdr10 = "hevc_metadata=colour_primaries=9:transfer_characteristics=16:matrix_coefficients=9";

    private const string Hlg = "hevc_metadata=colour_primaries=9:transfer_characteristics=18:matrix_coefficients=9";

    private string _container = string.Empty;

    public async Task Make()
    {
        Directory.CreateDirectory(folder);
        _container = await Tool.Container(Tool.Image, ["--init", "-v", folder + ":/media", "--entrypoint", "sleep"], "infinity");
        try
        {
            await Movies();
            await Shows();
            await Pictures();
            await Music();
            await Audiobooks();
            await Spare();
        }
        finally
        {
            await Tool.Run("docker", "rm", "-fv", _container);
        }

        Book("books/The Fixture Manual.epub", "The Fixture Manual");
        Book("shelf/The Second Shelf.epub", "The Second Shelf");
    }

    private async Task Movies()
    {
        // 24000/1001 is kept as 23.976025, which is not the 23.976 anyone types.
        await Film("movies/Blue Harbour (2021)/Blue Harbour (2021).mkv", "1920x1080", 20, 440, "24000/1001", crf: 30);
        Write("movies/Blue Harbour (2021)/Blue Harbour (2021).nfo", "<movie><genre>Mystery</genre><genre>Drama</genre></movie>");
        await Film("movies/Blue Harbour (2021)/behind the scenes/Making Of.mkv", "320x240", 2, rate: "10");

        // HDR10 has to go into the bitstream; the muxer-level color flags do not survive here.
        await Encode(
            "movies/Night Signal (2023)/Night Signal (2023).mkv",
            [.. Picture("3840x2160", "24", 15), .. Tone(300, 15), "-c:v", "libx265", "-preset", "ultrafast", "-crf", "32", "-pix_fmt", "yuv420p10le", "-x265-params", "pools=2:frame-threads=1", "-bsf:v", Hdr10, "-c:a", "eac3", "-ac", "6", "-b:a", "640k"]);

        // A title a spreadsheet would evaluate rather than print, filmed upright.
        await Film("movies/=Formula Trap (2024)/=Formula Trap (2024).mkv", "240x320", 2, rate: "10");

        // A name a CSV has to quote and an XML has to escape. Cropped to scope, which leaves a 1080p film shorter than 1080 lines.
        await Film("movies/Ärger, \"Quoted\" & <Mövie> (2018)/Ärger, \"Quoted\" & <Mövie> (2018).mkv", "1920x800", 2, rate: "10");

        // The file named after the folder is the film, and the second cut beside it is split in two.
        await Film("movies/Double Cut (2022)/Double Cut (2022).mkv", "640x360", 5, 500);
        await Film("movies/Double Cut (2022)/Double Cut (2022) - 720p - part1.mkv", "1280x720", 3, 500, crf: 34);
        await Film("movies/Double Cut (2022)/Double Cut (2022) - 720p - part2.mkv", "1280x720", 2, 500, crf: 34);

        // Here the film itself is the split one, beside a second cut in one file.
        await Film("movies/Two Cuts (2019)/Two Cuts (2019) - part1.mkv", "640x360", 6, 500);
        await Film("movies/Two Cuts (2019)/Two Cuts (2019) - part2.mkv", "640x360", 4, 500);
        await Film("movies/Two Cuts (2019)/Two Cuts (2019) - Directors Cut.mkv", "1280x720", 6, 500, crf: 34);

        await Film("movies/Two Part Feature (2019)/Two Part Feature (2019) - part1.mkv", "640x360", 6, 500);
        await Film("movies/Two Part Feature (2019)/Two Part Feature (2019) - part2.mkv", "640x360", 4, 500);
    }

    private async Task Shows()
    {
        Write("subtitle.srt", "1\n00:00:00,000 --> 00:00:05,000\nHarbour\n");

        // The three episodes weigh the same, so only the tie break decides their order.
        foreach (var episode in new[] { "01", "02", "03" })
        {
            await Encode(
                $"shows/Harbour Lights (2022)/Season 01/Harbour Lights S01E{episode}.mkv",
                [.. Picture("1920x1080", "25", 10), .. Tone(600, 10), .. Tone(700, 10), "-i", "/media/subtitle.srt", "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s", .. H264(32), "-c:a", "aac", "-ac", "2", "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=deu", "-c:s", "srt", "-metadata:s:s:0", "language=eng"]);
        }

        Write("shows/Harbour Lights (2022)/tvshow.nfo", "<tvshow><genre>Documentary</genre></tvshow>");
        Write("shows/Harbour Lights (2022)/Season 01/Harbour Lights S01E03.nfo", "<episodedetails><genre>Comedy</genre></episodedetails>");

        // Two seasons that differ in codec, so the series is mixed in it, and in rate only past the digits the table shows.
        await Film("shows/Long Run (2020)/Season 01/Long Run S01E01.mkv", "640x360", 4, 500, "24000/1001");
        await Film("shows/Long Run (2020)/Season 02/Long Run S02E01.mkv", "320x180", 2, 500, "2997/125", codec: "libx265");

        await Film("shows/Patchy (2021)/Season 01/Patchy S01E05.mkv", "640x360", 6, 500);
        Directory.CreateDirectory(At("shows/Patchy (2021)/Season 01"));
        await File.WriteAllBytesAsync(At("shows/Patchy (2021)/Season 01/Patchy S01E06.mkv"), new byte[2 * 1024 * 1024]);
    }

    private async Task Pictures()
    {
        // By width, Harbour would sort before Garden, which has fewer pixels.
        foreach (var (name, size) in new[] { ("Beach", "4032x3024"), ("Harbour", "700x1200"), ("Garden", "800x600") })
        {
            await Encode($"photos/Trip/{name}.jpg", [.. Picture(size, "1", 1), "-frames:v", "1"]);
        }
    }

    private async Task Music()
    {
        foreach (var (number, genre) in new[] { (1, "Ambient"), (2, "Electronic") })
        {
            await Encode(
                $"music/The Fixtures/Test Pattern/0{number} Track {number}.flac",
                [.. Tone(300 + (number * 100), 8), "-c:a", "flac", .. Tags(("artist", "The Fixtures"), ("album_artist", "Fixture Ensemble"), ("album", "Test Pattern"), ("genre", genre), ("title", $"Track {number}"), ("track", $"{number}"), ("date", "2024"))]);
        }

        // Beside the albums rather than in one, so no row opens to reach it.
        await Encode("music/Loose Single.flac", [.. Tone(800, 12), "-c:a", "flac", .. Tags(("artist", "Nobody"), ("title", "Loose Single"))]);
    }

    private async Task Audiobooks()
    {
        foreach (var number in new[] { 1, 2, 3 })
        {
            await Encode(
                $"audiobooks/Ada Author/Long Book (2020)/0{number}.mp3",
                [.. Tone(200 + (number * 50), 6), .. Mp3(), .. Tags(("album", "The Long Book"), ("album_artist", "Ada Author"), ("artist", "Ada Author"), ("composer", "Nick Narrator"), ("genre", "Mystery"), ("title", $"Part {number}"), ("track", $"{number}"), ("date", "2020"))]);
        }

        // Jellyfin keeps no item for a folder that holds a single file.
        await Encode("audiobooks/Ada Author/Short Story/Short Story.m4b", [.. Tone(500, 4), "-c:a", "aac", "-b:a", "64k", .. Tags(("album", "A Short Story"), ("artist", "Ada Author"), ("title", "Track 1"))]);
        await Encode("audiobooks/Ada Author/Second Story/Second Story.m4b", [.. Tone(550, 4), "-c:a", "aac", "-b:a", "64k", .. Tags(("album", "A Second Story"), ("artist", "Ada Author"), ("title", "Track 1"))]);

        // Numbered from one on each disc, so only the folders tell the discs apart.
        foreach (var (folder, disc, part) in new[] { ("CD1", 1, 1), ("CD1", 1, 2), ("Disc 2", 2, 1) })
        {
            await Encode(
                $"audiobooks/Ada Author/Disc Book/{folder}/0{part}.mp3",
                [.. Tone(300 + (disc * 100) + (part * 10), 3), .. Mp3(), .. Tags(("album", "The Disc Book"), ("artist", "Ada Author"), ("title", $"Disc {disc} Part {part}"), ("track", $"{part}"))]);
        }

        await Encode("audiobooks/Loose Tale.mp3", [.. Tone(600, 4), .. Mp3(), .. Tags(("artist", "Bó Writer"), ("title", "Loose Tale"))]);
    }

    // Kept outside the libraries, for the tests that add something to one.
    private async Task Spare()
    {
        foreach (var number in new[] { 1, 2, 3 })
        {
            await Encode($"spare/Disc Rip (2001)/VIDEO_TS/VTS_01_{number}.VOB", [.. Picture("720x576", "25", 2), .. Tone(500, 2), "-c:v", "mpeg2video", "-c:a", "ac3", "-ac", "2", "-f", "vob"]);
        }

        await Film("spare/Disc Rip (2001)/extras/Bonus.mkv", "320x240", 1);
        foreach (var number in new[] { 1, 2 })
        {
            await Encode($"spare/Blue Rip (2002)/BDMV/STREAM/0000{number}.m2ts", [.. Picture("1280x720", "25", 2), .. Tone(500, 2), .. H264(40), "-c:a", "ac3", "-ac", "2", "-f", "mpegts"]);
        }

        await Encode("spare/Late Arrival 10 (2025)/Late Arrival 10 (2025).mp4", ["-i", "/media/movies/Blue Harbour (2021)/Blue Harbour (2021).mkv", "-c", "copy"]);
        await Encode("spare/Late Arrival 11 (2025)/Late Arrival 11 (2025).m4v", ["-i", "/media/movies/Blue Harbour (2021)/Blue Harbour (2021).mkv", "-c", "copy", "-f", "mp4"]);
        await Encode("spare/Radio Play (2003).mkv", [.. Tone(650, 4), "-c:a", "aac"]);
        await Encode("spare/Field Order S01E02.mkv", [.. Picture("1920x1080", "25", 2), .. H264(40), "-flags", "+ilme+ildct", "-x264opts", "interlaced=1"]);
        await Encode("spare/Overnight Feed S01E01.mkv", ["-f", "lavfi", "-i", "color=size=64x64:rate=1/3600:duration=90000", .. H264(40)]);

        // Dolby Vision needs the colors of its base layer underneath.
        foreach (var (episode, colors, profile, compatibility) in new[] { ("03", Hdr10, 8, 1u), ("04", Hlg, 8, 4u), ("05", Hdr10, 5, 0u) })
        {
            var path = $"spare/Field Order S01E{episode}.mp4";
            await Encode(path, [.. Picture("1920x1080", "24", 1), "-c:v", "libx265", "-preset", "ultrafast", "-crf", "40", "-pix_fmt", "yuv420p10le", "-x265-params", "log-level=error:pools=2:frame-threads=1", "-bsf:v", colors, "-tag:v", "hvc1"]);
            MarkDolbyVision(At(path), profile, compatibility);
        }

        foreach (var (disc, track) in new[] { (1, 1), (1, 2), (2, 1), (2, 2) })
        {
            await Encode(
                $"spare/Volume 1 (2001)/D{disc}T{track}.flac",
                [.. Tone(400, 2), "-c:a", "flac", .. Tags(("artist", "The Fixtures"), ("album", "Volume 1"), ("title", $"D{disc}T{track}"), ("track", $"{track}"), ("disc", $"{disc}"))]);
        }

        string[][] spellings =
        [
            ["ger", "eng", "spa", "gle", "hrv"],
            ["de", "en", "es", "ga", "hrv"],
            ["German", "English", "Spanish", "Irish", "hrv"],
            ["de-DE", "en-US", "es-ES", "ga-IE", "hrv"],
            ["Deutsch", "English", "Español", "Gaeilge", "scr"]
        ];
        for (var at = 0; at < spellings.Length; at++)
        {
            var spelled = spellings[at];
            string[] subtitles = [spelled[0], "Elvish", spelled[2], "pt-BR", spelled[3], "zh-Hans-CN", spelled[0], spelled[4]];
            await Encode(
                $"spare/Spelled Out S01E0{at + 1}.mkv",
                [
                    .. Picture("320x180", "10", 2), .. Tone(600, 2), .. Tone(700, 2), "-i", "/media/subtitle.srt",
                    "-map", "0:v", "-map", "1:a", "-map", "2:a", .. subtitles.SelectMany(_ => new[] { "-map", "3:s" }), .. H264(40),
                    "-c:a:0", "aac", "-c:a:1", "ac3", "-ac", "2", "-disposition:a:0", "0", "-disposition:a:1", "default",
                    "-metadata:s:a:0", "language=" + spelled[0], "-metadata:s:a:1", "language=" + spelled[1],
                    "-c:s", "srt", .. subtitles.SelectMany((language, n) => new[] { $"-metadata:s:s:{n}", "language=" + language })
                ]);
        }
    }

    private Task Film(string path, string size, int seconds, int? tone = null, string rate = "25", int crf = 40, string codec = "libx264")
        => Encode(path, [.. Picture(size, rate, seconds), .. tone is { } hertz ? Tone(hertz, seconds) : [], .. H264(crf, codec), .. tone is null ? Array.Empty<string>() : ["-c:a", "aac", "-ac", "2", "-b:a", "128k"]]);

    private async Task Encode(string path, string[] arguments)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        await Tool.Run("docker", ["exec", _container, "/usr/lib/jellyfin-ffmpeg/ffmpeg", "-y", "-loglevel", "error", .. arguments, "/media/" + path]);
    }

    private static string[] Picture(string size, string rate, int seconds) => ["-f", "lavfi", "-i", $"testsrc2=size={size}:rate={rate}:duration={seconds}"];

    private static string[] Tone(int hertz, int seconds) => ["-f", "lavfi", "-i", $"sine=frequency={hertz}:duration={seconds}"];

    private static string[] H264(int crf, string codec = "libx264") => ["-c:v", codec, "-preset", "ultrafast", "-crf", $"{crf}", "-pix_fmt", "yuv420p"];

    private static string[] Mp3() => ["-c:a", "libmp3lame", "-b:a", "64k"];

    private static IEnumerable<string> Tags(params (string Key, string Value)[] tags) => tags.SelectMany(t => new[] { "-metadata", $"{t.Key}={t.Value}" });

    private string At(string path) => Path.Combine(folder, path);

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), text);
    }

    private void Book(string path, string title)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        using var book = ZipFile.Open(At(path), ZipArchiveMode.Create);
        Entry(book, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        Entry(book, "META-INF/container.xml", """
            <?xml version="1.0"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles>
            </container>
            """);
        Entry(book, "content.opf", $"""
            <?xml version="1.0"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="id">{title}</dc:identifier>
                <dc:title>{title}</dc:title>
                <dc:creator>A. Tester</dc:creator>
                <dc:language>en</dc:language>
              </metadata>
              <manifest><item id="c1" href="c1.xhtml" media-type="application/xhtml+xml"/></manifest>
              <spine><itemref idref="c1"/></spine>
            </package>
            """);
        Entry(book, "c1.xhtml", $"""<html xmlns="http://www.w3.org/1999/xhtml"><head><title>{title}</title></head><body><h1>{title}</h1></body></html>""");
    }

    private static void Entry(ZipArchive book, string name, string text, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var writer = new StreamWriter(book.CreateEntry(name, level).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    // ffmpeg writes no Dolby Vision without a stream that has it, so the box that announces it is added to the hvc1 entry.
    private static void MarkDolbyVision(string path, int profile, uint compatibility)
    {
        var data = File.ReadAllBytes(path).ToList();
        List<(int At, int Size)> chain = [Find(data, 0, data.Count, "moov")];
        foreach (var (kind, header) in new[] { ("trak", 8), ("mdia", 8), ("minf", 8), ("stbl", 8), ("stsd", 8), ("hvc1", 16) })
        {
            var (at, size) = chain[^1];
            chain.Add(Find(data, at + header, at + size, kind));
        }

        var box = new byte[32];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        Encoding.ASCII.GetBytes("dvvC").CopyTo(box, 4);
        box[8] = 1;

        // Level 6, with an RPU and a base layer.
        BinaryPrimitives.WriteUInt16BigEndian(box.AsSpan(10), (ushort)((profile << 9) | (6 << 3) | (1 << 2) | 1));
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(12), compatibility << 28);
        data.InsertRange(chain[^1].At + chain[^1].Size, box);
        var grown = data.ToArray();
        foreach (var (at, size) in chain)
        {
            BinaryPrimitives.WriteInt32BigEndian(grown.AsSpan(at), size + box.Length);
        }

        File.WriteAllBytes(path, grown);
    }

    private static (int At, int Size) Find(List<byte> data, int start, int end, string kind)
    {
        for (var at = start; at + 8 <= end;)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(data.GetRange(at, 4).ToArray());
            if (Encoding.ASCII.GetString(data.GetRange(at + 4, 4).ToArray()) == kind)
            {
                return (at, size);
            }

            at += Math.Max(size, 8);
        }

        throw new InvalidDataException($"The file holds no {kind} box.");
    }
}
