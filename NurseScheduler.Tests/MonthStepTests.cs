using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

public class MonthStepTests
{
    [Theory]
    [InlineData(2026, 5, 1, 2026, 6)]
    [InlineData(2026, 5, -1, 2026, 4)]
    [InlineData(2026, 12, 1, 2027, 1)]
    [InlineData(2026, 1, -1, 2025, 12)]
    [InlineData(2026, 3, 12, 2027, 3)]
    public void StepsAcrossYears(int year, int month, int delta, int expectedYear, int expectedMonth)
    {
        Assert.Equal((expectedYear, expectedMonth), MonthStep.Apply(year, month, delta, 2024, 2030));
    }

    [Theory]
    [InlineData(2024, 1, -1)]
    [InlineData(2030, 12, 1)]
    public void StaysAtTheEndOfTheSelectableYears(int year, int month, int delta)
    {
        Assert.Equal((year, month), MonthStep.Apply(year, month, delta, 2024, 2030));
    }
}
