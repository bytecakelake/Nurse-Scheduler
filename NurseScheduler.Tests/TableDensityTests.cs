using System;
using System.IO;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.ViewModels;
using NurseScheduler.Views;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>설정의 표 밀도가 근무표와 희망 휴무 격자의 칸 크기를 정하는지 확인한다.</summary>
public class TableDensityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"density_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public TableDensityTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "density.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [Theory]
    [InlineData(TableDensity.Auto, GridDensity.Auto, 0)]
    [InlineData(TableDensity.Wide, GridDensity.Wide, 40)]
    [InlineData(TableDensity.Normal, GridDensity.Normal, 32)]
    [InlineData(TableDensity.Narrow, GridDensity.Narrow, 24)]
    public void EachDensityGivesTheCellSizeOfTheRequirements(TableDensity setting, GridDensity expected, int side)
    {
        var density = (GridDensity)TableDensityConverter.Instance.Convert(setting, typeof(GridDensity), null, System.Globalization.CultureInfo.InvariantCulture)!;

        Assert.Equal(expected, density);
        if (side > 0)
        {
            Assert.Equal(side, RosterGridLayout.Measure(1920, 1920, 1000, 31, 5, density, 1).Cell);
        }
    }

    [Fact]
    public void RosterAndWantedOffPages_ShareTheOneSettingsOfTheWindow_AndTheDensityNotifiesAtOnce()
    {
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);
        Assert.Same(main.SettingsVm, main.RosterVm.Settings);
        Assert.Same(main.SettingsVm, main.WantedOffVm.Settings);

        var changed = new System.Collections.Generic.List<string?>();
        main.WantedOffVm.Settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(main.SettingsVm.SetTableDensity(TableDensity.Narrow));

        Assert.Contains(nameof(SettingsViewModel.TableDensity), changed);
        Assert.Equal(TableDensity.Narrow, main.RosterVm.Settings.TableDensity);
    }
}
