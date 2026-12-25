using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>쪽 틀, 달 이동, 상태 버튼, 격자에 넣는 내용을 확인한다. 솔버는 쓰지 않는다.</summary>
public class FrameViewModelTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"frame_vm_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public FrameViewModelTests()
    {
        Directory.CreateDirectory(_directory);
        _db = new DatabaseService(Path.Combine(_directory, "frame.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // 직원마다 낮, 저녁, 밤, 휴무를 돌려 가며 채운 근무표. 규칙은 지키지 않아도 된다.
    private void SaveRoster(int year, int month)
    {
        string[] cycle = [ShiftCodes.Day, ShiftCodes.Evening, ShiftCodes.Night, ShiftCodes.Off];
        var assignments = new Dictionary<uint, Dictionary<int, string>>();
        var staff = _db.GetAllStaff();
        for (int i = 0; i < staff.Count; i++)
        {
            assignments[staff[i].Id] = Enumerable.Range(1, DateTime.DaysInMonth(year, month))
                .ToDictionary(day => day, day => cycle[(day + i) % cycle.Length]);
        }

        _db.ReplaceSavedSchedule(year, month, assignments);
    }

    private MainViewModel NewMain(bool withRoster = true)
    {
        if (withRoster)
        {
            SaveRoster(Year, Month);
        }

        var main = new MainViewModel(() => { }, _db);
        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.RosterVm.RefreshMonthCommand.Execute(null);
        return main;
    }

    [Fact]
    public void TopMenuSelectionFollowsThePage_AndWantedOffKeepsTheRosterMenu()
    {
        var main = NewMain();
        Assert.Equal(AppPage.Roster, main.Page);
        Assert.True(main.IsRosterMenu);

        main.ShowWantedOffCommand.Execute(null);
        Assert.Equal(AppPage.WantedOff, main.Page);
        Assert.True(main.IsRosterMenu);
        Assert.False(main.IsStaffMenu);
        Assert.False(main.IsSettingsMenu);

        main.ShowStaffCommand.Execute(null);
        Assert.True(main.IsStaffMenu);
        Assert.False(main.IsRosterMenu);

        main.ShowSettingsCommand.Execute(null);
        Assert.True(main.IsSettingsMenu);
        Assert.Equal((int)AppPage.Settings, main.PageIndex);
    }

    [Fact]
    public void WantedOffPageOpensOnTheRosterMonth_AndTheMonthChosenThereComesBack()
    {
        var main = NewMain();
        main.RosterVm.StepMonthCommand.Execute(1);
        Assert.Equal((Year, Month + 1), (main.RosterVm.SelectedYear, main.RosterVm.SelectedMonth));

        main.ShowWantedOffCommand.Execute(null);
        Assert.Equal((Year, Month + 1), (main.WantedOffVm.SelectedYear, main.WantedOffVm.SelectedMonth));
        Assert.Equal(DateTime.DaysInMonth(Year, Month + 1), main.WantedOffVm.DaysHeader.Count);

        main.WantedOffVm.StepMonthCommand.Execute(-2);
        Assert.Equal((Year, Month - 1), (main.WantedOffVm.SelectedYear, main.WantedOffVm.SelectedMonth));

        main.ShowRosterCommand.Execute(null);
        Assert.Equal((Year, Month - 1), (main.RosterVm.SelectedYear, main.RosterVm.SelectedMonth));
    }

    [Fact]
    public void MonthStepOnTheRosterOnlyChangesTheChoice_UntilItIsLoaded()
    {
        var main = NewMain();
        var roster = main.RosterVm;
        int rows = roster.RosterRows.Count;

        roster.StepMonthCommand.Execute(1);

        Assert.Equal(Month, roster.ShownMonth);
        Assert.True(roster.IsMonthMismatch);
        Assert.Equal(rows, roster.RosterRows.Count);
    }

    [Fact]
    public void StateButtonTellsWhetherARosterExistsAndFollowsTheRules()
    {
        var main = NewMain(withRoster: false);
        var roster = main.RosterVm;
        Assert.True(roster.IsStateNone);
        Assert.Equal("근무표 없음", roster.StateText);
        Assert.Equal("생성하기", roster.GenerateLabel);

        SaveRoster(Year, Month);
        roster.RefreshMonthCommand.Execute(null);

        Assert.False(roster.IsStateNone);
        Assert.Equal("재생성하기", roster.GenerateLabel);
        Assert.Equal(roster.HasWarnings, roster.IsStateBad);
        Assert.Equal(!roster.HasWarnings, roster.IsStateOk);
        Assert.Equal(roster.HasWarnings ? $"⚠ 확인 필요 {roster.ValidationWarnings.Count}건" : "✓ 규칙 모두 지킴", roster.StateText);
    }

    [Fact]
    public void StatePanelOpensWhenGenerationStartsOrFails_AndTheUserCanToggleIt()
    {
        var roster = NewMain().RosterVm;
        Assert.False(roster.IsStatePanelOpen);

        roster.ToggleStatePanelCommand.Execute(null);
        Assert.True(roster.IsStatePanelOpen);
        roster.ToggleStatePanelCommand.Execute(null);
        Assert.False(roster.IsStatePanelOpen);

        roster.IsGenerating = true;
        Assert.True(roster.IsStatePanelOpen);
        Assert.Equal("재생성하기", roster.GenerateLabel);
        roster.IsGenerating = false;
        roster.ToggleStatePanelCommand.Execute(null);
        Assert.False(roster.IsStatePanelOpen);

        roster.HasError = true;
        Assert.True(roster.IsStatePanelOpen);
    }

    [Fact]
    public void ScheduleGridShowsTheShownRosterAndCountsWorkersPerDay()
    {
        var roster = NewMain().RosterVm;
        var grid = roster.Grid;

        Assert.Equal(roster.RosterRows.Count, grid.RowCount);
        Assert.Equal(31, grid.DayCount);
        Assert.Equal(roster.RosterRows[0].Cells[0].ShiftCode, grid.Code(0, 1));
        Assert.Equal(roster.RosterRows[0].DCount, grid.Total(0, 0));
        Assert.Equal(roster.RosterRows[0].OffCount, grid.Total(0, 4));
        Assert.Equal(5, grid.TotalHeaders.Count);
        Assert.False(grid.CanToggle);

        int working = Enumerable.Range(0, grid.RowCount).Count(row => ShiftCodes.IsWorking(grid.Code(row, 3)));
        Assert.Equal(working, grid.Footer(3));

        // 2026-05-01은 금요일이라 팀 수 × 3 + 1명이 필요하다. 5월 4일은 월요일, 5월 5일은 화요일.
        int teams = roster.Teams.Count;
        Assert.Equal(grid.Footer(1) < teams * 3 + 1, grid.FooterLow(1));
        Assert.Equal(grid.Footer(5) < teams * 3, grid.FooterLow(5));
    }

    [Fact]
    public void GridSourceRaisesChangedWhenTheShownMonthChanges()
    {
        var roster = NewMain().RosterVm;
        int changed = 0;
        roster.Grid.Changed += () => changed++;

        roster.SelectedMonth = Month + 1;
        roster.RefreshMonthCommand.Execute(null);

        Assert.True(changed > 0);
        Assert.Equal(0, roster.Grid.RowCount);
        Assert.Equal(Month + 1, roster.Grid.Month);
    }

    [Fact]
    public void WantedOffGridTogglesAndSavesTheDay()
    {
        var main = NewMain();
        main.ShowWantedOffCommand.Execute(null);
        var grid = main.WantedOffVm.Grid;
        int changed = 0;
        grid.Changed += () => changed++;
        uint staffId = main.WantedOffVm.WantedOffRows[2].Staff.Id;

        Assert.True(grid.CanToggle);
        Assert.Equal(string.Empty, grid.Code(2, 7));
        Assert.Equal(0, grid.Footer(7));

        grid.Toggle(2, 7);

        Assert.Equal(ShiftCodes.WantedOff, grid.Code(2, 7));
        Assert.Equal(1, grid.Footer(7));
        Assert.Equal(1, grid.Total(2, 0));
        Assert.Contains(_db.GetWantedOffs(Year, Month), w => w.StaffMemberId == staffId && w.Day == 7);
        Assert.True(changed > 0);

        grid.Toggle(2, 7);

        Assert.Equal(string.Empty, grid.Code(2, 7));
        Assert.DoesNotContain(_db.GetWantedOffs(Year, Month), w => w.StaffMemberId == staffId && w.Day == 7);
    }

    [Fact]
    public void WantedOffFooterTurnsRedWhenFourOrMoreOverlap()
    {
        var main = NewMain();
        main.ShowWantedOffCommand.Execute(null);
        var grid = main.WantedOffVm.Grid;

        for (int row = 0; row < 3; row++)
        {
            grid.Toggle(row, 12);
        }

        Assert.False(grid.FooterLow(12));
        grid.Toggle(3, 12);
        Assert.True(grid.FooterLow(12));
        Assert.NotNull(grid.FooterTip(12));
    }
}
