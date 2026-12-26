using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Inventory;

/// <summary>
/// Builds and caches the inventory rows, and answers queries against them.
/// </summary>
public sealed partial class InventoryService : IDisposable
{
    // Jellyfin announces a changed item before it has written its people and kept playback, and doesn't announce those.
    private const int SettleMilliseconds = 5000;

    private static readonly StringComparer _natural = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering);

    private static readonly char[] _delimiters = [' ', '-', '_', '.'];
    private static readonly string[] _discFolders = ["VIDEO_TS", "BDMV"];
    private static readonly string[] _rates = ["sizePerHour", "totalBitrate"];

    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IUserManager _userManager;
    private readonly IPlaylistManager _playlistManager;
    private readonly IServerConfigurationManager _config;
    private readonly Languages _languages;
    private readonly ILogger<InventoryService> _logger;
    private readonly ConcurrentDictionary<Level, Cached> _cache = new();

    // Playback is per user, so the shared rows are copied once per user and the copies carry it.
    private readonly ConcurrentDictionary<(Level Level, Guid UserId, bool Everyone), Cached> _perUser = new();

    // Reading playback for every user costs a query each, so the totals are copied onto their own set.
    private readonly ConcurrentDictionary<Level, Cached> _everyone = new();

    private readonly ConcurrentDictionary<BaseItemKind, Versioned> _versioned = new();

    private readonly object _userLock = new();

    // A set still building when the library changes is dropped the next time it is asked for.
    private int _generation;

    private long _changed;

    private int _userStamp;

    private Counted? _books;

    private Counted? _shows;

    private Merged? _merged;

    /// <summary>
    /// Initializes a new instance of the <see cref="InventoryService"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="mediaSourceManager">Instance of the <see cref="IMediaSourceManager"/> interface.</param>
    /// <param name="userDataManager">Instance of the <see cref="IUserDataManager"/> interface.</param>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    /// <param name="playlistManager">Instance of the <see cref="IPlaylistManager"/> interface.</param>
    /// <param name="config">Instance of the <see cref="IServerConfigurationManager"/> interface.</param>
    /// <param name="languages">Instance of the <see cref="Languages"/>.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{InventoryService}"/> interface.</param>
    public InventoryService(
        ILibraryManager libraryManager,
        IMediaSourceManager mediaSourceManager,
        IUserDataManager userDataManager,
        IUserManager userManager,
        IPlaylistManager playlistManager,
        IServerConfigurationManager config,
        Languages languages,
        ILogger<InventoryService> logger)
    {
        _libraryManager = libraryManager;
        _mediaSourceManager = mediaSourceManager;
        _userDataManager = userDataManager;
        _userManager = userManager;
        _playlistManager = playlistManager;
        _config = config;
        _languages = languages;
        _logger = logger;

        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemUpdated += OnLibraryChanged;
        _libraryManager.ItemRemoved += OnLibraryChanged;
        _userDataManager.UserDataSaved += OnUserDataSaved;
    }

    /// <summary>
    /// Gets the tabs that hold at least one item, with their levels.
    /// </summary>
    /// <param name="culture">The culture the captions are translated into.</param>
    /// <returns>The populated media types.</returns>
    public IReadOnlyList<MediaTypeInfo> GetMediaTypes(string? culture)
    {
        var types = new List<MediaTypeInfo>();
        foreach (var levels in Hierarchy.All)
        {
            var counts = levels.Select(Count).ToArray();
            var first = Array.FindIndex(counts, c => c > 0);
            if (first < 0)
            {
                continue;
            }

            // Music filed loose in a library has tracks and no album, and a tab listing the empty
            // album level would carry no row to reach them from.
            var available = levels.Where((l, i) => i >= first && counts[i] > 0).Select(l => new Level(l)).ToList();
            if (counts[^1] > 0 && Hierarchy.Versioned(levels[^1]) && Counts(levels[^1]).HasVersions)
            {
                available.Add(new Level(levels[^1], true));
            }

            var tab = Hierarchy.Tab(levels);
            types.Add(new MediaTypeInfo(
                tab.ToString(),
                Translations.Get(culture, "mediaType." + tab),
                levels[0] == BaseItemKind.MusicAlbum ? counts[^1] : counts[first],
                available.Select(l => new LevelInfo(l.Key, Translations.Get(culture, "level." + l.Key))).ToArray(),
                available.Select(l => l.Kind).Distinct().SelectMany(Hierarchy.Targets).Distinct().ToArray()));
        }

        return types;
    }

    /// <summary>
    /// Gets every collection, sorted by name.
    /// </summary>
    /// <returns>The collections.</returns>
    public IReadOnlyList<BoxSet> Collections() => _libraryManager.GetItemList(new InternalItemsQuery
    {
        IncludeItemTypes = [BaseItemKind.BoxSet],
        Recursive = true,
        DtoOptions = Lean()
    }).OfType<BoxSet>().OrderBy(c => c.Name, _natural).ToArray();

    /// <summary>
    /// Gets the playlists a user owns or may edit, sorted by name.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns>The playlists.</returns>
    public IReadOnlyList<Playlist> Playlists(User user)
    {
        ArgumentNullException.ThrowIfNull(user);

        // Jellyfin also returns the playlists shared read-only with the user and those open to everyone.
        return _playlistManager.GetPlaylists(user.Id)
            .Where(p => p.OwnerUserId.Equals(user.Id) || p.Shares.Any(s => s.UserId.Equals(user.Id) && s.CanEdit))
            .OrderBy(p => p.Name, _natural)
            .ToArray();
    }

    // Jellyfin keeps an extra in the general query, so it is counted and taken off again.
    private int Count(BaseItemKind kind) => kind switch
    {
        BaseItemKind.Folder => BookCount(),
        BaseItemKind.Series => ShowCount(),
        _ when Hierarchy.Versioned(kind) => Counts(kind).Rows,
        _ => Total(kind, []) - Total(kind, Enum.GetValues<ExtraType>())
    };

    private int ShowCount()
    {
        var generation = Volatile.Read(ref _generation);
        if (_shows is { } known && known.Generation == generation)
        {
            return known.Count;
        }

        var count = Stored(BaseItemKind.Series).DistinctBy(s => s.GetPresentationUniqueKey(), StringComparer.Ordinal).Count();
        _shows = new Counted(generation, count);
        return count;
    }

    private int BookCount()
    {
        var generation = Volatile.Read(ref _generation);
        if (_books is { } known && known.Generation == generation)
        {
            return known.Count;
        }

        var files = Items(BaseItemKind.AudioBook);
        var books = files.Count == 0 ? [] : BookFolders(files);
        var count = files.Count - books.Count + books.Values.Distinct().Count();
        _books = new Counted(generation, count);
        return count;
    }

    // Counted off the items rather than the rows, which would build every tab to draw the tabs.
    private Versioned Counts(BaseItemKind kind)
    {
        var generation = Volatile.Read(ref _generation);
        if (_versioned.TryGetValue(kind, out var known) && known.Generation == generation)
        {
            return known;
        }

        var items = Items(kind);
        var listed = items.Select(i => i.Id).ToHashSet();
        return _versioned[kind] = new Versioned(generation, items.Count, items.OfType<Video>().Any(v => Versions(v, listed).Length > 1));
    }

    private static bool HasVersions(Video video)
        => video.LocalAlternateVersions.Length > 0 || video.LinkedAlternateVersions.Length > 0;

    private int Total(BaseItemKind kind, ExtraType[] extras) => _libraryManager.GetCount(new InternalItemsQuery
    {
        IncludeItemTypes = [kind],
        Recursive = true,
        IsVirtualItem = false,
        ExtraTypes = extras
    });

    // The default options join images, provider ids and every user's playback, and locked fields come only with Settings.
    private static DtoOptions Lean(params ItemFields[] fields) => new(false) { EnableImages = false, EnableUserData = false, Fields = fields };

    /// <summary>
    /// Runs a query against one level of one media type.
    /// </summary>
    /// <param name="mediaType">The media type to list.</param>
    /// <param name="level">The level within it, or null for the one the tab is named after.</param>
    /// <param name="parentIds">When given, only the children of those items are returned.</param>
    /// <param name="user">The user whose playback data the rows carry, or null for none.</param>
    /// <param name="everyone">Whether the rows carry the playback totals over every user.</param>
    /// <param name="columns">The columns to return.</param>
    /// <param name="search">An optional substring the name, series, path or a person must contain.</param>
    /// <param name="filters">The conditions a row has to meet, all of them.</param>
    /// <param name="sortBy">The column key to sort on.</param>
    /// <param name="descending">Whether to sort descending.</param>
    /// <param name="startIndex">The first row to return.</param>
    /// <param name="limit">How many rows to return.</param>
    /// <param name="culture">The culture aggregated values are worded in.</param>
    /// <param name="topmost">Whether a row a matching row above it already accounts for is left out.</param>
    /// <param name="except">The rows left out before any is taken to account for those below it.</param>
    /// <returns>The matching page and the totals behind it.</returns>
    public InventoryPage Query(
        string mediaType,
        string? level,
        IReadOnlyList<Guid>? parentIds,
        User? user,
        bool everyone,
        IReadOnlyList<ColumnDefinition> columns,
        string? search,
        IReadOnlyList<RowFilter> filters,
        string? sortBy,
        bool descending,
        int startIndex,
        int limit,
        string? culture = null,
        bool topmost = false,
        IReadOnlySet<Guid>? except = null)
    {
        var listed = Hierarchy.Resolve(mediaType, level)
            ?? throw new ArgumentException($"Unknown media type '{mediaType}' or level '{level}'.", nameof(mediaType));
        search = search is null ? null : RowFilter.Plain(search);

        // The account list is what notices one that came or went, and a request that spans three
        // levels would otherwise ask the database for it three times over.
        if (everyone)
        {
            Users();
        }

        IReadOnlyList<InventoryRow> rows;
        var levels = Hierarchy.Levels(mediaType)!;
        var spanning = !string.IsNullOrWhiteSpace(search)
            && parentIds is not { Count: > 0 }
            && listed == new Level(levels[0]);

        if (spanning)
        {
            // A search reaches through the whole tab: typing an episode name in the series view has
            // to find the episode, which is not on the level being listed.
            var searched = levels.Select(l => new Level(l));
            if (Hierarchy.Versioned(levels[^1]))
            {
                searched = searched.Append(new Level(levels[^1], true));
            }

            rows = searched
                .SelectMany(l => Rows(l, user, everyone))
                .Where(r => Matches(r, search!) && Meets(r, filters))
                .ToArray();
        }
        else
        {
            rows = listed.Versions && parentIds is not { Count: > 0 }
                ? Files(listed.Kind, user, everyone)
                : Rows(listed, user, everyone);

            if (parentIds is { Count: > 0 })
            {
                var wanted = parentIds.ToHashSet();
                rows = rows.Where(r => r.ParentId.HasValue && wanted.Contains(r.ParentId.Value)).ToArray();
            }
            else if (levels.Count > 1 && listed == new Level(levels[0]))
            {
                // A track filed loose beside the albums is on no row that opens to reach it.
                var loose = Rows(new Level(levels[^1]), user, everyone).Where(r => r.AncestorId is null).ToArray();
                if (loose.Length > 0)
                {
                    rows = [.. rows, .. loose];
                }
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                rows = rows.Where(r => Matches(r, search)).ToArray();
            }

            if (filters.Count > 0)
            {
                rows = rows.Where(r => Meets(r, filters)).ToArray();
            }
        }

        if (except is { Count: > 0 })
        {
            rows = rows.Where(r => !except.Contains(r.VersionOf ?? r.Id)).ToArray();
        }

        // A series and its episodes can both match, and the bytes are then counted twice.
        var counted = rows;
        if (spanning && rows.Count > 1)
        {
            // The version an item plays by default goes by the item's id, and stands for no item itself.
            var present = rows.Where(r => !r.Id.Equals(r.ParentId)).Select(r => r.Id).ToHashSet();
            var parents = new Dictionary<Guid, Guid>();
            foreach (var row in levels.SelectMany(l => Shared(new Level(l))))
            {
                if (row.ParentId is { } parent && !parent.Equals(row.Id))
                {
                    parents.TryAdd(row.Id, parent);
                }
            }

            counted = rows.Where(r => !Covered(r, present, parents)).ToArray();
        }

        // A file carries no totals line, so it holds the rows the totals are made of instead.
        if (topmost)
        {
            rows = counted;
        }

        // No column reproduces the season and episode order the children arrive in.
        var sortColumn = Columns.Find(sortBy) ?? (parentIds is null ? columns[0] : null);
        IEnumerable<InventoryRow> sorted = rows;
        if (sortColumn is not null)
        {
            var order = sortColumn.Sort ?? sortColumn.Value;
            sorted = rows.OrderBy(
                r => r.Mixed?.Contains(sortColumn.Key) == true ? null : SortKey(order(r)),
                NullsLastComparer.For(descending, sortColumn.Key == "name"));
        }

        var mixed = Translations.Get(culture, "Mixed");
        var tops = spanning && levels.Count > 1 ? Shared(new Level(levels[0])).DistinctBy(r => r.Id).ToDictionary(r => r.Id, r => r.Name) : null;
        var sent = columns.Append(Columns.Find("name")!).DistinctBy(c => c.Key).ToArray();
        var page = sorted.Skip(startIndex).Take(limit)
            .Select(r => new InventoryRowResult(
                r.Id,
                r.ParentId,
                r.Expandable,
                sent.ToDictionary(c => c.Key, c => Present(r, c, mixed)),
                Within(r, tops),
                r.VersionOf));

        return new InventoryPage(
            page,
            rows.Count,
            rows.DistinctBy(r => r.VersionOf ?? r.Id).Count(),
            counted.Sum(r => r.Size ?? 0),
            Math.Round(counted.DistinctBy(r => r.VersionOf ?? r.Id).Sum(r => r.Duration ?? 0), 3));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemUpdated -= OnLibraryChanged;
        _libraryManager.ItemRemoved -= OnLibraryChanged;
        _userDataManager.UserDataSaved -= OnUserDataSaved;

        // Nothing can invalidate these once the handlers are gone.
        _cache.Clear();
        _perUser.Clear();
        _everyone.Clear();
    }

    private static object? Present(InventoryRow row, ColumnDefinition column, string mixed)
        => row.Mixed?.Contains(column.Key) == true ? mixed : column.Value(row);

    private static string? Within(InventoryRow row, Dictionary<Guid, string>? tops)
        => tops is not null && row.AncestorId is { } top && top != row.Id && tops.TryGetValue(top, out var name) && !Opens(row.Name, name)
            ? name
            : null;

    // A file name can't hold a colon, so "Star Trek: Picard" comes as "Star Trek - Picard S01E01".
    private static bool Opens(string text, string name)
        => string.Concat(name.Where(char.IsLetterOrDigit)) is { Length: > 0 } letters
            ? string.Concat(text.Where(char.IsLetterOrDigit)).StartsWith(letters, StringComparison.Ordinal)
            : text.StartsWith(name, StringComparison.Ordinal);

    private static bool Covered(InventoryRow row, HashSet<Guid> present, Dictionary<Guid, Guid> parents)
    {
        if (row.AncestorId.HasValue && present.Contains(row.AncestorId.Value))
        {
            return true;
        }

        var up = row.ParentId;
        for (var depth = 0; up is { } id && depth < 4; depth++)
        {
            if (present.Contains(id))
            {
                return true;
            }

            up = parents.TryGetValue(id, out var next) ? next : null;
        }

        return false;
    }

    // Jellyfin gives an item kept in several versions the path of the one it plays by default.
    private static bool Matches(InventoryRow row, string search)
        => Holds(row.Name, search) || Holds(row.SeriesName, search)
            || (row.Versions.Count == 0 ? row.Folders.Append(row.Path).All(p => Holds(p, search)) : row.Versions.All(v => Holds(v.Path, search)))
            || Holds(row.Artists, search) || Holds(row.Authors, search) || Holds(row.Narrators, search);

    private static bool Holds(string? text, string search)
        => text is not null && RowFilter.Plain(text).Contains(search, StringComparison.OrdinalIgnoreCase);

    private static bool Holds(IReadOnlyList<string>? names, string search) => names?.Any(name => Holds(name, search)) == true;

    private static bool Meets(InventoryRow row, IReadOnlyList<RowFilter> filters) => filters.All(f => f.Matches(row));

    private static IComparable? SortKey(object? value) => value switch
    {
        null => null,
        string s => s,
        DateTime d => d,
        bool b => b ? 1d : 0d,
        IConvertible c => Convert.ToDouble(c, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        // No column of this table is drawn from an image.
        if (e?.UpdateReason == ItemUpdateType.ImageUpdate)
        {
            return;
        }

        // A playlist is only on the copies made per user, and the shared rows they are made from stay.
        if (e?.Item is Playlist)
        {
            _perUser.Clear();
            return;
        }

        // A person or a studio is on no row, and a metadata refresh writes a great many of them.
        // A library and a collection stay, because their names show up in a column.
        if (e?.Item is { } item
            && Hierarchy.Of(item.GetBaseItemKind()) is null
            && item is not (CollectionFolder or BoxSet))
        {
            return;
        }

        Volatile.Write(ref _changed, Environment.TickCount64);
        Interlocked.Increment(ref _generation);
        _cache.Clear();
        _perUser.Clear();
        _everyone.Clear();
    }

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        // The report that passes the resume threshold is also the one that marks it played.
        if (e.SaveReason == UserDataSaveReason.PlaybackProgress && e.UserData is not { Played: true })
        {
            return;
        }

        // Marking an episode played moves the season and the series with it, so the whole tab goes.
        if (e.Item is null || Hierarchy.Of(e.Item.GetBaseItemKind()) is not { } levels)
        {
            return;
        }

        // A play by anyone moves the totals, so they go whichever user wrote it.
        foreach (var kind in levels.Reverse())
        {
            _everyone.TryRemove(new Level(kind), out _);
            _everyone.TryRemove(new Level(kind, true), out _);
        }

        DropPerUser(key => (key.UserId == e.UserId || key.Everyone) && levels.Contains(key.Level.Kind));
    }

    // The innermost level goes first, or a request in between folds a series out of the episodes about to go.
    private void DropPerUser(Func<(Level Level, Guid UserId, bool Everyone), bool> stale)
    {
        foreach (var innermost in new[] { true, false })
        {
            // By entry rather than by key, or a set another thread has just published is taken with it.
            foreach (var entry in _perUser)
            {
                if (stale(entry.Key) && (!innermost || Hierarchy.Of(entry.Key.Level.Kind)?[^1] == entry.Key.Level.Kind))
                {
                    _perUser.TryRemove(entry);
                }
            }
        }
    }

    private InventoryRow[] Files(BaseItemKind kind, User? user, bool everyone)
        => [.. Rows(new Level(kind), user, everyone).Where(r => r.Versions.Count == 0), .. Rows(new Level(kind, true), user, everyone)];

    private IReadOnlyList<InventoryRow> Rows(Level level, User? user, bool everyone)
    {
        if (user is null)
        {
            return everyone ? Everyone(level) : Shared(level);
        }

        return Build(_perUser, (level, user.Id, everyone), _ =>
        {
            // Read inside the factory, or an invalidation landing in between is stamped away.
            var basis = everyone ? Everyone(level) : Shared(level);
            var levels = Hierarchy.Of(level.Kind);
            var leaf = levels is null ? level.Kind : levels[^1];
            var playlists = Holders(Playlists(user));

            if (!level.Versions && leaf != level.Kind)
            {
                // Jellyfin keeps no playback record on a series, a season or an album, and folds
                // what its own client shows there out of the children.
                var toLeaves = levels![0] == level.Kind;
                var byParent = Rows(new Level(leaf), user, everyone).ToLookup(r => toLeaves ? r.AncestorId : r.ParentId);

                return basis.Select(row =>
                {
                    var copy = row.Copy();
                    FoldPlayback(copy, byParent[row.Id].ToArray(), playlists);
                    return copy;
                }).ToArray();
            }

            var playback = _userDataManager.GetUserDataBatch(Played(level.Kind, basis), user);
            var films = level.Versions ? Rows(new Level(level.Kind), user, everyone).ToDictionary(r => r.Id) : [];

            return basis.Select(row =>
            {
                var copy = row.Copy();
                copy.Playlists = Listed(playlists[row.Id]);
                copy.PlayCount = 0;
                copy.Played = false;
                foreach (var data in Records(playback, row))
                {
                    copy.PlayCount += data.PlayCount;
                    copy.LastPlayed = Later(copy.LastPlayed, data.LastPlayedDate);
                    copy.Played |= data.Played;
                }

                // Jellyfin keeps a playlist on the film, and a version added to a film already played stays without a record.
                if (row.VersionOf is { } id && films.TryGetValue(id, out var film))
                {
                    copy.Playlists = film.Playlists;
                    copy.Played = film.Played;
                }

                return copy;
            }).ToArray();
        });
    }

    private IReadOnlyList<InventoryRow> Everyone(Level level)
        => Build(_everyone, level, l => BuildEveryone(l, Users()));

    // An index stands for a user and nothing tells a plugin that an account came or went, so the
    // list and the number standing for it are read together and the order holds across levels.
    private User[] Users()
    {
        lock (_userLock)
        {
            var users = _userManager.GetUsers().OrderBy(u => u.Id).ToArray();
            var stamp = users.Aggregate(users.Length, (hash, user) => (hash * 31) + user.Id.GetHashCode());
            if (_userStamp != stamp)
            {
                _userStamp = stamp;
                _everyone.Clear();
                var present = users.Select(u => u.Id).ToHashSet();
                DropPerUser(key => key.Everyone || !present.Contains(key.UserId));
            }

            return users;
        }
    }

    private IReadOnlyList<InventoryRow> BuildEveryone(Level level, IReadOnlyList<User> users)
    {
        var rows = Shared(level);
        var levels = Hierarchy.Of(level.Kind);
        var leaf = levels is null ? level.Kind : levels[^1];

        if (!level.Versions && leaf != level.Kind)
        {
            var toLeaves = levels![0] == level.Kind;
            var byParent = Everyone(new Level(leaf)).ToLookup(r => toLeaves ? r.AncestorId : r.ParentId);

            return rows.Select(row =>
            {
                var copy = row.Copy();
                FoldEveryone(copy, byParent[row.Id].ToArray());
                return copy;
            }).ToArray();
        }

        var items = Played(level.Kind, rows);
        var copies = rows.Select(r => r.Copy()).ToArray();
        var watchers = new List<int>?[copies.Length];
        var index = 0;

        foreach (var copy in copies)
        {
            copy.EveryonePlayCount = 0;
        }

        foreach (var user in users)
        {
            var playback = _userDataManager.GetUserDataBatch(items, user);
            for (var at = 0; at < copies.Length; at++)
            {
                var copy = copies[at];
                var played = false;
                foreach (var data in Records(playback, copy))
                {
                    copy.EveryonePlayCount += data.PlayCount;
                    copy.EveryoneLastPlayed = Later(copy.EveryoneLastPlayed, data.LastPlayedDate);
                    played |= data.Played;
                }

                if (played)
                {
                    (watchers[at] ??= []).Add(index);
                }
            }

            index++;
        }

        var films = level.Versions ? Everyone(new Level(level.Kind)).ToDictionary(r => r.Id) : [];
        for (var at = 0; at < copies.Length; at++)
        {
            copies[at].PlayedBy = copies[at].VersionOf is { } id && films.TryGetValue(id, out var film)
                ? film.PlayedBy
                : watchers[at] ?? (IReadOnlyList<int>)[];
        }

        return copies;
    }

    // Jellyfin keeps a play on the version that was played, and shows the film played by it.
    private IReadOnlyList<BaseItem> Played(BaseItemKind kind, IReadOnlyList<InventoryRow> rows)
    {
        var items = Items(kind);
        var known = items.Select(i => i.Id).ToHashSet();
        var versions = rows.SelectMany(r => r.Versions.Prepend(r)).Select(r => r.Id).Where(id => !known.Contains(id)).Distinct()
            .Select(_libraryManager.GetItemById).OfType<BaseItem>().ToArray();
        return versions.Length > 0 ? [.. items, .. versions] : items;
    }

    private static IEnumerable<UserItemData> Records(Dictionary<Guid, UserItemData> playback, InventoryRow row)
    {
        foreach (var file in row.Versions.Count > 0 ? row.Versions : [row])
        {
            if (playback.TryGetValue(file.Id, out var data))
            {
                yield return data;
            }
        }
    }

    private static DateTime? Later(DateTime? current, DateTime? candidate)
        => candidate is { } value && (current is null || value > current) ? value : current;

    private static void FoldPlayback(InventoryRow row, IReadOnlyList<InventoryRow> children, ILookup<Guid, string> playlists)
    {
        if (children.Count == 0)
        {
            return;
        }

        row.Playlists = Listed(children.SelectMany(c => playlists[c.Id]));
        row.PlayCount = children.Sum(c => c.PlayCount ?? 0);
        row.LastPlayed = children.Max(c => c.LastPlayed);
        row.Played = children.All(c => c.Played == true);
    }

    private static void FoldEveryone(InventoryRow row, IReadOnlyList<InventoryRow> children)
    {
        if (children.Count == 0)
        {
            return;
        }

        row.EveryonePlayCount = children.Sum(c => c.EveryonePlayCount ?? 0);
        row.EveryoneLastPlayed = children.Max(c => c.EveryoneLastPlayed);
        row.PlayedBy = children.Select(c => c.PlayedBy ?? []).Aggregate(Shared);
    }

    // Both sides list their users in the order the server gave them, so one pass down the two is enough.
    private static IReadOnlyList<int> Shared(IReadOnlyList<int> left, IReadOnlyList<int> right)
    {
        if (left.Count == 0 || right.Count == 0)
        {
            return [];
        }

        var both = new List<int>(Math.Min(left.Count, right.Count));
        for (int a = 0, b = 0; a < left.Count && b < right.Count;)
        {
            if (left[a] == right[b])
            {
                both.Add(left[a]);
                a++;
                b++;
            }
            else if (left[a] < right[b])
            {
                a++;
            }
            else
            {
                b++;
            }
        }

        return both;
    }

    private IReadOnlyList<InventoryRow> Shared(Level level) => Build(_cache, level, BuildRows);

    // Lazy rather than a plain factory: a page that opens several tabs builds each set once.
    private IReadOnlyList<InventoryRow> Build<TKey>(
        ConcurrentDictionary<TKey, Cached> cache,
        TKey key,
        Func<TKey, IReadOnlyList<InventoryRow>> build)
        where TKey : notnull
    {
        // Stamped when the entry is made and not when it finishes, or a set folded from one that
        // was still building would hold older rows under the newer number.
        if (cache.TryGetValue(key, out var existing) && (existing.Generation != Volatile.Read(ref _generation) || Unsettled(existing)))
        {
            cache.TryRemove(new KeyValuePair<TKey, Cached>(key, existing));
        }

        var entry = cache.GetOrAdd(key, k => new Cached(
            Volatile.Read(ref _generation),
            Environment.TickCount64,
            new Lazy<IReadOnlyList<InventoryRow>>(() => build(k), LazyThreadSafetyMode.ExecutionAndPublication)));

        try
        {
            return entry.Rows.Value;
        }
        catch
        {
            // A faulted Lazy rethrows forever, so the entry has to go rather than be found again.
            cache.TryRemove(new KeyValuePair<TKey, Cached>(key, entry));
            throw;
        }
    }

    private bool Unsettled(Cached entry)
    {
        var settled = Volatile.Read(ref _changed) + SettleMilliseconds;
        return entry.Started < settled && Environment.TickCount64 >= settled;
    }

    private IReadOnlyList<InventoryRow> BuildRows(Level level)
    {
        if (level.Versions)
        {
            return Shared(new Level(level.Kind)).SelectMany(r => r.Versions).ToArray();
        }

        var watch = Stopwatch.StartNew();
        var kind = level.Kind;
        var levels = Hierarchy.Of(kind);
        var leaf = levels is null ? kind : levels[^1];
        var items = Items(kind);
        // Jellyfin keeps a renamed library under its old name as well until the next scan.
        var roots = Libraries().OrderByDescending(f => Directory.Exists(f.Path)).ToList();
        var libraries = new Dictionary<Guid, string?>();
        var listed = items.Select(i => i.Id).ToHashSet();
        var merged = Merge();
        var rows = new List<InventoryRow>(items.Count);

        if (leaf == kind)
        {
            // A book or a photo never has a stream, and asking anyway is one query per item.
            var streamed = kind is not (BaseItemKind.Book or BaseItemKind.Photo);

            // Reading the path of the others would name a folder rip "2049" after its own name.
            var fromPath = kind is BaseItemKind.Book or BaseItemKind.Photo or BaseItemKind.AudioBook;

            // Jellyfin keeps the scale of the reading progress in a book's runtime.
            var timed = kind is not BaseItemKind.Book;
            var subtitled = kind is not (BaseItemKind.Audio or BaseItemKind.AudioBook);

            // Only a book has an author or a narrator, and asking is one query per item.
            var credited = kind is BaseItemKind.Book or BaseItemKind.AudioBook;
            var books = kind == BaseItemKind.AudioBook ? BookFolders(items) : null;
            if (levels?.Count > 1)
            {
                items = InPlayOrder(items).ToArray();
            }

            foreach (var item in items)
            {
                var row = NewRow(item, roots, libraries);
                Move(row, merged);
                if (!timed)
                {
                    row.Duration = null;
                }

                if (credited)
                {
                    var people = _libraryManager.GetPeople(item);
                    row.Authors = Joined(people.Where(p => p.Type == PersonKind.Author).Select(p => p.Name));
                    row.Narrators = Joined(people.Where(p => p.Type == PersonKind.Narrator).Select(p => p.Name));
                }

                if (books is not null)
                {
                    if (books.TryGetValue(item.Id, out var book))
                    {
                        row.ParentId = book;
                        row.AncestorId = book;
                    }
                    else
                    {
                        row.Name = BookTitle(item, (item as Audio)?.Album);
                    }

                    row.Album = (item as Audio)?.Album;
                }

                if (streamed)
                {
                    ApplyStreams(row, _mediaSourceManager.GetMediaStreams(item.Id), subtitled);
                }

                if (fromPath)
                {
                    ApplyFile(row, item);
                }

                if (item is Video video && Versions(video, listed) is { Length: > 1 } versions)
                {
                    row.Versions = VersionRows(row, versions, roots, libraries);
                    FoldVersions(row, row.Versions);
                }

                rows.Add(row);
            }
        }
        else
        {
            // The leaf rows already carry every stream attribute, so a series totals its episodes
            // from memory instead of asking the database again for each series and each season.
            var toLeaves = levels![0] == kind;
            var byParent = Shared(new Level(leaf)).ToLookup(r => toLeaves ? r.AncestorId : r.ParentId);

            // What can be opened is the level directly below, which for a series is its seasons
            // rather than the episodes it is totaled from.
            var below = toLeaves && levels[1] != leaf
                ? Shared(new Level(levels[1])).ToLookup(r => r.ParentId)
                : byParent;

            foreach (var item in items)
            {
                var row = NewRow(item, roots, libraries);
                Move(row, merged);
                var children = byParent[item.Id].ToArray();
                Fold(row, children);
                row.Expandable = below[item.Id].Any();

                var others = merged.Others[item.Id].ToArray();
                if (others.Length > 0)
                {
                    row.Folders = others.Select(o => o.Path).ToArray();
                    row.Mixed = new HashSet<string>(row.Mixed ?? new HashSet<string>(), StringComparer.Ordinal) { "path" };
                    row.DateAdded = others.Append(item).Min(o => o.DateCreated > DateTime.MinValue ? o.DateCreated : (DateTime?)null);
                }

                if (kind == BaseItemKind.Folder && children.Length > 0)
                {
                    // Jellyfin dates a folder by the scan that found it.
                    row.DateAdded = children.Min(c => c.DateAdded) ?? row.DateAdded;
                    row.Name = BookTitle(item, children[0].Album);
                    row.Year ??= children[0].Year;

                    // Genres locked while empty were emptied on purpose.
                    row.Genres ??= item.LockedFields.Contains(MetadataField.Genres) ? null : children[0].Genres;
                }

                rows.Add(row);
            }
        }

        // Jellyfin keeps the genres of a show on the series, not on its seasons and episodes.
        var shows = kind is BaseItemKind.Season or BaseItemKind.Episode ? Items(BaseItemKind.Series) : null;
        if (shows is not null)
        {
            var genres = shows.ToDictionary(s => s.Id, s => Joined(s.Genres));
            foreach (var row in rows)
            {
                if (row.Genres is null && row.AncestorId is { } show && genres.TryGetValue(show, out var named))
                {
                    row.Genres = named;
                }
            }
        }

        CountDuplicates(kind, items, rows, shows);

        var collections = Holders(Collections());
        for (var at = 0; at < rows.Count; at++)
        {
            var row = rows[at];
            row.Collections = Listed(merged.Others[row.Id].Select(o => o.Id).Prepend(row.Id).SelectMany(id => collections[id]));
            row.SortName = SortName(row.Name, items[at].ForcedSortName);

            // Jellyfin keeps genres and collections on an item, not on its other versions.
            foreach (var version in row.Versions)
            {
                version.Genres = row.Genres;
                version.Collections = row.Collections;
                version.Duplicates = row.Duplicates;
                version.SortName = row.SortName + " " + SortName(version.Name, null);
            }
        }

        _logger.LogDebug("Built {Count} inventory rows for {Kind} in {Elapsed} ms", rows.Count, kind, watch.ElapsedMilliseconds);
        return rows;
    }

    private static IEnumerable<BaseItem> InPlayOrder(IEnumerable<BaseItem> files)
        => files
            .OrderBy(f => f.ParentIndexNumber ?? Number(PartName(), Path.GetDirectoryName(f.Path)) ?? 0)
            .ThenBy(f => f.IndexNumber ?? 0)
            .ThenBy(f => f.Path, _natural);

    /// <summary>
    /// Gets the files the table lists below each book, album, show or season, in that order.
    /// </summary>
    /// <param name="kind">The kind of folder.</param>
    /// <returns>The ids of the files by the id of their folder.</returns>
    public ILookup<Guid, Guid> Leaves(BaseItemKind kind)
    {
        var levels = Hierarchy.Of(kind);
        var files = levels is null || levels[^1] == kind ? [] : Shared(new Level(levels[^1]));
        return files.ToLookup(r => (levels![0] == kind ? r.AncestorId : r.ParentId) ?? Guid.Empty, r => r.Id);
    }

    // Taken from the name the row shows rather than the item's own, which for an episode or a track
    // leads with its number and for an audiobook is not the album it is shown by.
    private string SortName(string name, string? forced)
        => BaseItem.GetSortName(string.IsNullOrEmpty(forced) ? name : forced, true, _config.Configuration);

    private IReadOnlyList<BaseItem> Items(BaseItemKind kind)
    {
        if (kind == BaseItemKind.Folder)
        {
            return Books();
        }

        var items = Stored(kind);
        if (kind is not (BaseItemKind.Series or BaseItemKind.Season))
        {
            return items;
        }

        var merged = Merge();
        return items.Where(i => !merged.Into.ContainsKey(i.Id)).ToArray();
    }

    private BaseItem[] Stored(BaseItemKind kind)
    {
        var libraries = Libraries();
        return _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [kind],
            Recursive = true,
            IsVirtualItem = false,
            // Kept wherever the sorted column ties, which is what orders the episodes of a season.
            OrderBy =
            [
                (ItemSortBy.ParentIndexNumber, SortOrder.Ascending),
                (ItemSortBy.IndexNumber, SortOrder.Ascending),
                (ItemSortBy.SortName, SortOrder.Ascending)
            ],
            DtoOptions = kind == BaseItemKind.AudioBook ? Lean(ItemFields.Settings, ItemFields.ProviderIds) : Lean(ItemFields.ProviderIds)
            // A trailer or a making of belongs to the film it sits with, not to a row of its own.
        }).Where(item => item.ExtraType is null && Owner(item, libraries) == item).ToArray();
    }

    // Jellyfin's client shows a show kept in several folders of a library as one, under the lowest of their ids, and so its seasons.
    private Merged Merge()
    {
        var generation = Volatile.Read(ref _generation);
        if (_merged is { } known && known.Generation == generation)
        {
            return known;
        }

        var into = new Dictionary<Guid, BaseItem>();
        var others = new List<BaseItem>();
        void Add(IEnumerable<BaseItem> copies)
        {
            var ordered = copies.OrderBy(c => c.Id.ToString(), StringComparer.Ordinal).ToArray();
            foreach (var copy in ordered[1..])
            {
                into[copy.Id] = ordered[0];
                others.Add(copy);
            }
        }

        foreach (var shows in Stored(BaseItemKind.Series).GroupBy(s => s.GetPresentationUniqueKey(), StringComparer.Ordinal))
        {
            Add(shows);
        }

        var numbered = Stored(BaseItemKind.Season).OfType<Season>().Where(s => s.IndexNumber.HasValue && !s.SeriesId.Equals(default));
        foreach (var seasons in numbered.GroupBy(s => (Show: into.GetValueOrDefault(s.SeriesId)?.Id ?? s.SeriesId, s.IndexNumber)))
        {
            Add(seasons);
        }

        return _merged = new Merged(generation, into, others.ToLookup(o => into[o.Id].Id));
    }

    private static void Move(InventoryRow row, Merged merged)
    {
        if (row.ParentId is { } parent && merged.Into.TryGetValue(parent, out var folder))
        {
            row.ParentId = folder.Id;
        }

        if (row.AncestorId is { } ancestor && merged.Into.TryGetValue(ancestor, out var show))
        {
            row.AncestorId = show.Id;
            row.SeriesName = show.Name;
        }
    }

    /// <summary>
    /// Gets the item whose row another belongs to: the film of a version, or the show or season that one in another folder is merged into.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>That item, or the item itself where it has a row of its own.</returns>
    public BaseItem Owner(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Merge().Into.GetValueOrDefault(item.Id) ?? Owner(item, Libraries());
    }

    /// <summary>
    /// Gets the ids Jellyfin keeps the item of a row under, one per folder of a show or season.
    /// </summary>
    /// <param name="item">The item of the row.</param>
    /// <returns>Its own id and those merged into it.</returns>
    public IEnumerable<Guid> Copies(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Merge().Others[item.Id].Select(o => o.Id).Prepend(item.Id);
    }

    // Jellyfin 12.1 lists a version filed in another folder than its film, but its client groups the two within a library.
    private BaseItem Owner(BaseItem item, List<Folder> libraries)
        => item is Video video && Film(video) is { } film && Together(video, film, libraries) ? film : item;

    private bool Together(Video version, Video film, List<Folder> libraries)
        => version is Episode episode
            ? episode.Series is { } show && (film as Episode)?.Series is { } other
                && string.Equals(show.GetPresentationUniqueKey(), other.GetPresentationUniqueKey(), StringComparison.Ordinal)
            : _libraryManager.GetCollectionFolders(version, libraries).Intersect(_libraryManager.GetCollectionFolders(film, libraries)).Any();

    // Once a film gets a new default version, Jellyfin can leave a version pointing at a film that doesn't have it.
    private Video? Film(Video version)
        => version.PrimaryVersionId is { } id && _libraryManager.GetItemById(id) is Video film && film.GetAllVersions().Any(v => v.Id.Equals(version.Id))
            ? film
            : null;

    private List<Folder> Libraries() => _libraryManager.GetUserRootFolder().Children.OfType<Folder>().ToList();

    private IReadOnlyList<BaseItem> Books()
    {
        var ids = Shared(new Level(BaseItemKind.AudioBook)).Select(r => r.AncestorId).OfType<Guid>().Distinct().ToArray();
        return ids.Length == 0
            ? []
            : _libraryManager.GetItemList(new InternalItemsQuery
            {
                ItemIds = ids,
                OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)],
                DtoOptions = Lean(ItemFields.Settings)
            });
    }

    // Jellyfin keeps no item for a folder that holds a single file, which then hangs off the folder above it.
    private Dictionary<Guid, Guid> BookFolders(IReadOnlyList<BaseItem> files)
    {
        var shelves = _libraryManager.GetVirtualFolders().SelectMany(f => f.Locations).ToHashSet(StringComparer.Ordinal);
        var parents = Folders(files.Select(f => f.ParentId));

        // A disc, a folder named CD1 or Disc 2, belongs to the book in the folder above it.
        var holders = Folders(parents.Values.Where(f => DiscNumber(f.Path) is not null).Select(f => f.ParentId));

        var books = new Dictionary<Guid, Guid>();
        foreach (var file in files)
        {
            if (!parents.TryGetValue(file.ParentId, out var book))
            {
                continue;
            }

            if (DiscNumber(book.Path) is not null && holders.TryGetValue(book.ParentId, out var holder))
            {
                book = holder;
            }

            var folder = Path.GetDirectoryName(file.Path);
            if (!shelves.Contains(book.Path)
                && (string.Equals(book.Path, folder, StringComparison.Ordinal)
                    || (DiscNumber(folder) is not null && string.Equals(book.Path, Path.GetDirectoryName(folder), StringComparison.Ordinal))))
            {
                books[file.Id] = book.Id;
            }
        }

        return books;
    }

    private Dictionary<Guid, BaseItem> Folders(IEnumerable<Guid> ids)
    {
        var wanted = ids.Where(id => !id.Equals(default)).Distinct().ToArray();
        return wanted.Length == 0
            ? []
            : _libraryManager.GetItemList(new InternalItemsQuery { ItemIds = wanted, DtoOptions = Lean() })
                .Where(f => f is Folder and not ICollectionFolder)
                .ToDictionary(f => f.Id);
    }

    private static int? DiscNumber(string? path) => Number(DiscName(), path);

    private static int? Number(Regex name, string? path)
        => path is not null && name.Match(Path.GetFileName(path)) is { Success: true } match
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;

    // Jellyfin locks an edited field only when told to, but keeps a folder it has not renamed under its name on disk.
    private static string BookTitle(BaseItem book, string? album)
        => string.IsNullOrEmpty(album)
            || book.LockedFields.Contains(MetadataField.Name)
            || (book is Folder && !string.Equals(book.Name, Path.GetFileName(book.Path), StringComparison.Ordinal))
                ? book.Name ?? string.Empty
                : album;

    [GeneratedRegex(@"^(?:cd|dis[ck])\s*([0-9]{1,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex DiscName();

    // The folders Jellyfin takes for parts of one album.
    [GeneratedRegex(@"^[-.()\s]*(?:cd|digital media|dis[ck]|vol(?:ume)?|part|act)[-.()\s]*([0-9]{1,3})(?![^-.()\s])", RegexOptions.IgnoreCase)]
    private static partial Regex PartName();

    // Jellyfin 12.1 lists a version filed in another library as a row of its own, which weighs itself and the versions beside it.
    private Video[] Versions(Video video, HashSet<Guid> listed)
        => HasVersions(video)
            ? [video, .. video.GetAllVersions().Where(v => !listed.Contains(v.Id) && (Film(v) is not { } film || film.Id.Equals(video.Id) || !listed.Contains(film.Id)))]
            : [];

    private InventoryRow[] VersionRows(InventoryRow item, IReadOnlyList<Video> versions, List<Folder> roots, Dictionary<Guid, string?> libraries)
    {
        // Jellyfin labels a version by what the name of its file adds to the name the versions share.
        var names = versions.Select(FileName).ToArray();
        var shared = Prefix(names);
        var labels = names.Select(name => name[shared.Length..].Trim(_delimiters) is { Length: > 0 } label ? label : null).ToArray();
        var title = Title(item.Name, shared.Trim(_delimiters), names[0]);
        var rows = new InventoryRow[versions.Count];
        for (var at = 0; at < versions.Count; at++)
        {
            var row = at == 0 ? item.Copy() : NewRow(versions[at], roots, libraries);
            if (at > 0)
            {
                ApplyStreams(row, _mediaSourceManager.GetMediaStreams(versions[at].Id), true);
            }

            row.Name = labels[at] is { } label ? $"{title} - {label}" : item.Name;
            row.Year = item.Year;
            row.Artists = item.Artists;
            row.SeriesName = item.SeriesName;
            row.SeasonNumber = item.SeasonNumber;
            row.EpisodeNumber = item.EpisodeNumber;
            row.ParentId = item.Id;
            row.VersionOf = item.Id;
            row.AncestorId = item.AncestorId ?? item.Id;
            rows[at] = row;
        }

        return rows;
    }

    // Jellyfin gives a film the runtime of the cut it plays by default.
    private static void FoldVersions(InventoryRow row, IReadOnlyList<InventoryRow> versions)
    {
        var duration = row.Duration;
        var mixed = Fold(row, versions);
        row.Duration = duration;
        row.Rateable = false;
        row.TotalBitrate = CommonValue(versions, v => v.TotalBitrate, mixed, "totalBitrate");
        row.SizePerHour = CommonValue(versions, v => v.SizePerHour, mixed, "sizePerHour");
        if (versions.Select(v => v.Path).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            mixed.Add("path");
        }

        row.Expandable = true;
    }

    // Jellyfin names an episode or a music video after the file of its default version.
    private static string Title(string name, string stem, string file)
    {
        var bare = name.TrimEnd(_delimiters);
        if (stem.Length > 0 && string.Equals(bare, stem, StringComparison.OrdinalIgnoreCase))
        {
            return bare;
        }

        return stem.Length > 0 && string.Equals(bare, file.TrimEnd(_delimiters), StringComparison.OrdinalIgnoreCase) ? stem : name;
    }

    private static string FileName(Video video)
    {
        var name = video.VideoType is VideoType.Dvd or VideoType.BluRay
            ? Path.GetFileName(video.Path)
            : Path.GetFileNameWithoutExtension(video.Path);
        return video.AdditionalParts.Length == 0
            ? name ?? string.Empty
            : PartNumber().Replace(name ?? string.Empty, string.Empty);
    }

    // The part number of Jellyfin's stacking rules, as in "Film - 1080p - Part 1".
    [GeneratedRegex(@"(?:(?<=[\])}])|[ _.-]+)[(\[]?(?:cd|dvd|part|pt|dis[ck])[ _.-]*(?:[0-9]+|[a-d])[)\]]?$", RegexOptions.IgnoreCase)]
    private static partial Regex PartNumber();

    // Cut back to the end of a word, or "1080p" and "1440p" would share their "1".
    private static string Prefix(IReadOnlyList<string> names)
    {
        var first = names[0];
        var at = 0;
        while (at < first.Length && names.All(n => at < n.Length && char.ToUpperInvariant(n[at]) == char.ToUpperInvariant(first[at])))
        {
            at++;
        }

        if (at > 0 && char.IsLetterOrDigit(first[at - 1]) && names.Any(n => at < n.Length && char.IsLetterOrDigit(n[at])))
        {
            while (at > 0 && char.IsLetterOrDigit(first[at - 1]))
            {
                at--;
            }
        }

        // Jellyfin's docs put a label in square brackets, which the names then share the opening one of.
        var bracket = first.LastIndexOfAny(['[', '(', '{'], Math.Max(at - 1, 0));
        return first[..(bracket >= 0 && first.IndexOfAny([']', ')', '}'], bracket, at - bracket) < 0 ? bracket : at)];
    }

    // Items Jellyfin keeps as versions of one another are one title to it, and not counted as duplicates.
    private static void CountDuplicates(BaseItemKind kind, IReadOnlyList<BaseItem> items, List<InventoryRow> rows, IReadOnlyList<BaseItem>? shows)
    {
        var series = shows is null ? null : Shows(shows);
        var keys = new string[items.Count][];
        for (var at = 0; at < items.Count; at++)
        {
            var row = rows[at];
            var show = row.AncestorId is { } id ? series?.GetValueOrDefault(id, id) ?? id : (Guid?)null;
            keys[at] = kind switch
            {
                BaseItemKind.Season when show is not null && row.SeasonNumber is { } season
                    => [string.Create(CultureInfo.InvariantCulture, $"{show:N}/{season}")],
                BaseItemKind.Episode when show is not null && row.EpisodeNumber is { } episode
                    => [string.Create(CultureInfo.InvariantCulture, $"{show:N}/{row.SeasonNumber}/{episode}")],
                _ => Ids(items[at], Providers(kind))
            };
        }

        var titles = Titles(keys);
        // Jellyfin 12.0 clears a merged copy's PrimaryVersionId on the next scan, while the primary still lists the copy.
        var primaries = new Dictionary<Guid, Guid>();
        foreach (var video in items.OfType<Video>().Where(v => v.PrimaryVersionId is null && HasVersions(v)))
        {
            foreach (var version in video.GetAllVersions())
            {
                primaries.TryAdd(version.Id, video.Id);
            }
        }

        var groups = items.Select(i => primaries.TryGetValue(i.Id, out var primary) ? primary : (i as Video)?.PrimaryVersionId ?? i.Id).ToArray();
        var members = Enumerable.Range(0, items.Count)
            .Where(at => titles[at].HasValue)
            .ToLookup(at => titles[at]!.Value, at => groups[at]);
        for (var at = 0; at < rows.Count; at++)
        {
            rows[at].Duplicates = titles[at] is { } title ? members[title].Where(g => !g.Equals(groups[at])).Distinct().Count() : null;
        }
    }

    // A show without an id is a title of its own, so its episodes are still held against one another.
    private static Dictionary<Guid, Guid> Shows(IReadOnlyList<BaseItem> shows)
    {
        var titles = Titles(shows.Select(s => Ids(s, Providers(BaseItemKind.Series))).ToArray());
        return shows.Select((show, at) => (show.Id, Title: titles[at] is { } title ? shows[title].Id : show.Id))
            .ToDictionary(s => s.Id, s => s.Title);
    }

    private static MetadataProvider[] Providers(BaseItemKind kind) => kind switch
    {
        BaseItemKind.Movie or BaseItemKind.Series or BaseItemKind.MusicVideo or BaseItemKind.Video
            => [MetadataProvider.Tmdb, MetadataProvider.Imdb, MetadataProvider.Tvdb],
        BaseItemKind.MusicAlbum => [MetadataProvider.MusicBrainzAlbum],
        BaseItemKind.Audio => [MetadataProvider.MusicBrainzTrack],
        _ => []
    };

    private static string[] Ids(BaseItem item, MetadataProvider[] providers)
        => providers.Select(p => item.GetProviderId(p) is { Length: > 0 } id ? p + ":" + id.Trim() : null).OfType<string>().ToArray();

    // One item can share an id with a second and another id with a third, which makes the three one title.
    private static int?[] Titles(IReadOnlyList<IReadOnlyList<string>> keys)
    {
        var parent = Enumerable.Range(0, keys.Count).ToArray();
        int Root(int at)
        {
            while (parent[at] != at)
            {
                at = parent[at] = parent[parent[at]];
            }

            return at;
        }

        var claimed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var at = 0; at < keys.Count; at++)
        {
            foreach (var key in keys[at])
            {
                if (claimed.TryGetValue(key, out var other))
                {
                    parent[Root(at)] = Root(other);
                }
                else
                {
                    claimed[key] = at;
                }
            }
        }

        return keys.Select((k, at) => k.Count > 0 ? Root(at) : (int?)null).ToArray();
    }

    private static HashSet<string> Fold(InventoryRow row, IReadOnlyList<InventoryRow> children)
    {
        row.Children = children.Count;
        if (children.Count == 0)
        {
            // A series whose episodes are all missing would otherwise report its metadata runtime.
            row.Size = null;
            row.Duration = null;
            row.Container = null;
            return [];
        }

        var mixed = new HashSet<string>(StringComparer.Ordinal);
        row.Mixed = mixed;

        row.Size = children.Any(c => c.Size.HasValue) ? children.Sum(c => c.Size ?? 0) : null;
        // Rounded, or adding up seventy-two episodes writes 721.6560000000011 into the spreadsheet.
        row.Duration = children.Any(c => c.Duration.HasValue)
            ? Math.Round(children.Sum(c => c.Duration ?? 0), 3)
            : null;

        row.Container = Common(children, c => c.Container, mixed, "container");
        row.VideoCodec = Common(children, c => c.VideoCodec, mixed, "videoCodec");
        row.VideoProfile = Common(children, c => c.VideoProfile, mixed, "videoProfile");
        row.Resolution = Common(children, c => c.Resolution, mixed, "resolution");
        row.Quality = Lowest(row, children, mixed);
        row.VideoRange = Common(children, c => c.VideoRange, mixed, "videoRange");
        row.DolbyVision = Common(children, c => c.DolbyVision, mixed, "dolbyVision");
        row.PixelFormat = Common(children, c => c.PixelFormat, mixed, "pixelFormat");
        row.AudioCodec = Common(children, c => c.AudioCodec, mixed, "audioCodec");
        row.AudioLayout = Common(children, c => c.AudioLayout, mixed, "audioLayout");
        row.SpatialAudio = Common(children, c => c.SpatialAudio, mixed, "spatialAudio");
        row.AudioLanguages = Common(children, c => c.AudioLanguages, mixed, "audioLanguages");
        row.SubtitleLanguages = Common(children, c => c.SubtitleLanguages, mixed, "subtitleLanguages");
        row.Authors = Common(children, c => c.Authors, mixed, "authors");
        row.Narrators = Common(children, c => c.Narrators, mixed, "narrators");

        row.Width = CommonValue(children, c => c.Width, mixed, null);
        row.Height = CommonValue(children, c => c.Height, mixed, "height");
        row.BitDepth = CommonValue(children, c => c.BitDepth, mixed, "bitDepth");
        row.FrameRate = CommonValue(children, c => c.FrameRate, mixed, "frameRate");
        row.Interlaced = CommonValue(children, c => c.Interlaced, mixed, "interlaced");
        row.AudioChannels = CommonValue(children, c => c.AudioChannels, mixed, "audioChannels");
        row.AudioSampleRate = CommonValue(children, c => c.AudioSampleRate, mixed, "audioSampleRate");
        row.AudioBitrate = CommonValue(children, c => c.AudioBitrate, mixed, "audioBitrate");
        row.VideoBitrate = CommonValue(children, c => c.VideoBitrate, mixed, "videoBitrate");
        row.AudioTracks = CommonValue(children, c => c.AudioTracks, mixed, "audioTracks");
        row.SubtitleTracks = CommonValue(children, c => c.SubtitleTracks, mixed, "subtitleTracks");

        row.Rateable = children.All(c => c.Rateable && c.Size.HasValue && c.Duration.HasValue);
        foreach (var rate in _rates)
        {
            if (children.Any(c => c.Mixed?.Contains(rate) == true))
            {
                mixed.Add(rate);
            }
        }

        row.TotalBitrate = row.Rateable && row.Size is > 0 && row.Duration is > 0
            ? (long?)(row.Size.Value * 8 / row.Duration.Value)
            : null;
        return mixed;
    }

    private InventoryRow NewRow(BaseItem item, List<Folder> roots, Dictionary<Guid, string?> libraries)
    {
        var row = new InventoryRow
        {
            Id = item.Id,
            Name = item.Name ?? string.Empty,
            Year = item.ProductionYear,
            Genres = Joined(item.Genres),
            Artists = ArtistsOf(item),
            Path = item.Path,
            Container = ContainerOf(item),
            Size = item.Size,
            DateAdded = item.DateCreated > DateTime.MinValue ? item.DateCreated : null,
            Duration = item.RunTimeTicks is > 0 ? item.RunTimeTicks.Value / (double)TimeSpan.TicksPerSecond : null,
            Library = Library(item, roots, libraries)
        };

        if (item is Video video)
        {
            if (video.AdditionalParts.Length > 0)
            {
                // A stacked film keeps its later parts as items of their own, and carries only the first.
                var parts = video.GetAdditionalParts().ToArray();
                var bytes = (item.Size ?? 0) + parts.Sum(p => p.Size ?? 0);
                row.Size = bytes > 0 ? bytes : null;
                var ticks = (item.RunTimeTicks ?? 0) + parts.Sum(p => p.RunTimeTicks ?? 0);
                row.Duration = ticks > 0 ? ticks / (double)TimeSpan.TicksPerSecond : null;
            }

            // Jellyfin weighs a disc folder by the first file of its title.
            if (video.VideoType is VideoType.Dvd or VideoType.BluRay)
            {
                row.Size = FolderSize(item.Path);
                row.Rateable = false;
            }
        }

        // Jellyfin weighs a .strm by its text, not by what it points at.
        if (item.IsShortcut)
        {
            row.Size = null;
            row.Rateable = false;
        }

        if (item is Episode episode)
        {
            // Jellyfin can leave the show and the season of a new episode empty until it refreshes it.
            row.SeriesName = episode.SeriesName ?? episode.Series?.Name;
            row.SeasonNumber = episode.ParentIndexNumber;
            row.EpisodeNumber = episode.IndexNumber;
            row.ParentId = Identifier(episode.SeasonId) ?? Identifier(episode.FindSeasonId());
            row.AncestorId = Identifier(episode.SeriesId) ?? Identifier(episode.FindSeriesId());
        }
        else if (item is Season season)
        {
            row.SeriesName = season.SeriesName;
            row.SeasonNumber = season.IndexNumber;
            row.ParentId = Identifier(season.SeriesId);
            row.AncestorId = row.ParentId;
        }
        else if (item is Audio track)
        {
            row.ParentId = track.AlbumEntity?.Id;
            row.AncestorId = row.ParentId;
        }

        return row;
    }

    // One walk up the parents per folder, each step a query; without a parent it starts at the owner.
    private string? Library(BaseItem item, List<Folder> roots, Dictionary<Guid, string?> known)
    {
        if (known.TryGetValue(item.ParentId, out var name))
        {
            return name;
        }

        name = _libraryManager.GetCollectionFolders(item, roots).FirstOrDefault()?.Name;
        if (!item.ParentId.Equals(default))
        {
            known[item.ParentId] = name;
        }

        return name;
    }

    // Jellyfin keeps every name ffprobe has for a format, "mov,mp4,m4a,3gp,3g2,mj2", and shows the one the file goes by.
    private static string? ContainerOf(BaseItem item)
    {
        var names = item.Container?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names is not { Length: > 1 })
        {
            return item.Container;
        }

        var suffix = Path.GetExtension(item.Path)?.TrimStart('.').ToLowerInvariant();

        // An audiobook or an iTunes video is an MP4 under a name ffprobe does not list.
        return names.FirstOrDefault(n => string.Equals(n, suffix, StringComparison.OrdinalIgnoreCase))
            ?? (suffix is "m4b" or "m4v" && names.Contains("mp4", StringComparer.OrdinalIgnoreCase) ? suffix : names[0]);
    }

    private static ILookup<Guid, string> Holders(IEnumerable<Folder> targets)
        => targets
            .SelectMany(t => t.LinkedChildren.Select(c => (c.ItemId, t.Name)))
            .Where(link => link.ItemId.HasValue)
            .ToLookup(link => link.ItemId!.Value, link => link.Name);

    private static string[]? Listed(IEnumerable<string> names) => Joined(names.Order(_natural));

    private static string[]? Joined(IEnumerable<string> values)
        => values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() is { Length: > 0 } all
            ? all
            : null;

    // An audiobook names its authors as artists, and those have a column of their own.
    private static string[]? ArtistsOf(BaseItem item) => item switch
    {
        AudioBook => null,
        MusicAlbum album => Joined(album.AlbumArtists.Count > 0 ? album.AlbumArtists : album.Artists),
        IHasArtist music => Joined(music.Artists),
        _ => null
    };

    private static Guid? Identifier(Guid value) => value.Equals(default) ? null : value;

    // A disc folder can sit in the film's folder, beside its extras and files Jellyfin ignores.
    private static long? FolderSize(string? path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return null;
            }

            var folder = new DirectoryInfo(path);
            var disc = IsDisc(folder) ? folder : folder.EnumerateDirectories().FirstOrDefault(IsDisc);
            return disc is null
                ? folder.EnumerateFiles().Sum(f => f.Length)
                : disc.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Jellyfin's own title for a Dolby Vision stream names the layer it falls back on in brackets.
    private static string? RangeName(MediaStream video) => video.VideoRangeType switch
    {
        VideoRangeType.Unknown => null,
        VideoRangeType.HDR10Plus => "HDR10+",
        VideoRangeType.DOVI => "Dolby Vision",
        VideoRangeType.DOVIWithHDR10 => "Dolby Vision (HDR10)",
        VideoRangeType.DOVIWithHDR10Plus => "Dolby Vision (HDR10+)",
        VideoRangeType.DOVIWithHLG => "Dolby Vision (HLG)",
        VideoRangeType.DOVIWithSDR => "Dolby Vision (SDR)",
        VideoRangeType.DOVIWithEL => "Dolby Vision EL (HDR10)",
        VideoRangeType.DOVIWithELHDR10Plus => "Dolby Vision EL (HDR10+)",

        // Jellyfin plays a Dolby Vision stream out of spec as its base layer.
        VideoRangeType.DOVIInvalid when string.Equals(video.ColorTransfer, "arib-std-b67", StringComparison.OrdinalIgnoreCase) => "HLG",
        VideoRangeType.DOVIInvalid => video.VideoRange == VideoRange.HDR ? "HDR10" : "SDR",
        _ => video.VideoRangeType.ToString()
    };

    private static bool IsDisc(DirectoryInfo folder) => _discFolders.Contains(folder.Name, StringComparer.OrdinalIgnoreCase);

    // Jellyfin names no container for a photo, a book or an audiobook, and keeps a photo's
    // dimensions on the item rather than on a stream. Both are only read where nothing was found.
    private static void ApplyFile(InventoryRow row, BaseItem item)
    {
        // A folder that happens to carry a dot, such as "Show 2.0" or "Dune 2.10", is not a format.
        if (string.IsNullOrEmpty(row.Container)
            && Path.GetExtension(item.Path) is { Length: > 2 } suffix
            && suffix[1..].All(char.IsAsciiLetterOrDigit)
            && suffix[1..].Any(char.IsAsciiLetter))
        {
            row.Container = suffix[1..].ToLowerInvariant();
        }

        if (row.Height is null && item.Width > 0 && item.Height > 0)
        {
            row.Width = item.Width;
            row.Height = item.Height;
            row.Resolution = string.Create(CultureInfo.InvariantCulture, $"{item.Width}x{item.Height}");
        }
    }

    private void ApplyStreams(InventoryRow row, IReadOnlyList<MediaStream> streams, bool subtitled)
    {
        var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        if (video is not null)
        {
            row.VideoCodec = video.Codec;
            row.VideoProfile = video.Profile;
            row.VideoBitrate = video.BitRate;
            row.Width = video.Width is > 0 ? video.Width : null;
            row.Height = video.Height is > 0 ? video.Height : null;
            row.FrameRate = video.ReferenceFrameRate is { } rate ? MathF.Round(rate, 3) : null;
            row.BitDepth = video.BitDepth;
            row.PixelFormat = video.PixelFormat;
            row.Interlaced = video.IsInterlaced;
            row.Resolution = video.Width is > 0 && video.Height is > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{video.Width}x{video.Height}")
                : null;
            row.Quality = video.Width is > 0 && video.Height is > 0
                ? VideoQuality.Of(video.Width.Value, video.Height.Value, video.IsInterlaced)
                : null;
            row.VideoRange = RangeName(video);
            row.DolbyVision = video.VideoDoViTitle;
        }

        var audioStreams = streams.Where(s => s.Type == MediaStreamType.Audio).ToArray();
        var audio = audioStreams.FirstOrDefault(s => s.IsDefault) ?? audioStreams.FirstOrDefault();
        if (audio is not null)
        {
            row.AudioCodec = audio.Codec;
            row.AudioLayout = audio.ChannelLayout;
            row.AudioChannels = audio.Channels;
            row.AudioBitrate = audio.BitRate;
            row.AudioSampleRate = audio.SampleRate;
            row.SpatialAudio = audio.AudioSpatialFormat == AudioSpatialFormat.None ? null : audio.AudioSpatialFormat.ToString();
        }

        // A file waiting to be probed has no streams at all, not a file that carries no sound.
        row.AudioTracks = streams.Count > 0 ? audioStreams.Length : null;
        row.AudioLanguages = Join(audioStreams.Select(s => s.Language));

        var subtitles = subtitled ? streams.Where(s => s.Type == MediaStreamType.Subtitle).ToArray() : null;
        row.SubtitleTracks = subtitles is not null && streams.Count > 0 ? subtitles.Length : null;
        row.SubtitleLanguages = subtitles is null ? null : Join(subtitles.Select(s => s.Language));

        row.TotalBitrate = row.Rateable && row.Size is > 0 && row.Duration is > 0
            ? (long?)(row.Size.Value * 8 / row.Duration.Value)
            : streams.Sum(s => (long)(s.BitRate ?? 0)) is var sum && sum > 0 ? sum : null;
    }

    private string[]? Join(IEnumerable<string?> values)
    {
        // "und" is the ISO 639-2 code for undetermined, not a German word.
        var distinct = values
            .Select(v => string.IsNullOrWhiteSpace(v) ? "und" : _languages.Code(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return distinct.Length > 0 ? distinct : null;
    }

    // A value the children disagree on is left empty and the column noted, so the table can word it
    // rather than showing the blank cell an unprobed file gets. Nothing counts as disagreement.
    private static T? CommonValue<T>(
        IReadOnlyList<InventoryRow> children,
        Func<InventoryRow, T?> read,
        ISet<string> mixed,
        string? column)
        where T : struct
    {
        // An episode kept in versions that differ is mixed itself, and its series with it.
        if (column is not null && children.Any(c => c.Mixed?.Contains(column) == true))
        {
            mixed.Add(column);
            return null;
        }

        var values = children.Select(read).Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        var distinct = values.Distinct().Take(2).ToArray();
        if (distinct.Length == 1 && values.Length == children.Count)
        {
            return distinct[0];
        }

        if (distinct.Length > 0 && column is not null)
        {
            mixed.Add(column);
        }

        return null;
    }

    private static string? Lowest(InventoryRow row, IReadOnlyList<InventoryRow> children, ISet<string> mixed)
    {
        if (children.Any(c => c.Mixed?.Contains("quality") == true))
        {
            mixed.Add("quality");
            return null;
        }

        var known = children.Where(c => c.Quality is not null).ToArray();
        if (known.Length == 0)
        {
            return null;
        }

        // A file the scan has not read yet could be below the lowest one known.
        if (known.Length < children.Count)
        {
            mixed.Add("quality");
            return null;
        }

        var lowest = known.MinBy(c => (VideoQuality.Rank(c.Quality) ?? int.MaxValue, c.Quality!.EndsWith('i') ? 0 : 1))!.Quality;
        row.QualityVaries = known.Any(c => c.QualityVaries || !string.Equals(c.Quality, lowest, StringComparison.OrdinalIgnoreCase));
        return lowest;
    }

    private static string? Common(
        IReadOnlyList<InventoryRow> children,
        Func<InventoryRow, string?> read,
        ISet<string> mixed,
        string column)
        => Common(children, c => read(c) is { Length: > 0 } value ? value : null, mixed, column, StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<string>? Common(
        IReadOnlyList<InventoryRow> children,
        Func<InventoryRow, IReadOnlyList<string>?> read,
        ISet<string> mixed,
        string column)
        => Common(children, read, mixed, column, NamesComparer.Instance);

    private static T? Common<T>(
        IReadOnlyList<InventoryRow> children,
        Func<InventoryRow, T?> read,
        ISet<string> mixed,
        string column,
        IEqualityComparer<T> comparer)
        where T : class
    {
        if (children.Any(c => c.Mixed?.Contains(column) == true))
        {
            mixed.Add(column);
            return null;
        }

        var values = children.Select(read).OfType<T>().ToArray();
        var distinct = values.Distinct(comparer).Take(2).ToArray();
        if (distinct.Length == 1 && values.Length == children.Count)
        {
            return distinct[0];
        }

        if (distinct.Length > 0)
        {
            mixed.Add(column);
        }

        return null;
    }

    private sealed record Cached(int Generation, long Started, Lazy<IReadOnlyList<InventoryRow>> Rows);

    private sealed record Counted(int Generation, int Count);

    private sealed record Merged(int Generation, Dictionary<Guid, BaseItem> Into, ILookup<Guid, BaseItem> Others);

    private sealed record Versioned(int Generation, int Rows, bool HasVersions);

    private sealed class NamesComparer : IEqualityComparer<IReadOnlyList<string>>
    {
        public static NamesComparer Instance { get; } = new();

        public bool Equals(IReadOnlyList<string>? x, IReadOnlyList<string>? y)
            => ReferenceEquals(x, y) || (x is not null && y is not null && x.SequenceEqual(y, StringComparer.OrdinalIgnoreCase));

        public int GetHashCode(IReadOnlyList<string> obj)
        {
            var hash = default(HashCode);
            foreach (var name in obj)
            {
                hash.Add(name, StringComparer.OrdinalIgnoreCase);
            }

            return hash.ToHashCode();
        }
    }

    // Empty cells belong at the end whichever way the column is sorted, so the direction is applied
    // here rather than by OrderByDescending, which would reverse the nulls along with the values.
    private sealed class NullsLastComparer : IComparer<IComparable?>
    {
        private static readonly NullsLastComparer[] _all = [new(1, false), new(-1, false), new(1, true), new(-1, true)];

        private readonly int _sign;

        private readonly bool _ordinal;

        private NullsLastComparer(int sign, bool ordinal)
        {
            _sign = sign;
            _ordinal = ordinal;
        }

        // Jellyfin's database compares the sort names it folds without a collation, byte by byte.
        public static NullsLastComparer For(bool descending, bool ordinal) => _all[(descending ? 1 : 0) + (ordinal ? 2 : 0)];

        public int Compare(IComparable? x, IComparable? y)
        {
            if (x is null)
            {
                return y is null ? 0 : 1;
            }

            if (y is null)
            {
                return -1;
            }

            // Linguistic rather than ordinal, or "Ärzte" sorts behind "Zulu" in four of the five
            // languages this ships with, and digits by their value, or "Season 10" sorts ahead of "Season 2".
#pragma warning disable CA1309
            return _sign * (x is string a && y is string b
                ? (_ordinal ? string.CompareOrdinal(a, b) : string.Compare(a, b, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering))
                : x.CompareTo(y));
#pragma warning restore CA1309
        }
    }
}
