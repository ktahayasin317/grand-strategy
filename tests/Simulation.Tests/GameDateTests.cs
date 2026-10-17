namespace GrandStrategy.Simulation.Tests;

public class GameDateTests
{
    [Fact]
    public void RoundTripsCivilDates()
    {
        var samples = new (int Year, int Month, int Day, int Hour)[]
        {
            (1, 1, 1, 0), (1936, 1, 1, 0), (1936, 2, 29, 23), (1914, 7, 28, 12),
            (1945, 5, 9, 6), (1999, 12, 31, 23), (2000, 2, 29, 1), (2026, 10, 17, 14),
        };
        foreach (var (year, month, day, hour) in samples)
        {
            var date = GameDate.Create(year, month, day, hour);
            Assert.Equal(year, date.Year);
            Assert.Equal(month, date.Month);
            Assert.Equal(day, date.Day);
            Assert.Equal(hour, date.Hour);
        }
    }

    [Fact]
    public void LeapYearsFollowTheGregorianRule()
    {
        Assert.True(GameDate.IsLeapYear(1936));
        Assert.False(GameDate.IsLeapYear(1900));
        Assert.True(GameDate.IsLeapYear(2000));
        Assert.False(GameDate.IsLeapYear(2023));
    }

    [Fact]
    public void FebruaryTwentyNinthExistsOnlyInLeapYears()
    {
        var feb28 = GameDate.Create(1936, 2, 28, 0);
        Assert.Equal("1936-02-29 00:00", feb28.AddDays(1).ToString());
        Assert.Equal("1936-03-01 00:00", feb28.AddDays(2).ToString());

        var feb28NonLeap = GameDate.Create(1937, 2, 28, 0);
        Assert.Equal("1937-03-01 00:00", feb28NonLeap.AddDays(1).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => GameDate.Create(1937, 2, 29, 0));
    }

    [Fact]
    public void HourlyStepsCrossDayMonthAndYearBoundaries()
    {
        var start = GameDate.Create(1936, 12, 31, 23);
        Assert.Equal("1937-01-01 00:00", start.AddHours(1).ToString());

        var endOfMonth = GameDate.Create(1936, 4, 30, 23);
        Assert.Equal("1936-05-01 00:00", endOfMonth.AddHours(1).ToString());
    }

    [Fact]
    public void DifferenceIsExactInHours()
    {
        var a = GameDate.Create(1936, 1, 1, 0);
        var b = GameDate.Create(1937, 1, 1, 0);
        Assert.Equal(366L * 24L, GameDate.HoursBetween(a, b)); // 1936 is a leap year
        Assert.Equal(-366L * 24L, GameDate.HoursBetween(b, a));
    }

    [Fact]
    public void FiveYearsOfHourlyTicksLandOnTheCorrectDate()
    {
        var date = GameDate.Create(1936, 1, 1, 0);
        var fiveYearsOfHours = (366 + 365 + 365 + 365 + 366) * 24L; // 1936..1940 (1936 and 1940 leap)
        Assert.Equal("1941-01-01 00:00", date.AddHours(fiveYearsOfHours).ToString());
    }
}
