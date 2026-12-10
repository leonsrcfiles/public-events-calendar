using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using static Events.Api.Services.Bot.JsonRead;

namespace Events.Api.Services.Bot;

public record PostImage(byte[] Bytes, string MediaType);

/// <summary>Everything Claude needs to read one events page or pasted post.</summary>
/// <param name="Location">Where it came from (an events page's location, or the one the admin picked), or null.</param>
/// <param name="SourceUrl">The events page, or empty for a pasted post.</param>
/// <param name="Pasted">True for screenshots/text the admin pasted (usually from Instagram).</param>
/// <param name="Venues">Names of the listed locations, so Claude can name the venue the way the calendar does.</param>
public record PostToRead(
    Models.Location? Location,
    string SourceUrl,
    bool Pasted,
    string Text,
    IReadOnlyList<PostImage> Images,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Venues,
    DateOnly Today);

/// <summary>An event Claude found. Start/End are Seattle wall-clock times.</summary>
/// <param name="Venue">Where it happens: a listed location's name when it matches one, else as written, or empty.</param>
/// <param name="ImageNumber">Which of the post's images is this event's flyer (1-based), or 0.</param>
/// <param name="ImageUrl">Flyer to download instead (events pages read without Claude), or empty.</param>
/// <param name="Link">The event's own page, or empty.</param>
/// <param name="Recurrence">Repeat rule (see Services/Recurrence.cs) when the event repeats, or empty.</param>
public record FoundEvent(
    string Title,
    string Venue,
    DateTime Start,
    DateTime? End,
    bool TimeStated,
    string Category,
    string Description,
    int ImageNumber,
    string Confidence,
    string Notes,
    string ImageUrl = "",
    string Link = "",
    string Recurrence = "");

/// <summary>The Claude API failed. StopRun: it would fail the same way for every post (bad key, no credit…).</summary>
public class ClaudeException(string message, bool stopRun) : Exception(message)
{
    public bool StopRun { get; } = stopRun;
}

// Sends a page's text or a pasted post (caption and screenshots) to the Claude API and gets back the events it announces,
// as structured data (a forced tool call).
public class ClaudeEventReader(HttpClient http, IOptionsMonitor<EventBotOptions> options, ILogger<ClaudeEventReader> logger)
{
    private const string ToolName = "record_events";
    private const string ApiUrl = "https://api.anthropic.com/v1/messages";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.CurrentValue.Claude.ApiKey);

    public async Task<IReadOnlyList<FoundEvent>> ReadAsync(PostToRead post, CancellationToken ct)
    {
        var o = options.CurrentValue.Claude;
        var body = BuildRequest(o, post).ToJsonString();

        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, ApiUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("x-api-key", o.ApiKey.Trim());
            request.Headers.Add("anthropic-version", "2023-06-01");

            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode) return ParseResponse(text, post);

            var status = (int)response.StatusCode;
            if (status is 401 or 403)
            {
                throw new ClaudeException("The Claude API key was refused. Check EventBot:Claude:ApiKey.", stopRun: true);
            }

            // Busy or rate limited: wait and try again a few times.
            if ((status is 429 or 500 or 502 or 503 or 529) && attempt < 4)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10 * attempt);
                if (wait > TimeSpan.FromMinutes(2)) wait = TimeSpan.FromMinutes(2);
                logger.LogWarning("Claude API answered {Status}; trying again in {Wait}", status, wait);
                await Task.Delay(wait, ct);
                continue;
            }

            var message = ErrorMessage(text) ?? $"HTTP {status}";
            // A missing model or an empty credit balance would fail for every post, so stop the run.
            var stop = message.Contains("model", StringComparison.OrdinalIgnoreCase)
                       || message.Contains("credit", StringComparison.OrdinalIgnoreCase);
            throw new ClaudeException($"Claude API error: {message}", stop);
        }
    }

    private static JsonObject BuildRequest(ClaudeOptions o, PostToRead post)
    {
        var content = new JsonArray();
        for (var i = 0; i < post.Images.Count; i++)
        {
            content.Add(new JsonObject { ["type"] = "text", ["text"] = $"Image {i + 1}:" });
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64",
                    ["media_type"] = post.Images[i].MediaType,
                    ["data"] = Convert.ToBase64String(post.Images[i].Bytes),
                },
            });
        }

        content.Add(new JsonObject { ["type"] = "text", ["text"] = Describe(post) });

        var categories = new JsonArray();
        foreach (var c in post.Categories) categories.Add(c);
        categories.Add("");
        var schema = JsonNode.Parse(InputSchema)!;
        schema["properties"]!["events"]!["items"]!["properties"]!["category"]!["enum"] = categories;

        return new JsonObject
        {
            ["model"] = o.Model,
            ["max_tokens"] = o.MaxTokens,
            ["system"] = SystemPrompt(post),
            ["tools"] = new JsonArray(new JsonObject
            {
                ["name"] = ToolName,
                ["description"] = "Record every upcoming event the post announces. Call it with an empty list if it announces none.",
                ["input_schema"] = schema,
            }),
            ["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = ToolName },
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = content }),
        };
    }

    private static string Describe(PostToRead post)
    {
        var text = post.Text.Trim().Length > 0 ? post.Text.Trim() : "(no text)";
        var where = post.Location is null
            ? "not chosen: work out the venue from the post"
            : post.Location.Address.Length > 0 ? $"{post.Location.Name} ({post.Location.Address})" : post.Location.Name;

        if (post.Pasted)
        {
            return $"The admin pasted this, usually screenshots of an Instagram post or story plus its caption. " +
                   $"Ignore Instagram's own interface in screenshots (buttons, like counts, comments, other accounts). " +
                   $"When it was posted isn't known: use hints in the screenshots like \"2d\" or \"3 hours ago\", otherwise assume it was posted today.\n" +
                   $"Venue picked by the admin: {where}\n\nPasted text:\n{text}";
        }
        return $"Events page of: {where}\nLink: {post.SourceUrl}\nRead today.\n\nPage text:\n{text}";
    }

    private static string SystemPrompt(PostToRead post)
    {
        var today = post.Today.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture);
        var categories = post.Categories.Count > 0 ? string.Join(", ", post.Categories) : "(none)";
        var venues = post.Venues.Count > 0 ? string.Join(", ", post.Venues) : "(none)";
        return $"""
            You read event pages, Instagram posts and flyers from Seattle queer bars, clubs, venues and event promoters, and pull out the events they announce, for a community events calendar. An admin reviews everything you record before it is published.

            Today is {today} in Seattle.

            Rules:
            - Record only events with a date from today up to six months ahead. Skip past events, recaps, photo dumps, general announcements, merch, drink specials without an event, hiring posts and giveaways.
            - Venue: the calendar's venues are: {venues}. If the event is at one of them, set venue to that exact name; otherwise write the venue as stated, or "" if none is given. The source is usually where the event happens.
            - Work out relative dates ("this Friday", "tonight", "next Saturday") from when the post was published. If the year is missing, use the next upcoming date.
            - If a post lists specific dates, record one entry per date and leave repeats empty.
            - For a recurring night with no specific dates ("every Thursday", "first Saturday of the month", "1st and 3rd Mondays"), record it once: start is its next date from today, and repeats is the rule, written like one of these:
              every Thursday: FREQ=WEEKLY;BYDAY=TH
              every Friday and Saturday: FREQ=WEEKLY;BYDAY=FR,SA
              first Saturday of the month: FREQ=MONTHLY;BYDAY=1SA (use 2, 3 or 4 for the 2nd to 4th, -1 for the last)
              1st and 3rd Monday of the month: FREQ=MONTHLY;BYDAY=1MO,3MO
              3rd Tuesday of the month: FREQ=MONTHLY;BYDAY=3TU
              the 15th of every month: FREQ=MONTHLY;BYMONTHDAY=15
              Add ;UNTIL=YYYYMMDD when the post says when it ends (for example "every Sunday through March"). Day codes: MO TU WE TH FR SA SU.
              Use only these forms. "Every other week" doesn't fit them: record the next date only and explain the pattern in notes (the admin will set it, for example as the 1st and 3rd weekday). Do the same for any other pattern that doesn't fit.
            - Use the start or doors time. If no time is given, use 21:00, set time_stated to false and add the note "Time not stated". If the event ends after midnight, the end is on the next day's date.
            - Choose the category that fits best from this list, or "" if none fits: {categories}.
            - Write the title as the event is promoted (for example "Butch Please: Drag King Night"), without the date, venue name, hashtags or emoji, unless the event has no name of its own.
            - Write the description yourself in 1 to 3 short sentences: who is performing or DJing, price, age limit and how to get tickets, when stated. Do not copy the caption.
            - Flyer images often carry the date and time. If the flyer and the caption disagree, trust the flyer and mention it in notes.
            - Set confidence to "low" when you had to guess the date, and "medium" when you guessed the time or the category.
            """;
    }

    private const string InputSchema = """
        {
          "type": "object",
          "properties": {
            "events": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "title": { "type": "string" },
                  "venue": { "type": "string", "description": "A venue name from the list in the instructions, the venue as written, or empty" },
                  "start": { "type": "string", "description": "Seattle local start, YYYY-MM-DDTHH:MM" },
                  "end": { "type": ["string", "null"], "description": "Seattle local end, YYYY-MM-DDTHH:MM, or null if not stated" },
                  "time_stated": { "type": "boolean", "description": "False if the start time was not in the post" },
                  "category": { "type": "string", "enum": [] },
                  "description": { "type": "string" },
                  "image": { "type": "integer", "description": "Number of the image that is this event's flyer, or 0 if none" },
                  "repeats": { "type": "string", "description": "Repeat rule for a recurring night, like FREQ=WEEKLY;BYDAY=TH or FREQ=MONTHLY;BYDAY=1MO,3MO, or empty" },
                  "confidence": { "type": "string", "enum": ["high", "medium", "low"] },
                  "notes": { "type": "string", "description": "What the admin should double-check, or empty" }
                },
                "required": ["title", "venue", "start", "end", "time_stated", "category", "description", "image", "repeats", "confidence", "notes"]
              }
            }
          },
          "required": ["events"]
        }
        """;

    private List<FoundEvent> ParseResponse(string body, PostToRead post)
    {
        JsonNode? json;
        try
        {
            json = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            throw new ClaudeException("Claude API sent back something that isn't JSON.", stopRun: false);
        }

        var input = (json?["content"] as JsonArray)?
            .FirstOrDefault(b => Str(b?["type"]) == "tool_use" && Str(b?["name"]) == ToolName)?["input"];
        if (input?["events"] is not JsonArray events)
        {
            logger.LogWarning("Claude didn't record events for {Url}", post.SourceUrl);
            return [];
        }

        var found = new List<FoundEvent>();
        foreach (var e in events)
        {
            if (e is null) continue;
            var title = Clean(Str(e["title"]));
            if (title.Length == 0 || !TryParseLocal(Str(e["start"]), out var start)) continue;
            DateTime? end = TryParseLocal(Str(e["end"]), out var endValue) && endValue > start ? endValue : null;

            var notes = Clean(Str(e["notes"]));
            var repeats = Clean(Str(e["repeats"]));
            if (repeats.Length > 0)
            {
                if (RecurrenceRule.TryParse(repeats, out var rule, out _))
                {
                    repeats = rule.ForStart(DateOnly.FromDateTime(start)).ToString();
                }
                else
                {
                    notes = string.Join(' ', new[] { notes, $"Said to repeat ({repeats}), but the pattern couldn't be used: set it in the form." }.Where(n => n.Length > 0));
                    repeats = string.Empty;
                }
            }

            found.Add(new FoundEvent(
                title,
                Clean(Str(e["venue"])),
                start,
                end,
                Bool(e["time_stated"]) ?? true,
                Str(e["category"]) ?? string.Empty,
                Clean(Str(e["description"])),
                Int(e["image"]) ?? 0,
                Str(e["confidence"]) ?? string.Empty,
                notes,
                Recurrence: repeats));
        }
        return found;
    }

    private static readonly string[] LocalFormats =
        ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd"];

    private static bool TryParseLocal(string? value, out DateTime result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!DateTime.TryParseExact(value.Trim(), LocalFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }
        result = DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified);
        return true;
    }

    private static string Clean(string? value) => (value ?? string.Empty).Trim();

    private static string? ErrorMessage(string body)
    {
        try
        {
            return Str(JsonNode.Parse(body)?["error"]?["message"]);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
