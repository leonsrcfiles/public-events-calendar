using Events.Api.Models;

namespace Events.Api.Data;

// An event has one color category (CalendarEvent.Category, which paints it on the calendar) and can have more:
// CalendarEvent.Categories holds ALL its category names, comma-separated, color category first, e.g. "DRAG,DANCE".
// Category names can't contain commas (see CategoryRequest).
public static class EventCategories
{
    public const int MaxPerEvent = 12;

    // Every category of the event, color category first, normalized and without repeats.
    // Events saved before multiple categories existed only have Category; this covers them too.
    public static List<string> Of(CalendarEvent e) => Combine(e.Category, Parse(e.Categories));

    public static bool Has(CalendarEvent e, string name) => Of(e).Contains(name);

    // Names from the stored text, normalized, without repeats or blanks.
    public static List<string> Parse(string? text) =>
        Clean((text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries));

    public static List<string> Clean(IEnumerable<string?> names) =>
        names.Select(EventLimits.NormalizeCategory).Where(n => n.Length > 0).Distinct().ToList();

    // The color category first (when there is one), then the others in their order.
    public static List<string> Combine(string? colorCategory, IEnumerable<string?> names)
    {
        var primary = EventLimits.NormalizeCategory(colorCategory);
        var all = Clean(names).Where(n => n != primary).ToList();
        if (primary.Length > 0) all.Insert(0, primary);
        return all;
    }

    // Sets both fields. With no color category given, the first category becomes the color category.
    public static void Set(CalendarEvent e, string? colorCategory, IEnumerable<string?> names)
    {
        var all = Combine(colorCategory, names);
        e.Category = all.Count > 0 ? all[0] : string.Empty;
        e.Categories = string.Join(',', all);
    }

    // Renames (or merges) one category on the event. Returns true when the event had it.
    public static bool Rename(CalendarEvent e, string from, string to)
    {
        var all = Of(e);
        if (!all.Contains(from)) return false;
        Set(e, e.Category == from ? to : e.Category, all.Select(n => n == from ? to : n));
        return true;
    }

    // Takes one category off the event. If it was the color category, the next one takes its place.
    public static bool Remove(CalendarEvent e, string name)
    {
        var all = Of(e);
        if (!all.Remove(name)) return false;
        Set(e, e.Category == name ? null : e.Category, all);
        return true;
    }
}
