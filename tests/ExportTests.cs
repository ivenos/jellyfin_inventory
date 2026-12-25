using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed partial class ExportTests(Fresh fresh)
{
    private static readonly XNamespace _office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";

    private static readonly XNamespace _table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";

    private static readonly XNamespace _text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";

    private static readonly XNamespace _style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";

    private static readonly XNamespace _number = "urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0";

    private static readonly string[] _films =
    [
        "=Formula Trap (2024)", "Ärger, \"Quoted\" & <Mövie> (2018)", "Blue Harbour (2021)", "Double Cut (2022)", "Night Signal (2023)", "Two Cuts (2019)", "Two Part Feature (2019)"
    ];

    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task ACsvIsUtf8WithTheMarkExcelNeedsAndCrlfLineEndings()
    {
        var file = await _server.Download("Inventory/Export?mediaType=Movie&format=csv");
        Assert.Equal(Encoding.UTF8.GetPreamble(), file[..3]);
        var lines = Encoding.UTF8.GetString(file).Split("\r\n");
        Assert.Equal(1 + _films.Length, lines.Length - 1);
        Assert.All(lines, line => Assert.DoesNotContain("\n", line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACsvHoldsEveryFilmByItsWholeNameAndOneASpreadsheetWouldEvaluateAsText()
    {
        var rows = await _server.Csv("mediaType=Movie&sortBy=name", ["name", "size", "path"]);
        Assert.Equal(["Name", .. _films.Select(name => name[0] == '=' ? "'" + name : name)], rows.Select(r => r[0]));
        Assert.All(rows, row => Assert.Equal(3, row.Length));
    }

    [Fact]
    public async Task NoCellOfACsvIsHandedToTheSpreadsheetAsAFormula()
    {
        var columns = (await _server.Schema()).GetProperty("Columns").EnumerateArray().Select(c => c.GetProperty("Key").GetString()!).ToArray();
        var cells = (await _server.Csv("mediaType=Movie", columns)).SelectMany(row => row).ToArray();
        Assert.Equal((1 + _films.Length) * columns.Length, cells.Length);
        Assert.DoesNotContain(cells, cell => cell.Length > 0 && "=+@-\t\r".Contains(cell[0], StringComparison.Ordinal) && !Digits().IsMatch(cell));
    }

    // A comma that marks the decimals can't separate the fields too, and no spreadsheet reads the decimal mark of ar-SA.
    [Theory]
    [InlineData("", "Name,Duration (s),Size/hour (B)")]
    [InlineData("en", "Name,Duration (s),Size/hour (B)")]
    [InlineData("de", "Name;Laufzeit (s);Größe/Stunde (B)")]
    [InlineData("de-de", "Name;Laufzeit (s);Größe/Stunde (B)")]
    [InlineData("ar-SA", "Name,Duration (s),Size/hour (B)")]
    [InlineData("x-invented", "Name,Duration (s),Size/hour (B)")]
    [InlineData("root", "Name,Duration (s),Size/hour (B)")]
    [InlineData("de-x-private", "Name,Laufzeit (s),Größe/Stunde (B)")]
    public async Task ACsvSpeaksTheLanguageItWasAskedForAndWritesItsNumbersTheSameWay(string culture, string header)
    {
        var page = await _server.Items("mediaType=Series&level=Episode", ["name", "duration", "sizePerHour"]);
        var file = await _server.Download($"Inventory/Export?mediaType=Series&level=Episode&columnLevel=MusicVideo&format=csv&culture={culture}");
        var (separator, mark) = header.Contains(';', StringComparison.Ordinal) ? (';', ',') : (',', '.');
        string[] rows = [.. page.Rows.Select(r => string.Join(separator, r.Name, r.Text("duration")?.Replace('.', mark), r.Text("sizePerHour")))];
        Assert.Contains(page.Rows, r => r.Text("duration")?.Contains('.', StringComparison.Ordinal) == true);
        Assert.Equal([header, .. rows, string.Empty], Encoding.UTF8.GetString(file).TrimStart('\uFEFF').Split("\r\n"));
    }

    [Fact]
    public async Task ACellThatIsMixedSaysSoInTheLanguageOfTheExport()
    {
        var rows = await _server.Csv("mediaType=Movie&culture=de", ["name", "resolution"]);
        Assert.Equal("Gemischt", rows.Single(r => r[0] == "Double Cut (2022)")[1]);
    }

    [Fact]
    public async Task ACsvNamesTheUnitOfANumberInItsHeader()
    {
        var rows = await _server.Csv("mediaType=Series", ["name", "children", "size", "duration", "totalBitrate", "sizePerHour"]);
        Assert.Equal(["Name", "Items", "Size (B)", "Duration (s)", "Bitrate (bit/s)", "Size/hour (B)"], rows[0]);
    }

    [Fact]
    public async Task AnExportCarriesTheColumnsOfItsLevelOrOfTheOneTheTableIsShowing()
    {
        Assert.Equal(
            ["Series", "Season", "Episode", "Name", "Size (B)", "Duration (s)"],
            (await _server.Csv("mediaType=Series&level=Episode"))[0][..6]);
        Assert.Equal(
            ["Name", "Year", "Items", "Size (B)", "Duration (s)", "Size/hour (B)"],
            (await _server.Csv("mediaType=Series&level=Episode&columnLevel=Series"))[0][..6]);
    }

    [Fact]
    public async Task ARuntimeAddedUpFromSeveralEpisodesKeepsNoMoreThanThreeDecimals()
    {
        var rows = await _server.Csv("mediaType=Series", ["name", "duration", "sizePerHour"]);
        Assert.All(rows[1..], row =>
        {
            Assert.Matches(@"^\d+(\.\d{1,3})?$", row[1]);
            Assert.Matches(@"^\d*$", row[2]);
        });
    }

    [Theory]
    [InlineData("mediaType=Movie", "csv", "inventory-movie.csv")]
    [InlineData("mediaType=Movie&level=Version", "csv", "inventory-movie-versions.csv")]
    [InlineData("mediaType=AudioBook&level=Folder", "csv", "inventory-audiobook.csv")]
    [InlineData("mediaType=AudioBook&level=AudioBook", "csv", "inventory-audiobook-files.csv")]
    [InlineData("mediaType=Series&level=Episode", "ods", "inventory-episode.ods")]
    public async Task AnExportIsAFileNamedAfterItsLevelThatSaysHowLongItIs(string query, string format, string name)
    {
        using var response = await _server.Send(HttpMethod.Get, $"Inventory/Export?{query}&format={format}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("attachment; filename=" + name, response.Content.Headers.ContentDisposition?.ToString());
        Assert.Equal(
            format == "ods" ? "application/vnd.oasis.opendocument.spreadsheet" : "text/csv; charset=utf-8",
            response.Content.Headers.ContentType?.ToString());

        // Read by its name, because the typed property counts the bytes itself where the header is missing.
        Assert.True(response.Content.Headers.TryGetValues("Content-Length", out var length));
        Assert.Equal([$"{(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Length}"], length);
    }

    [Fact]
    public async Task TheVersionsOfATabAreExportedOnePerRow()
        => Assert.Equal(
            [
                "=Formula Trap (2024)", "Blue Harbour (2021)", "Double Cut (2022)", "Double Cut (2022) - 720p", "Night Signal (2023)", "Two Cuts (2019)",
                "Two Cuts (2019) - Directors Cut", "Two Part Feature (2019)", "Ärger, \"Quoted\" & <Mövie> (2018)"
            ],
            (await _server.Csv("mediaType=Movie&level=Version", ["name"]))[1..].Select(r => r[0].TrimStart('\'')).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("format=CSV", 200)]
    [InlineData("format=pdf", 400)]
    [InlineData("format=csv&sortBy=siez", 400)]
    public async Task AFormatIsReadWhateverItsCaseAndAnUnknownFormatOrSortColumnIsRefused(string query, int status)
        => Assert.Equal(status, await _server.Status("Inventory/Export?mediaType=Movie&" + query));

    // Name is what an unsorted export falls back to, so sorting by it would prove nothing.
    [Fact]
    public async Task AnExportFollowsTheSortTheTableIsShowing()
    {
        const string Query = "mediaType=Movie&sortBy=size&descending=true";
        var page = await _server.Items(Query, ["name", "size"]);
        Assert.Equal("Blue Harbour (2021)", page.Names[0]);
        Assert.Equal(page.Rows.Select(r => r.Text("size")), (await _server.Csv(Query, ["name", "size"]))[1..].Select(r => r[1]));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public async Task ADateIsWrittenTheOneWayEverySpreadsheetReadsWhateverTheLanguage(string culture)
    {
        var page = await _server.Items("mediaType=Movie", ["name", "dateAdded"]);
        var days = page.Rows.Select(r => r.Text("dateAdded")![..10]).ToArray();
        Assert.All(days, day => Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", day));
        Assert.Equal(days, (await _server.Csv("mediaType=Movie&culture=" + culture, ["name", "dateAdded"]))[1..].Select(r => r[1]));
    }

    // Read from the front, as the tools that tell a file type do, not through the directory at its end.
    [Fact]
    public async Task AnOdsPutsItsMimetypeFirstAndStoredAndCarriesItsSizesInTheLocalHeaders()
    {
        var file = await _server.Download("Inventory/Export?mediaType=Movie&format=ods");
        var entries = new List<string>();
        for (var at = 0; BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at)) == 0x04034b50;)
        {
            int Field(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at + offset));
            var name = Encoding.UTF8.GetString(file, at + 30, Field(26));
            Assert.False((Field(6) & 0x08) != 0, name + " leaves its size to a descriptor behind it");
            entries.Add(name + (Field(8) == 0 ? " stored" : " deflated"));
            at += 30 + Field(26) + Field(28) + BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 18));
        }

        Assert.Equal(["mimetype stored", "META-INF/manifest.xml deflated", "content.xml deflated"], entries);
        using var book = new ZipArchive(new MemoryStream(file));
        using var mimetype = new StreamReader(await book.GetEntry("mimetype")!.OpenAsync(TestContext.Current.CancellationToken));
        Assert.Equal("application/vnd.oasis.opendocument.spreadsheet", await mimetype.ReadToEndAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnOdsDeclaresItsColumnsAheadOfARowForEachFilmWithACellForEachColumn()
    {
        var sheet = (await _server.Ods("mediaType=Movie&sortBy=name", ["name", "audioCodec", "size"])).Descendants(_table + "table").Single();
        Assert.Equal(["table-column", .. Enumerable.Repeat("table-row", 1 + _films.Length)], sheet.Elements().Select(e => e.Name.LocalName));
        Assert.Equal("3", sheet.Element(_table + "table-column")!.Attribute(_table + "number-columns-repeated")!.Value);
        var rows = sheet.Elements(_table + "table-row").Select(r => r.Elements(_table + "table-cell").ToArray()).ToArray();
        Assert.All(rows, row => Assert.Equal(3, row.Length));
        Assert.Equal(["Name", .. _films], rows.Select(row => row[0].Value));
    }

    [Fact]
    public async Task AnOdsTypesItsValuesAndShowsTheirUnitsInTheFormat()
    {
        string[] columns = ["name", "year", "size", "sizePerHour", "totalBitrate", "duration", "dateAdded", "interlaced"];
        var film = (await _server.Items("mediaType=Movie&search=blue harbour", columns)).Rows.Single();
        var sheet = await _server.Ods("mediaType=Movie&search=blue harbour", columns);
        Assert.Equal(
            [
                "string Blue Harbour (2021)",
                "float 2021",
                $"float {film.Text("size")} as number B",
                $"float {film.Text("sizePerHour")} as number B",
                $"float {film.Text("totalBitrate")} as number bit/s",
                $"time PT0H0M{film.Text("duration")}S as hours:minutes:seconds",
                $"date {film.Text("dateAdded")![..10]} as year-month-day",
                "boolean false as boolean"
            ],
            sheet.Descendants(_table + "table-row").Last().Elements().Select(cell => Typed(sheet, cell)));

        // Without it a runtime past a day starts over at 0 hours.
        Assert.Equal("false", sheet.Descendants(_number + "time-style").Single().Attribute(_number + "truncate-on-overflow")?.Value);
    }

    [Fact]
    public async Task ARuntimeInAnOdsIsTheTimeTheTableShows()
    {
        var page = await _server.Items("mediaType=Series&level=Episode", ["name", "duration"]);
        var cells = (await _server.Ods("mediaType=Series&level=Episode", ["name", "duration"])).Descendants(_table + "table-row").Skip(1).Select(r => r.Elements().Last());
        Assert.Contains(page.Rows, r => r.Empty("duration"));
        Assert.Equal(
            page.Rows.Select(r => r.Empty("duration") ? (double?)null : Math.Round(r.Number("duration"), 3)),
            cells.Select(c => c.Attribute(_office + "time-value") is { } time ? Math.Round(XmlConvert.ToTimeSpan(time.Value).TotalSeconds, 3) : (double?)null));
    }

    private static string Typed(XDocument sheet, XElement cell)
    {
        var type = cell.Attribute(_office + "value-type")!.Value;
        var value = cell.Attribute(_office + (type == "float" ? "value" : type + "-value"))?.Value ?? cell.Element(_text + "p")!.Value;
        return $"{type} {value}" + (cell.Attribute(_table + "style-name") is { } style ? " as " + Format(sheet, style.Value) : string.Empty);
    }

    private static string Format(XDocument sheet, string style)
    {
        XElement Named(string name) => sheet.Descendants().Single(e => e.Attribute(_style + "name")?.Value == name);
        return string.Concat(Named(Named(style).Attribute(_style + "data-style-name")!.Value).Elements()
            .Select(part => part.Name.LocalName == "text" ? part.Value : part.Name.LocalName));
    }

    [GeneratedRegex(@"^-?[\d.,]+$")]
    private static partial Regex Digits();
}
