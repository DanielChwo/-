using System.Globalization;

namespace LessonRelay.Contracts;

public static class IntakeValues
{
    private static readonly string[] Dates = ["yyyy-MM-dd", "yyyy-M-d", "yyyy/M/d"];
    private static readonly string[] Times = ["HH:mm", "H:mm", "H:mm:ss"];

    public static bool TryDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value?.Trim(), Dates, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static bool TryOptionalTime(string? value, out TimeOnly? time)
    {
        time = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!TimeOnly.TryParseExact(value.Trim().Replace('：', ':'), Times, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed)) return false;
        time = parsed;
        return true;
    }

    public static bool TryDays(string? value, out DayOfWeek[] days)
    {
        var selected = new HashSet<DayOfWeek>();
        foreach (var token in (value ?? "").Split(['、', ',', '，', ';', '；', ' ', '\t', '/', '|'], StringSplitOptions.RemoveEmptyEntries))
        {
            var name = token.Trim().Replace("星期", "").Replace("礼拜", "").TrimStart('周', '週');
            var weekday = name switch
            {
                "一" => DayOfWeek.Monday, "二" => DayOfWeek.Tuesday, "三" => DayOfWeek.Wednesday,
                "四" => DayOfWeek.Thursday, "五" => DayOfWeek.Friday, "六" => DayOfWeek.Saturday,
                "天" or "日" or "7" => DayOfWeek.Sunday, _ => (DayOfWeek?)null
            };
            if (weekday is { } known) selected.Add(known);
            else if (Enum.TryParse<DayOfWeek>(name, true, out var parsed) && Enum.IsDefined(parsed)) selected.Add(parsed);
            else
            {
                days = [];
                return false;
            }
        }
        days = selected.Order().ToArray();
        return true;
    }

    public static string ShowDays(IEnumerable<DayOfWeek> days) => string.Join("、", days.Select(d => $"周{"日一二三四五六"[(int)d]}"));
}
