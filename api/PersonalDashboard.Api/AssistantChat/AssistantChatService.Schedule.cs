using System.Globalization;
using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.AssistantChat;

public sealed partial class AssistantChatService
{
    private sealed record LightDayIntent(string Mode, string Dates, bool Future = false);
    private const RegexOptions ScheduleOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Polite = @"(?:(?:can|could|would|will) you )?(?:please )?";
    private const string DeferFlexible = @"(?:move|postpone|defer|push back) (?:the )?(?:things|stuff|tasks|items|anything|everything|what)(?: that)? (?:can wait|can be moved)";
    private const string Lighter = @"(?:lighten(?: up)?(?: (?:my |the )?(?:day|schedule|plan|days))?|make (?:my |the )?(?:day|schedule|plan) (?:lighter|easier)|" + DeferFlexible + ")";
    private const string AdjustForCondition = @"(?:adjust|change|fix|rework) (?:my |the )?(?:day|schedule|plan)(?: (?:so I can |to )take it easy)?";
    private const string JoinAction = @"(?:\s*[,.;!—]\s*|\s+)(?:(?:so|and|then)\s+)?";
    private const string DatesQuestion = "Which dates should I lighten? Give the first and last light day, such as “today” or “Monday through Wednesday”.";
    private static readonly Regex ConditionStart = new(
        @"^(?<tense>I'm|I am|I feel|I'll be|I will be|I'm going to be) (?:(?<sick>sick|ill|unwell|feeling (?:sick|ill|unwell)|not feeling (?:well|great)|under the weather)|(?<travel>travell?ing|on a (?:(?:work|business) )?trip))\b", ScheduleOptions);

    private async Task<ChatReply?> TryScheduleChatAsync(ChatRequest input, ClientClock clock, CancellationToken ct)
    {
        var messages = input.Messages!;
        var intent = ParseLightDayIntent(messages[^1].Content);
        if (intent == null && messages.Count >= 3 && messages[^2].Content == DatesQuestion &&
            ParseLightDayIntent(messages[^3].Content) is { } original && messages[^1].Content.Length <= 100 &&
            TryLightDates(NormalizeScheduleText(messages[^1].Content), clock.Today, out _, out _))
            intent = original with { Dates = NormalizeScheduleText(messages[^1].Content), Future = false };
        if (intent == null) return null;
        if (Regex.IsMatch(intent.Dates, @"\b(?:keep|leave|only|skip|cancel|reschedule|instead|move|postpone|defer|but)\b", ScheduleOptions))
            return new("I can preview flexible to-dos and optional practice for a date range. Your request includes an individual change. Tell me the full plan you want before I move anything.");
        if ((intent.Future && intent.Dates.Length == 0) || !TryLightDates(intent.Dates, clock.Today, out var start, out var end))
            return new(DatesQuestion);
        try
        {
            var preview = await actions.ProposeLightDayAsync(intent.Mode, start, end, clock, ct, input.RequestId);
            return new("Here’s the proposed change to your dashboard plan.", preview);
        }
        catch (ChatException ex) when (ex.StatusCode is 422 or 409)
        {
            return new(ex.Message);
        }
    }

    private static string NormalizeScheduleText(string raw) =>
        raw.Trim().Replace('’', '\'').TrimEnd('.', '!', '?').Trim();

    private static LightDayIntent? ParseLightDayIntent(string raw)
    {
        if (raw.Length > 650 || raw.Any(char.IsControl)) return null;
        var text = NormalizeScheduleText(raw);
        if (Regex.IsMatch(text, @"\b(?:if|unless|hypothetically|pretend|example|do not|don't|maybe|except|without)\b|[“”""]", ScheduleOptions)) return null;
        var condition = ConditionStart.Match(text);
        // Keep ordinary conversation such as “I'm sick of meetings” and trip questions in general chat.
        if (condition.Success && Regex.IsMatch(text[condition.Length..], @"^\s+of\b", ScheduleOptions)) return null;
        var action = Lighter + (condition.Success ? "|" + AdjustForCondition : "");
        var command = Polite + "(?:" + action + ")(?:" + JoinAction + DeferFlexible + ")?";
        if (!condition.Success)
        {
            var standalone = Regex.Match(text, "^" + command + @"(?=\s|$)", ScheduleOptions);
            if (!standalone.Success || raw.TrimEnd().EndsWith('?') && !Regex.IsMatch(text, @"^(?:can|could|would|will) you\b", ScheduleOptions)) return null;
            var tail = text[standalone.Length..].Trim().TrimStart(',', '.').Trim();
            var because = Regex.Match(tail, @"^(?<dates>.*?)(?:\s*[,.;]?\s*(?:because|as|since)\s+|^)(?<condition>I.+)$", ScheduleOptions);
            if (because.Success && ConditionStart.Match(because.Groups["condition"].Value) is { Success: true } why)
            {
                var conditionDates = because.Groups["condition"].Value[why.Length..].Trim();
                return new(why.Groups["sick"].Success ? "sick" : "travel",
                    (because.Groups["dates"].Value + " " + conditionDates).Trim(), IsFutureCondition(why));
            }
            return new("light", tail);
        }
        var rest = text[condition.Length..];
        var request = Regex.Match(rest, JoinAction + command + @"(?=\s|$)", ScheduleOptions);
        if (raw.TrimEnd().EndsWith('?') && !request.Success) return null;
        // An unrecognized exception, second instruction or destination remains in Dates.
        // Only a fully parsed date expression can produce a preview.
        if (request.Success) rest = rest.Remove(request.Index, request.Length);
        if (Regex.IsMatch(rest, @"\b(?:what|why|where|how|should I|can I)\b", ScheduleOptions)) return null;
        return new(condition.Groups["sick"].Success ? "sick" : "travel", rest.Trim(' ', ',', '.', '!', ';'),
            IsFutureCondition(condition));
    }

    private static bool IsFutureCondition(Match condition) =>
        Regex.IsMatch(condition.Groups["tense"].Value, @"will|I'll|going to", ScheduleOptions);

    private static bool TryLightDates(string text, DateOnly today, out DateOnly start, out DateOnly end)
    {
        start = end = today;
        text = Regex.Replace(text.Trim().ToLowerInvariant(), @"^(?:on|from|starting)\s+", "");
        if (text.Length == 0) return true;
        if (text is "this week" or "for the rest of the week" or "the rest of this week" or "next week")
        {
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            if (text == "next week") { start = monday.AddDays(7); end = start.AddDays(6); }
            else end = monday.AddDays(6);
            return true;
        }
        var duration = Regex.Match(text, @"^(?:(?<start>.+?)\s+)?for (?:(?:the )?next )?(?<days>\d{1,2}|two|three|four|five|six|seven) days?(?: starting (?<from>.+))?$");
        if (duration.Success)
        {
            var first = duration.Groups["start"].Value;
            var from = duration.Groups["from"].Value;
            if (first.Length > 0 && from.Length > 0 || !TryLightDate(first.Length > 0 ? first : from, today, out start)) return false;
            var count = duration.Groups["days"].Value;
            int days = int.TryParse(count, out var n) ? n : Array.IndexOf(new[] { "", "", "two", "three", "four", "five", "six", "seven" }, count);
            if (days < 1 || start.DayNumber > DateOnly.MaxValue.DayNumber - days) return false;
            end = start.AddDays(days - 1);
            return true;
        }
        var interval = Regex.Match(text, @"^(?<first>.+?)\s+(?:through|to)\s+(?<last>.+)$|^(?<first>.+?)\s*[–—]\s*(?<last>.+)$|^through (?<last>.+)$");
        if (interval.Success)
            return TryLightDate(interval.Groups["first"].Value, today, out start) &&
                TryLightDate(interval.Groups["last"].Value, today, out end, start) && end >= start;
        if (!TryLightDate(text, today, out start)) return false;
        end = start;
        return true;
    }

    private static bool TryLightDate(string text, DateOnly today, out DateOnly result, DateOnly? weekdayAnchor = null)
    {
        result = today;
        if (text is "" or "today") return true;
        if (text == "tomorrow") { result = today.AddDays(1); return true; }
        var day = Regex.Match(text, @"^(?:(?:on|this|next) )?(?<day>monday|tuesday|wednesday|thursday|friday|saturday|sunday)$");
        if (day.Success)
        {
            var anchor = weekdayAnchor ?? today;
            var weekday = Enum.Parse<DayOfWeek>(day.Groups["day"].Value, true);
            int distance = ((int)weekday - (int)anchor.DayOfWeek + 7) % 7;
            if (text.StartsWith("next ", StringComparison.Ordinal) && distance == 0) distance = 7;
            if (anchor.DayNumber > DateOnly.MaxValue.DayNumber - distance) return false;
            result = anchor.AddDays(distance);
            return true;
        }
        var culture = CultureInfo.InvariantCulture;
        string[] formats = ["yyyy-MM-dd", "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy"];
        if (DateOnly.TryParseExact(text, formats, culture, DateTimeStyles.None, out result)) return true;
        if (!DateOnly.TryParseExact(text + " " + today.Year, formats, culture, DateTimeStyles.None, out result)) return false;
        if (result < (weekdayAnchor ?? today)) result = result.AddYears(1);
        return true;
    }
}
