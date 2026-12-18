using System.Globalization;
using System.Text.Json;

namespace PeekHoursIndicator;

/// <summary>
/// Расписание пиковых часов из JSON-файла.
/// Диапазоны заданы в UTC и действуют только по будням (пн–пт);
/// в субботу и воскресенье пиковых часов нет.
/// </summary>
internal sealed class PeakSchedule
{
    private const int MinutesPerDay = 24 * 60;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly string[] ClockFormats = ["HH:mm", "H:mm"];

    private readonly PeakRange[] _peakRanges;

    private PeakSchedule(PeakRange[] peakRanges)
    {
        _peakRanges = peakRanges;
    }

    /// <summary>Загружает и проверяет расписание из JSON-файла.</summary>
    internal static PeakSchedule Load(string path)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Не удалось прочитать файл настроек «{path}»: {ex.Message}", ex);
        }

        PeakHoursConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<PeakHoursConfig>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Некорректный JSON в файле настроек «{path}»: {ex.Message}", ex);
        }

        if (config?.PeakHoursUtc is not { Length: > 0 } configuredRanges)
        {
            throw new InvalidDataException(
                $"В файле настроек «{path}» должен быть задан непустой массив peakHoursUtc.");
        }

        var ranges = new List<PeakRange>(configuredRanges.Length);
        for (int i = 0; i < configuredRanges.Length; i++)
        {
            PeakHourRangeConfig? item = configuredRanges[i];
            if (item is null)
            {
                throw new InvalidDataException(
                    $"В файле настроек «{path}» элемент peakHoursUtc[{i}] не может быть null.");
            }

            int start = ParseClock(item.Start, path, i, "start", allowEndOfDay: false);
            int end = ParseClock(item.End, path, i, "end", allowEndOfDay: true);

            if (end <= start)
            {
                throw new InvalidDataException(
                    $"В файле настроек «{path}» интервал peakHoursUtc[{i}] должен заканчиваться позже, " +
                    "чем начинается. Пиковый интервал не может переходить через полночь — " +
                    "разделите его на два интервала.");
            }

            ranges.Add(new PeakRange(start, end));
        }

        ranges.Sort((a, b) => a.StartMinute.CompareTo(b.StartMinute));
        for (int i = 1; i < ranges.Count; i++)
        {
            if (ranges[i].StartMinute < ranges[i - 1].EndMinute)
            {
                throw new InvalidDataException(
                    $"В файле настроек «{path}» пиковые интервалы не должны пересекаться: " +
                    $"{FormatRange(ranges[i - 1])} и {FormatRange(ranges[i])}.");
            }
        }

        return new PeakSchedule(ranges.ToArray());
    }

    /// <summary>
    /// Возвращает текущий интервал и округлённое вверх время до его конца.
    /// Интервал вне пика может начинаться в пятницу и заканчиваться в понедельник:
    /// выходные целиком относятся к зелёному интервалу.
    /// </summary>
    internal IndicatorState GetState(DateTime utcNow)
    {
        DateTime day = utcNow.Date;
        int minuteOfDay = utcNow.Hour * 60 + utcNow.Minute;

        if (IsWorkday(day.DayOfWeek))
        {
            foreach (PeakRange range in _peakRanges)
            {
                if (range.Contains(minuteOfDay))
                {
                    var peak = new TimeInterval(
                        day.AddMinutes(range.StartMinute),
                        day.AddMinutes(range.EndMinute),
                        IsPeak: true);
                    return CreateState(peak, utcNow);
                }
            }
        }

        DateTime previousEnd = FindPreviousPeakEnd(day, minuteOfDay);
        DateTime nextStart = FindNextPeakStart(day, minuteOfDay);
        var offPeak = new TimeInterval(previousEnd, nextStart, IsPeak: false);
        return CreateState(offPeak, utcNow);
    }

    private static IndicatorState CreateState(TimeInterval interval, DateTime utcNow)
    {
        long remainingTicks = interval.EndUtc.Ticks - utcNow.Ticks;
        int remainingMinutes = (int)((remainingTicks + TimeSpan.TicksPerMinute - 1) / TimeSpan.TicksPerMinute);
        return new IndicatorState(interval, remainingMinutes);
    }

    private DateTime FindPreviousPeakEnd(DateTime day, int minuteOfDay)
    {
        if (IsWorkday(day.DayOfWeek))
        {
            for (int i = _peakRanges.Length - 1; i >= 0; i--)
            {
                int endMinute = _peakRanges[i].EndMinute;
                if (endMinute <= minuteOfDay)
                    return day.AddMinutes(endMinute);
            }
        }

        // Ищем последний будний день перед текущим: в выходные пиков нет.
        for (int dayOffset = 1; dayOffset <= 7; dayOffset++)
        {
            DateTime candidate = day.AddDays(-dayOffset);
            if (IsWorkday(candidate.DayOfWeek))
                return candidate.AddMinutes(_peakRanges[^1].EndMinute);
        }

        throw new InvalidOperationException("В расписании нет ни одного буднего дня.");
    }

    private DateTime FindNextPeakStart(DateTime day, int minuteOfDay)
    {
        if (IsWorkday(day.DayOfWeek))
        {
            foreach (PeakRange range in _peakRanges)
            {
                if (range.StartMinute > minuteOfDay)
                    return day.AddMinutes(range.StartMinute);
            }
        }

        // В выходные следующий пик наступит только в понедельник.
        for (int dayOffset = 1; dayOffset <= 7; dayOffset++)
        {
            DateTime candidate = day.AddDays(dayOffset);
            if (IsWorkday(candidate.DayOfWeek))
                return candidate.AddMinutes(_peakRanges[0].StartMinute);
        }

        throw new InvalidOperationException("В расписании нет ни одного буднего дня.");
    }

    private static bool IsWorkday(DayOfWeek day) =>
        day is DayOfWeek.Monday or DayOfWeek.Tuesday or DayOfWeek.Wednesday
            or DayOfWeek.Thursday or DayOfWeek.Friday;

    private static int ParseClock(string? value, string path, int index, string field, bool allowEndOfDay)
    {
        string text = value?.Trim() ?? string.Empty;
        if (allowEndOfDay && text == "24:00")
            return MinutesPerDay;

        if (!TimeOnly.TryParseExact(text, ClockFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time))
        {
            string allowed = allowEndOfDay ? "HH:mm (также допускается 24:00)" : "HH:mm";
            throw new InvalidDataException(
                $"В файле настроек «{path}» поле peakHoursUtc[{index}].{field} должно быть временем " +
                $"в формате {allowed}, получено «{value}».");
        }

        return time.Hour * 60 + time.Minute;
    }

    private static string FormatRange(PeakRange range) =>
        $"{range.StartMinute / 60:00}:{range.StartMinute % 60:00}–{range.EndMinute / 60:00}:{range.EndMinute % 60:00}";
}

internal readonly record struct PeakRange(int StartMinute, int EndMinute)
{
    internal bool Contains(int minuteOfDay) => minuteOfDay >= StartMinute && minuteOfDay < EndMinute;
}

/// <summary>Границы текущего интервала в UTC.</summary>
internal readonly record struct TimeInterval(DateTime StartUtc, DateTime EndUtc, bool IsPeak);

/// <summary>Текущий интервал и остаток до его конца в минутах (округлён вверх).</summary>
internal readonly record struct IndicatorState(TimeInterval Interval, int RemainingMinutes);

internal sealed class PeakHoursConfig
{
    public PeakHourRangeConfig?[]? PeakHoursUtc { get; init; }
}

internal sealed class PeakHourRangeConfig
{
    public string? Start { get; init; }

    public string? End { get; init; }
}
