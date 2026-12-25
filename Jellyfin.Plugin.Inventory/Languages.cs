using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using MediaBrowser.Model.Globalization;

namespace Jellyfin.Plugin.Inventory;

/// <summary>
/// Brings the spellings of a language, such as ger, deu, de, de-DE, German and Deutsch, to one code.
/// </summary>
public sealed class Languages
{
    private const string Table = "Jellyfin.Plugin.Inventory.LanguageNames.json";

    private readonly ILocalizationManager _localization;
    private readonly Lazy<FrozenDictionary<string, string>> _names;

    /// <summary>
    /// Initializes a new instance of the <see cref="Languages"/> class.
    /// </summary>
    /// <param name="localization">Instance of the <see cref="ILocalizationManager"/> interface.</param>
    public Languages(ILocalizationManager localization)
    {
        _localization = localization;
        _names = new Lazy<FrozenDictionary<string, string>>(Names);
    }

    /// <summary>
    /// Gets the code Jellyfin keeps for a language: the tag of a regional variant such as pt-br,
    /// else its ISO 639-2/T code. A tag Jellyfin doesn't list counts as its language, so de-DE is deu.
    /// </summary>
    /// <param name="language">A language the way a track or a filter spells it.</param>
    /// <returns>The code, or the language as given where it's unknown or its name fits several languages.</returns>
    public string Code(string language)
    {
        ArgumentNullException.ThrowIfNull(language);
        var spelled = RowFilter.Composed(language);
        while (true)
        {
            // Jellyfin finds the language named Ga before the one with the code ga, which is Irish.
            if (string.Equals(spelled, "ga", StringComparison.OrdinalIgnoreCase))
            {
                return "gle";
            }

            if (_localization.FindLanguageInfo(spelled) is { } culture && Kept(culture) is { } code)
            {
                return code;
            }

            if (_names.Value.TryGetValue(spelled, out var named))
            {
                return named;
            }

            var cut = spelled.LastIndexOf('-');
            if (cut < 0)
            {
                return language;
            }

            spelled = spelled[..cut];
        }
    }

    private static string? Kept(CultureDto culture)
    {
        var tag = culture.TwoLetterISOLanguageName;
        // Jellyfin after 12.4 puts the tag of a variant such as ze in front of its ISO 639-2 codes.
        return tag.Contains('-', StringComparison.Ordinal)
            ? tag
            : culture.ThreeLetterISOLanguageNames.FirstOrDefault(code => !string.Equals(code, tag, StringComparison.OrdinalIgnoreCase));
    }

    private FrozenDictionary<string, string> Names()
    {
        var names = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string code)
        {
            var key = RowFilter.Composed(name);
            names[key] = names.TryGetValue(key, out var known) && !string.Equals(known, code, StringComparison.OrdinalIgnoreCase) ? null : code;
        }

        foreach (var culture in _localization.GetCultures().Where(c => !c.TwoLetterISOLanguageName.Contains('-', StringComparison.Ordinal)))
        {
            if (Kept(culture) is { } code)
            {
                foreach (var part in culture.DisplayName.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    Add(part, code);
                }
            }
        }

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Table)
            ?? throw new InvalidOperationException($"Missing resource {Table}.");
        foreach (var (code, spellings) in JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream) ?? [])
        {
            foreach (var name in spellings)
            {
                Add(name, code);
            }
        }

        return names.Where(n => n.Value is not null).ToFrozenDictionary(n => n.Key, n => n.Value!, StringComparer.OrdinalIgnoreCase);
    }
}
