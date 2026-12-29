using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>쪽 틀, 달 이동, 상태 버튼, 격자에 넣는 내용을 확인한다. 계산은 가짜 계산기로 대신한다.</summary>
public class FrameViewModelTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"frame_vm_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public FrameViewModelTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "frame.db"));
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

        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);
        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.RosterVm.LoadSavedSchedule();
        return main;
    }

    // 솔버를 바꿔 끼우지 않은 앱과 같은 경로(기본 만들기 동작, 진짜 CP-SAT)로 작은 달을 만들고 저장하는 것까지 이어지는지 본다.
    [UiFact]
    public async System.Threading.Tasks.Task DefaultSolverPath_GeneratesAndSavesARoster()
    {
        var main = new MainViewModel(() => { }, _db);
        var roster = main.RosterVm;
        roster.SelectedYear = Year;
        roster.SelectedMonth = Month;
        Assert.False(_db.HasSavedSchedule(Year, Month));

        var running = roster.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(roster);
        setup.FairnessIndex = 0; // 빠르게
        Assert.True(setup.CanStart);
        setup.Start();
        await TestRosters.FinishAsync(roster, running);

        Assert.True(_db.HasSavedSchedule(Year, Month));
        Assert.True(roster.HasRoster);
        Assert.Equal(_db.GetAllStaff().Count, roster.RosterRows.Count);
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
        Assert.Equal(DateTime.DaysInMonth(Year, Month + 1), main.WantedOffVm.Grid.DayCount);

        main.WantedOffVm.StepMonthCommand.Execute(-2);
        Assert.Equal((Year, Month - 1), (main.WantedOffVm.SelectedYear, main.WantedOffVm.SelectedMonth));

        main.ShowRosterCommand.Execute(null);
        Assert.Equal((Year, Month - 1), (main.RosterVm.SelectedYear, main.RosterVm.SelectedMonth));
    }

    [Fact]
    public void MonthStepOnTheRosterLoadsThatMonthAtOnce()
    {
        var main = NewMain();
        var roster = main.RosterVm;
        Assert.True(roster.HasRoster);

        roster.StepMonthCommand.Execute(1);

        Assert.Equal((Year, Month + 1), (roster.ShownYear, roster.ShownMonth));
        Assert.False(roster.HasRoster);
        Assert.True(roster.IsStateNone);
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
        roster.LoadSavedSchedule();

        Assert.False(roster.IsStateNone);
        Assert.Equal("재생성하기", roster.GenerateLabel);
        Assert.Equal(roster.HasWarnings, roster.IsStateBad);
        Assert.Equal(!roster.HasWarnings, roster.IsStateOk);
        Assert.Equal(roster.HasWarnings ? $"⚠ 확인 필요 {roster.ValidationWarnings.Count}건" : "✓ 규칙 모두 지킴", roster.StateText);
    }

    [Fact]
    public void StatePanel_IsOnlyOpenedAndClosedByTheUser()
    {
        var roster = NewMain().RosterVm;
        Assert.False(roster.IsStatePanelOpen);

        roster.ToggleStatePanelCommand.Execute(null);
        Assert.True(roster.IsStatePanelOpen);
        roster.ToggleStatePanelCommand.Execute(null);
        Assert.False(roster.IsStatePanelOpen);

        roster.IsGenerating = true;
        Assert.False(roster.IsStatePanelOpen); // 만드는 동안에도 옆 창은 저절로 열리지 않는다.
        roster.IsGenerating = false;
        roster.HasError = true;
        Assert.False(roster.IsStatePanelOpen);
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
    public void DailyRowNeedsOneMoreWorkerOnMondaysAndFridays()
    {
        // 2026-05-01은 금요일이다. 월요일과 금요일에는 팀 수 × 3명에 M 근무자 1명이 더 필요하다.
        var staff = _db.GetAllStaff();
        int need = _db.GetTeams().Count * 3;
        Assert.True(staff.Count > need);
        var assignments = staff.ToDictionary(s => s.Id, _ => new Dictionary<int, string>());
        for (int day = 1; day <= 31; day++)
        {
            int working = need;
            for (int i = 0; i < staff.Count; i++)
            {
                assignments[staff[i].Id][day] = i < working ? ShiftCodes.Day : ShiftCodes.Off;
            }
        }

        _db.ReplaceSavedSchedule(Year, Month, assignments);
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);
        main.RosterVm.SelectedYear = Year;
        main.RosterVm.SelectedMonth = Month;
        main.RosterVm.LoadSavedSchedule();
        var grid = main.RosterVm.Grid;

        foreach (int day in Enumerable.Range(1, 31))
        {
            var weekday = new DateTime(Year, Month, day).DayOfWeek;
            bool longDay = weekday is DayOfWeek.Monday or DayOfWeek.Friday;
            Assert.Equal(need, grid.Footer(day));
            Assert.Equal(longDay, grid.FooterLow(day)); // 모든 날이 팀 수 × 3명이라 월요일과 금요일만 모자란다.
            Assert.Equal(longDay, grid.FooterTip(day)!.StartsWith($"{need + 1}명이 필요합니다"));
        }

        // 월요일과 금요일에 M 근무자 한 명이 더 있으면 채워진다.
        foreach (int day in new[] { 1, 4 })
        {
            assignments[staff[need].Id][day] = ShiftCodes.Mid;
        }

        _db.ReplaceSavedSchedule(Year, Month, assignments);
        main.RosterVm.LoadSavedSchedule();

        Assert.Equal(need + 1, grid.Footer(1));
        Assert.False(grid.FooterLow(1)); // 금요일
        Assert.False(grid.FooterLow(4)); // 월요일
        Assert.True(grid.FooterLow(8)); // 다음 금요일
        Assert.False(grid.FooterLow(5)); // 화요일은 팀 수 × 3명으로 충분하다.
    }

    [Fact]
    public void GridSourceRaisesChangedWhenTheShownMonthChanges()
    {
        var roster = NewMain().RosterVm;
        int changed = 0;
        roster.Grid.Changed += () => changed++;

        roster.SelectedMonth = Month + 1;
        roster.LoadSavedSchedule();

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
