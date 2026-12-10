using System.Text.RegularExpressions;

namespace Events.Api.Services.Bot;

// Category keywords: "drag, drag king, queen". The bot gives a found event every category whose keyword appears in
// its title or description, as a whole word or phrase, ignoring upper/lower case ("art" doesn't match "party").
public static class CategoryKeywords
{
    public const int MaxLength = 1000;

    private static readonly char[] Separators = [',', ';', '\n', '\r'];

    /// <summary>The keywords as a list: trimmed, lowercase, single-spaced, no repeats.</summary>
    public static List<string> Split(string? keywords) =>
        (keywords ?? string.Empty)
            .Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(k => string.Join(' ', k.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .Where(k => k.Length > 0)
            .Distinct()
            .ToList();

    /// <summary>One spelling to store: "drag, drag king, queen".</summary>
    public static string Normalize(string? keywords) => string.Join(", ", Split(keywords));

    /// <summary>Whole-word pattern for a category's keywords, or null if it has none.</summary>
    public static Regex? Pattern(string? keywords)
    {
        var words = Split(keywords);
        if (words.Count == 0) return null;
        // Phrases match across any spacing or line breaks; letters/digits may not touch either end.
        var alternatives = words.Select(w => string.Join(@"\s+", w.Split(' ').Select(Regex.Escape)));
        return new Regex($@"(?<![\p{{L}}\p{{N}}])(?:{string.Join('|', alternatives)})(?![\p{{L}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }
}

/// <summary>Finds which categories' keywords appear in an event's text.</summary>
public class KeywordMatcher
{
    private readonly List<(string Name, Regex Pattern)> categories;

    /// <param name="categories">Category names with their keywords, in display order (the first match wins).</param>
    public KeywordMatcher(IEnumerable<(string Name, string Keywords)> categories)
    {
        this.categories = categories
            .Select(c => (c.Name, Pattern: CategoryKeywords.Pattern(c.Keywords)))
            .Where(c => c.Pattern is not null)
            .Select(c => (c.Name, c.Pattern!))
            .ToList();
    }

    /// <summary>Names of the categories with a keyword in the title or description, in display order.</summary>
    public List<string> Match(string title, string description)
    {
        var text = $"{title}\n{description}";
        return categories.Where(c => c.Pattern.IsMatch(text)).Select(c => c.Name).ToList();
    }
}
