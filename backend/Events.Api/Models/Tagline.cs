namespace Events.Api.Models;

// A line shown under the banner title ("your presence is a gift. be generous."). Admins manage the list under
// Taglines; each visitor sees one picked at random, kept for their browser session and the day.
public class Tagline
{
    public int Id { get; set; }

    // As the admin wrote it (shown in capitals by the site's styling).
    public required string Text { get; set; }
}
