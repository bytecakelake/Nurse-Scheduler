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

    /// <summary>직원이 속할 수 있는 팀(저장된 팀을 만든 순서대로).</summary>
    [ObservableProperty]
    private ObservableCollection<TeamEntity> _availableTeams = [];

    public void LoadStaffList()
    {
        var list = _databaseService.GetAllStaff();
        StaffList = new ObservableCollection<StaffMemberEntity>(list);

        // 선택한 팀이 사라졌으면(다른 화면에서 지움) 첫 팀으로 돌아간다. 같은 번호의 팀은 바뀐 이름으로 다시 고른다.
        var teams = _databaseService.GetTeams();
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
        SelectedTeam = AvailableTeams.FirstOrDefault(t => t.Id == staff.TeamId);
        MaxConsecutiveDaysInput = staff.MaxConsecutiveDays;
        IsEditing = true;
        StatusMessage = $"'{staff.Name}' 정보 수정 모드";
    }

    // 직원을 지우면 그 직원의 희망 휴무와 저장된 모든 달의 근무 기록도 함께 사라지므로, 무엇이 사라지는지 알리고 먼저 묻는다.
    [RelayCommand]
    private async Task DeleteStaffAsync(StaffMemberEntity? staff)
    {
        if (staff == null) return;

        if (!await _prompt.AskAsync(
            "직원을 삭제할까요?",
            $"'{staff.Name}'의 희망 휴무와\n저장된 모든 달의 근무 기록도 함께 삭제됩니다.\n삭제하면 되돌릴 수 없습니다.\n계속할까요?",
            "삭제"))
        {
            return;
        }

        try
        {
            _databaseService.DeleteStaff(staff.Id);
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
        SelectedTeam = AvailableTeams.FirstOrDefault();
        MaxConsecutiveDaysInput = 4;
        IsEditing = false;
    }
}

