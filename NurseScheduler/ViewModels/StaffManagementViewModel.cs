using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;

namespace NurseScheduler.ViewModels;

public partial class StaffManagementViewModel : ViewModelBase
{
    private readonly DatabaseService _databaseService;

    public StaffManagementViewModel(DatabaseService databaseService)
    {
        _databaseService = databaseService;
        LoadStaffList();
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
    private NurseTeam _selectedTeam = NurseTeam.Team1;

    [ObservableProperty]
    private int _maxConsecutiveDaysInput = 4;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public NurseRole[] AvailableRoles { get; } = [NurseRole.Leader, NurseRole.General, NurseRole.Newbie];
    public NurseTeam[] AvailableTeams { get; } = [NurseTeam.Team1, NurseTeam.Team2];

    public void LoadStaffList()
    {
        var list = _databaseService.GetAllStaff();
        StaffList = new ObservableCollection<StaffMemberEntity>(list);
    }

    [RelayCommand]
    private void SaveStaff()
    {
        if (string.IsNullOrWhiteSpace(NameInput))
        {
            StatusMessage = "간호사 이름을 입력해 주세요.";
            return;
        }

        if (MaxConsecutiveDaysInput < 1 || MaxConsecutiveDaysInput > StaffMemberEntity.ConsecutiveDaysLimit)
        {
            StatusMessage = $"최대 연속 근무일은 1~{StaffMemberEntity.ConsecutiveDaysLimit}일 사이여야 합니다.";
            return;
        }

        if (IsEditing && SelectedStaff != null)
        {
            SelectedStaff.Name = NameInput.Trim();
            SelectedStaff.Role = SelectedRole;
            SelectedStaff.Team = SelectedTeam;
            SelectedStaff.MaxConsecutiveDays = MaxConsecutiveDaysInput;

            _databaseService.UpdateStaff(SelectedStaff);
            StatusMessage = $"'{SelectedStaff.Name}' 정보가 수정되었습니다.";
        }
        else
        {
            var newStaff = new StaffMemberEntity
            {
                Name = NameInput.Trim(),
                Role = SelectedRole,
                Team = SelectedTeam,
                MaxConsecutiveDays = MaxConsecutiveDaysInput
            };

            _databaseService.AddStaff(newStaff);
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
        SelectedTeam = staff.Team;
        MaxConsecutiveDaysInput = staff.MaxConsecutiveDays;
        IsEditing = true;
        StatusMessage = $"'{staff.Name}' 정보 수정 모드";
    }

    [RelayCommand]
    private void DeleteStaff(StaffMemberEntity? staff)
    {
        if (staff == null) return;

        _databaseService.DeleteStaff(staff.Id);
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
        SelectedTeam = NurseTeam.Team1;
        MaxConsecutiveDaysInput = 4;
        IsEditing = false;
    }
}

