using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Logging;
using NurseScheduler.ViewModels.Errors;

namespace NurseScheduler.ViewModels;

public partial class StaffManagementViewModel : ViewModelBase
{
    private readonly DatabaseService _databaseService;

    private readonly PromptViewModel _prompt;
    private readonly DiagnosticLog _log;

    /// <param name="prompt">삭제하기 전에 묻는 대화상자. 근무표 화면과 같은 것을 쓴다.</param>
    public StaffManagementViewModel(DatabaseService databaseService, PromptViewModel? prompt = null, DiagnosticLog? log = null)
    {
        _databaseService = databaseService;
        _log = log ?? DiagnosticLog.Off;
        _prompt = prompt ?? new PromptViewModel();
        LoadStaffList();
    }

    // 보인 오류는 로그에도 남긴다.
    private void ShowError(AppError error)
    {
        _log.Error(error);
        StatusMessage = ErrorTexts.Describe(error);
    }

    [ObservableProperty]
    private ObservableCollection<StaffMemberEntity> _staffList = [];

    /// <summary>퇴사한 직원도 목록에 보일지. 기본은 재직 중인 직원만 보인다.</summary>
    [ObservableProperty]
    private bool _showRetired;

    partial void OnShowRetiredChanged(bool value) => LoadStaffList();

    // 퇴사 처리에서 고른 마지막 근무 달. 기본은 이번 달이다.
    [ObservableProperty]
    private int _retireYearInput = DateTime.Today.Year;

    [ObservableProperty]
    private int _retireMonthInput = DateTime.Today.Month;

    public int[] AvailableYears { get; } = [2024, 2025, 2026, 2027, 2028, 2029, 2030];
    public int[] AvailableMonths { get; } = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

    [ObservableProperty]
    private StaffMemberEntity? _selectedStaff;

    [ObservableProperty]
    private string _nameInput = string.Empty;

    [ObservableProperty]
    private NurseRole _selectedRole = NurseRole.General;

    [ObservableProperty]
    private TeamEntity? _selectedTeam;

    [ObservableProperty]
    private int _maxConsecutiveDaysInput = 4;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public NurseRole[] AvailableRoles { get; } = [NurseRole.Leader, NurseRole.General, NurseRole.Newbie];

    /// <summary>직원이 속할 수 있는 팀(지우지 않은 팀을 만든 순서대로). 지운 팀에 속한 퇴사한 직원을 고칠 때만 그 팀이 함께 나온다.</summary>
    [ObservableProperty]
    private ObservableCollection<TeamEntity> _availableTeams = [];

    public void LoadStaffList()
    {
        var list = _databaseService.GetAllStaff().Where(s => ShowRetired || !s.IsRetired).ToList();
        StaffList = new ObservableCollection<StaffMemberEntity>(list);

        LoadTeams();
    }

    // 선택한 팀이 사라졌으면(다른 화면에서 지움) 첫 팀으로 돌아간다. 같은 번호의 팀은 바뀐 이름으로 다시 고른다.
    // 퇴사한 직원이 속한 팀이 지운 팀이면 그 직원을 고치는 동안에는 그대로 둘 수 있게 함께 보인다.
    private void LoadTeams()
    {
        int? keptTeamId = IsEditing && SelectedStaff is { IsRetired: true } ? SelectedStaff.TeamId : null;
        var teams = _databaseService.GetTeams().Where(t => !t.IsDeleted || t.Id == keptTeamId).ToList();
        AvailableTeams = new ObservableCollection<TeamEntity>(teams);
        SelectedTeam = teams.FirstOrDefault(t => t.Id == SelectedTeam?.Id) ?? teams.FirstOrDefault();
    }

    [RelayCommand]
    private void SaveStaff()
    {
        if (string.IsNullOrWhiteSpace(NameInput))
        {
            ShowError(StaffErrors.NameMissing());
            return;
        }

        if (MaxConsecutiveDaysInput < 1 || MaxConsecutiveDaysInput > StaffMemberEntity.ConsecutiveDaysLimit)
        {
            ShowError(StaffErrors.MaxConsecutiveDaysOutOfRange(MaxConsecutiveDaysInput, StaffMemberEntity.ConsecutiveDaysLimit));
            return;
        }

        if (IsEditing && SelectedStaff != null)
        {
            SelectedStaff.Name = NameInput.Trim();
            SelectedStaff.Role = SelectedRole;
            SelectedStaff.TeamId = SelectedTeam?.Id ?? 0;
            SelectedStaff.MaxConsecutiveDays = MaxConsecutiveDaysInput;

            if (_databaseService.UpdateStaff(SelectedStaff) is { } updateError)
            {
                ShowError(updateError);
                LoadStaffList();
                return;
            }

            StatusMessage = $"'{SelectedStaff.Name}' 정보가 수정되었습니다.";
        }
        else
        {
            var newStaff = new StaffMemberEntity
            {
                Name = NameInput.Trim(),
                Role = SelectedRole,
                TeamId = SelectedTeam?.Id ?? 0,
                MaxConsecutiveDays = MaxConsecutiveDaysInput
            };

            if (_databaseService.AddStaff(newStaff) is { } addError)
            {
                ShowError(addError);
                LoadStaffList();
                return;
            }

            StatusMessage = $"새 간호사 '{newStaff.Name}'이(가) 등록되었습니다.";
        }

        ResetForm();
        LoadStaffList();
    }

    [RelayCommand]
    private void StartEdit(StaffMemberEntity? staff)
    {
        if (staff == null) return;

        SelectedStaff = staff;
        NameInput = staff.Name;
        SelectedRole = staff.Role;
        MaxConsecutiveDaysInput = staff.MaxConsecutiveDays;
        IsEditing = true;
        LoadTeams();
        SelectedTeam = AvailableTeams.FirstOrDefault(t => t.Id == staff.TeamId);
        StatusMessage = $"'{staff.Name}' 정보 수정 모드";
    }

    /// <summary>
    /// 직원을 퇴사 처리한다. 고른 달까지 근무표에 들어가고 그다음 달부터 빠진다. 지난 근무표와 희망 휴무는 그대로다.
    /// 이미 퇴사 처리한 직원이면 마지막 근무 달을 바꾼다. 처리하면 true.
    /// </summary>
    public bool RetireStaff(StaffMemberEntity staff, int lastWorkYear, int lastWorkMonth)
    {
        if (_databaseService.RetireStaff(staff.Id, lastWorkYear, lastWorkMonth) is { } error)
        {
            ShowError(error);
            LoadStaffList();
            return false;
        }

        int last = StaffRoster.MonthKey(lastWorkYear, lastWorkMonth);
        int stillShown = _databaseService.GetSavedMonthsOf(staff.Id).Count(month => month > last);
        StatusMessage = $"'{staff.Name}'을(를) 퇴사 처리했습니다. {lastWorkYear}년 {lastWorkMonth}월까지 근무표에 들어가고 그다음 달부터 빠집니다." +
            (stillShown > 0 ? $" 그 뒤 {stillShown}개 달의 저장된 근무표에는 이 직원이 남아 있어, 그 근무표를 열면 확인할 내용으로 알려 줍니다." : string.Empty);
        LoadStaffList();
        return true;
    }

    /// <summary>퇴사 처리를 되돌려 다시 재직 중으로 둔다. 되돌리면 true.</summary>
    public bool ReinstateStaff(StaffMemberEntity staff)
    {
        if (_databaseService.ReinstateStaff(staff.Id) is { } error)
        {
            ShowError(error);
            LoadStaffList();
            return false;
        }

        StatusMessage = $"'{staff.Name}'을(를) 다시 재직 중으로 되돌렸습니다.";
        LoadStaffList();
        return true;
    }

    [RelayCommand]
    private void RetireStaffFromList(StaffMemberEntity? staff)
    {
        if (staff != null)
        {
            RetireStaff(staff, RetireYearInput, RetireMonthInput);
        }
    }

    [RelayCommand]
    private void ReinstateStaffFromList(StaffMemberEntity? staff)
    {
        if (staff != null)
        {
            ReinstateStaff(staff);
        }
    }

    // 직원을 지우면 그 직원의 희망 휴무와 저장된 모든 달의 근무 기록도 함께 사라지므로, 무엇이 사라지는지 알리고 먼저 묻는다.
    // 재직 중인 직원은 묻지 않고 알린다. 퇴사 처리한 직원만 지울 수 있다.
    [RelayCommand]
    private async Task DeleteStaffAsync(StaffMemberEntity? staff)
    {
        if (staff == null) return;

        if (!staff.IsRetired)
        {
            ShowError(StaffErrors.DeleteActive(staff.Id, staff.Name));
            return;
        }

        int savedMonths = _databaseService.GetSavedMonthsOf(staff.Id).Count;
        string records = savedMonths > 0 ? $"저장된 {savedMonths}개 달의 근무 기록" : "저장된 근무 기록";
        if (!await _prompt.AskAsync(
            "직원을 삭제할까요?",
            $"'{staff.Name}'의 희망 휴무와\n{records}도 함께 삭제됩니다.\n삭제하면 되돌릴 수 없습니다.\n계속할까요?",
            "삭제"))
        {
            return;
        }

        try
        {
            if (_databaseService.DeleteStaff(staff.Id) is { } error)
            {
                ShowError(error);
                LoadStaffList();
                return;
            }
        }
        catch (Exception e)
        {
            ShowError(StorageErrors.DeleteStaffFailed(staff.Id, staff.Name, e));
            return;
        }

        StatusMessage = $"'{staff.Name}'이(가) 삭제되었습니다.";

        if (SelectedStaff?.Id == staff.Id)
        {
            ResetForm();
        }

        LoadStaffList();
    }

    [RelayCommand]
    private void ResetForm()
    {
        SelectedStaff = null;
        NameInput = string.Empty;
        SelectedRole = NurseRole.General;
        MaxConsecutiveDaysInput = 4;
        IsEditing = false;
        LoadTeams();
        SelectedTeam = AvailableTeams.FirstOrDefault();
    }
}

