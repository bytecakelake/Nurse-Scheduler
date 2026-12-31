using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 생성하기 대화상자가 막는 항목마다 권고를 그 항목 밑에 보이는지, 고치러 가는 버튼이 그대로인지, 고르거나 완화를 켤 때마다 권고가 바뀌는지.
/// 실제 <see cref="RosterViewModel"/>과 데이터베이스로 열며 솔버는 돌리지 않는다. 2026년 5월(31일)이다.
/// </summary>
public class PreCheckAdviceFlowTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"advice_flow_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;
    private readonly SettingsViewModel _settings;
    private int _solverCalls;

    public PreCheckAdviceFlowTests()
    {
        Directory.CreateDirectory(_directory);
        _db = new DatabaseService(Path.Combine(_directory, "advice.db"));
        Assert.Null(_db.DeleteTeam(2)); // 한 팀만 둔다.
        _settings = new SettingsViewModel(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void AddStaff(int leaders, int others)
    {
        for (int i = 0; i < leaders + others; i++)
        {
            Assert.Null(_db.AddStaff(new StaffMemberEntity
            {
                Name = i < leaders ? $"리더{i + 1}" : $"간호{i + 1}",
                Role = i < leaders ? NurseRole.Leader : NurseRole.General,
                TeamId = 1,
                MaxConsecutiveDays = 4,
                TenureMonths = 24,
            }));
        }
    }

    private RosterViewModel NewVm() => new(_db, (_, _, _) =>
    {
        _solverCalls++;
        throw new InvalidOperationException("막힌 대화상자에서는 솔버가 돌지 않아야 합니다.");
    }, settings: _settings) { SelectedYear = 2026, SelectedMonth = 5 };

    [UiFact]
    public async Task ShortMonth_ShowsAdviceUnderTheBlockingCheck_WithTheStaffButton_AndTheDisclaimerOnce()
    {
        AddStaff(1, 4); // 5명: 부족 2일은 M 없애기만으로 메워진다.
        var vm = NewVm();
        var requested = new List<RosterNavigation>();
        vm.NavigationRequested += requested.Add;
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        var blocking = Assert.Single(setup.Checks, c => c.IsBlocking);
        Assert.Equal("휴무 기준 미달", blocking.Title);
        Assert.Equal(2, blocking.Advice.Count);
        Assert.StartsWith("'휴무 기준과 연속 근무 한도 완화'를 켜세요(M 없애기 9회로 부족한 2일을 메울 수 있습니다)", blocking.Advice[0]);
        Assert.Equal("직원을 1명 더 등록하세요(지금 5명, 필요 6명 이상).", blocking.Advice[1]);
        Assert.True(setup.HasAdvice);
        Assert.Equal([PreCheckTexts.AdviceDisclaimer], setup.Checks.Where(c => c.ShowsDisclaimer).Select(c => c.Disclaimer));
        Assert.True(setup.Checks.Last(c => c.HasAdvice).ShowsDisclaimer);
        Assert.Contains(blocking.Advice[1], setup.Description);

        // 버튼은 그대로이고 자동으로 고치지 않는다.
        Assert.Equal((GenerateChoice.GoStaff, "직원으로"), (blocking.Fix!.Value, blocking.FixLabel));
        Assert.Equal(5, _db.GetAllStaff().Count);
        setup.FixCommand.Execute(blocking);
        await running;
        Assert.Equal([RosterNavigation.Staff], requested);
        Assert.Equal(0, _solverCalls);
    }

    [UiFact]
    public async Task TurningOnRelaxation_RemovesTheBlockingCheckAndItsAdvice()
    {
        AddStaff(1, 4);
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.True(setup.HasAdvice);

        setup.Relax = true;

        Assert.DoesNotContain(setup.Checks, c => c.IsBlocking);
        Assert.False(setup.HasAdvice);
        setup.Cancel();
        await running;
    }

    [UiFact]
    public async Task AutomaticMode_ShortMonth_HasNothingToAdvise()
    {
        Assert.True(_settings.SetRelaxationMode(RelaxationMode.Auto));
        AddStaff(1, 4);
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        Assert.False(setup.HasAdvice);
        Assert.DoesNotContain(setup.Checks, c => c.IsBlocking);
        setup.Cancel();
        await running;
    }

    [UiFact]
    public async Task AutomaticMode_WhenRelaxationIsNotEnough_AdvisesTheLimitAndStaff_WithoutAskingToTurnItOn()
    {
        // 한 팀 3명이면 5월 부족이 42일이라 한도 1일(M 9회 + 3일)로도 30일이 남는다.
        Assert.True(_settings.SetRelaxationMode(RelaxationMode.Auto));
        AddStaff(1, 2);
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        var blocking = Assert.Single(setup.Checks, c => c.IsBlocking && c.Title == "휴무 기준 완화로도 부족");
        Assert.DoesNotContain(blocking.Advice, a => a.Contains("완화를 켜"));
        Assert.Equal("직원을 2명 더 등록하세요(지금 3명, 필요 5명 이상).", blocking.Advice[^1]);
        setup.Cancel();
        await running;
    }

    [UiFact]
    public async Task WantedOffClash_AdviceSitsUnderThatCheck_AndGoesToTheWantedOffScreen()
    {
        AddStaff(1, 4);
        foreach (var s in _db.GetAllStaff().Take(3))
        {
            _db.SetWantedOff(s.Id, 2026, 5, 10);
        }

        var vm = NewVm();
        var requested = new List<RosterNavigation>();
        vm.NavigationRequested += requested.Add;
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        var clash = Assert.Single(setup.Checks, c => c.Title == "희망 휴무 겹침");
        Assert.Equal(["10일 1팀 희망 휴무 3건 중 1건을 다른 날로 옮기세요(지금 근무 가능 2명, 필요 3명)."], clash.Advice);
        Assert.Equal((GenerateChoice.GoWantedOff, "희망 휴무로"), (clash.Fix!.Value, clash.FixLabel));

        // 다른 항목의 권고가 섞이지 않는다.
        var basis = Assert.Single(setup.Checks, c => c.Title == "휴무 기준 미달");
        Assert.DoesNotContain(basis.Advice, a => a.Contains("희망 휴무"));

        setup.FixCommand.Execute(clash);
        await running;
        Assert.Equal([RosterNavigation.WantedOff], requested);
    }

    [UiFact]
    public async Task NightDelegates_AdviceFollowsTheChoice_AndHasNoButtonBecauseItIsFixedInTheSameDialog()
    {
        AddStaff(1, 6); // 5월 31일: 리더가 4회, 남은 27회를 한 사람이 최대 7회씩 → 4명 이상
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        var picks = setup.NightGroups.Single().Members;
        Assert.DoesNotContain(setup.Checks, c => c.IsBlocking); // 처음에는 모두 골라져 있다.

        foreach (var pick in picks)
        {
            pick.IsSelected = false;
        }

        var none = Assert.Single(setup.Checks, c => c.IsBlocking);
        Assert.Equal("1팀 추가 밤 근무자 없음", none.Title);
        Assert.Equal(["1팀 추가 밤 근무자를 4명 더 고르세요(남은 밤 근무 27회)."], none.Advice);
        Assert.Null(none.Fix);

        picks[0].IsSelected = true;
        picks[1].IsSelected = true;
        var few = Assert.Single(setup.Checks, c => c.IsBlocking);
        Assert.Equal("1팀 추가 밤 근무자 부족", few.Title);
        Assert.Equal(["1팀 추가 밤 근무자를 2명 더 고르세요(지금 2명이 최대 14회, 남은 밤 근무 27회)."], few.Advice);

        picks[2].IsSelected = true;
        picks[3].IsSelected = true;
        Assert.DoesNotContain(setup.Checks, c => c.IsBlocking);
        Assert.False(setup.HasAdvice);
        setup.Cancel();
        await running;
    }

    [Fact]
    public void Disclaimer_SitsUnderTheLastAdvisedCheck_NotUnderTheFirst_NorUnderALaterCheckWithoutAdvice()
    {
        var withAdvice = new GenerationCheck(GenerationCheckKind.Blocking, "하나", "설명", null, null) { Advice = ["고치세요."] };
        var second = withAdvice with { Title = "둘" };
        var warning = new GenerationCheck(GenerationCheckKind.Warning, "알림", "설명", null, null);
        var dialog = new GenerateDialogViewModel(5, false, (_, _) => [withAdvice, second, warning], "직원 3명", [], FairnessEffort.Normal, (_, _) => { });

        Assert.Equal(["둘"], dialog.Checks.Where(c => c.ShowsDisclaimer).Select(c => c.Title));
        Assert.True(dialog.HasAdvice);
    }

    [UiFact]
    public async Task TooFewStaff_AdvisesHowManyToRegister()
    {
        AddStaff(1, 1); // 두 명뿐이라 한 팀에 3명이 모자란다.
        var vm = NewVm();
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);

        var few = Assert.Single(setup.Checks, c => c.Title == "직원이 모자랍니다");
        Assert.Equal(["직원을 1명 더 등록하세요(지금 2명, 필요 3명 이상)."], few.Advice);
        Assert.Equal(GenerateChoice.GoStaff, few.Fix);
        setup.Cancel();
        await running;
    }
}
