using NurseScheduler.Models;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;

namespace NurseScheduler.Cli;

/// <summary><c>import</c>: 엑셀 파일을 읽어 그 달의 근무표로 바로 저장한다. 이미 저장된 달은 묻는다.</summary>
internal static class ImportCommand
{
    public static int Run(CliContext c, CliArgs args)
    {
        if (!CliArgs.TryParseMonth(args.Positionals[0], out int year, out int month))
        {
            c.Term.Notice(CliArgs.MonthError(args.Positionals[0]));
            return ExitCode.Usage;
        }

        string path = args.Positionals[1];
        if (!File.Exists(path))
        {
            return c.Fail(FileErrors.ImportNotFound());
        }

        var allStaff = c.Db.GetAllStaff();
        var staff = StaffRoster.WorkingIn(allStaff, year, month);
        var monthTeams = TeamRoster.Resolve(c.Db.GetTeams(), allStaff, year, month);
        var started = InputSnapshot.FromDatabase(c.Db, year, month, staff, monthTeams);

        // 읽기 시작할 때 잡은 입력만으로 근무표를 만들고, 저장 잠금도 같은 입력과 견준다. 중간에 다시 읽으면 그사이 바뀌었다 돌아온
        // 값과 어긋난 근무표가 저장 검사를 지나갈 수 있다. 팀과 희망 휴무는 이 스냅샷에서 가져온다.
        var wantedDays = started.Wanted.Select(w => (w.StaffId, w.Day)).ToHashSet();
        var startedStaff = StaffKeys(allStaff);

        RosterImportResult result;
        try
        {
            result = c.Excel.ImportScheduleFromExcel(path, year, month, allStaff);
        }
        catch (RosterImportException e)
        {
            return c.Fail(e.Error);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return c.Fail(FileErrors.ImportReadFailed(path, e));
        }

        // 희망 휴무로 신청하지 않은 날의 W는 받아들이지 않고 휴무로 둔다(앱과 같다).
        var unrequestedWanted = new List<string>();
        foreach (var (staffId, dayMap) in result.Assignments)
        {
            foreach (int day in dayMap.Where(p => p.Value == ShiftCodes.WantedOff && !wantedDays.Contains((staffId, p.Key))).Select(p => p.Key).ToList())
            {
                dayMap[day] = ShiftCodes.Off;
                unrequestedWanted.Add($"{allStaff.First(s => s.Id == staffId).Name} {day}일");
            }
        }

        c.Term.Line($"직원 {result.Assignments.Count}명의 근무를 읽었습니다.");
        foreach (string? note in new[]
        {
            RosterIo.Note("일치하는 직원이 없어 건너뛴 행", result.UnmatchedRows),
            RosterIo.Note("다른 직원의 근무일 수 있어 건너뛴 행(다른 PC에서 만든 파일일 수 있습니다)", result.ConflictRows),
            RosterIo.Note("같은 이름의 직원이 여럿이라 구분할 수 없어 건너뛴 행", result.AmbiguousRows),
            RosterIo.Note("이름이 달라도 ID가 같아 그 직원으로 읽은 행", result.RenamedRows),
            RosterIo.Note("같은 직원이 또 나와 건너뛴 행", result.DuplicateRows),
            RosterIo.Note("파일에 없어 휴무로 채운 직원", [.. result.MissingStaff.Select(s => s.Name)]),
            RosterIo.Note("알 수 없는 근무 코드라 휴무로 읽은 칸", result.UnknownCodes),
            RosterIo.Note("희망 휴무로 신청하지 않아 휴무로 읽은 W", unrequestedWanted),
        })
        {
            if (note is not null)
            {
                c.Term.Line($"  {note}");
            }
        }

        var expected = c.Db.GetRosterRevision(year, month);
        if (RosterIo.AskReplace(c, year, month, expected, args.Flags.Contains("--replace")) == RosterIo.ReplaceDecision.Refuse)
        {
            return ExitCode.Declined;
        }

        // 손으로 만든 이전 달 근무표도 이월에 쓰도록, 규칙을 어긴 파일은 경고와 함께 저장한다
        // (만든 근무표와 달리 하드 제약 검사로 거절하지 않는다. 앱과 같다). 묻는 동안 직원, 팀, 희망 휴무가 바뀌었으면
        // 저장하지 않는다. W를 정리할 때 희망 휴무를 읽었으므로, 바뀐 희망 휴무로는 읽은 근무표가 맞지 않다.
        var (rows, grid) = RosterIo.Fill(allStaff, wantedDays, year, month, result.Assignments);
        // 휴무가 모자란 달의 근무표나 한도가 4일인 직원의 5일 이상 연속 근무(30일 이하)가 허락된 완화 범위로 설명되면 완화한 것으로 보고 기록한다(앱과 같다). 나머지는 경고로 남는다.
        var relaxation = RelaxationPlanner.Infer(year, month, rows, grid, c.Db.GetTeams(), c.Db.GetCarryover(year, month, rows));
        var info = new SavedRosterInfoEntity
        {
            MadeOn = c.Today().ToString("yyyy-MM-dd"),
            Origin = RosterOrigin.Imported,
            StopReason = ScheduleStopReason.None,
            Fingerprint = RosterFingerprint.Compute(year, month, staff, monthTeams),
            Relaxations = relaxation.Encode(),
        };
        var error = RosterIo.Save(c.Db, year, month, grid, info, expected, () =>
        {
            var changed = started.Differences(InputSnapshot.FromDatabase(c.Db, year, month, staff))
                & (GenerationErrors.ChangedInput.Staff | GenerationErrors.ChangedInput.Teams | GenerationErrors.ChangedInput.WantedOffs | GenerationErrors.ChangedInput.Carryover);
            if (!startedStaff.SequenceEqual(StaffKeys(c.Db.GetAllStaff())))
            {
                changed |= GenerationErrors.ChangedInput.Staff; // 이 달에 일하지 않는 직원의 ID와 이름도 행을 맞추는 데 썼다.
            }

            return changed != 0 ? FileErrors.ImportChangedWhileAsking(changed) : null;
        });
        if (error is not null)
        {
            c.Fail(error);
            if (expected.Count != 0)
            {
                c.Term.Notice("저장된 근무표는 그대로입니다.");
            }

            return ExitCode.Failed;
        }

        c.Log.Info(
            "roster.imported",
            ("year", year),
            ("month", month),
            ("matchedStaff", result.Assignments.Count),
            ("skippedRows", result.UnmatchedRows.Count + result.ConflictRows.Count + result.AmbiguousRows.Count + result.DuplicateRows.Count));

        c.Term.Line($"{RosterIo.MonthText(year, month)} 근무표를 불러와 저장했습니다.");
        if (!relaxation.IsNone)
        {
            c.Term.Line("  " + RelaxationTexts.ImportNote(year, month, relaxation, id => rows.FirstOrDefault(s => s.Id == id)?.Name ?? $"직원 {id}") + ".");
        }

        // 희망 휴무인 날에 근무가 있는 칸은 가져오기를 막지 않고 경고로 알린다. 근무표를 채울 때 쓴 희망 휴무로 견주므로,
        // 저장한 뒤에 바뀐 희망 휴무와 상관없이 저장한 근무표 그대로를 알린다.
        var wantedClashes = new List<string>();
        foreach (var row in rows)
        {
            foreach (var (day, code) in grid[row.Id].OrderBy(p => p.Key))
            {
                if (ShiftCodes.IsWorking(code) && wantedDays.Contains((row.Id, day)))
                {
                    wantedClashes.Add($"{row.Name} {day}일 {code}");
                }
            }
        }

        if (RosterIo.Note("희망 휴무인데 근무가 있는 칸", wantedClashes) is { } clashNote)
        {
            c.Term.Line($"  {clashNote}");
        }

        var wantedOffs = started.Wanted.Select(w => new WantedOffEntity { StaffMemberId = w.StaffId, Year = year, Month = month, Day = w.Day, ShiftCode = w.Shift }).ToList();
        int warnings = RosterIo.Validate(c.Db, year, month, rows, grid, wantedOffs).Count;
        if (warnings > 0)
        {
            c.Term.Line($"확인할 내용 {warnings}건이 있습니다. `nurse-scheduler check {RosterIo.MonthText(year, month)}`로 볼 수 있습니다.");
        }

        return ExitCode.Ok;
    }

    // 가져오기가 행을 맞추는 데 쓰는 직원 정보 전부(퇴사한 직원 포함).
    private static List<(uint Id, string Name, NurseRole Role, int TeamId, int MaxDays, int? LastWork)> StaffKeys(IEnumerable<StaffMemberEntity> staff) =>
        [.. staff.Select(s => (s.Id, s.Name, s.Role, s.TeamId, s.MaxConsecutiveDays, s.LastWorkMonth)).Order()];
}
