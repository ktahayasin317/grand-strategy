namespace GrandStrategy.Simulation;

/// <summary>
/// Calendar date of the simulation, stored canonically as whole hours since 0001-01-01T00:00.
/// Integer-only so save/load can never drift (spec §7: no floating-point drift in saved state).
/// </summary>
public readonly record struct GameDate(long TotalHours) : IComparable<GameDate>
{
    public const int HoursPerDay = 24;

    /// <summary>Days between 0001-01-01 and 1970-01-01 (the civil-algorithm reference epoch).</summary>
    private const long UnixToYearOneShift = 719528;

    public static GameDate Create(int year, int month, int day, int hour)
    {
        if (hour is < 0 or >= HoursPerDay)
            throw new ArgumentOutOfRangeException(nameof(hour), hour, "hour must be 0..23");
        var totalDays = DaysFromCivil(year, month, day) + UnixToYearOneShift;
        return new GameDate(totalDays * HoursPerDay + hour);
    }

    public int Year => Civil().Year;
    public int Month => Civil().Month;
    public int Day => Civil().Day;
    public int Hour => (int)(TotalHours % HoursPerDay);
    public long TotalDays => TotalHours / HoursPerDay;

    public GameDate AddHours(long hours) => new(TotalHours + hours);
    public GameDate AddDays(long days) => new(TotalHours + days * HoursPerDay);
    public GameDate StartOfDay => new(TotalDays * HoursPerDay);

    public int CompareTo(GameDate other) => TotalHours.CompareTo(other.TotalHours);

    public static bool IsLeapYear(int year)
        => (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;

    public static int DaysInMonth(int year, int month) => month switch
    {
        1 or 3 or 5 or 7 or 8 or 10 or 12 => 31,
        4 or 6 or 9 or 11 => 30,
        2 => IsLeapYear(year) ? 29 : 28,
        _ => throw new ArgumentOutOfRangeException(nameof(month), month, "month must be 1..12"),
    };

    public override string ToString() => $"{Year:D4}-{Month:D2}-{Day:D2} {Hour:D2}:00";

    // ---------------------------------------------------------------- civil calendar math

    private readonly (int Year, int Month, int Day) Civil()
    {
        var (y, m, d) = CivilFromDays(TotalDays - UnixToYearOneShift);
        return (y, m, d);
    }

    /// <summary>Days since 1970-01-01 for a proleptic Gregorian date (Hinnant's algorithm).</summary>
    private static long DaysFromCivil(int year, int month, int day)
    {
        if (year < 1) throw new ArgumentOutOfRangeException(nameof(year), year, "year must be >= 1");
        if (month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), month, "month must be 1..12");
        if (day < 1 || day > DaysInMonth(year, month))
            throw new ArgumentOutOfRangeException(nameof(day), day, "day out of range for month");

        var y = (long)year;
        var m = (long)month;
        y -= m <= 2 ? 1 : 0;
        var era = (y >= 0 ? y : y - 399) / 400;
        var yoe = (ulong)(y - era * 400);                              // [0, 399]
        var doy = (ulong)((153 * (m + (m > 2 ? -3 : 9)) + 2) / 5);     // [0, 365]
        var doe = yoe * 365 + yoe / 4 - yoe / 100 + (ulong)doy;        // [0, 146096]
        return era * 146097 + (long)doe - 719468 + (day - 1);
    }

    /// <summary>Proleptic Gregorian (year, month, day) for days since 1970-01-01.</summary>
    private static (int Year, int Month, int Day) CivilFromDays(long days)
    {
        var z = days + 719468;
        var era = (z >= 0 ? z : z - 146096) / 146097;
        var doe = (ulong)(z - era * 146097);                                 // [0, 146096]
        var yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;     // [0, 399]
        var y = (long)yoe + era * 400;
        var doy = doe - (365 * yoe + yoe / 4 - yoe / 100);                   // [0, 365]
        var mp = (5 * doy + 2) / 153;                                        // [0, 11]
        var d = (int)(doy - (153 * mp + 2) / 5 + 1);                         // [1, 31]
        var m = (int)(mp < 10 ? mp + 3 : mp - 9);                            // [1, 12]
        if (m <= 2) y += 1;
        return ((int)y, m, d);
    }

    /// <summary>Total hours between two dates, signed.</summary>
    public static long HoursBetween(GameDate from, GameDate to) => to.TotalHours - from.TotalHours;
}
