using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 생성하기 대화상자의 휴무 기준 완화 흐름: 대화상자에서 켤 때만과 자동, 이번에만 쓰는 선택, 쓴 완화를 알리는 문장과 옆 창, 일별 인원 경고.
/// 한 팀 5명의 2026년 5월은 휴무 합계가 모자라 완화 없이는 만들 수 없다. 진짜 솔버로 풀되 같은 입력은 한 번만 푼다.
/// </summary>
public class RelaxationFlowTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"relax_flow_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;
    private readonly SettingsViewModel _settings;

    public RelaxationFlowTests()
    {
        Directory.CreateDirectory(_directory);
        _db = new DatabaseService(Path.Combine(_directory, "relax.db"));
        (string Name, NurseRole Role)[] people =
        [
            ("김수간", NurseRole.Leader), ("정신규", NurseRole.Newbie), ("이간호", NurseRole.General), ("박간호", NurseRole.General), ("최간호", NurseRole.General),
        ];
        foreach (var (name, role) in people)
        {
            Assert.Null(_db.AddStaff(new StaffMemberEntity { Name = name, Role = role, TeamId = 1, MaxConsecutiveDays = 4, TenureMonths = 24 }));
        }

        Assert.Null(_db.DeleteTeam(2)); // 한 팀만 둔다.
        _settings = new SettingsViewModel(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // 실제 솔버. 작업 하나와 아주 작은 계산량, 고정 시드로 풀고 완화 설정만 요청에서 받는다.
    private static ScheduleResult Generate(ScheduleRequest request, Action<ScheduleProgress> onProgress, CancellationToken cancellationToken) =>
        TestRosters.SolveOnce(new ScheduleRequest
        {
            Year = request.Year,
            Month = request.Month,
            StaffMembers = request.StaffMembers,
            Teams = request.Teams,
            WantedRequests = request.WantedRequests,
            LeaderNightDelegates = request.LeaderNightDelegates,
            Carryover = request.Carryover,
            RandomSeed = 42,
            Options = new GenerationOptions { Workers = 1, FixedSeed = 5, FairnessBudget = 0.05, Relaxation = request.Options.Relaxation },
        });

    private RosterViewModel NewVm() => new(_db, Generate, settings: _settings) { SelectedYear = Year, SelectedMonth = Month };

    [UiFact]
    public async Task DialogOnly_ShortMonth_BlocksUntilTheChoiceIsTurnedOn_ThenSavesAndSaysWhatWasRelaxed()
    {
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.True(setup.ShowsRelaxChoice);
        Assert.False(setup.IsRelaxAutomatic);
        Assert.False(setup.Relax);
        var blocking = Assert.Single(setup.Checks, check => check.IsBlocking);
        Assert.Equal("휴무 기준 미달", blocking.Title);
        Assert.False(setup.CanStart);

        setup.Relax = true;
        Assert.DoesNotContain(setup.Checks, check => check.IsBlocking);
        Assert.True(setup.CanStart);
        setup.Start();
        await TestRosters.FinishAsync(vm, running);

        var info = _db.GetSavedRosterInfo(Year, Month)!;
        Assert.False(info.Relaxation.IsNone);
        Assert.Equal(2, info.Relaxation.OffDayReductions.Count);
        Assert.Contains("휴무 기준(토·일 10일 + 1일 = 11일)을 완화했습니다", vm.StatusMessage);
        Assert.Contains("휴무 1일 줄임", vm.StatusMessage);
        foreach (uint id in info.Relaxation.OffDayReductions.Keys)
        {
            Assert.Contains($"'{_db.GetAllStaff().Single(s => s.Id == id).Name}' 휴무 1일 줄임", vm.StatusMessage);
        }

        // 저장된 완화 기록을 읽는 검사기가 완화한 근무표를 위반으로 보지 않는다. 옆 창은 쓴 완화를 보인다.
        Assert.DoesNotContain(vm.ValidationWarnings, warning => warning.IsHardViolation);
        Assert.True(vm.Panel.HasRelaxation);
        Assert.Contains("휴무 1일 줄임", vm.Panel.RelaxationText);

        // 선택은 이번 한 번뿐이고 저장된 설정은 그대로다. 다시 열면 꺼진 채로 시작한다.
        Assert.Equal(RelaxationMode.DialogOnly, _settings.RelaxationMode);
        Assert.Empty(_db.GetSettings());
        var again = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var second = await TestRosters.SetupDialogAsync(vm);
        Assert.False(second.Relax);
        Assert.False(second.CanStart);
        second.Cancel();
        await again;
    }

    // 4월 말에 일반 직원 3명이 4일 연속 근무했고 5월 1일에 리더와 신규가 희망 휴무다: 1일에 일할 사람이 3명뿐이라(M을 없애면 3명이 필요하다) 한도 안에서는 어떤 완화로도 만들 수 없다.
    private void ArrangeAFirstDayThatOnlyALongerRunCanCover()
    {
        var staff = _db.GetAllStaff();
        var april = staff.ToDictionary(
            member => member.Id,
            member => Enumerable.Range(1, 30).ToDictionary(d => d, d => member.Role == NurseRole.General && d >= 27 ? ShiftCodes.Day : ShiftCodes.Off));
        _db.ReplaceSavedSchedule(Year, 4, april, new SavedRosterInfoEntity { MadeOn = "2026-04-01", Fingerprint = "abc123" });
        foreach (var member in staff.Where(member => member.Role != NurseRole.General))
        {
            _db.SetWantedOff(member.Id, Year, Month, 1);
        }
    }

    [UiFact]
    public async Task DialogOnly_AProvenImpossibleMonth_SavesWithTheLongerRun_AndTellsWhoWorksHowManyDays()
    {
        ArrangeAFirstDayThatOnlyALongerRunCanCover();
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        // 허락하지 않으면 시작은 막히고, 허락하면 연속 근무 한도 완화를 미리 알린다.
        Assert.DoesNotContain(setup.Checks, check => check.Title == "연속 근무 한도 완화");
        setup.Relax = true;
        // 휴무가 모자란 달이라 휴무 기준 완화 한 줄이 연속 근무 한도 늘리기까지 순서로 알린다(별도 줄은 없다).
        Assert.DoesNotContain(setup.Checks, check => check.Title == "연속 근무 한도 완화");
        Assert.Contains(setup.Checks, check => check.Title == "휴무 기준 완화" && check.Detail.Contains("연속 근무 한도 늘리기"));
        setup.Start();
        await TestRosters.FinishAsync(vm, running);

        var info = _db.GetSavedRosterInfo(Year, Month)!;
        var runs = info.Relaxation.RunLengths;
        Assert.Equal(3, runs.Count);
        // 1일에 3명이 5일째를 맡고, 밤 근무자는 2일에 쉬어야 하므로 2일에는 리더와 신규 말고 한 명이 더 필요해 한 명은 6일째다(4일을 넘는 날 4일이 가장 적다).
        Assert.Equal(4, runs.Values.Sum(run => run - RelaxationOptions.StandardConsecutiveDays));
        Assert.True(info.Relaxation.MidRemoved);
        Assert.Contains("연속 근무 한도(4일)를 늘렸습니다", vm.StatusMessage);
        foreach (uint id in runs.Keys)
        {
            string name = _db.GetAllStaff().Single(s => s.Id == id).Name;
            Assert.Contains($"'{name}' {runs[id]}일 연속 근무", vm.StatusMessage);
            Assert.Contains($"'{name}' {runs[id]}일 연속 근무", vm.Panel.RelaxationText);
        }

        // 기록을 읽는 검사기가 위반으로 보지 않고, 저장된 근무표를 다시 열어도 같다.
        Assert.DoesNotContain(vm.ValidationWarnings, warning => warning.IsHardViolation);
        vm.SelectedMonth = 4;
        vm.SelectedMonth = Month;
        Assert.DoesNotContain(vm.ValidationWarnings, warning => warning.IsHardViolation);
        Assert.True(vm.Panel.HasRelaxation);
    }

    [UiFact]
    public async Task DialogOnly_AProvenImpossibleMonth_WithoutTheChoice_IsNotMadeAndNothingIsRelaxed()
    {
        ArrangeAFirstDayThatOnlyALongerRunCanCover();
        _settings.SetRelaxFirst(RelaxationKind.OffDayDeviation);
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Contains(setup.Checks, check => check.IsBlocking); // 휴무 합계가 모자라 휴무 기준 미달이 먼저 막는다.
        setup.Cancel();
        await running;
        Assert.Null(_db.GetSavedRosterInfo(Year, Month));
    }

    [UiFact]
    public async Task RunLimitLine_IsANeutralInfoLine_ShownOnceAfterTickingInAMonthThatIsNotShort()
    {
        Assert.Null(_db.AddStaff(new StaffMemberEntity { Name = "한간호", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4, TenureMonths = 24 })); // 6명이면 5월도 휴무가 모자라지 않는다
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.DoesNotContain(setup.Checks, check => check.Title == "연속 근무 한도 완화"); // 허락하지 않았으면 없다
        setup.Relax = true;
        var line = Assert.Single(setup.Checks, check => check.Title == "연속 근무 한도 완화");
        Assert.Equal(GenerationCheckKind.Info, line.Kind);
        Assert.False(line.IsWarning);
        Assert.False(line.IsBlocking);
        Assert.DoesNotContain(setup.Checks, check => check.IsWarning && check.Title.Contains("완화"));
        setup.Cancel();
        await running;
    }

    [UiFact]
    public async Task FailureDialog_WhenTheRunLimitConflictsAndRelaxationIsOff_SuggestsTurningItOn()
    {
        Assert.Null(_db.AddStaff(new StaffMemberEntity { Name = "한간호", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4, TenureMonths = 24 }));
        ArrangeAFirstDayThatOnlyALongerRunCanCover();
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        setup.Start();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerationFailedDialogViewModel, vm.Dialog);
        var failed = (GenerationFailedDialogViewModel)vm.Dialog.Current!;

        Assert.True(failed.HasHint);
        Assert.Contains("완화를 켜거나", failed.Hint);
        Assert.Contains("30일", failed.Hint);
        failed.Cancel();
        await running;
    }

    [UiFact]
    public async Task ACancelledDialog_DoesNotLeaveTheChoiceOnForTheNextGeneration()
    {
        var vm = NewVm();
        var first = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        setup.Relax = true;
        setup.Cancel();
        await first;
        Assert.Null(_db.GetSavedRosterInfo(Year, Month));

        var next = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var reopened = await TestRosters.SetupDialogAsync(vm);
        Assert.False(reopened.Relax);
        Assert.False(reopened.CanStart);
        reopened.Cancel();
        await next;
    }

    [UiFact]
    public async Task AutomaticMode_NeedsNoChoice_RelaxesOnItsOwn_AndStillTellsWhatWasRelaxed()
    {
        Assert.True(_settings.SetRelaxationMode(RelaxationMode.Auto));
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.False(setup.ShowsRelaxChoice);
        Assert.True(setup.IsRelaxAutomatic);
        Assert.DoesNotContain(setup.Checks, check => check.IsBlocking);
        Assert.True(setup.CanStart);
        setup.Start();
        await TestRosters.FinishAsync(vm, running);

        Assert.False(_db.GetSavedRosterInfo(Year, Month)!.Relaxation.IsNone);
        Assert.Contains("을 완화했습니다", vm.StatusMessage);
        Assert.Equal(RelaxationMode.Auto, _settings.RelaxationMode);
    }

    [UiFact]
    public async Task MidRemovalFirst_SavesWithoutMid_AndTheDailyHeadcountWarningNoLongerAsksForTheExtraPersonOnMondaysAndFridays()
    {
        Assert.True(_settings.SetRelaxationMode(RelaxationMode.Auto));
        Assert.True(_settings.SetRelaxFirst(RelaxationKind.MidRemoval));
        var vm = NewVm();
        await TestRosters.GenerateAsync(vm);

        var info = _db.GetSavedRosterInfo(Year, Month)!;
        Assert.True(info.Relaxation.MidRemoved);
        Assert.Empty(info.Relaxation.OffDayReductions);
        Assert.DoesNotContain(_db.GetSavedSchedule(Year, Month), cell => cell.ShiftCode == ShiftCodes.Mid);
        Assert.Contains("5월 M 근무 없앰", vm.StatusMessage);
        Assert.DoesNotContain(vm.ValidationWarnings, warning => warning.IsHardViolation);

        // 월요일과 금요일도 팀 수 × 3명이면 충분하다(M을 없앴으니 더 일할 사람이 없다).
        Assert.True(vm.ShownRelaxation.MidRemoved);
        foreach (int day in Enumerable.Range(1, 31))
        {
            Assert.False(vm.Grid.FooterLow(day), $"{day}일 인원 {vm.Grid.Footer(day)}명");
        }

        // 다시 불러와도(저장된 기록을 읽는다) 같다.
        var reloaded = NewVm();
        reloaded.LoadSavedSchedule();
        Assert.True(reloaded.ShownRelaxation.MidRemoved);
        Assert.False(reloaded.Grid.FooterLow(1)); // 금요일
        Assert.False(reloaded.Grid.FooterLow(4)); // 월요일
        Assert.DoesNotContain(reloaded.ValidationWarnings, warning => warning.IsHardViolation);
        Assert.Contains("5월 M 근무 없앰", reloaded.Panel.RelaxationText);
    }

    [UiFact]
    public async Task AMonthWithoutRelaxation_StillWarnsWhenMondaysAndFridaysLackTheMidPerson()
    {
        // 비교: 완화 없이 만든 달은 월·금에 M까지 팀 수 × 3 + 1명이 일해야 한다. 저장된 근무표에서 M을 빼면 붉게 알린다.
        var staff = _db.GetAllStaff();
        _db.ReplaceSavedSchedule(Year, Month, staff.Select((s, i) => (s, i)).ToDictionary(
            pair => pair.s.Id, pair => Enumerable.Range(1, 31).ToDictionary(d => d, _ => pair.i < 3 ? ShiftCodes.Day : ShiftCodes.Off)));
        var vm = NewVm();
        vm.LoadSavedSchedule();

        Assert.False(vm.ShownRelaxation.MidRemoved);
        Assert.True(vm.Grid.FooterLow(1)); // 금요일은 4명이 필요하다.
    }

    private static string ExportRoster(string folder, DatabaseService db, Dictionary<uint, Dictionary<int, string>> assignments)
    {
        string path = Path.Combine(folder, $"{Guid.NewGuid():N}.xlsx");
        new NurseScheduler.Services.Excel.RosterExcelService().ExportScheduleToExcel(path, Year, Month, db.GetAllStaff(), assignments);
        return path;
    }

    [UiFact]
    public async Task TheDialogTellsBeforehandThatThisMonthWillBeRelaxed_InAutomaticModeAndAfterTicking()
    {
        // 대화상자에서 켤 때만: 켜기 전에는 막는 점검만, 켠 뒤에는 모자란 일수와 시도 순서를 알린다.
        var vm = NewVm();
        var first = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.DoesNotContain(setup.Checks, check => check.Title == "휴무 기준 완화");
        setup.Relax = true;
        var preview = Assert.Single(setup.Checks, check => check.Title == "휴무 기준 완화");
        Assert.False(preview.IsBlocking);
        Assert.Contains("5월은 휴무가 2일 모자라", preview.Detail);
        Assert.Contains("휴무 줄이기(한 사람당 최대 1일) → M 없애기", preview.Detail);
        Assert.True(setup.CanStart);
        setup.Relax = false;
        Assert.DoesNotContain(setup.Checks, check => check.Title == "휴무 기준 완화");
        setup.Cancel();
        await first;

        // 자동: 열자마자 알린다. 먼저 쓸 완화 설정이 순서에 반영된다.
        Assert.True(_settings.SetRelaxationMode(RelaxationMode.Auto));
        Assert.True(_settings.SetRelaxFirst(RelaxationKind.MidRemoval));
        var second = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var auto = await TestRosters.SetupDialogAsync(vm);
        var autoPreview = Assert.Single(auto.Checks, check => check.Title == "휴무 기준 완화");
        Assert.Contains("M 없애기(월·금 M 9회) → 휴무 줄이기", autoPreview.Detail);
        auto.Cancel();
        await second;
    }

    [UiFact]
    public async Task ImportingAShortMonthRosterThatFitsTheRelaxation_RecordsAndAnnouncesIt_InsteadOfWarning()
    {
        var staff = _db.GetAllStaff();
        var request = new ScheduleRequest
        {
            Year = Year, Month = Month, StaffMembers = staff, Teams = _db.GetTeams(),
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            Options = new GenerationOptions { Workers = 1, FixedSeed = 5, FairnessBudget = 0.05, Relaxation = new RelaxationOptions { Allowed = true } },
        };
        var relaxed = TestRosters.SolveOnce(request);
        Assert.False(relaxed.Relaxation!.IsNone);

        var vm = NewVm();
        await TestRosters.ImportAsync(vm, ExportRoster(_directory, _db, relaxed.Assignments));

        var info = _db.GetSavedRosterInfo(Year, Month)!;
        Assert.Equal(RosterOrigin.Imported, info.Origin);
        Assert.Equal(relaxed.Relaxation.Encode(), info.Relaxations);
        Assert.Contains("완화한 근무표로 보고 기록했습니다", vm.StatusMessage);
        Assert.Contains("휴무 1일 줄임", vm.StatusMessage);
        Assert.DoesNotContain("확인할 내용", vm.StatusMessage);
        Assert.DoesNotContain(vm.ValidationWarnings, warning => warning.IsHardViolation);
        Assert.True(vm.Panel.HasRelaxation);
    }

    [UiFact]
    public async Task ImportingAShortMonthRosterBeyondTheLimit_KeepsTheWarning()
    {
        var staff = _db.GetAllStaff();
        var request = new ScheduleRequest
        {
            Year = Year, Month = Month, StaffMembers = staff, Teams = _db.GetTeams(),
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            Options = new GenerationOptions { Workers = 1, FixedSeed = 5, FairnessBudget = 0.05, Relaxation = new RelaxationOptions { Allowed = true } },
        };
        var roster = TestRosters.Copy(TestRosters.SolveOnce(request));
        uint person = staff.First(s => s.Role == NurseRole.General).Id;
        foreach (int day in roster.Assignments[person].Where(pair => pair.Value == ShiftCodes.Off).Select(pair => pair.Key).Take(6).ToList())
        {
            roster.Assignments[person][day] = ShiftCodes.Day; // 휴무가 기준보다 3일을 넘게 모자라게
        }

        var vm = NewVm();
        await TestRosters.ImportAsync(vm, ExportRoster(_directory, _db, roster.Assignments));

        var info = _db.GetSavedRosterInfo(Year, Month)!;
        Assert.DoesNotContain(person, info.Relaxation.OffDayReductions.Keys); // 휴무 줄임은 한도(3일)를 넘어 추정하지 않는다(연속 근무 추정은 따로 있다).
        Assert.Contains(vm.ValidationWarnings, warning => warning.RuleName == RosterValidator.OffDayBasisRule && warning.StaffMemberId == person);
        Assert.Contains("확인할 내용", vm.StatusMessage);

        // 저장 안내의 건수와 옆 창의 건수가 같다(둘 다 저장된 완화 기록과 2.1.0 규칙으로 센다).
        Assert.Contains($"확인할 내용 {vm.Panel.Count}건", vm.StatusMessage);
    }

    [UiFact]
    public async Task ImportingAnInferredRelaxation_CountsTheSameInTheToastAndThePanel()
    {
        var staff = _db.GetAllStaff();
        var request = new ScheduleRequest
        {
            Year = Year, Month = Month, StaffMembers = staff, Teams = _db.GetTeams(),
            LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            Options = new GenerationOptions { Workers = 1, FixedSeed = 5, FairnessBudget = 0.05, Relaxation = new RelaxationOptions { Allowed = true } },
        };
        var roster = TestRosters.SolveOnce(request);
        string file = ExportRoster(_directory, _db, roster.Assignments);

        // 화면에 보이는 달: 추정한 완화가 있어 경고가 없고, 안내와 옆 창이 모두 0건이다.
        var shown = NewVm();
        await TestRosters.ImportAsync(shown, file);
        Assert.Equal(0, shown.Panel.Count);
        Assert.DoesNotContain("확인할 내용", shown.StatusMessage);
        string recorded = _db.GetSavedRosterInfo(Year, Month)!.Relaxations;

        Assert.NotEqual(string.Empty, recorded);
    }
}
