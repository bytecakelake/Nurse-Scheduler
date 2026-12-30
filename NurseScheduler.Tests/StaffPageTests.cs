using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.ViewModels;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>직원 화면: 검색, 오른쪽 창, 양식, 퇴사 처리와 되돌리기, 팀 관리. 직원은 팀마다 리더 1·일반 3·신규 1(번호 1~10)이다.</summary>
public class StaffPageTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"test_staff_page_{Guid.NewGuid():N}.db");
    private readonly DatabaseService _db;
    private readonly PromptViewModel _prompt = new();
    private readonly StaffManagementViewModel _vm;

    public StaffPageTests()
    {
        _db = TestRosters.OpenWithStaff(_path);
        _vm = New();
    }

    public void Dispose()
    {
        _db.Dispose();
        foreach (string file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private StaffManagementViewModel New() => new(_db, _prompt) { ShownMonth = () => (Year, Month) };

    private DialogHostViewModel Host => _prompt.Host;

    private StaffRowViewModel Row(uint id) => _vm.Rows.Single(r => r.Staff.Id == id);

    private Task Pick(uint id) => _vm.PickCommand.ExecuteAsync(Row(id));

    private void Raw(string sql)
    {
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_path).Build());
        raw.OpenConnection();
        raw.Execute(sql);
    }

    // 아무도 대답하지 않는 대화상자가 떠 있으면 5분을 기다리지 않고 그 대화상자를 밝히며 실패한다.
    private Task Within(Task task) => TestRosters.Within(task, Host);

    // ---- 목록과 검색 ----

    [Fact]
    public void TheListShowsActivePeopleByTeamAndRole_WithTheCount()
    {
        Assert.Equal(10, _vm.Rows.Count);
        Assert.Equal("10명", _vm.CountText);
        Assert.Equal([1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u, 9u, 10u], _vm.Rows.Select(r => r.Staff.Id));
        Assert.Equal(("김수간 (L1)", "1팀", "리더", "4일"), (Row(1).Name, Row(1).TeamLabel, Row(1).RoleText, Row(1).LastColumn));
        Assert.True(Row(1).IsLeader);
        Assert.True(Row(5).IsNewbie);
        Assert.Equal("최대 연속 근무", _vm.LastColumnHeader);
    }

    [Fact]
    public void Searching_ByNameTeamAndRole_NarrowsTheListAndTheCount()
    {
        _vm.Query = "간호";
        Assert.Equal(6, _vm.Rows.Count); // 이간호 박간호 최간호 윤간호 장간호 임간호
        Assert.Equal("6명", _vm.CountText);

        _vm.Query = "간호 팀:2팀";
        Assert.Equal([7u, 8u, 9u], _vm.Rows.Select(r => r.Staff.Id));

        _vm.Query = "팀:1팀 역할:신규";
        Assert.Equal([5u], _vm.Rows.Select(r => r.Staff.Id));

        _vm.Query = "팀:없는팀";
        Assert.Empty(_vm.Rows);
        Assert.True(_vm.HasNoRows);
        Assert.Equal("조건에 맞는 직원이 없습니다", _vm.EmptyText);
        Assert.Equal("0명", _vm.CountText);

        _vm.Query = string.Empty;
        Assert.Equal(10, _vm.Rows.Count);
    }

    [Fact]
    public void RetiredPeopleAreHiddenUntilTheBoxIsTicked_ThenListedLastWithTheirLastMonth()
    {
        Assert.Null(_db.RetireStaff(2, 2026, 4));
        _vm.LoadStaffList();
        Assert.DoesNotContain(_vm.Rows, r => r.Staff.Id == 2);
        Assert.Equal("9명", _vm.CountText);

        _vm.ShowRetired = true;

        Assert.Equal("10명", _vm.CountText);
        Assert.Equal(2u, _vm.Rows.Last().Staff.Id); // 재직 중인 직원 뒤에 나온다.
        Assert.Equal("퇴사 · 2026년 4월까지", _vm.Rows.Last().LastColumn);
        Assert.Equal("최대 연속 근무 / 마지막 근무 달", _vm.LastColumnHeader);

        _vm.ShowRetired = false;
        Assert.DoesNotContain(_vm.Rows, r => r.Staff.Id == 2);
    }

    [Fact]
    public void TeamsOfTheSameName_AreToldApartInTheListAndTheirConditionsWork()
    {
        // 1팀 직원을 모두 퇴사시켜 팀을 지운 팀으로 남긴 뒤, 같은 이름의 새 팀을 만든다.
        foreach (uint id in new uint[] { 1, 2, 3, 4, 5 })
        {
            Assert.Null(_db.RetireStaff(id, 2026, 1));
        }

        Assert.Null(_db.SaveTeams([new(2, "2팀"), new(null, "1팀")]));
        Assert.Null(_db.AddStaff(new StaffMemberEntity { Name = "새 직원", TeamId = _db.GetTeams().Last().Id }));
        _vm.ShowRetired = true;
        _vm.LoadStaffList();

        Assert.Equal(5, _vm.Rows.Count(r => r.TeamLabel == "1팀(삭제한 팀)"));
        _vm.Query = "팀:1팀(삭제한 팀)";
        Assert.Equal([1u, 2u, 3u, 4u, 5u], _vm.Rows.Select(r => r.Staff.Id));
        _vm.Query = "팀:1팀";
        Assert.Equal(["새 직원"], _vm.Rows.Select(r => r.Name));
    }

    [Fact]
    public void ATeamNameWithASpaceOrAColon_CanBeSearchedAndSuggested()
    {
        Assert.Null(_db.RenameTeam(1, "내과 병동"));
        Assert.Null(_db.RenameTeam(2, "A:B"));
        _vm.LoadStaffList();

        _vm.Query = "팀:내과 병동 역할:리더";
        Assert.Equal([1u], _vm.Rows.Select(r => r.Staff.Id));
        _vm.Query = "팀:A:B";
        Assert.Equal(5, _vm.Rows.Count);

        _vm.Query = "팀:내과";
        Assert.Equal(["내과 병동"], _vm.Suggestions.Select(s => s.Label));
        Assert.True(_vm.TakeCurrentSuggestion());
        Assert.Equal("팀:내과 병동 ", _vm.Query);
        Assert.Equal(5, _vm.Rows.Count);
    }

    [Fact]
    public void Suggestions_AreMovedWithTheArrowsInACircle_TakenWithEnter_AndClosedWithEscape()
    {
        _vm.Query = "팀:";
        Assert.True(_vm.IsSuggestionListVisible);
        Assert.Equal(["1팀", "2팀"], _vm.Suggestions.Select(s => s.Label));
        Assert.Equal([true, false], _vm.Suggestions.Select(s => s.IsSelected));

        _vm.MoveSuggestion(1);
        Assert.Equal([false, true], _vm.Suggestions.Select(s => s.IsSelected));
        _vm.MoveSuggestion(1);
        Assert.Equal([true, false], _vm.Suggestions.Select(s => s.IsSelected));
        _vm.MoveSuggestion(-1);
        Assert.Equal([false, true], _vm.Suggestions.Select(s => s.IsSelected));

        _vm.CloseSuggestions();
        Assert.False(_vm.IsSuggestionListVisible);
        Assert.False(_vm.TakeCurrentSuggestion()); // 닫힌 동안 Enter는 아무것도 고르지 않는다.
        _vm.MoveSuggestion(1); // 방향키는 다시 연다.
        Assert.True(_vm.IsSuggestionListVisible);

        _vm.MoveSuggestion(1);
        Assert.True(_vm.TakeCurrentSuggestion());
        Assert.Equal("팀:2팀 ", _vm.Query);
        Assert.Equal(5, _vm.Rows.Count);
    }

    [Fact]
    public void ClickingASuggestionTakesIt_AndAskForTheCursorAtTheEnd()
    {
        var focus = new List<StaffFocusTarget>();
        _vm.FocusRequested += (target, _) => focus.Add(target);
        _vm.Query = "역";

        _vm.TakeSuggestionCommand.Execute(_vm.Suggestions.Single());

        Assert.Equal("역할:", _vm.Query);
        Assert.Equal([StaffFocusTarget.SearchEnd], focus);
        Assert.Equal(["리더", "일반", "신규"], _vm.Suggestions.Select(s => s.Label));
    }

    // ---- 팀 구성 ----

    [Fact]
    public void TheTeamPanelShowsEachTeamsNumbers_AndMarksTeamsTheExistingPreCheckSaysAreShort()
    {
        Assert.True(_vm.IsTeamPanel);
        Assert.Equal(["1팀 · 5명", "2팀 · 5명"], _vm.TeamCards.Select(c => c.Title));
        Assert.Equal("리더 1 · 일반 3 · 신규 1", _vm.TeamCards[0].RolesText);
        Assert.All(_vm.TeamCards, c => Assert.False(c.IsShort));
        Assert.False(_vm.HasShortTeam);
        Assert.Equal("하루에 6명, 월요일과 금요일에는 7명이 일합니다.", _vm.TeamFooter);

        Assert.Null(_db.RetireStaff(8, 2026, 1));
        Assert.Null(_db.RetireStaff(9, 2026, 1));
        Assert.Null(_db.RetireStaff(10, 2026, 1));
        _vm.LoadStaffList();

        var card = _vm.TeamCards[1];
        Assert.True(card.IsShort);
        Assert.Equal("⚠ 2팀 · 2명", card.Title);
        Assert.Equal("인력 부족", card.ShortText);
        Assert.Contains("[2팀 인력 부족]", card.ShortDetail);
        Assert.Equal("⚠ 2팀 부족", _vm.ShortTeamText);
        Assert.True(_vm.HasShortTeam);
    }

    [Fact]
    public void ClickingATeamFiltersTheListToIt()
    {
        _vm.FilterTeamCommand.Execute(_vm.TeamCards[1]);

        Assert.Equal("팀:2팀 ", _vm.Query);
        Assert.Equal([6u, 7u, 8u, 9u, 10u], _vm.Rows.Select(r => r.Staff.Id));
    }

    // ---- 양식 ----

    [UiFact]
    public async Task PickingAPersonOpensTheirFormAndPickingThemAgainClosesIt()
    {
        await Pick(3);

        Assert.True(_vm.IsFormOpen);
        Assert.Equal("직원 정보", _vm.FormTitle);
        Assert.Equal(("박간호 (G2)", 1, 1, 3), (_vm.NameInput, _vm.SelectedTeam!.Id, _vm.RoleIndex, _vm.MaxDaysIndex));
        Assert.True(Row(3).IsSelected);
        Assert.False(_vm.IsTeamPanel);
        Assert.False(_vm.IsDirty);

        await Pick(3);

        Assert.False(_vm.IsFormOpen);
        Assert.True(_vm.IsTeamPanel);
        Assert.False(Row(3).IsSelected);
    }

    [UiFact]
    public async Task AddingAPerson_ChecksTheNameAtTheField_AndKeepsWhatWasTyped()
    {
        await _vm.AddCommand.ExecuteAsync(null);
        Assert.Equal("새 직원", _vm.FormTitle);
        Assert.False(_vm.CanRetire);
        int count = _db.GetAllStaff().Count;

        _vm.NameInput = "   ";
        _vm.RoleIndex = 2;
        _vm.SaveStaffCommand.Execute(null);

        Assert.Equal("이름을 입력해 주세요", _vm.NameError);
        Assert.True(_vm.HasNameError);
        Assert.Equal(count, _db.GetAllStaff().Count);
        Assert.Equal(2, _vm.RoleIndex);

        _vm.NameInput = "새로운 간호사";
        Assert.False(_vm.HasNameError); // 고쳐 쓰면 이유가 사라진다.
        _vm.MaxDaysIndex = 1;
        _vm.SaveStaffCommand.Execute(null);

        var saved = _db.GetAllStaff().Single(s => s.Name == "새로운 간호사");
        Assert.Equal((NurseRole.Newbie, 2, 1), (saved.Role, saved.MaxConsecutiveDays, saved.TeamId));
        Assert.False(_vm.IsFormOpen);
        Assert.Equal("저장했습니다", _vm.Toast.Text);
        Assert.Contains(_vm.Rows, r => r.Name == "새로운 간호사");
    }

    [UiFact]
    public async Task APersonIsEditedWithoutChangingWhoHasRetiredOrTheirOtherData()
    {
        await Pick(3);
        _vm.NameInput = "  고친 이름  ";
        _vm.SelectedTeam = _vm.AvailableTeams.Single(t => t.Id == 2);
        _vm.RoleIndex = 2;
        _vm.MaxDaysIndex = 0;
        Assert.True(_vm.IsDirty);

        _vm.SaveStaffCommand.Execute(null);

        var stored = _db.GetAllStaff().Single(s => s.Id == 3);
        Assert.Equal(("고친 이름", 2, NurseRole.Newbie, 1), (stored.Name, stored.TeamId, stored.Role, stored.MaxConsecutiveDays));
        Assert.Null(stored.LastWorkMonth);
    }

    [UiFact]
    public async Task LeavingAFormWithChangedInput_Asks_AndKeepingItLosesNothing()
    {
        await Pick(3);
        _vm.NameInput = "고친 이름";

        var switching = Pick(4);

        Assert.Equal("입력한 내용을 버릴까요?", _prompt.Title);
        Assert.Equal("버리기", _prompt.AcceptLabel);
        Assert.True(_prompt.IsOpen);
        _prompt.CancelCommand.Execute(null); // 기본 동작은 취소다.
        await Within(switching);
        Assert.Equal(3u, _vm.Selected!.Id);
        Assert.Equal("고친 이름", _vm.NameInput);

        switching = Pick(4);
        _prompt.AcceptCommand.Execute(null);
        await Within(switching);
        Assert.Equal(4u, _vm.Selected!.Id);
        Assert.Equal("최간호 (G3)", _vm.NameInput);
        Assert.Equal("박간호 (G2)", _db.GetAllStaff().Single(s => s.Id == 3).Name); // 버린 입력은 저장되지 않았다.
    }

    [UiFact]
    public async Task EscapeAddAndTheCloseButtonAskBeforeDroppingChangedInput_ButAFormWithoutChangesClosesAtOnce()
    {
        await Pick(3);
        await _vm.CloseAsync();
        Assert.False(_prompt.IsOpen);
        Assert.False(_vm.IsFormOpen);

        await _vm.AddCommand.ExecuteAsync(null);
        _vm.NameInput = "쓰던 이름";
        var closing = _vm.CloseAsync();
        Assert.True(_prompt.IsOpen);
        _prompt.CancelCommand.Execute(null);
        await Within(closing);
        Assert.True(_vm.IsFormOpen);
        Assert.Equal("쓰던 이름", _vm.NameInput);

        var adding = _vm.AddCommand.ExecuteAsync(null);
        Assert.True(_prompt.IsOpen);
        _prompt.CancelCommand.Execute(null);
        await Within(adding);
        Assert.Equal("쓰던 이름", _vm.NameInput);

        _vm.CancelFormCommand.Execute(null); // 취소 버튼은 버리겠다는 뜻이라 묻지 않는다.
        Assert.False(_vm.IsFormOpen);
        Assert.False(_prompt.IsOpen);
    }

    [UiFact]
    public async Task LeavingThePageKeepsTheFormAndItsInput()
    {
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);
        var staff = main.StaffManagementVm;
        main.ShowStaffCommand.Execute(null);
        await staff.PickCommand.ExecuteAsync(staff.Rows.First(r => r.Staff.Id == 3));
        staff.NameInput = "쓰던 이름";

        main.ShowSettingsCommand.Execute(null);
        main.ShowRosterCommand.Execute(null);
        main.ShowStaffCommand.Execute(null);

        Assert.True(staff.IsFormOpen);
        Assert.Equal("쓰던 이름", staff.NameInput);
        Assert.Equal(3u, staff.Selected!.Id);
        Assert.True(staff.IsDirty);
    }

    [UiFact]
    public async Task WhenSavingFails_TheReasonShowsInTheForm_TheInputStays_AndTheNextSaveSucceeds()
    {
        await _vm.AddCommand.ExecuteAsync(null);
        _vm.NameInput = "새 직원";
        Raw("CREATE TRIGGER RefuseAdd BEFORE INSERT ON StaffMemberEntity BEGIN SELECT RAISE(ABORT, '저장 거부 시험'); END");
        int count = _db.GetAllStaff().Count;

        _vm.SaveStaffCommand.Execute(null);

        Assert.StartsWith("직원 정보를 저장하지 못했습니다.", _vm.SaveError);
        Assert.Contains("저장 거부 시험", _vm.SaveError);
        Assert.Equal("다시 저장", _vm.SaveLabel);
        Assert.True(_vm.IsFormOpen);
        Assert.Equal("새 직원", _vm.NameInput);
        Assert.Equal(count, _db.GetAllStaff().Count);

        Raw("DROP TRIGGER RefuseAdd");
        _vm.SaveStaffCommand.Execute(null);

        Assert.Equal(count + 1, _db.GetAllStaff().Count);
        Assert.False(_vm.IsFormOpen);
        Assert.Equal("저장", _vm.SaveLabel);
    }

    [UiFact]
    public async Task StaffManagementViewModel_InvalidInput_ShowsTheExactErrorAndSavesNothing()
    {
        await Pick(3);
        _vm.NameInput = "고친 이름";
        int count = _db.GetAllStaff().Count;

        // 선택 묶음에서 선택을 해제하면(번호 -1) 가까운 값으로 바꿔 저장하지 않고 이유를 보인다.
        _vm.RoleIndex = -1;
        _vm.SaveStaffCommand.Execute(null);
        Assert.Equal("역할을 골라 주세요", _vm.SaveError);
        Assert.Equal("다시 저장", _vm.SaveLabel);
        Assert.True(_vm.IsFormOpen);
        Assert.Equal("고친 이름", _vm.NameInput);

        _vm.RoleIndex = 1;
        _vm.MaxDaysIndex = -1; // 최대 연속 근무일 0
        _vm.SaveStaffCommand.Execute(null);
        Assert.Equal($"최대 연속 근무일은 1~{StaffMemberEntity.ConsecutiveDaysLimit}일 사이여야 합니다", _vm.SaveError);

        _vm.MaxDaysIndex = StaffMemberEntity.ConsecutiveDaysLimit; // 최대 연속 근무일 5
        _vm.SaveStaffCommand.Execute(null);
        Assert.Equal("최대 연속 근무일은 1~4일 사이여야 합니다", _vm.SaveError);

        _vm.RoleIndex = 3;
        _vm.MaxDaysIndex = 0;
        _vm.SaveStaffCommand.Execute(null);
        Assert.Equal("역할을 골라 주세요", _vm.SaveError);

        Assert.Equal(count, _db.GetAllStaff().Count);
        var stored = _db.GetAllStaff().Single(s => s.Id == 3);
        Assert.NotEqual("고친 이름", stored.Name);
        Assert.True(_vm.IsFormOpen);

        _vm.RoleIndex = 2;
        _vm.SaveStaffCommand.Execute(null);
        Assert.False(_vm.IsFormOpen);
        Assert.Equal((NurseRole.Newbie, 1), (_db.GetAllStaff().Single(s => s.Id == 3).Role, _db.GetAllStaff().Single(s => s.Id == 3).MaxConsecutiveDays));
    }

    [UiFact]
    public async Task WhenThePersonWasDeletedElsewhere_TheFormShowsWhy_AndKeepsTheTypedInput()
    {
        await Pick(3);
        _vm.NameInput = "고친 이름";
        _vm.RoleIndex = 2;
        _vm.MaxDaysIndex = 1;
        _db.RemoveStaff(3);
        int count = _db.GetAllStaff().Count;

        _vm.SaveStaffCommand.Execute(null);

        Assert.Contains("다른 곳에서 삭제되었는지", _vm.SaveError);
        Assert.True(_vm.IsFormOpen);
        Assert.Null(_vm.Selected);
        Assert.Equal("새 직원", _vm.FormTitle);
        Assert.Equal(("고친 이름", 2, 1), (_vm.NameInput, _vm.RoleIndex, _vm.MaxDaysIndex));
        Assert.Equal(count, _db.GetAllStaff().Count);

        _vm.SaveStaffCommand.Execute(null); // 입력은 새 직원으로 저장할 수 있다.
        Assert.Equal(count + 1, _db.GetAllStaff().Count);
        Assert.False(_vm.IsFormOpen);
    }

    [UiFact]
    public async Task WhenTheChosenTeamIsGoneAfterAFailedSave_NoTeamIsPickedForThePerson_AndOneMustBeChosen()
    {
        Assert.Null(_db.AddTeam("3팀"));
        _vm.LoadStaffList();
        await _vm.AddCommand.ExecuteAsync(null);
        _vm.NameInput = "새 직원";
        _vm.SelectedTeam = _vm.AvailableTeams.Single(t => t.Label == "3팀");
        int teamId = _vm.SelectedTeam.Id;
        Assert.Null(_db.DeleteTeam(teamId));
        int count = _db.GetAllStaff().Count;

        _vm.SaveStaffCommand.Execute(null);

        Assert.NotEmpty(_vm.SaveError);
        Assert.True(_vm.IsFormOpen);
        Assert.Null(_vm.SelectedTeam);
        Assert.DoesNotContain(_vm.AvailableTeams, t => t.Id == teamId);

        _vm.SaveStaffCommand.Execute(null);
        Assert.Equal("팀을 골라 주세요", _vm.SaveError);
        Assert.Equal(count, _db.GetAllStaff().Count);

        _vm.SelectedTeam = _vm.AvailableTeams.First();
        _vm.SaveStaffCommand.Execute(null);
        Assert.Equal(count + 1, _db.GetAllStaff().Count);
        Assert.False(_vm.IsFormOpen);
    }

    [UiFact]
    public async Task AfterSaving_ARosterMadeWithOtherDataIsMentionedWithAWayToTheRosterPage()
    {
        int requested = 0;
        _vm.RosterRequested += () => requested++;
        await _vm.AddCommand.ExecuteAsync(null);
        _vm.NameInput = "첫 직원";
        _vm.SaveStaffCommand.Execute(null);
        Assert.Equal("저장했습니다", _vm.Toast.Text);
        Assert.Empty(_vm.Toast.Actions); // 이 달의 근무표가 없으면 알릴 것이 없다.

        _db.ReplaceSavedSchedule(Year, Month, new() { [1] = new() { [1] = ShiftCodes.Day } });
        await _vm.AddCommand.ExecuteAsync(null);
        _vm.NameInput = "둘째 직원";
        _vm.SaveStaffCommand.Execute(null);

        Assert.Equal("저장했습니다. 5월 근무표를 재생성해야 합니다", _vm.Toast.Text);
        var action = Assert.Single(_vm.Toast.Actions);
        Assert.Equal("근무표로 돌아가기", action.Text);
        action.Command.Execute(null);
        Assert.Equal(1, requested);
        Assert.False(_vm.Toast.IsOpen);
    }

    // ---- 퇴사 처리, 되돌리기, 삭제 ----

    [UiFact]
    public async Task Retiring_ChoosesTheLastMonthInADialog_ThenOffersUndoInTheToast()
    {
        await Pick(3);
        Assert.True(_vm.CanRetire);

        var retiring = _vm.RetireSelectedCommand.ExecuteAsync(null);

        var dialog = Assert.IsType<RetireDialogViewModel>(Host.Current);
        Assert.Equal("박간호 (G2) 님 퇴사 처리", dialog.Title);
        Assert.Equal(new RetireMonth(Year, Month), dialog.Selected); // 근무표 화면의 달에서 시작한다.
        Assert.True(dialog.FocusesInput);
        Assert.False(dialog.IsWide);
        dialog.Selected = dialog.Months.Single(m => m.Year == 2027 && m.Month == 3);
        dialog.Buttons.Last().Invoke();
        await Within(retiring);

        Assert.Equal(202703, _db.GetAllStaff().Single(s => s.Id == 3).LastWorkMonth);
        Assert.Equal("박간호 (G2) 님은 2027년 3월까지 근무합니다", _vm.Toast.Text);
        Assert.DoesNotContain(_vm.Rows, r => r.Staff.Id == 3);
        Assert.False(_vm.IsFormOpen);
        Assert.Equal("되돌리기", Assert.Single(_vm.Toast.Actions).Text);

        _vm.Toast.Actions[0].Command.Execute(null);

        Assert.Null(_db.GetAllStaff().Single(s => s.Id == 3).LastWorkMonth);
        Assert.Equal("박간호 (G2) 님을 재직으로 되돌렸습니다", _vm.Toast.Text);
        Assert.Contains(_vm.Rows, r => r.Staff.Id == 3);
    }

    [UiFact]
    public async Task TheRetireDialogOffersEveryMonthOfEveryYear_AndTheToastNamesOnlyTheMonthInTheShownYear()
    {
        await Pick(3);
        var retiring = _vm.RetireSelectedCommand.ExecuteAsync(null);
        var dialog = (RetireDialogViewModel)Host.Current!;

        Assert.Equal(12 * 7, dialog.Months.Count);
        Assert.Equal(new RetireMonth(2024, 1), dialog.Months[0]);
        Assert.Equal(new RetireMonth(2030, 12), dialog.Months[^1]);
        Assert.Equal("2026년 5월", dialog.Selected.Label);
        dialog.Selected = dialog.Months.Single(m => m.Year == 2026 && m.Month == 1);
        dialog.Buttons.Last().Invoke();
        await Within(retiring);

        Assert.Equal("박간호 (G2) 님은 1월까지 근무합니다", _vm.Toast.Text);
    }

    [Fact]
    public void TheRetireDialogReachesTheShownMonthEvenOutsideTheUsualYears()
    {
        var dialog = new RetireDialogViewModel("가", 2035, 6, []);

        Assert.Equal(new RetireMonth(2035, 6), dialog.Selected);
        Assert.Equal(new RetireMonth(2035, 12), dialog.Months[^1]);
        Assert.Equal(new RetireMonth(2024, 1), dialog.Months[0]);
    }

    [UiFact]
    public async Task CancellingTheRetireDialogChangesNothing_AndTheNeighbouringRetireNeedsASelectedPerson()
    {
        await Pick(3);
        var retiring = _vm.RetireSelectedCommand.ExecuteAsync(null);
        Host.Current!.Cancel();
        await Within(retiring);

        Assert.Null(_db.GetAllStaff().Single(s => s.Id == 3).LastWorkMonth);
        Assert.False(Host.IsOpen);
        Assert.True(_vm.IsFormOpen);

        _vm.CancelFormCommand.Execute(null);
        Assert.False(_vm.CanRetire);
        await _vm.RetireSelectedCommand.ExecuteAsync(null);
        Assert.False(Host.IsOpen);
    }

    [UiFact]
    public async Task RetiringAPersonWhoseFormHasChangedInputAsksBeforeDroppingTheInput()
    {
        await Pick(3);
        _vm.NameInput = "쓰던 이름";
        var retiring = _vm.RetireSelectedCommand.ExecuteAsync(null);
        Host.Current!.Buttons.Last().Invoke();
        await Task.Delay(1); // 퇴사 대화상자가 닫힌 뒤 묻는다.
        Assert.True(_prompt.IsOpen);

        _prompt.CancelCommand.Execute(null);
        await Within(retiring);

        Assert.Null(_db.GetAllStaff().Single(s => s.Id == 3).LastWorkMonth);
        Assert.Equal("쓰던 이름", _vm.NameInput);
    }

    [UiFact]
    public async Task ARetiredPersonShowsTheirInfo_CanBeTakenBack_AndDeletedAfterAQuestionNamingTheMonths()
    {
        Assert.Null(_db.RetireStaff(3, 2026, 4));
        _db.ReplaceSavedSchedule(2026, 3, new() { [3] = new() { [1] = ShiftCodes.Day } });
        _db.ReplaceSavedSchedule(2026, 4, new() { [3] = new() { [1] = ShiftCodes.Day } });
        _vm.LoadStaffList();
        _vm.ShowRetired = true;

        await Pick(3);

        Assert.True(_vm.IsRetiredPanel);
        Assert.True(_vm.IsRetiredSelected);
        Assert.False(_vm.CanRetire);
        Assert.False(_vm.IsFormOpen);

        var deleting = _vm.DeleteStaffCommand.ExecuteAsync(_vm.Selected);
        var dialog = Assert.IsType<DeleteStaffDialogViewModel>(Host.Current);
        Assert.Contains("저장된 근무표 2개에서", dialog.Warning);
        dialog.Cancel();
        await Within(deleting);
        Assert.Contains(_db.GetAllStaff(), s => s.Id == 3);

        _vm.ReinstateSelectedCommand.Execute(null);

        Assert.Null(_db.GetAllStaff().Single(s => s.Id == 3).LastWorkMonth);
        Assert.False(_vm.IsRetiredPanel);
        Assert.Equal("박간호 (G2) 님을 재직으로 되돌렸습니다", _vm.Toast.Text);
    }

    [UiFact]
    public async Task UntickingTheRetiredBoxClosesTheInfoOfARetiredPerson()
    {
        Assert.Null(_db.RetireStaff(3, 2026, 4));
        _vm.LoadStaffList();
        _vm.ShowRetired = true;
        await Pick(3);

        _vm.ShowRetired = false;

        Assert.Null(_vm.Selected);
        Assert.True(_vm.IsTeamPanel);
    }

    // ---- 팀 관리 ----

    private (TeamsDialogViewModel Dialog, Task Opened) OpenTeams()
    {
        var opened = _vm.OpenTeamsCommand.ExecuteAsync(null);
        return (Assert.IsType<TeamsDialogViewModel>(Host.Current), opened);
    }

    [UiFact]
    public async Task TheTeamDialogListsTheTeamsWithTheirNumbers_AndWhyATeamCannotBeDeleted()
    {
        var (dialog, opened) = OpenTeams();

        Assert.Equal(["1팀", "2팀"], dialog.Rows.Select(r => r.Name));
        Assert.Equal(["5명", "5명"], dialog.Rows.Select(r => r.CountText));
        Assert.All(dialog.Rows, r => Assert.False(r.CanDelete));
        Assert.Equal("직원을 다른 팀으로 옮기거나 퇴사 처리한 뒤 지울 수 있습니다", dialog.Rows[0].DeleteHint);
        Assert.True(dialog.IsWide);
        Assert.Equal(["취소", "저장"], dialog.Buttons.Select(b => b.Text));

        dialog.Cancel();
        await Within(opened);
        Assert.False(Host.IsOpen);
    }

    [UiFact]
    public async Task TheLastTeamCannotBeDeleted_AndATeamWithNobodyCan()
    {
        foreach (uint id in new uint[] { 6, 7, 8, 9, 10 })
        {
            Assert.Null(_db.RetireStaff(id, 2026, 1));
        }

        _vm.LoadStaffList();
        var (dialog, opened) = OpenTeams();
        Assert.Equal(["5명", "0명 · ⚠ 인력 부족"], dialog.Rows.Select(r => r.CountText));
        Assert.True(dialog.Rows[1].CanDelete);
        Assert.False(dialog.Rows[0].CanDelete);

        dialog.DeleteCommand.Execute(dialog.Rows[1]);

        Assert.Single(dialog.Rows);
        Assert.False(dialog.Rows[0].CanDelete);
        Assert.Equal("마지막 팀은 지울 수 없습니다", dialog.Rows[0].DeleteHint);
        Assert.Contains("퇴사한 직원이 속했던 팀(2팀)은 지난 근무표가", dialog.KeptText); // 퇴사한 직원이 속했던 팀은 기록이 남는다.
        dialog.Cancel();
        await Within(opened);
        Assert.Equal(2, _db.GetTeams().Count(t => !t.IsDeleted));
    }

    [UiFact]
    public async Task TheTeamDialogSavesAddRenameAndDeleteTogether_AndTheToastMentionsTheRosterWhenTheSetOfTeamsChanged()
    {
        foreach (uint id in new uint[] { 6, 7, 8, 9, 10 })
        {
            Assert.Null(_db.RetireStaff(id, 2026, 1));
            Assert.Null(_db.DeleteStaff(id)); // 아무도 속한 적 없는 팀이 되어 기록까지 지워진다.
        }

        _db.ReplaceSavedSchedule(Year, Month, new() { [1] = new() { [1] = ShiftCodes.Day } });
        _vm.LoadStaffList();
        var (dialog, opened) = OpenTeams();

        dialog.Rows[0].Name = "내과";
        dialog.Buttons.Last().Invoke();
        await Within(opened);
        Assert.Equal("팀을 저장했습니다", _vm.Toast.Text); // 이름만 바꾸면 이 달의 팀은 그대로다.

        (dialog, opened) = OpenTeams();
        dialog.DeleteCommand.Execute(dialog.Rows[1]);
        dialog.AddCommand.Execute(null);
        Assert.Equal("2팀", dialog.Rows[1].Name);
        Assert.True(dialog.Rows[1].WantsFocus);
        dialog.Rows[1].Name = "외과";
        Assert.Equal("재직 중인 직원이 있는 팀은 직원을 먼저 옮기거나 퇴사 처리해야 지울 수 있습니다. 하루에 6명, 월요일과 금요일에는 7명이 필요합니다.", dialog.FooterText);
        dialog.Buttons.Last().Invoke();
        await Within(opened);

        Assert.Equal(["내과", "외과"], _db.GetTeams().Where(t => !t.IsDeleted).Select(t => t.Name));
        Assert.Equal("팀을 저장했습니다. 5월 근무표를 재생성해야 합니다", _vm.Toast.Text); // 팀 수는 그대로여도 팀이 바뀌었다.

        // 팀이 늘어도 이 달의 근무표를 다시 만들어야 한다.
        var (second, secondOpened) = OpenTeams();
        second.AddCommand.Execute(null);
        second.Buttons.Last().Invoke();
        await Within(secondOpened);
        Assert.Equal("팀을 저장했습니다. 5월 근무표를 재생성해야 합니다", _vm.Toast.Text);
        Assert.Equal(3, _vm.TeamCards.Count);
    }

    [UiFact]
    public async Task ADeletedTeamIsNamedByItsStoredName_EvenIfTheRowWasRenamedBeforeDeleting()
    {
        foreach (uint id in new uint[] { 6, 7, 8, 9, 10 })
        {
            Assert.Null(_db.RetireStaff(id, 2026, 1)); // 퇴사한 직원이 속했던 팀은 지워도 기록이 남는다.
        }

        _vm.LoadStaffList();
        var (dialog, opened) = OpenTeams();
        dialog.Rows[1].Name = "바꾼 이름";
        dialog.DeleteCommand.Execute(dialog.Rows[1]);

        Assert.Contains("(2팀)", dialog.KeptText);
        Assert.DoesNotContain("바꾼 이름", dialog.KeptText);
        dialog.Cancel();
        await Within(opened);
    }

    [UiFact]
    public async Task TwoTeamsCanSwapNamesInTheDialog()
    {
        var (dialog, opened) = OpenTeams();
        dialog.Rows[0].Name = "2팀";
        dialog.Rows[1].Name = "1팀";

        dialog.Buttons.Last().Invoke();
        await Within(opened);

        Assert.Equal([(1, "2팀"), (2, "1팀")], _db.GetTeams().Select(t => (t.Id, t.Name)));
        Assert.Equal("2팀", _db.GetAllStaff().Single(s => s.Id == 1).TeamDisplayName);
    }

    [UiFact]
    public async Task ABadNameKeepsTheDialogOpenWithTheReason_AndNothingIsSaved()
    {
        var (dialog, opened) = OpenTeams();
        dialog.Rows[0].Name = "외과";
        dialog.Rows[1].Name = "외과";

        dialog.Buttons.Last().Invoke();

        Assert.True(dialog.HasError);
        Assert.Equal("같은 이름의 팀이 이미 있습니다: 외과", dialog.ErrorText);
        Assert.Same(dialog, Host.Current);
        Assert.Equal(["1팀", "2팀"], _db.GetTeams().Select(t => t.Name));

        dialog.Rows[1].Name = " ";
        dialog.Buttons.Last().Invoke();
        Assert.Equal("팀 이름을 입력해 주세요.", dialog.ErrorText);

        dialog.Rows[1].Name = "내과"; // 고쳐 쓰면 이유가 사라진다.
        Assert.False(dialog.HasError);
        dialog.Buttons.Last().Invoke();
        await Within(opened);
        Assert.Equal(["외과", "내과"], _db.GetTeams().Select(t => t.Name));
    }

    [UiFact]
    public async Task WhenTheStoreRefusesTheTeamSave_TheDialogStaysWithTheReasonAndNothingChanged()
    {
        var (dialog, opened) = OpenTeams();
        Raw("CREATE TRIGGER RefuseTeam BEFORE UPDATE ON TeamEntity BEGIN SELECT RAISE(ABORT, '팀 저장 거부 시험'); END");
        dialog.Rows[0].Name = "내과";
        dialog.AddCommand.Execute(null);

        dialog.Buttons.Last().Invoke();

        Assert.StartsWith("팀을 저장하지 못했습니다. 아무것도 바꾸지 않았습니다.", dialog.ErrorText);
        Assert.Same(dialog, Host.Current);
        Assert.Equal(["1팀", "2팀"], _db.GetTeams().Select(t => t.Name));
        dialog.Cancel();
        await Within(opened);
    }

    [Fact]
    public void TheTeamDialogRowMarksATeamThePreCheckSaysIsShort_EvenAFreshlyAddedOne()
    {
        var dialog = new TeamsDialogViewModel(_db, NurseScheduler.Services.Logging.DiagnosticLog.Off, _db.GetTeams(), _db.GetAllStaff(), Year, Month);

        dialog.AddCommand.Execute(null);

        Assert.Equal("0명 · ⚠ 인력 부족", dialog.Rows[2].CountText);
        Assert.Contains("[3팀 인력 부족]", dialog.Rows[2].ShortDetail);
        Assert.False(dialog.Rows[0].IsShort);
    }

    [Fact]
    public void ANewTeamRowGetsTheFirstFreeNumberedName()
    {
        var dialog = new TeamsDialogViewModel(_db, NurseScheduler.Services.Logging.DiagnosticLog.Off, _db.GetTeams(), _db.GetAllStaff(), Year, Month);
        dialog.Rows[1].Name = "3팀";

        dialog.AddCommand.Execute(null);
        dialog.AddCommand.Execute(null);

        Assert.Equal(["1팀", "3팀", "4팀", "5팀"], dialog.Rows.Select(r => r.Name));
    }

    // ---- 줄 높이 ----

    [Theory]
    [InlineData(800, 5, 64)] // 직원이 적으면 줄이 64까지 커진다.
    [InlineData(640, 14, 43)]
    [InlineData(600, 45, 32)] // 많으면 32에서 멈추고 스크롤한다.
    [InlineData(500, 0, 64)]
    public void RowHeightFillsTheListBetween32And64(double listHeight, int count, double expected) =>
        Assert.Equal(expected, StaffListLayout.RowHeight(listHeight, count));

    [Fact]
    public void TheRowHeightFollowsTheListHeightAndTheNumberOfPeopleThatCouldBeShown_NotTheSearch()
    {
        _vm.FitRows(34 + 10 * 40);
        Assert.Equal(40, _vm.RowHeight);

        _vm.Query = "신규";
        Assert.Equal(2, _vm.Rows.Count);
        Assert.Equal(40, _vm.RowHeight); // 검색으로 줄어도 줄 높이는 그대로다.

        Assert.Null(_db.RetireStaff(1, 2026, 1));
        _vm.LoadStaffList();
        Assert.Equal(44, _vm.RowHeight); // 퇴사한 직원이 숨겨져 9명이 된다.
    }

    // ---- 근속 월수 ----

    [UiFact]
    public async Task TheFormShowsTheStoredTenure_AndSavesWhatWasTyped()
    {
        var person = _db.GetAllStaff().Single(s => s.Id == 3);
        person.TenureMonths = 38;
        Assert.Null(_db.UpdateStaff(person));
        _vm.LoadStaffList();

        await Pick(3);
        Assert.Equal("38", _vm.TenureInput);
        Assert.False(_vm.IsDirty);
        Assert.Equal("38개월", Row(3).TenureText);
        Assert.Equal("24개월", Row(2).TenureText); // 시험용 직원은 모두 24개월이다.
        Assert.Equal("-", new StaffRowViewModel(new StaffMemberEntity { Name = "x" }, false).TenureText);

        _vm.TenureInput = " 007 ";
        Assert.True(_vm.IsDirty);
        _vm.SaveStaffCommand.Execute(null);

        Assert.Equal(7, _db.GetAllStaff().Single(s => s.Id == 3).TenureMonths);
        Assert.False(_vm.IsFormOpen);
        Assert.Equal("7개월", Row(3).TenureText);
    }

    [UiFact]
    public async Task AnEmptyTenureFieldMeansNotEntered()
    {
        await _vm.AddCommand.ExecuteAsync(null);
        _vm.NameInput = "근속 없는 직원";
        Assert.Equal(string.Empty, _vm.TenureInput);
        _vm.SaveStaffCommand.Execute(null);

        Assert.Null(_db.GetAllStaff().Single(s => s.Name == "근속 없는 직원").TenureMonths);

        await Pick(3);
        _vm.TenureInput = "12";
        _vm.SaveStaffCommand.Execute(null);
        await Pick(3);
        _vm.TenureInput = "  ";
        _vm.SaveStaffCommand.Execute(null);
        Assert.Null(_db.GetAllStaff().Single(s => s.Id == 3).TenureMonths);
    }

    [UiTheory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("1201")]
    [InlineData("99999999999")]
    [InlineData("+3")]
    public async Task InvalidTenure_IsCheckedWhenCommitted_NamesTheFieldAndTheText_AndRestoresTheOldValue(string typed)
    {
        var person = _db.GetAllStaff().Single(s => s.Id == 3);
        person.TenureMonths = 38;
        Assert.Null(_db.UpdateStaff(person));
        _vm.LoadStaffList();
        await Pick(3);

        _vm.TenureInput = typed;
        Assert.False(_vm.HasTenureError); // 입력하는 동안에는 검사하지 않는다.

        Assert.False(_vm.CommitTenure());

        Assert.True(_vm.HasTenureError);
        Assert.Contains("근속 월수", _vm.TenureError);
        Assert.Contains($"'{typed}'", _vm.TenureError);
        Assert.Equal("38", _vm.TenureInput);

        _vm.TenureInput = "40"; // 다시 입력하기 시작하면 이유가 사라진다.
        Assert.False(_vm.HasTenureError);
        Assert.True(_vm.CommitTenure());
        Assert.Equal("40", _vm.TenureInput);
    }

    [UiFact]
    public async Task SavingWithAnInvalidTenure_StopsAtTheField_AndStoresNothing()
    {
        await Pick(3);
        _vm.NameInput = "바뀌면 안 됨";
        _vm.TenureInput = "열두 달";
        var focus = new List<StaffFocusTarget>();
        _vm.FocusRequested += (target, _) => focus.Add(target);

        _vm.SaveStaffCommand.Execute(null);

        Assert.True(_vm.IsFormOpen);
        Assert.True(_vm.HasTenureError);
        Assert.Equal([StaffFocusTarget.Tenure], focus);
        Assert.Equal("박간호 (G2)", _db.GetAllStaff().Single(s => s.Id == 3).Name);
        Assert.Equal("바뀌면 안 됨", _vm.NameInput); // 입력은 그대로 남는다.
    }

    [UiFact]
    public async Task SavingRightAfterTheTenureFieldLostFocusWithAnInvalidValue_DoesNotSaveTheRevertedValue()
    {
        var person = _db.GetAllStaff().Single(s => s.Id == 3);
        person.TenureMonths = 38;
        Assert.Null(_db.UpdateStaff(person));
        _vm.LoadStaffList();
        await Pick(3);
        _vm.NameInput = "바뀐 이름";
        _vm.TenureInput = "열두 달";

        // 저장 단추를 누르면 포커스가 먼저 빠져나가 칸이 입력을 읽고(LostFocus), 이어서 저장 명령이 실행된다.
        Assert.False(_vm.CommitTenure());
        Assert.Equal("38", _vm.TenureInput);
        _vm.SaveStaffCommand.Execute(null);

        Assert.True(_vm.IsFormOpen);
        Assert.True(_vm.HasTenureError);
        Assert.Contains("'열두 달'", _vm.TenureError);
        Assert.Equal("박간호 (G2)", _db.GetAllStaff().Single(s => s.Id == 3).Name);
        Assert.Equal(38, _db.GetAllStaff().Single(s => s.Id == 3).TenureMonths);

        // 칸을 고치면 다시 저장할 수 있다.
        _vm.TenureInput = "39";
        _vm.SaveStaffCommand.Execute(null);
        Assert.Equal(39, _db.GetAllStaff().Single(s => s.Id == 3).TenureMonths);
        Assert.Equal("바뀐 이름", _db.GetAllStaff().Single(s => s.Id == 3).Name);
    }

    [UiFact]
    public async Task ASecondCommitOfARejectedTenure_KeepsTheErrorAndSaveStaysBlocked()
    {
        var person = _db.GetAllStaff().Single(s => s.Id == 3);
        person.TenureMonths = 38;
        Assert.Null(_db.UpdateStaff(person));
        _vm.LoadStaffList();
        await Pick(3);
        _vm.NameInput = "바뀐 이름";
        _vm.TenureInput = "열두 달";

        // 포커스가 빠질 때와 저장할 때 CommitTenure가 연달아 불린다. 되돌려 둔 글자(38)를 입력으로 받아 오류를 지우면 안 된다.
        Assert.False(_vm.CommitTenure());
        Assert.False(_vm.CommitTenure());

        Assert.True(_vm.HasTenureError);
        Assert.Contains("'열두 달'", _vm.TenureError);
        Assert.Equal("38", _vm.TenureInput);
        _vm.SaveStaffCommand.Execute(null);
        Assert.True(_vm.IsFormOpen);
        Assert.Equal("박간호 (G2)", _db.GetAllStaff().Single(s => s.Id == 3).Name);
    }

    [UiFact]
    public async Task ChangingOnlyTheTenure_MarksTheFormAsChanged_AndRevertingClearsIt()
    {
        await Pick(3);
        Assert.False(_vm.IsDirty);
        _vm.TenureInput = "5";
        Assert.True(_vm.IsDirty);
        _vm.TenureInput = "24"; // 시험용 직원의 근속 월수
        Assert.False(_vm.IsDirty);
    }
}
