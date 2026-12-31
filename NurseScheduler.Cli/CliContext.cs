using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;

namespace NurseScheduler.Cli;

/// <summary>프로그램이 돌려주는 종료 코드. 사람이 터미널에서 직접 쓰는 용도지만 셸이 구별할 수 있게 값을 고정한다.</summary>
internal static class ExitCode
{
    /// <summary>요청한 일을 했다.</summary>
    public const int Ok = 0;

    /// <summary>하지 못했다(근무표를 만들 수 없음, 규칙 위반, 저장·파일 오류).</summary>
    public const int Failed = 1;

    /// <summary>명령이나 인자가 잘못되었다.</summary>
    public const int Usage = 2;

    /// <summary>사용자가 하지 않기로 했거나(질문에 아니오, Ctrl+C), 물을 수 없어 하지 않았다. 아무것도 바뀌지 않았다.</summary>
    public const int Declined = 3;
}

/// <summary>명령이 쓰는 저장소, 터미널, 계산 동작. 시험은 임시 데이터베이스와 가짜 터미널, 정해 둔 계산 동작을 넣는다.</summary>
internal sealed class CliContext(DatabaseService db, Terminal terminal)
{
    public DatabaseService Db { get; } = db;

    public Terminal Term { get; } = terminal;

    public RosterExcelService Excel { get; init; } = new();

    /// <summary>근무표를 만드는 동작. 앱과 같은 CP-SAT 엔진이다.</summary>
    public Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> Generate { get; init; } =
        new CpSatSchedulerEngine().GenerateSchedule;

    public DiagnosticLog Log { get; init; } = DiagnosticLog.Off;

    public Func<DateTime> Today { get; init; } = () => DateTime.Today;

    /// <summary>내보낼 파일 이름에 경로를 주지 않았을 때 쓰는 폴더.</summary>
    public string WorkingDirectory { get; init; } = Environment.CurrentDirectory;

    public int ProcessorCount { get; init; } = Environment.ProcessorCount;

    /// <summary>끝내기 요청을 두 번째로 받았을 때의 동작. 시험은 이를 바꿔 끼운다.</summary>
    public Action<int> ForceExit { get; init; } = Environment.Exit;

    public int Fail(AppError error)
    {
        Log.Error(error);
        Term.Notice(ErrorTexts.Describe(error));
        return ExitCode.Failed;
    }
}

/// <summary>두 명령이 함께 쓰는 근무표 읽기·저장 규칙. 앱의 근무표 화면과 같은 값을 만든다.</summary>
internal static class RosterIo
{
    public static string MonthText(int year, int month) => $"{year}-{month:D2}";

    /// <summary>
    /// 근무표의 모든 칸을 채운다. 그 달에 일하는 직원과 근무표에 줄이 있는 직원을 모두 담고, 없는 칸은 휴무이며,
    /// 희망 휴무를 낸 날의 휴무는 W로 둔다. 화면이 저장·검사·내보내기에 쓰는 값(<c>CurrentAssignments</c>)과 같다.
    /// </summary>
    public static (List<StaffMemberEntity> Rows, Dictionary<uint, Dictionary<int, string>> Grid) Fill(
        DatabaseService db, int year, int month, IReadOnlyDictionary<uint, Dictionary<int, string>> assignments) =>
        Fill(db.GetAllStaff(), db.GetWantedOffs(year, month).Select(w => (w.StaffMemberId, w.Day)).ToHashSet(), year, month, assignments);

    /// <summary>
    /// <see cref="Fill(DatabaseService, int, int, IReadOnlyDictionary{uint, Dictionary{int, string}})"/>와 같되 직원과 희망 휴무를 넘겨받는다.
    /// 가져오기는 읽기 시작할 때 잡아 둔 값으로 채워야 저장 잠금이 견주는 입력과 같은 입력으로 만든 근무표가 된다.
    /// </summary>
    public static (List<StaffMemberEntity> Rows, Dictionary<uint, Dictionary<int, string>> Grid) Fill(
        IReadOnlyList<StaffMemberEntity> allStaff, IReadOnlySet<(uint StaffId, int Day)> wantedDays, int year, int month,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments)
    {
        int days = DateTime.DaysInMonth(year, month);
        var rows = StaffRoster.InRoster(allStaff, year, month, assignments.Keys);
        var grid = new Dictionary<uint, Dictionary<int, string>>();
        foreach (var staff in rows)
        {
            var cells = new Dictionary<int, string>();
            for (int day = 1; day <= days; day++)
            {
                string shift = ShiftCodes.Off;
                if (assignments.TryGetValue(staff.Id, out var dayMap) && dayMap.TryGetValue(day, out var code))
                {
                    shift = code;
                }

                if (wantedDays.Contains((staff.Id, day)) && ShiftCodes.IsOff(shift))
                {
                    shift = ShiftCodes.WantedOff;
                }

                cells[day] = shift;
            }

            grid[staff.Id] = cells;
        }

        return (rows, grid);
    }

    /// <summary>저장된 근무표(없으면 빈 사전).</summary>
    public static Dictionary<uint, Dictionary<int, string>> LoadSaved(DatabaseService db, int year, int month) =>
        db.GetSavedSchedule(year, month)
            .GroupBy(c => c.StaffMemberId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Day, c => c.ShiftCode));

    /// <summary>
    /// 저장된 근무표에 쓰는 규칙 검사. 저장된 근무표에는 추가 밤 근무자 선택이 없으므로
    /// 리더가 아닌 모든 직원이 밤 근무를 할 수 있는 것으로 본다(화면과 같다).
    /// 규칙 모음은 저장된 정보가 정한다(<see cref="RosterRuleSets.For"/>): 2.0.0이 저장한 근무표는 그때의 규칙으로만 검사한다.
    /// </summary>
    /// <param name="wantedOffs">검사에 쓸 그 달의 희망 휴무. 없으면 저장소에서 읽는다. 가져오기는 근무표를 채울 때 쓴 목록을 넘긴다.</param>
    public static List<ValidationWarning> Validate(DatabaseService db, int year, int month, List<StaffMemberEntity> rows, Dictionary<uint, Dictionary<int, string>> grid,
        IReadOnlyList<WantedOffEntity>? wantedOffs = null)
    {
        var info = db.GetSavedRosterInfo(year, month);
        return RosterValidator.ValidateRoster(
            year,
            month,
            rows,
            grid,
            RosterRuleSets.For(info),
            wantedOffs ?? db.GetWantedOffs(year, month),
            rows.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            db.GetCarryover(year, month, rows),
            db.GetTeams(),
            savedRoster: true,
            relaxation: info?.Relaxation);
    }

    /// <summary>
    /// 근무표를 저장한다. 새 근무표가 생기기 전에는 저장된 근무표를 지우지 않는다(한 트랜잭션).
    /// 저장하는 동안 그 달의 저장본이 <paramref name="expected"/>와 달라졌으면(예: 앱이 먼저 저장) 아무것도 바꾸지 않고 오류를 돌려준다.
    /// 어떤 실패도 밖으로 던지지 않는다.
    /// </summary>
    public static AppError? Save(
        DatabaseService db, int year, int month, Dictionary<uint, Dictionary<int, string>> grid,
        SavedRosterInfoEntity info, DatabaseService.RosterRevision expected, Func<AppError?>? validate = null)
    {
        try
        {
            return db.TryReplaceSavedSchedule(year, month, grid, info, expected, validate);
        }
        catch (Exception e)
        {
            return StorageErrors.SaveRosterFailed(year, month, StorageErrors.ShownAfterSaveFailure.Nothing, e);
        }
    }

    public enum ReplaceDecision
    {
        /// <summary>저장된 근무표가 없어 묻지 않았다.</summary>
        NothingToReplace,

        /// <summary>바꾸기로 했다(<c>--replace</c> 또는 사용자의 승낙).</summary>
        Replace,

        /// <summary>바꾸지 않기로 했거나 물을 수 없어 거절했다.</summary>
        Refuse,
    }

    /// <summary>
    /// 이미 저장된 달을 바꿔도 되는지 정한다. <c>--replace</c>가 있으면 바로 바꾸고, 없으면 터미널에서 묻는다.
    /// 입력이 터미널이 아니면 묻지 않고 거절한다.
    /// </summary>
    public static ReplaceDecision AskReplace(CliContext c, int year, int month, DatabaseService.RosterRevision current, bool replaceFlag)
    {
        if (current.Count == 0)
        {
            return ReplaceDecision.NothingToReplace;
        }

        string month2 = MonthText(year, month);
        var info = c.Db.GetSavedRosterInfo(year, month);
        string origin = info is null ? "" : $" ({info.MadeOn}에 {(info.Origin == RosterOrigin.Imported ? "불러온" : "만든")} 근무표)";
        if (replaceFlag)
        {
            c.Term.Notice($"--replace: 이미 저장된 {month2} 근무표{origin}를 바꿉니다.");
            return ReplaceDecision.Replace;
        }

        if (!c.Term.IsInteractive)
        {
            c.Term.Notice($"{month2} 근무표가 이미 저장되어 있어 바꾸지 않았습니다. 터미널에서 직접 실행해 묻는 말에 답하거나 --replace를 붙여 다시 실행해 주세요.");
            return ReplaceDecision.Refuse;
        }

        bool yes = c.Term.Confirm($"{month2} 근무표가 이미 저장되어 있습니다{origin}. 새 근무표로 바꿉니다. 계속할까요?");
        if (!yes)
        {
            c.Term.Notice("바꾸지 않았습니다. 저장된 근무표는 그대로입니다.");
        }

        return yes ? ReplaceDecision.Replace : ReplaceDecision.Refuse;
    }

    /// <summary>건너뛴 항목이 길어지지 않게 앞의 3개만 보이고 나머지는 개수로 알린다(화면의 불러오기 안내와 같다).</summary>
    public static string? Note(string title, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return null;
        }

        string shown = string.Join(", ", items.Take(3));
        return items.Count > 3 ? $"{title}: {shown} 외 {items.Count - 3}건" : $"{title}: {shown}";
    }
}

/// <summary>
/// 만들거나 불러오는 동안 입력이 바뀌지 않았는지 보려고 쓰는 값. 만들기를 시작할 때의 요청에서 한 번,
/// 저장하는 순간의 데이터베이스에서 한 번 만들어 견준다. 앱 화면과 달리 근무표를 찾지 못해도 이월을 비교한다.
/// </summary>
internal sealed record InputSnapshot(
    List<(uint Id, string Name, NurseRole Role, int TeamId, int MaxDays, int? LastWork, int? Tenure)> Staff,
    List<int> Teams,
    List<string> TeamNames,
    List<(uint StaffId, int Day, string Shift)> Wanted,
    List<(uint StaffId, int Day, string Shift)> NextMonthWanted,
    List<(uint StaffId, int Work, int Nights, int OffAfter, bool OffOnly, bool LastDayKnown, string Last4)> Carryover)
{
    public static InputSnapshot FromRequest(ScheduleRequest request)
    {
        var working = request.WorkingStaff;
        var following = new DateTime(request.Year, request.Month, 1).AddMonths(1);
        return Build(
            request.Year, request.Month, working,
            request.MonthTeams,
            request.WantedRequests,
            request.Carryover,
            following);
    }

    /// <param name="monthTeams">이미 읽어 둔 그 달의 팀. 주면 팀을 다시 읽지 않아, 같은 팀으로 저장 정보와 비교값을 함께 만든다.</param>
    public static InputSnapshot FromDatabase(DatabaseService db, int year, int month, IReadOnlyList<StaffMemberEntity> carryoverStaff,
        IReadOnlyList<TeamEntity>? monthTeams = null)
    {
        var following = new DateTime(year, month, 1).AddMonths(1);
        return Build(
            year, month, db.GetStaffWorkingIn(year, month),
            monthTeams ?? TeamRoster.Resolve(db.GetTeams(), db.GetAllStaff(), year, month),
            [.. db.GetWantedOffs(year, month), .. db.GetWantedOffs(following.Year, following.Month)],
            db.GetCarryover(year, month, carryoverStaff),
            following);
    }

    private static InputSnapshot Build(
        int year, int month, IReadOnlyList<StaffMemberEntity> working, IEnumerable<TeamEntity> teams,
        IEnumerable<WantedOffEntity> wanted, IReadOnlyDictionary<uint, PreviousMonthCarryover> carryover, DateTime following)
    {
        var ids = working.Select(s => s.Id).ToHashSet();
        var nextWorking = working.Where(s => StaffRoster.WorksIn(s, following.Year, following.Month)).Select(s => s.Id).ToHashSet();
        return new InputSnapshot(
            [.. working.Select(s => (s.Id, s.Name, s.Role, s.TeamId, s.MaxConsecutiveDays, s.LastWorkMonth, s.TenureMonths)).Order()],
            [.. teams.Select(t => t.Id).Order()],
            [.. teams.Select(t => t.Name)],
            [.. wanted.Where(w => w.Year == year && w.Month == month).Select(w => (w.StaffMemberId, w.Day, w.ShiftCode)).Order()],
            [.. wanted.Where(w => w.Year == following.Year && w.Month == following.Month && w.Day >= 1 && w.Day <= CpSatSolverSettings.LookaheadDays && nextWorking.Contains(w.StaffMemberId))
                .Select(w => (w.StaffMemberId, w.Day, w.ShiftCode)).Order()],
            [.. carryover.Where(p => ids.Contains(p.Key))
                .Select(p => (p.Key, p.Value.ConsecutiveWorkDaysAtMonthEnd, p.Value.ConsecutiveNightsAtMonthEnd, p.Value.OffDaysAfterLastNightAtMonthEnd, p.Value.OffOnlySinceLastNightAtMonthEnd, p.Value.HasKnownPreviousMonthLastDay, string.Join(",", p.Value.Last4DaysShifts)))
                .Order()]);
    }

    /// <summary>두 값에서 다른 것. 직원 이름만 바뀐 것은 근무표 규칙과 무관하지만 직원 정보가 바뀐 것으로 센다(앱과 같다).</summary>
    /// <param name="now">저장하는 순간(또는 실패를 알리는 순간)의 값.</param>
    /// <param name="feasible">
    /// 근무표를 찾았는지. 앱처럼 찾지 못했을 때는 이유가 되는 팀 이름도 견주고, 결과가 남지 않으므로 다음 달 희망 휴무는 보지 않는다.
    /// </param>
    /// <param name="lastDayKnownStaff">
    /// 전월 마지막 날 근무를 아는지(이월 값 가운데 이 하나)까지 견줄 직원. 그 값을 쓰는 추가 밤 근무자(팀장이 아닌 선택된 직원)만 주며,
    /// 비면 그 값만 바뀐 것은 다르다고 보지 않는다. 나머지 이월 값은 항상 견준다.
    /// </param>
    public GenerationErrors.ChangedInput Differences(InputSnapshot now, bool feasible = true, IReadOnlySet<uint>? lastDayKnownStaff = null)
    {
        GenerationErrors.ChangedInput changed = 0;
        if (!Staff.SequenceEqual(now.Staff))
        {
            changed |= GenerationErrors.ChangedInput.Staff;
        }

        if (!Teams.SequenceEqual(now.Teams) || (!feasible && !TeamNames.SequenceEqual(now.TeamNames)))
        {
            changed |= GenerationErrors.ChangedInput.Teams;
        }

        if (!Wanted.SequenceEqual(now.Wanted))
        {
            changed |= GenerationErrors.ChangedInput.WantedOffs;
        }

        if (feasible && !NextMonthWanted.SequenceEqual(now.NextMonthWanted))
        {
            changed |= GenerationErrors.ChangedInput.NextMonthWantedOffs;
        }

        if (!Carryover.Select(c => Comparable(c, lastDayKnownStaff)).SequenceEqual(now.Carryover.Select(c => Comparable(c, lastDayKnownStaff))))
        {
            changed |= GenerationErrors.ChangedInput.Carryover;
        }

        return changed;
    }

    /// <summary>전월 마지막 날 근무를 아는지를 쓰는 직원: 추가 밤 근무자로 선택된 팀장이 아닌 직원.</summary>
    public static HashSet<uint> ExtraNightWorkers(ScheduleRequest request) =>
        [.. request.WorkingStaff.Where(s => s.Role != NurseRole.Leader && request.LeaderNightDelegates.Contains(s.Id)).Select(s => s.Id)];

    private static (uint StaffId, int Work, int Nights, int OffAfter, bool OffOnly, bool LastDayKnown, string Last4) Comparable(
        (uint StaffId, int Work, int Nights, int OffAfter, bool OffOnly, bool LastDayKnown, string Last4) value, IReadOnlySet<uint>? lastDayKnownStaff) =>
        lastDayKnownStaff is not null && lastDayKnownStaff.Contains(value.StaffId) ? value : value with { LastDayKnown = false };
}
