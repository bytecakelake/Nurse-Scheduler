using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;
using SQLite.Framework.Exceptions;

namespace NurseScheduler.ViewModels;

// 근무표 만들기: 생성하기 대화상자(확인과 고르기) → 계산하는 중 → 결과(저장, 만들 수 없음, 저장 실패). 모든 단계가 같은 대화상자 자리를 쓴다.
public partial class RosterViewModel
{
    /// <summary>만든 근무표를 저장했다. 희망 휴무 화면에서 시작한 만들기가 끝나면 근무표 화면으로 가는 데 쓴다.</summary>
    public event Action? Saved;

    private CancellationTokenSource? _generationCts;
    private RunningChoice _runningChoice;
    private SaveFailedDialogViewModel? _keptDialog;

    /// <summary>
    /// 생성하기 버튼. 어떤 경우에도 생성하기 대화상자를 먼저 띄우고, 거기서 시작을 눌러야 솔버가 돈다.
    /// 흐름이 끝날 때(저장했거나 취소했거나 실패를 알렸을 때)까지 기다린다.
    /// </summary>
    [RelayCommand]
    private async Task GenerateScheduleAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsInFlow = true;
        try
        {
            await RunGenerationFlowAsync();
        }
        finally
        {
            IsInFlow = false;
            ReloadDeferred();
        }
    }

    private async Task RunGenerationFlowAsync()
    {
        // 물을 때의 달과 직원을 적어 두고, 시작을 누른 뒤 바뀌었으면 만들지 않고 알린다. 직원은 그 달에 일하는 사람만이다.
        int year = SelectedYear;
        int month = SelectedMonth;
        DatabaseService.RosterRevision expected;
        try
        {
            expected = _databaseService.GetRosterRevision(year, month);
        }
        catch (SQLiteException e)
        {
            ShowError(StorageErrors.ReadRosterFailed(year, month, StorageErrors.ReadFailedWhile.StartingGeneration, e));
            return;
        }

        // 먼저 내보내기도 지금 저장된 근무표를 써야 한다. 저장했지만 보이지 못했거나 읽지 못한 달은 저장소가 지금 어떤지(지워졌을 수도 있다)
        // 다시 읽어 평소대로 화면을 채우거나 비워야 그 상태가 끝난다. 대화상자를 바꿀 근무표가 있는지는 화면이 아니라 저장소(expected)로 정한다.
        bool reloadRoster = expected.Count != 0 || IsSavedNotShown || IsUnread;
        while (true)
        {
            // 대화상자는 지금 저장된 직원과 팀으로 연다. 화면에 불러 둔 목록은 읽지 못해 비었거나 오래되었을 수 있다. 읽지 못하면 열지 않는다.
            if (RefreshStaffAndTeams(reloadRoster) is { } unread)
            {
                ShowError(StorageErrors.ReadRosterFailed(year, month, StorageErrors.ReadFailedWhile.StartingGeneration, unread));
                return;
            }

            reloadRoster = false;
            var staff = WorkingStaff(year, month);
            var teams = MonthTeams(year, month);
            GenerateDialogViewModel setup;
            try
            {
                setup = BuildSetupDialog(year, month, staff, expected.Count != 0);
            }
            catch (SQLiteException e)
            {
                ShowError(StorageErrors.ReadRosterFailed(year, month, StorageErrors.ReadFailedWhile.StartingGeneration, e));
                return;
            }

            Dialog.Show(setup);
            var choice = await setup.Result;
            switch (choice)
            {
                case GenerateChoice.Cancel:
                    Dialog.Close(setup);
                    return;
                case GenerateChoice.GoStaff:
                    Dialog.Close(setup);
                    NavigationRequested?.Invoke(RosterNavigation.Staff);
                    return;
                case GenerateChoice.GoWantedOff:
                    Dialog.Close(setup);
                    NavigationRequested?.Invoke(RosterNavigation.WantedOff);
                    return;
                case GenerateChoice.ExportFirst:
                    Dialog.Close(setup);
                    if (await ExportFlowAsync() == ExportOutcome.Failed)
                    {
                        await AcknowledgeNoticeAsync(); // 오류를 확인하기 전에 생성하기 대화상자가 덮지 않는다.
                    }

                    continue; // 취소하거나 거절해도 만들지 않고 이 대화상자로 돌아온다.
                case GenerateChoice.ImportPrevious:
                    Dialog.Close(setup);
                    await ImportPreviousFlowAsync(year, month);
                    await AcknowledgeNoticeAsync();
                    continue;
            }

            try
            {
                if (!IsUnchanged(year, month, staff, teams))
                {
                    Dialog.Close(setup);
                    ShowError(GenerationErrors.InputChangedWhileAsking(teamsChanged: !IsSameTeams(teams, SavedMonthTeams(year, month))));
                    return;
                }

                if (expected != _databaseService.GetRosterRevision(year, month))
                {
                    Dialog.Close(setup);
                    LoadSavedSchedule();
                    ShowError(StorageErrors.RosterChanged(year, month));
                    return;
                }
            }
            catch (SQLiteException e)
            {
                Dialog.Close(setup);
                ShowError(StorageErrors.ReadRosterFailed(year, month, StorageErrors.ReadFailedWhile.StartingGeneration, e));
                return;
            }

            OneTimeFairness = setup.Fairness;
            if (!await RunSolverFlowAsync(year, month, staff, expected, setup.Relax))
            {
                return;
            }
        }
    }

    // 직원과 팀을 저장소에서 새로 읽는다. 화면의 목록과 다르거나 reloadRoster면 화면의 근무표도 다시 채운다.
    // 읽지 못하면 원인을 돌려준다(근무표를 다시 채우다 읽지 못했으면 화면은 '읽지 못함'이다). 읽었으면 null이다.
    private SQLiteException? RefreshStaffAndTeams(bool reloadRoster)
    {
        List<StaffMemberEntity> staff;
        List<TeamEntity> teams;
        try
        {
            staff = _databaseService.GetAllStaff();
            teams = _databaseService.GetTeams();
        }
        catch (SQLiteException e)
        {
            return e;
        }

        if (!IsSameStaff(StaffList, staff) || !IsSameTeamNames(Teams, teams))
        {
            StaffList = new ObservableCollection<StaffMemberEntity>(staff);
            Teams = teams;
            reloadRoster = true;
        }

        return reloadRoster ? TryLoadSavedSchedule() : null;
    }

    // 확인할 내용은 사전 점검이 정한다. 직원 수가 모자라거나 팀에 사람이 없는 것은 막는 항목, 전월 근무표가 없는 것은 알리기만 하는 항목이다.
    // 저장소는 여기서 한 번만 읽는다. 고를 때마다 다시 하는 사전 점검이 저장소를 읽으면, 읽지 못할 때 대화상자 안에서 던지게 된다.
    private GenerateDialogViewModel BuildSetupDialog(int year, int month, List<StaffMemberEntity> staff, bool replaces)
    {
        var previous = new DateTime(year, month, 1).AddMonths(-1);
        bool hasPrevious = _databaseService.HasSavedSchedule(previous.Year, previous.Month);
        var inputs = ReadRequestInputs(year, month, staff);

        int minimumStaff = MinimumStaff(year, month);

        // 사전 점검은 추가 밤 근무자 선택에 따라 달라지므로 선택이 바뀔 때마다 다시 한다.
        IReadOnlyList<GenerationCheck> Evaluate(IReadOnlySet<uint> nightDelegates, bool relax)
        {
            var found = new List<GenerationCheck>();
            if (staff.Count < minimumStaff)
            {
                found.Add(new GenerationCheck(GenerationCheckKind.Blocking, "직원이 모자랍니다", ErrorTexts.Describe(GenerationErrors.TooFewStaff(staff.Count, minimumStaff)), GenerateChoice.GoStaff, "직원으로")
                {
                    Advice = [PreValidateAdvisor.TooFewStaff(staff.Count, minimumStaff).Text],
                });
            }

            var probe = BuildRequest(year, month, staff, inputs, nightDelegates.ToHashSet(), Settings.Current.ToGenerationOptions(relaxThisTime: relax), RandomSeed);
            found.AddRange(InfeasibilityDiagnostics.PreValidateDetailed(probe).Issues.Select(PreCheckIssue.Describe));
            if (RelaxationTexts.Preview(probe) is { Length: > 0 } relaxing)
            {
                found.Add(new GenerationCheck(GenerationCheckKind.Warning, "휴무 기준 완화", relaxing, null, null));
            }

            // 휴무가 모자란 달은 위의 한 줄이 연속 근무일 늘리기까지 순서로 알리므로, 그렇지 않은 달에만 안내 한 줄을 보인다(경고가 아니다).
            if (!found.Any(check => check.Title == "휴무 기준 완화") && RelaxationTexts.RunPreview(probe) is { Length: > 0 } relaxingRuns)
            {
                found.Add(new GenerationCheck(GenerationCheckKind.Info, "연속 근무 한도 완화", relaxingRuns, null, null));
            }

            if (!hasPrevious)
            {
                found.Add(new GenerationCheck(GenerationCheckKind.Warning, "전월 근무표 없음", $"{previous.Month}월 말 근무를 이어받지 못합니다", GenerateChoice.ImportPrevious, "파일에서 불러오기"));
            }

            return found;
        }


        int wantedCount = inputs.Wanted.Count(w => w.Year == year && w.Month == month);
        var ok = new List<string>();
        if (staff.Count >= minimumStaff)
        {
            ok.Add($"직원 {staff.Count}명");
        }

        ok.Add($"희망 휴무 {wantedCount}건");
        if (hasPrevious)
        {
            ok.Add("전월 근무표");
        }

        var groups = new List<NightGroup>();
        // 필요한 추가 밤 근무자 수는 허락할 수 있는 완화 가운데 가장 느슨한 경우의 휴무 범위로 센다(최소 필요 인원). 모자라는지는 사전 점검이 정확히 가린다.
        int minOff = RelaxationPlanner.OffDayBounds(BuildRequest(year, month, staff, inputs, [], Settings.Current.ToGenerationOptions(relaxThisTime: true), RandomSeed)).Min;
        int days = DateTime.DaysInMonth(year, month);
        foreach (var team in MonthTeams(year, month))
        {
            var members = staff.Where(s => s.TeamId == team.Id).ToList();
            // 팀에 리더가 아닌 직원이 필요한 수보다 적으면 팀 점검이 알리므로, 있는 사람보다 많이 고르라고 하지 않는다.
            int needed = Math.Min(
                RosterMath.AdditionalNightStaffNeeded(days, members.Count(s => s.Role == NurseRole.Leader), minOff),
                members.Count(s => s.Role != NurseRole.Leader));
            groups.Add(new NightGroup(
                team.Name,
                needed,
                members.Where(s => s.Role != NurseRole.Leader).Select(s => new NightPick(s.Id, s.Name, IsNightChosen(s.Id)))));
        }

        return new GenerateDialogViewModel(month, replaces, Evaluate, string.Join(" · ", ok), groups, Settings.DefaultFairness, SetNightChoice, Settings.RelaxationMode);
    }

    // 근무표를 만들 수 있는 최소 직원 수: 팀마다 낮·저녁·밤에 1명씩.
    private int MinimumStaff(int year, int month) => 3 * MonthTeams(year, month).Count;

    /// <summary>요청에 담는 저장소의 입력(팀, 이번 달과 다음 달의 희망 휴무, 이월).</summary>
    private sealed record RequestInputs(List<TeamEntity> Teams, List<WantedOffEntity> Wanted, Dictionary<uint, PreviousMonthCarryover> Carryover);

    private RequestInputs ReadRequestInputs(int year, int month, List<StaffMemberEntity> staff) => new(
        _databaseService.GetTeams(), // 묻는 동안 이름만 바뀌었을 수 있다. 만들지 못한 이유에 지금 이름이 나와야 한다.
        GetWantedOffsWithNextMonth(year, month),
        _databaseService.GetCarryover(year, month, staff));

    private ScheduleRequest BuildRequest(int year, int month, List<StaffMemberEntity> staff, HashSet<uint> nightDelegates, GenerationOptions options, int seed) =>
        BuildRequest(year, month, staff, ReadRequestInputs(year, month, staff), nightDelegates, options, seed);

    private static ScheduleRequest BuildRequest(int year, int month, List<StaffMemberEntity> staff, RequestInputs inputs, HashSet<uint> nightDelegates, GenerationOptions options, int seed) => new()
    {
        Year = year,
        Month = month,
        StaffMembers = staff,
        Teams = inputs.Teams,
        WantedRequests = inputs.Wanted,
        LeaderNightDelegates = nightDelegates,
        Carryover = inputs.Carryover,
        RandomSeed = seed,
        Options = options,
    };

    // 다음 달 첫 며칠을 이어 갈 수 있는지 볼 때 이미 입력된 다음 달 희망 휴무도 쓴다.
    private List<WantedOffEntity> GetWantedOffsWithNextMonth(int year, int month)
    {
        var following = new DateTime(year, month, 1).AddMonths(1);
        return [.. _databaseService.GetWantedOffs(year, month), .. _databaseService.GetWantedOffs(following.Year, following.Month)];
    }

    // 계산하고 결과를 처리한다. 생성하기 대화상자를 다시 열어야 하면 true(추가 밤 근무자를 고치러 돌아옴).
    // relaxThisTime은 대화상자에서 이번 만들기에만 켠 휴무 기준 완화다. 대화상자를 열 때마다 꺼진 채로 시작하므로 다음 만들기에 남지 않는다.
    // 결과를 확인하거나 보이려고 저장소를 읽다 실패하면(SQLiteException) 결과를 저장하지 않고, 계산하는 중 대화상자를 닫고,
    // 화면을 저장된 근무표로 되돌린 뒤 알린다. 저장한 뒤의 읽기 실패는 저장한 쪽(SaveKeptAsync)이 '저장됨 · 표시 못 함'으로 알린다.
    private async Task<bool> RunSolverFlowAsync(int year, int month, List<StaffMemberEntity> staff, DatabaseService.RosterRevision expected, bool relaxThisTime)
    {
        _lastFailure = null;
        HasError = false;
        _runningChoice = RunningChoice.None;
        var running = new RunningDialogViewModel(ChooseWhileRunning);
        Dialog.Show(running);
        try
        {
            return await SolveAndKeepAsync(year, month, staff, expected, relaxThisTime, running);
        }
        catch (SQLiteException e)
        {
            Dialog.Close(running);
            TryLoadSavedSchedule(); // 저장하지 않은 결과가 저장본처럼 남지 않게 한다. 이것도 읽지 못하면 화면은 '읽지 못함'이다.
            ShowError(StorageErrors.ReadRosterFailed(year, month, StorageErrors.ReadFailedWhile.CheckingResult, e));
            return false;
        }
    }

    private async Task<bool> SolveAndKeepAsync(int year, int month, List<StaffMemberEntity> staff, DatabaseService.RosterRevision expected, bool relaxThisTime, RunningDialogViewModel running)
    {
        RandomSeed = CreateSeed();

        // 이번 만들기의 설정은 지금 값이다. 계산하는 동안 바뀐 설정은 다음 만들기에 쓴다.
        var options = Settings.Current.ToGenerationOptions(OneTimeFairness, relaxThisTime);
        OneTimeFairness = null;
        ScheduleRequest request;
        try
        {
            request = BuildRequest(year, month, staff, SelectedNightDelegateIds(year, month), options, RandomSeed);
        }
        catch (SQLiteException e)
        {
            Dialog.Close(running);
            ShowError(StorageErrors.ReadRosterFailed(year, month, StorageErrors.ReadFailedWhile.StartingGeneration, e));
            return false;
        }

        IsGenerating = true;

        using var cts = new CancellationTokenSource();
        _generationCts = cts;
        var progress = new Progress<ScheduleProgress>(p =>
        {
            // 완료 뒤 늦게 도착한 중간 결과는 버린다. 중간 결과는 대화상자에 차이만 알리고 화면의 근무표에는 보이지 않는다.
            if (!ReferenceEquals(_generationCts, cts) || cts.IsCancellationRequested || p.Assignments.Count == 0)
            {
                return;
            }

            running.Found(RosterIssueFinder.MaxSpread(year, month, request.WorkingStaff, request.MonthTeams, p.Assignments, request.LeaderNightDelegates));
        });
        IProgress<ScheduleProgress> reporter = progress;

        var duration = Stopwatch.StartNew();
        using var ticking = new CancellationTokenSource();
        _ = TickAsync(running, duration, ticking.Token);

        ScheduleResult result;
        try
        {
            result = await Task.Run(() => _generate(request, reporter.Report, cts.Token));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // 사용자가 취소해 솔버가 취소 예외로 끝났다. 프로그램 오류가 아니므로 취소와 똑같이 아무것도 바꾸지 않는다.
            Dialog.Close(running);
            LoadSavedSchedule();
            Announce("생성을 취소했습니다. 바뀐 것은 없습니다");
            return false;
        }
        catch (Exception e)
        {
            // 솔버를 부르다 던진 예외(예: 네이티브 라이브러리를 읽지 못함)는 앱을 멈추거나 진행 대화상자를 남기지 않는다. 저장된 근무표는 그대로다.
            Dialog.Close(running);
            LoadSavedSchedule();
            ShowError(GenerationErrors.SolverFailed(year, month, savedRosterKept: RosterRows.Count > 0, e));
            return false;
        }
        finally
        {
            ticking.Cancel();
            _generationCts = null;
            IsGenerating = false;
        }

        running.Lock();
        _log.Write(request, result, duration.Elapsed);

        // 취소는 아무것도 바꾸지 않는다. 저장된 근무표가 그대로 보인다.
        if (_runningChoice == RunningChoice.Discard)
        {
            Dialog.Close(running);
            LoadSavedSchedule();
            Announce("생성을 취소했습니다. 바뀐 것은 없습니다");
            return false;
        }

        // 계산하는 동안 입력이 바뀌었으면 결과는 지금 입력으로는 규칙을 어길 수 있으므로 쓰지 않는다. 저장된 근무표는 그대로다.
        if (ChangedInputSince(request, result.IsFeasible) is var changed && changed != 0)
        {
            Dialog.Close(running);
            DiscardAfterChange(request, changed);
            return false;
        }

        if (!IsShowingCurrentTeams())
        {
            LoadStaffAndSetupMonth(); // 계산하는 동안 팀 이름이 바뀌었다. 결과를 보이기 전에 화면의 팀 이름을 새로 불러온다.
        }

        if (!result.IsFeasible)
        {
            // 실패해도 저장된 근무표는 그대로이므로 다시 불러와 화면과 저장 상태를 맞춘다.
            LoadSavedSchedule();
            string reason = result.Error is { } error ? ErrorTexts.Describe(error) : result.ErrorMessage ?? "근무표를 만들지 못했습니다.";
            if (result.Error is { } shown)
            {
                _log.Error(shown);
            }

            _lastFailure = (year, month, reason, [.. result.DiagnosticBottlenecks]);
            RefreshPanel();
            var failed = new GenerationFailedDialogViewModel(month, reason, result.DiagnosticBottlenecks, RosterRows.Count > 0,
                RelaxationTexts.RunLimitHint(result.DiagnosticBottlenecks, request.Options.Relaxation.Allowed, command: false));
            Dialog.Show(failed);
            var again = await failed.Result;
            Dialog.Close(failed);
            switch (again)
            {
                case FailureChoice.GoStaff:
                    NavigationRequested?.Invoke(RosterNavigation.Staff);
                    return false;
                case FailureChoice.GoWantedOff:
                    NavigationRequested?.Invoke(RosterNavigation.WantedOff);
                    return false;
                case FailureChoice.GoNightStaff:
                    return true;
                default:
                    return false;
            }
        }

        var relaxation = result.Relaxation ?? RosterRelaxation.None;
        DisplaySchedule(result.Assignments, year, month, request.LeaderNightDelegates, relaxation: relaxation);

        // 화면의 근무표가 하드 제약 위반을 하나라도 가지면 저장하지 않는다. 저장된 근무표가 있으면 그대로 둔다.
        var hardViolations = ValidationWarnings.Where(warning => warning.IsHardViolation).ToList();
        if (hardViolations.Count > 0)
        {
            LoadSavedSchedule();
            Dialog.Close(running);
            ShowError(GenerationErrors.ResultBreaksRules(hardViolations, year, month, savedRosterKept: RosterRows.Count > 0));
            return false;
        }

        var info = new SavedRosterInfoEntity
        {
            MadeOn = DateTime.Today.ToString("yyyy-MM-dd"),
            Origin = RosterOrigin.Generated,
            StopReason = result.StoppedByUser ? ScheduleStopReason.StoppedByUser : result.StopReason,
            Fingerprint = RosterFingerprint.Compute(year, month, request.StaffMembers, request.MonthTeams),
            Relaxations = relaxation.Encode(),
        };
        var kept = new KeptResult(request, CurrentAssignments(), info, expected, relaxation);
        string message = $"{month}월 근무표를 만들어 저장했습니다{RelaxationNote(request, relaxation)}{NextMonthNote(result)}";
        if (await SaveKeptAsync(kept, running, message))
        {
            IsStatePanelOpen = false;
        }

        return false;
    }

    // 만들기를 시작한 뒤의 입력이 바뀌었는지. 팀 이름만 바뀐 것은 결과를 쓰지만, 만들지 못한 이유에는 그때의 팀 이름이 들어 있어 쓰지 않는다.
    private GenerationErrors.ChangedInput ChangedInputSince(ScheduleRequest request, bool feasible)
    {
        GenerationErrors.ChangedInput changed = 0;
        if (!IsSameStaff(request.StaffMembers, _databaseService.GetStaffWorkingIn(request.Year, request.Month)))
        {
            changed |= GenerationErrors.ChangedInput.Staff;
        }

        var currentTeams = SavedMonthTeams(request.Year, request.Month);
        bool sameTeams = IsSameTeams(request.MonthTeams, currentTeams);
        bool sameTeamNames = request.MonthTeams.Select(t => t.Name).SequenceEqual(currentTeams.Select(t => t.Name));
        if (!sameTeams || (!feasible && !sameTeamNames))
        {
            changed |= GenerationErrors.ChangedInput.Teams;
        }

        if (!IsSameWantedOffs(request.WantedRequests.Where(w => w.Year == request.Year && w.Month == request.Month), _databaseService.GetWantedOffs(request.Year, request.Month)))
        {
            changed |= GenerationErrors.ChangedInput.WantedOffs;
        }

        // 다음 달 첫 며칠(미리 보는 날)의 희망 휴무도 엔진이 쓰는 것과 같은 기준으로 견준다. 근무표를 찾지 못했다면 결과가 남지 않으므로 이 검사는 이유를 가리기만 한다. 그날 이후와 다음 달에 일하지 않는 직원의 것은 쓰이지 않으므로 보지 않는다.
        var following = new DateTime(request.Year, request.Month, 1).AddMonths(1);
        if (feasible && !IsSameWantedOffs(LookaheadWantedOffs(request.WantedRequests, request.StaffMembers, following), LookaheadWantedOffs(_databaseService.GetWantedOffs(following.Year, following.Month), request.StaffMembers, following)))
        {
            changed |= GenerationErrors.ChangedInput.NextMonthWantedOffs;
        }

        if (!request.LeaderNightDelegates.SetEquals(SelectedNightDelegateIds(request.Year, request.Month)))
        {
            changed |= GenerationErrors.ChangedInput.NightDelegates;
        }

        return changed;
    }

    private static IEnumerable<WantedOffEntity> LookaheadWantedOffs(IEnumerable<WantedOffEntity> wanted, IEnumerable<StaffMemberEntity> staff, DateTime following)
    {
        var working = staff.Where(s => StaffRoster.WorksIn(s, following.Year, following.Month)).Select(s => s.Id).ToHashSet();
        return wanted.Where(w => w.Year == following.Year && w.Month == following.Month && w.Day >= 1 && w.Day <= CpSatSolverSettings.LookaheadDays && working.Contains(w.StaffMemberId));
    }

    private void DiscardAfterChange(ScheduleRequest request, GenerationErrors.ChangedInput changed)
    {
        bool sameStaff = !changed.HasFlag(GenerationErrors.ChangedInput.Staff);
        bool sameTeams = !changed.HasFlag(GenerationErrors.ChangedInput.Teams);
        if (sameStaff && sameTeams && IsShowingCurrentTeams())
        {
            LoadSavedSchedule();
        }
        else
        {
            LoadStaffAndSetupMonth();
            if (_reloadPending)
            {
                // 다른 대화상자가 떠 있어 미뤄졌다. 저장하지 않은 결과가 저장본처럼 남지 않게 근무표는 바로 되돌린다.
                LoadSavedSchedule();
            }
        }

        ShowError(GenerationErrors.InputChangedWhileCalculating(changed, savedRosterKept: RosterRows.Count > 0));
    }

    private void ChooseWhileRunning(RunningChoice choice)
    {
        if (_runningChoice != RunningChoice.None)
        {
            return;
        }

        _runningChoice = choice;
        _generationCts?.Cancel();
    }

    private static async Task TickAsync(RunningDialogViewModel running, Stopwatch clock, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                running.Tick(clock.Elapsed.TotalSeconds);
                await Task.Delay(200, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // 휴무 기준 완화를 썼을 때 저장 안내에 덧붙이는 말. 쓴 완화는 언제나 알린다.
    private static string RelaxationNote(ScheduleRequest request, RosterRelaxation relaxation) =>
        relaxation.IsNone
            ? string.Empty
            : ". " + RelaxationTexts.SaveNote(request.Year, request.Month, relaxation, id => request.StaffMembers.FirstOrDefault(s => s.Id == id)?.Name ?? $"직원 {id}");

    // 다음 달 이어 가기를 확인하지 못했을 때 저장 안내에 덧붙이는 말.
    internal static string NextMonthNote(ScheduleResult result)
    {
        if (!result.NextMonthNotGuaranteed)
        {
            return string.Empty;
        }

        int next = new DateTime(result.Year, result.Month, 1).AddMonths(1).Month;
        return $". 다만 {next}월 1~{CpSatSolverSettings.LookaheadDays}일까지 규칙을 지키며 이어지는 근무표는 찾지 못했습니다. " +
               $"이대로면 {next}월 근무표를 만들지 못할 수 있으니, {next}월 희망 휴무와 추가 밤 근무자를 확인하고 다시 만들어 보세요";
    }

    /// <summary>저장하지 못한 만든 결과. 입력이 바뀌지 않았는지 다시 확인한 뒤에야 다시 저장한다.</summary>
    private sealed record KeptResult(ScheduleRequest Request, Dictionary<uint, Dictionary<int, string>> Assignments, SavedRosterInfoEntity Info, DatabaseService.RosterRevision Expected, RosterRelaxation Relaxation);

    /// <summary>
    /// 이월이 같은지. 전월 마지막 날 근무를 아는지는 그 값을 쓰는 추가 밤 근무자(팀장이 아닌 선택된 직원)만 견준다.
    /// 다른 직원은 그 값만 바뀌어도 결과가 달라지지 않으므로 버리지 않는다.
    /// </summary>
    private static bool IsSameCarryover(IReadOnlyDictionary<uint, PreviousMonthCarryover> a, IReadOnlyDictionary<uint, PreviousMonthCarryover> b, ISet<uint> lastDayKnownStaff) =>
        a.Count == b.Count && b.All(pair => a.TryGetValue(pair.Key, out var old) &&
            (old.HasKnownPreviousMonthLastDay == pair.Value.HasKnownPreviousMonthLastDay || !lastDayKnownStaff.Contains(pair.Key)) &&
            old.ConsecutiveWorkDaysAtMonthEnd == pair.Value.ConsecutiveWorkDaysAtMonthEnd &&
            old.ConsecutiveNightsAtMonthEnd == pair.Value.ConsecutiveNightsAtMonthEnd &&
            old.OffDaysAfterLastNightAtMonthEnd == pair.Value.OffDaysAfterLastNightAtMonthEnd &&
            old.OffOnlySinceLastNightAtMonthEnd == pair.Value.OffOnlySinceLastNightAtMonthEnd &&
            old.Last4DaysShifts.SequenceEqual(pair.Value.Last4DaysShifts));

    // 저장할 값 자체를 검사한다. 최초 저장과 재시도 모두 저장 트랜잭션의 쓰기 잠금 안에서 현재 이월 등 입력을 읽는다.
    private AppError? SaveGenerated(KeptResult kept)
    {
        var request = kept.Request;
        return SaveRoster(request.Year, request.Month, kept.Assignments, kept.Info, kept.Expected, () =>
        {
            var carryover = _databaseService.GetCarryover(request.Year, request.Month, request.StaffMembers);
            var changed = ChangedInputSince(request, feasible: true);
            var extraNightWorkers = request.StaffMembers
                .Where(s => s.Role != NurseRole.Leader && request.LeaderNightDelegates.Contains(s.Id)).Select(s => s.Id).ToHashSet();
            if (!IsSameCarryover(request.Carryover, carryover, extraNightWorkers))
            {
                changed |= GenerationErrors.ChangedInput.Carryover;
            }

            if (changed != 0) return GenerationErrors.InputChangedWhileCalculating(changed, kept.Expected.Count != 0);
            var violations = RosterValidator.ValidateRoster(request.Year, request.Month, request.StaffMembers, kept.Assignments, RosterRuleSet.Current,
                request.WantedRequests, request.LeaderNightDelegates, carryover, request.Teams, relaxation: kept.Relaxation)
                .Where(w => w.IsHardViolation).ToList();
            return violations.Count == 0 ? null : GenerationErrors.ResultBreaksRules(violations, request.Year, request.Month, kept.Expected.Count != 0);
        });
    }

    private bool RefusedGeneratedSave(AppError error, DialogContent shown, KeptResult kept)
    {
        if (error.Code == StorageErrors.SaveRosterFailedCode) return false; // 입출력 오류만 같은 결과로 다시 시도할 수 있다.
        Dialog.Close(shown);
        RestoreAfterFailedSave(kept.Request.Year, kept.Request.Month);
        ShowError(error);
        return true;
    }

    // 결과를 저장한다. 저장하지 못하면 결과를 메모리에 남기고, 이유를 보이며 다시 저장하거나 버리게 한다. 저장했으면 true다.
    private async Task<bool> SaveKeptAsync(KeptResult kept, DialogContent shown, string successMessage)
    {
        var error = SaveGenerated(kept);
        if (error is null)
        {
            Dialog.Close(shown);
            Announce(successMessage);
            Saved?.Invoke();
            return true;
        }

        if (RefusedGeneratedSave(error, shown, kept)) return false;

        HasKeptResult = true;
        RestoreAfterFailedSave(kept.Request.Year, kept.Request.Month); // 화면은 저장된 근무표(있다면)로 돌아가고, 만든 결과는 메모리에 있다.
        _log.Error(error);
        var dialog = new SaveFailedDialogViewModel(ErrorTexts.Describe(error), RosterRows.Count > 0, () => CloseRequested?.Invoke());
        _keptDialog = dialog;
        Dialog.Show(dialog);
        try
        {
            while (true)
            {
                var choice = await dialog.Result;
                if (choice == SaveChoice.Discard)
                {
                    Dialog.Close(dialog);
                    Announce("만든 결과를 버렸습니다. 저장된 근무표는 그대로입니다");
                    return false;
                }

                error = SaveGenerated(kept);
                if (error is null)
                {
                    // 저장은 끝났다. 화면을 채우려고 읽다 실패해도 저장하지 못했다고 하지 않고 '저장됨 · 표시 못 함'으로 둔다.
                    SQLiteException? notShown = null;
                    try
                    {
                        DisplaySchedule(kept.Assignments, kept.Request.Year, kept.Request.Month, kept.Request.LeaderNightDelegates, relaxation: kept.Relaxation);
                        RefreshPanel();
                    }
                    catch (SQLiteException e)
                    {
                        ShowSavedNotShown(kept.Request.Year, kept.Request.Month);
                        notShown = e;
                    }

                    Dialog.Close(dialog);
                    if (notShown is null)
                    {
                        Announce(successMessage);
                    }
                    else
                    {
                        ShowError(StorageErrors.SavedButNotShown(kept.Request.Year, kept.Request.Month, successMessage, notShown));
                    }

                    Saved?.Invoke(); // 처음 저장했을 때와 같이 알려, 희망 휴무 화면에서 만들었다면 근무표 화면으로 옮긴다.
                    return true;
                }

                if (RefusedGeneratedSave(error, dialog, kept)) return false;

                _log.Error(error);
                dialog.Retry(ErrorTexts.Describe(error));
            }
        }
        finally
        {
            _keptDialog = null;
            HasKeptResult = false;
        }
    }

    // 근무표와 부가 정보를 한 트랜잭션으로 저장한다. 저장 중의 어떤 실패도 명령 밖으로 던지지 않는다. 앱이 그대로 종료되기 때문이다.
    // 원본 예외는 오류에 담아 남긴다.
    private AppError? SaveRoster(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments, SavedRosterInfoEntity info,
        DatabaseService.RosterRevision expected, Func<AppError?>? validate = null)
    {
        try
        {
            if (_databaseService.TryReplaceSavedSchedule(year, month, assignments, info, expected, validate) is { } error) return error;
        }
        catch (Exception e)
        {
            return StorageErrors.SaveRosterFailed(year, month, SavedRosterShownAfterFailure(year, month), e);
        }

        // 저장은 끝났다. 옆 창을 다시 읽다 실패해도 저장 실패로 알리지 않는다(다시 저장하면 방금 저장한 근무표와 부딪힌다).
        try
        {
            RefreshPanel();
        }
        catch (Exception)
        {
        }

        return null;
    }

    // 저장하지 못한 뒤 화면에 무엇이 남는지. 저장된 근무표가 있으면 그것을 다시 보인다.
    private StorageErrors.ShownAfterSaveFailure SavedRosterShownAfterFailure(int year, int month)
    {
        try
        {
            return _databaseService.GetSavedSchedule(year, month).Count > 0 ? StorageErrors.ShownAfterSaveFailure.PreviousRoster : StorageErrors.ShownAfterSaveFailure.Nothing;
        }
        catch (Exception)
        {
            return StorageErrors.ShownAfterSaveFailure.Cleared;
        }
    }

    // 저장소를 읽지 못하면 화면은 '읽지 못함'이 되고 그렇게 보이므로, 부른 쪽이 저장하지 못한 이유만 알린다.
    private void RestoreAfterFailedSave(int year, int month)
    {
        try
        {
            TryLoadSavedSchedule();
        }
        catch (Exception)
        {
            // 저장소를 읽지도 못하면 저장되지 않은 근무표를 저장됨으로 보이지 않게 비운다.
            RosterRows = [];
            ValidationWarnings.Clear();
            RefreshPanel();
        }
    }
}
