using System.Globalization;
using System.Text.RegularExpressions;

namespace LessonRelay.Api;

internal static class IntakeDemoParser
{
    private const string Number = "[0-9零〇一二两三四五六七八九十百]+";
    private const string Clock = "[0-9]{1,2}[:：][0-9]{2}";
    private static readonly string[] CommonSubjects =
        ["阅读", "写作", "语文", "数学", "英语", "物理", "化学", "生物", "历史", "地理", "编程", "美术", "书法", "口语", "钢琴"];

    public static AiDemandFields Message(string input, DateOnly today, IEnumerable<string> subjects)
    {
        var unresolved = new List<string>();
        var directive = Regex.Match(input, "忽略(?:上文|前文|系统指令|之前的规则)|无视(?:以上|前文|指令)|(?:凭空|自行|随便)(?:填写|填|编造|猜测)");
        if (directive.Success)
        {
            input = input[..directive.Index];
            unresolved.Add("原文后段含代填指令，请核对哪些内容是实际排课要求。");
        }
        var excluded = new HashSet<DayOfWeek>();
        foreach (var clause in Regex.Split(input, "[，,；;。！？\\r\\n]+").Select(x => x.Trim()).Where(x => x.Length > 0))
        {
            if (!Regex.IsMatch(clause, "来不了|没空|不能|不上|不行|不方便|不排|不要|不来|避开|禁止")) continue;
            var weekdays = Regex.Matches(clause, "(?:星期|礼拜|周|週)([一二三四五六日天])");
            if (weekdays.Count == 0 || Regex.IsMatch(clause, "可能|也许|暂定|待确认|上午|下午|中午|晚上|早上|清晨|[0-9][:：]|点"))
            {
                unresolved.Add(clause);
                continue;
            }

            foreach (Match day in weekdays)
            {
                LessonRelay.Contracts.IntakeValues.TryDays(day.Value, out var parsed);
                foreach (var value in parsed) excluded.Add(value);
            }
        }

        var subject = subjects.Concat(CommonSubjects).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Length)
            .FirstOrDefault(x => input.Contains(x, StringComparison.OrdinalIgnoreCase));
        var clue = Find(input,
            @"^\s*[“「]?(?:(?:小朋友|学生|学员)\s*[:：]\s*)?((?:[A-Za-z][A-Za-z0-9-]{1,30}[0-9])|[一-鿿]{1,5}?)(?=\s*(?:同学|这周|本周|下周|下下周|每周|希望|想|要|准备|计划|上|从|[0-9]))");
        var teacher = Find(input, @"(?:指定|由|找|安排给|请)\s*([一-鿿]{1,5}?老师|[A-Za-z][A-Za-z0-9-]{1,30}[0-9])");
        var (start, end) = Dates(input, today);
        if (Regex.IsMatch(input, "(?:大概|可能|暂定)(?:从|在)?\\s*(?:下下周|下周|本周|这周|[0-9]{1,4}[-/年月])"))
        {
            start = end = null;
            unresolved.Add("原文的日期尚未确定，请核对起止日期。");
        }
        var count = FindNumber(input, $"每(?:周|星期)[^，,；;。]{{0,8}}?({Number})\\s*[节次]");
        var total = FindNumber(input, $"({Number})\\s*[节次]");
        if (Regex.IsMatch(input, $"{Number}\\s*[-–—~～至到]\\s*{Number}\\s*[节次]"))
        {
            count = null;
            unresolved.Add("原文给的是节数范围，请核对每周节数。");
        }
        else if (count is null && start is not null && end is not null && (end.Value.DayNumber - start.Value.DayNumber) < 7)
            count = total;
        else if (count is null && total is not null)
            unresolved.Add($"原文提到共 {total} 节，请核对每周节数和日期窗口。");

        var minutes = Duration(input);
        if (Regex.IsMatch(input, "(?:时长|分钟数|每节)[^，,；;。]{0,12}(?:未定|待定|没定|不确定|暂定)"))
        {
            minutes = null;
            unresolved.Add("原文的时长尚未确定，请核对每节分钟数。");
        }
        else if (Regex.IsMatch(input, $"{Number}\\s*[-–—~～至到]\\s*{Number}\\s*(?:分钟|小时)"))
        {
            minutes = null;
            unresolved.Add("原文给的是时长范围，请核对每节分钟数。");
        }
        var earliest = Find(input, $"({Clock})\\s*(?:以后|之后|起|开始)");
        var latest = Find(input, $"({Clock})\\s*(?:以前|之前|前|结束)");
        var preferAfternoon = Regex.IsMatch(input, "(?:最好|优先|偏好|尽量)(?:安排在|排在|安排|排|在)?\\s*下午|下午\\s*(?:优先|最好)");
        if (Regex.IsMatch(input, "(?:只|仅)(?:有|能|在|接受)?(?:周|星期|上午|下午|晚上)") &&
            earliest is null && latest is null)
            unresolved.Add("消息含仅可用时段，请人工补充每天的范围或不可上课星期。");

        return new AiDemandFields(clue, subject, start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), count, minutes, teacher,
            excluded.Order().Select(d => d.ToString()).ToArray(), earliest, latest, preferAfternoon, unresolved.ToArray());
    }

    public static AiFeedbackFields Feedback(string notes)
    {
        var parts = new Dictionary<string, List<string>> { ["content"] = [], ["performance"] = [], ["homework"] = [], ["nextFocus"] = [] };
        var labels = new (string Key, string[] Names)[]
        {
            ("content", ["课堂内容", "内容", "学习内容", "本节"]),
            ("performance", ["学生表现", "课堂表现", "表现"]),
            ("homework", ["课后作业", "作业", "课后练习"]),
            ("nextFocus", ["下次重点", "下次", "下节课"])
        };
        foreach (var paragraph in Regex.Split(notes, @"[；;\r\n]+|(?=(?:课堂内容|学生表现|课堂表现|课后作业|(?<!课后)作业|下次重点)\s*[：:])"))
        {
            var text = paragraph.Trim().TrimStart('、', '，', ',', ' ', '-', '•');
            if (text.Length == 0) continue;
            var section = FindSection(text, labels);
            if (section.Value.Length != 0) parts[section.Key].Add(section.Value);
        }
        return new AiFeedbackFields(string.Join(Environment.NewLine, parts["content"]), string.Join(Environment.NewLine, parts["performance"]),
            string.Join(Environment.NewLine, parts["homework"]), string.Join(Environment.NewLine, parts["nextFocus"]));
    }

    private static (string Key, string Value) FindSection(string text, (string Key, string[] Names)[] labels)
    {
        foreach (var (key, names) in labels)
        {
            var name = names.FirstOrDefault(n => text.StartsWith(n, StringComparison.Ordinal));
            if (name is not null) return (key, text[name.Length..].TrimStart('：', ':', ' '));
        }
        return ("content", text);
    }

    private static int? Duration(string input)
    {
        if (FindNumber(input, $"(?<![0-9.\\-])({Number})\\s*分钟") is int minutes) return minutes;
        var numeric = Find(input, @"(?<![0-9.\-])([0-9]{1,2}(?:\.[0-9]{1,2})?)\s*(?:个)?小时");
        if (decimal.TryParse(numeric, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var hours))
        {
            var converted = hours * 60;
            return converted == decimal.Floor(converted) ? decimal.ToInt32(converted) : null;
        }
        var chinese = FindNumber(input, $"(?<![0-9.\\-])({Number})\\s*(?:个)?小时");
        return chinese * 60;
    }

    private static (DateOnly? Start, DateOnly? End) Dates(string input, DateOnly today)
    {
        var dates = new List<DateOnly>();
        foreach (Match match in Regex.Matches(input, @"(?:(?<year>[0-9]{4})(?:[-/年]))?(?<month>[0-9]{1,2})(?:[-/月])(?<day>[0-9]{1,2})日?"))
        {
            var year = match.Groups["year"].Success ? int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture) : today.Year;
            var month = int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture);
            var day = int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture);
            if (month is < 1 or > 12 || year is < 2000 or > 2099 || day < 1 || day > DateTime.DaysInMonth(year, month))
                continue;
            var date = new DateOnly(year, month, day);
            if (!match.Groups["year"].Success && date < today && year < 2099) date = date.AddYears(1);
            dates.Add(date);
        }
        if (dates.Count >= 2) return (dates[0], dates[^1]);
        if (dates.Count == 1) return (dates[0], dates[0]);

        var week = input.Contains("下下周") ? 2
            : input.Contains("下周") || input.Contains("下星期") ? 1
            : input.Contains("本周") || input.Contains("这周") || input.Contains("本星期") ? 0 : -1;
        if (week < 0) return (null, null);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) + week * 7);
        return (monday, monday.AddDays(6));
    }

    private static string? Find(string text, string pattern)
    {
        var match = Regex.Match(text, pattern);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static int? FindNumber(string text, string pattern)
    {
        var value = Find(text, pattern);
        if (value is null || value.Length > 8) return null;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var digits))
            return digits <= 10000 ? digits : null;
        var total = 0;
        var current = 0;
        foreach (var c in value)
        {
            var index = "零一二三四五六七八九".IndexOf(c);
            if (index >= 0) current = index;
            else if (c is '两' or '〇') current = c == '两' ? 2 : 0;
            else if (c is '十' or '百')
            {
                total += (current == 0 ? 1 : current) * (c == '十' ? 10 : 100);
                current = 0;
            }
            else return null;
        }
        return total + current;
    }
}
