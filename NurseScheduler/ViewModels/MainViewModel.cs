using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.Services.Update;

namespace NurseScheduler.ViewModels;

/// <summary>위쪽 메뉴로 여는 화면. 희망 휴무는 메뉴에 없고 근무표 화면의 버튼으로 들어간다.</summary>
public enum AppPage
{
    Roster,
    WantedOff,
    Staff,
    Settings,
}

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly DatabaseService _databaseService;

    /// <summary>창 안의 대화상자 하나. 질문, 근무표 만들기, 내보내기, 불러오기가 이 자리를 나눠 쓴다.</summary>
    public DialogHostViewModel Dialog { get; } = new();

    /// <summary>화면 아래의 알림 하나.</summary>
    public ToastViewModel Toast { get; } = new();

    /// <summary>지우기 전에 묻는 질문. 근무표와 직원 삭제가 하나를 같이 쓴다.</summary>
    public PromptViewModel Prompt { get; }

    public StaffManagementViewModel StaffManagementVm { get; }
    public RosterViewModel RosterVm { get; }
    public WantedOffViewModel WantedOffVm { get; }
    public SettingsViewModel SettingsVm { get; }
    public UpdateViewModel UpdateVm { get; }
    public ShiftColorsViewModel ColorsVm => RosterVm.Colors;
    public SettingsPageViewModel SettingsPageVm { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageIndex))]
    [NotifyPropertyChangedFor(nameof(IsRosterMenu))]
    [NotifyPropertyChangedFor(nameof(IsStaffMenu))]
    [NotifyPropertyChangedFor(nameof(IsSettingsMenu))]
    private AppPage _page;

    public int PageIndex => (int)Page;

    // 위쪽 메뉴의 선택 표시. 희망 휴무는 근무표에서 들어가는 쪽이라 근무표 메뉴가 선택된 채로 있다.
    public bool IsRosterMenu => Page is AppPage.Roster or AppPage.WantedOff;
    public bool IsStaffMenu => Page == AppPage.Staff;
    public bool IsSettingsMenu => Page == AppPage.Settings;

    public MainViewModel()
        : this(exitApp: static () => { })
    {
    }

    /// <param name="exitApp">업데이트 설치를 시작한 뒤 앱을 종료하는 동작.</param>
    public MainViewModel(Action exitApp, DiagnosticLog? log = null)
        : this(exitApp, new DatabaseService(), log)
    {
    }

    /// <param name="log">진단 로그. 없으면 아무것도 남기지 않는다.</param>
    /// <param name="folderOpener">폴더를 여는 방법. 없으면 운영체제의 파일 관리 프로그램.</param>
    /// <param name="generate">근무표를 만드는 동작. 없으면 CP-SAT 엔진(앱이 쓰는 경로). 테스트는 같은 입력을 한 번만 푸는 진짜 솔버(<c>TestRosters.Generate</c>)나 정해 둔 결과를 돌려주는 동작을 넣어 만들기 시간을 줄인다.</param>
    /// <param name="updater">새 버전을 확인하고 설치하는 방법. 없으면 Velopack(앱이 쓰는 경로).</param>
    /// <param name="excelService">근무표 화면의 엑셀 입출력. 없으면 기본 서비스. 테스트가 파일을 읽는 중인 상태를 붙잡아 두려고 바꿔 끼운다.</param>
    internal MainViewModel(Action exitApp, DatabaseService databaseService, DiagnosticLog? log = null, IFolderOpener? folderOpener = null, Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult>? generate = null,
        IAppUpdater? updater = null, RosterExcelService? excelService = null)
    {
        _databaseService = databaseService;
        Prompt = new PromptViewModel(Dialog);
        StaffManagementVm = new StaffManagementViewModel(_databaseService, Prompt, log, Toast);
        SettingsVm = new SettingsViewModel(_databaseService, log);
        RosterVm = generate is null && excelService is null
            ? new RosterViewModel(_databaseService, Dialog, log, SettingsVm, Toast)
            : new RosterViewModel(_databaseService, generate ?? new CpSatSchedulerEngine().GenerateSchedule, excelService, Dialog, log, SettingsVm, Toast);
        UpdateVm = new UpdateViewModel(updater ?? new VelopackAppUpdater(log), exitApp, log, canExit: () => RosterVm.TryCloseWindow());
        RosterVm.NavigationRequested += target =>
        {
            if (target == RosterNavigation.Staff)
            {
                ShowStaff();
            }
            else
            {
                ShowWantedOff();
            }
        };
        StaffManagementVm.ShownMonth = () => (RosterVm.SelectedYear, RosterVm.SelectedMonth);
        StaffManagementVm.RosterRequested += ShowRoster;
        WantedOffVm = new WantedOffViewModel(_databaseService, RosterVm.Colors, SettingsVm, Toast, log);
        WantedOffVm.GenerateRequested += () => _ = GenerateFromWantedOffAsync();
        SettingsPageVm = new SettingsPageViewModel(SettingsVm, RosterVm.Colors, UpdateVm, folderOpener ?? new SystemFolderOpener(), DiagnosticLog.DefaultFolder(), log);
    }

    [RelayCommand]
    private void ShowRoster()
    {
        // 희망 휴무 화면에서 달을 바꿨으면 근무표도 그 달로 옮긴다. 근무표 화면이 작업 중이면 그 달에 머문다.
        if (Page == AppPage.WantedOff)
        {
            RosterVm.TrySelectMonth(WantedOffVm.SelectedYear, WantedOffVm.SelectedMonth);
        }

        Page = AppPage.Roster;

        // 직원이나 희망 휴무가 바뀌었을 수 있으므로 저장된 근무표를 다시 불러와 규칙 검사를 새로 한다.
        RosterVm.LoadStaffAndSetupMonth();
    }

    // 희망 휴무 화면의 생성하기. 근무표 화면과 같은 생성하기 대화상자를 이 화면 위에 띄우고, 새 근무표를 저장하면 근무표 화면으로 간다.
    // 취소하거나 만들지 못하면 희망 휴무 화면에 머문다.
    // 근무표 화면이 작업 중(계산, 파일 고르기·읽기, 대답 기다리기)이면 생성하기를 시작하지 않으므로 달도 옮기지 않는다.
    // 버튼은 끝나기를 기다리지 않으므로 여기서 예외가 나면 아무도 받지 못한다. 시험이 끝까지 기다릴 수 있게 internal이다.
    internal async Task GenerateFromWantedOffAsync()
    {
        if (!RosterVm.TrySelectMonth(WantedOffVm.SelectedYear, WantedOffVm.SelectedMonth))
        {
            return;
        }

        RosterVm.LoadStaffAndSetupMonth();

        bool saved = false;
        void OnSaved() => saved = true;
        RosterVm.Saved += OnSaved;
        try
        {
            await RosterVm.GenerateScheduleCommand.ExecuteAsync(null);
        }
        finally
        {
            RosterVm.Saved -= OnSaved;
        }

        if (Page == AppPage.WantedOff)
        {
            WantedOffVm.RefreshRosterState();
            if (saved)
            {
                ShowRoster();
            }
        }
    }

    [RelayCommand]
    private void ShowWantedOff()
    {
        Page = AppPage.WantedOff;
        WantedOffVm.ShowMonth(RosterVm.SelectedYear, RosterVm.SelectedMonth);
    }

    [RelayCommand]
    private void ShowStaff()
    {
        Page = AppPage.Staff;
        StaffManagementVm.LoadStaffList();
    }

    [RelayCommand]
    private void ShowSettings()
    {
        Page = AppPage.Settings;
        SettingsPageVm.StaffCount = StaffRoster.WorkingIn(RosterVm.StaffList, RosterVm.SelectedYear, RosterVm.SelectedMonth).Count;
        SettingsPageVm.Show();
    }

    public void Dispose()
    {
        _databaseService.Dispose();
        GC.SuppressFinalize(this);
    }
}
