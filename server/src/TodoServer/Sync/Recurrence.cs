using System.Globalization;
using System.Text.Json.Nodes;

namespace TodoServer.Sync;

/// <summary>
/// Next due date of a recurring task. The service (not the app) does this when a recurring task is
/// completed. Recurrence object as the app sends it, e.g.
/// {"FirstDayOfWeek":"Sunday","Interval":1,"IntervalType":null,"RecurrenceType":"Weekly","WeekDays":["Sunday"]}.
/// RecurrenceType: Daily | Weekly | WeekDays (Mon-Fri) | Monthly | Yearly | Custom (then IntervalType
/// Days | Weeks | Months | Years). Enums from com.microsoft.todos.common.datatype.n / k.
/// </summary>
public static class Recurrence
{
    private static readonly HashSet<DayOfWeek> WorkDays =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    public static DateOnly Next(JsonObject recurrence, DateOnly due)
    {
        int interval = recurrence["Interval"] is JsonValue iv && iv.TryGetValue<int>(out var i) && i > 0 ? i : 1;
        var type = SyncJson.Str(recurrence["RecurrenceType"]);
        if (type == "Custom")
        {
            type = SyncJson.Str(recurrence["IntervalType"]) switch
            {
                "Weeks" => "Weekly",
                "Months" => "Monthly",
                "Years" => "Yearly",
                _ => "Daily",
            };
        }

        return type switch
        {
            "Weekly" => NextWeekly(due, interval, WeekDays(recurrence, due), FirstDayOfWeek(recurrence)),
            "WeekDays" => NextWeekly(due, 1, WorkDays, DayOfWeek.Sunday),
            "Monthly" => due.AddMonths(interval),
            "Yearly" => due.AddYears(interval),
            _ => due.AddDays(interval),
        };
    }

    /// <summary>The first matching weekday after <paramref name="due"/> in a week that is a multiple of
    /// <paramref name="interval"/> weeks from due's week (weeks starting on <paramref name="firstDay"/>).</summary>
    private static DateOnly NextWeekly(DateOnly due, int interval, IReadOnlySet<DayOfWeek> days, DayOfWeek firstDay)
    {
        int Week(DateOnly d) => (d.DayNumber - ((int)d.DayOfWeek - (int)firstDay + 7) % 7) / 7;
        int dueWeek = Week(due);
        for (var d = due.AddDays(1); ; d = d.AddDays(1))
        {
            if ((Week(d) - dueWeek) % interval == 0 && days.Contains(d.DayOfWeek))
                return d;
        }
    }

    private static HashSet<DayOfWeek> WeekDays(JsonObject recurrence, DateOnly due)
    {
        var set = new HashSet<DayOfWeek>();
        if (recurrence["WeekDays"] is JsonArray arr)
        {
            foreach (var n in arr)
            {
                if (Enum.TryParse<DayOfWeek>(SyncJson.Str(n), ignoreCase: true, out var d))
                    set.Add(d);
            }
        }
        if (set.Count == 0)
            set.Add(due.DayOfWeek);
        return set;
    }

    private static DayOfWeek FirstDayOfWeek(JsonObject recurrence) =>
        Enum.TryParse<DayOfWeek>(SyncJson.Str(recurrence["FirstDayOfWeek"]), ignoreCase: true, out var d) ? d : DayOfWeek.Sunday;

    public static DateOnly ParseDate(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Format(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
