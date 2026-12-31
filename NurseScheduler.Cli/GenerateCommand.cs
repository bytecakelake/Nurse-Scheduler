using System.Collections.Concurrent;
using System.Diagnostics;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;
using SQLite.Framework.Exceptions;

namespace NurseScheduler.Cli;

/// <summary>
/// <c>generate</c>: 한 달 근무표를 만들어 바로 저장한다. 앱의 생성하기와 같은 규칙과 순서를 따른다.
/// 직원 수 점검 → 사전 점검 → (저장된 근무표가 있으면 묻기) → 계산 → 입력이 바뀌지 않았는지와 규칙 검사 → 한 트랜잭션으로 저장.
/// 만든 근무표는 확인 질문 없이 저장하지만, 이미 저장된 달을 바꿀 때만 계산 전에 묻는다.
/// </summary>
internal static class GenerateCommand
{
    public static int Run(CliContext c, CliArgs args)
    {
        if (!CliArgs.TryParseMonth(args.Positionals[0], out int year, out int month))
        {
            c.Term.Notice(CliArgs.MonthError(args.Positionals[0]));
            return ExitCode.Usage;
        }

        // 저장소를 읽지 못하면(다른 프로그램이 잠근 경우 등) 앱과 같은 오류로 알린다. 읽기 실패는 저장 전에만 나므로 아무것도 바꾸지 않았다.
        // 저장 트랜잭션 안의 실패는 RosterIo.Save가 저장 실패로 알린다.
        var during = StorageErrors.ReadFailedWhile.StartingGeneration;
        try
        {
            return Generate(c, args, year, month, ref during);
        }
        catch (SQLiteException e)
        {
            return c.Fail(StorageErrors.ReadRosterFailed(year, month, during, e));
        }
    }

    // during은 지금 단계다. 계산을 마치면 만든 근무표를 확인하는 단계로 바꾼다.
    private static int Generate(CliContext c, CliArgs args, int year, int month, ref StorageErrors.ReadFailedWhile during)
    {
        var term = c.Term;

        // 설정: 앱의 만들기 설정(공정성, 작업 수, 고정 시드, 계산량)이 기본값이고, 옵션은 이번 한 번만 덮어쓴다.
        var settings = AppSettings.FromStored(c.Db.GetSettings(), c.ProcessorCount);
        FairnessEffort? fairness = null;
        if (args.Values.TryGetValue("--fairness", out var fairnessText))
        {
            fairness = ParseFairness(fairnessText);
            if (fairness is null)
            {
                term.Notice($"--fairness 값을 읽을 수 없습니다: {fairnessText} (fast, normal, thorough 중 하나)");
                return ExitCode.Usage;
            }
        }

        var options = settings.ToGenerationOptions(fairness, relaxThisTime: args.Flags.Contains("--relax"));
        if (args.Values.TryGetValue("--seed", out var seedText))
        {
            if (!int.TryParse(seedText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int seed))
            {
                term.Notice($"--seed 값은 정수여야 합니다: {seedText}");
                return ExitCode.Usage;
            }

            options.FixedSeed = seed;
        }

        var optionIssues = CpSatSolverSettings.Validate(options, c.ProcessorCount);
        if (optionIssues.Count > 0)
        {
            term.Notice("근무표 만들기 설정이 올바르지 않습니다. 앱의 설정 화면에서 확인해 주세요.");
            foreach (string issue in optionIssues)
            {
                term.Notice($"  - {issue}");
            }

            return ExitCode.Usage;
        }

        var allStaff = c.Db.GetAllStaff();
        var staff = StaffRoster.WorkingIn(allStaff, year, month);
        var monthTeams = TeamRoster.Resolve(c.Db.GetTeams(), allStaff, year, month);

        // 추가 밤 근무자: 리더가 아닌 직원이 모두 후보이고, 앱의 생성하기 대화상자도 처음에는 모두 고른 상태다. 빼려면 --exclude-night.
        var nightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet();
        if (args.Values.TryGetValue("--exclude-night", out var excludeText) && ExcludeNight(c, staff, nightDelegates, excludeText) is { } exitCode)
        {
            return exitCode;
        }

        int minimum = 3 * monthTeams.Count;
        if (staff.Count < minimum)
        {
            var failed = c.Fail(GenerationErrors.TooFewStaff(staff.Count, minimum));
            term.Notice($"  권고: {PreValidateAdvisor.TooFewStaff(staff.Count, minimum).Text}");
            term.Notice(PreCheckTexts.AdviceDisclaimer);
            return failed;
        }

        var request = new ScheduleRequest
        {
            Year = year,
            Month = month,
            StaffMembers = staff,
            Teams = c.Db.GetTeams(),
            WantedRequests = WantedOffsWithNextMonth(c.Db, year, month),
            LeaderNightDelegates = nightDelegates,
            Carryover = c.Db.GetCarryover(year, month, staff),
            RandomSeed = CreateSeed(),
            Options = options,
        };

        // 사전 점검: 앱처럼 풀기 전에 확실히 불가능한 조건을 알린다. 막히면 저장된 근무표를 바꾸겠느냐고 묻지 않는다.
        var (isValid, issues) = InfeasibilityDiagnostics.PreValidateDetailed(request);
        if (!isValid)
        {
            term.Notice($"{RosterIo.MonthText(year, month)} 근무표를 만들 수 있는 조건이 갖춰지지 않았습니다:");
            foreach (string line in PreCheckTexts.CliLines(issues))
            {
                term.Notice(line);
            }

            term.Notice("직원과 희망 휴무를 앱에서 고친 뒤 다시 실행해 주세요. 휴무 기준과 연속 근무 4일 한도만 --relax나 앱 설정의 자동 완화로 낮출 수 있고, 다른 규칙은 완화하지 않습니다.");
            return ExitCode.Failed;
        }

        var previous = new DateTime(year, month, 1).AddMonths(-1);
        if (!c.Db.HasSavedSchedule(previous.Year, previous.Month))
        {
            term.Notice($"알림: {previous.Month}월 근무표가 저장되어 있지 않아 {previous.Month}월 말 근무를 이어받지 못합니다. " +
                        $"(nurse-scheduler import {RosterIo.MonthText(previous.Year, previous.Month)} <파일>로 불러올 수 있습니다)");
        }

        var expected = c.Db.GetRosterRevision(year, month);
        if (RosterIo.AskReplace(c, year, month, expected, args.Flags.Contains("--replace")) == RosterIo.ReplaceDecision.Refuse)
        {
            return ExitCode.Declined;
        }

        var started = InputSnapshot.FromRequest(request);
        var (result, stoppedByUser, elapsed) = Solve(c, request);
        during = StorageErrors.ReadFailedWhile.CheckingResult;
        c.Log.Write(request, result, elapsed);

        if (stoppedByUser && !result.IsFeasible)
        {
            term.Notice("생성을 취소했습니다. 바뀐 것은 없습니다.");
            return ExitCode.Declined;
        }

        if (!result.IsFeasible)
        {
            // 계산하는 동안 입력이 바뀌었으면 이유가 지금 입력과 맞지 않을 수 있으므로 앱처럼 이유 대신 바뀐 것을 알린다.
            var changedInput = started.Differences(InputSnapshot.FromDatabase(c.Db, year, month, request.StaffMembers), feasible: false);
            if (changedInput != 0)
            {
                c.Fail(GenerationErrors.InputChangedWhileCalculating(changedInput, expected.Count != 0));
                return ExitCode.Failed;
            }

            string reason = result.Error is { } error ? ErrorTexts.Describe(error) : result.ErrorMessage ?? "근무표를 만들지 못했습니다.";
            if (result.Error is { } logged)
            {
                c.Log.Error(logged);
            }

            term.Notice($"{RosterIo.MonthText(year, month)} 근무표를 만들지 못했습니다. {reason}");
            foreach (string cause in result.DiagnosticBottlenecks)
            {
                term.Notice($"  - {cause.TrimStart().TrimStart('-').TrimStart()}");
            }

            if (RelaxationTexts.RunLimitHint(result.DiagnosticBottlenecks, request.Options.Relaxation.Allowed, command: true) is { Length: > 0 } hint)
            {
                term.Notice(hint);
            }

            if (expected.Count != 0)
            {
                term.Notice("저장된 근무표는 그대로입니다.");
            }

            return ExitCode.Failed;
        }

        if (stoppedByUser)
        {
            // 앱의 "지금 결과로 저장"에 해당한다. 그 시점까지 찾은 근무표가 규칙을 모두 지키고 있을 때만 묻는다.
            int spread = RosterIssueFinder.MaxSpread(year, month, request.WorkingStaff, request.MonthTeams, result.Assignments, request.LeaderNightDelegates);
            if (!term.Confirm($"지금까지 찾은 근무표(근무 횟수 차이 최대 {spread}회)를 저장할까요?"))
            {
                term.Notice("저장하지 않았습니다. 저장된 근무표는 그대로입니다.");
                return ExitCode.Declined;
            }
        }

        var (_, grid) = RosterIo.Fill(c.Db, year, month, result.Assignments);
        var relaxation = result.Relaxation ?? RosterRelaxation.None;
        var info = new SavedRosterInfoEntity
        {
            MadeOn = c.Today().ToString("yyyy-MM-dd"),
            Origin = RosterOrigin.Generated,
            StopReason = stoppedByUser ? ScheduleStopReason.StoppedByUser : result.StopReason,
            Fingerprint = RosterFingerprint.Compute(year, month, request.StaffMembers, request.MonthTeams),
            Relaxations = relaxation.Encode(),
        };

        // 입력이 계산하는 동안 바뀌었거나 하드 제약을 어기면 저장 트랜잭션 안에서 거절한다. 앱도 같다.
        var saveError = RosterIo.Save(c.Db, year, month, grid, info, expected, () =>
        {
            var changed = started.Differences(InputSnapshot.FromDatabase(c.Db, year, month, request.StaffMembers), lastDayKnownStaff: InputSnapshot.ExtraNightWorkers(request));
            if (changed != 0)
            {
                return GenerationErrors.InputChangedWhileCalculating(changed, expected.Count != 0);
            }

            var violations = RosterValidator.ValidateRoster(
                    year, month, request.StaffMembers, grid, RosterRuleSet.Current, request.WantedRequests, request.LeaderNightDelegates, request.Carryover, request.Teams, relaxation: relaxation)
                .Where(w => w.IsHardViolation).ToList();
            return violations.Count == 0 ? null : GenerationErrors.ResultBreaksRules(violations, year, month, expected.Count != 0);
        });
        if (saveError is not null)
        {
            c.Fail(saveError);
            if (expected.Count != 0)
            {
                term.Notice("저장된 근무표는 그대로입니다.");
            }

            return ExitCode.Failed;
        }

        int finalSpread = RosterIssueFinder.MaxSpread(year, month, request.WorkingStaff, request.MonthTeams, grid);
        term.Line($"{RosterIo.MonthText(year, month)} 근무표를 만들어 저장했습니다. (직원 {request.WorkingStaff.Count}명, 근무 횟수 차이 최대 {finalSpread}회, 시드 {result.Seed}, {elapsed.TotalSeconds:0.0}초)");
        if (!relaxation.IsNone)
        {
            term.Line(RelaxationTexts.SaveNote(year, month, relaxation, id => request.StaffMembers.FirstOrDefault(s => s.Id == id)?.Name ?? $"직원 {id}") + ".");
        }

        if (stoppedByUser)
        {
            term.Line("사용자가 멈춘 시점의 근무표입니다. 더 공정한 근무표를 찾으려면 다시 만들어 주세요.");
        }

        if (result.NextMonthNotGuaranteed)
        {
            term.Line(NextMonthNote(year, month));
        }

        return ExitCode.Ok;
    }

    // 계산한다. Ctrl+C를 처음 누르면 솔버를 멈추게 하고(그때까지 찾은 근무표가 있으면 그것을 받는다), 한 번 더 누르면 바로 끝낸다.
    private static (ScheduleResult Result, bool StoppedByUser, TimeSpan Elapsed) Solve(CliContext c, ScheduleRequest request)
    {
        using var cts = new CancellationTokenSource();
        bool stopped = false;
        var clock = Stopwatch.StartNew();
        long lastShown = -1;

        c.Term.Notice($"{RosterIo.MonthText(request.Year, request.Month)} 근무표를 만드는 중입니다. 멈추려면 Ctrl+C를 누르세요.");
        // 진행 줄은 계산과 무관한 전용 스레드에서만 쓴다. 표준 오류가 파이프 등에서 막히면 쓰기가 풀릴 때까지
        // 기다리게 되는데, 계산 콜백과 Ctrl+C 처리가 그 쓰기를 함께 기다리면 취소가 전달되지 않는다.
        var progressOut = new BackgroundNotice(c.Term);

        void OnProgress(ScheduleProgress p)
        {
            if (cts.IsCancellationRequested || p.Assignments.Count == 0)
            {
                return;
            }

            long second = (long)clock.Elapsed.TotalSeconds;
            if (second == lastShown)
            {
                return;
            }

            lastShown = second;
            int spread = RosterIssueFinder.MaxSpread(request.Year, request.Month, request.WorkingStaff, request.MonthTeams, p.Assignments, request.LeaderNightDelegates);
            progressOut.Post($"  {second}초: 규칙을 지키는 근무표를 찾았습니다(근무 횟수 차이 최대 {spread}회). 더 공정한 근무표를 찾는 중...");
        }

        // Ctrl+C 처리는 계산이 끝나고 진행 출력을 정리하는 동안에도 설치된 채로 있어야 한다. 정리가 출력이
        // 막혀 길어지면 그때 첫 Ctrl+C는 취소를 전달하고(이미 끝난 계산이라 조용히 지나간다), 두 번째는 바로
        // 끝내는 길이다. 처리를 먼저 닫으면 막힌 정리에서 벗어날 방법이 없어진다.
        using (c.Term.OnInterrupt(
            first: () =>
            {
                stopped = true;
                try
                {
                    cts.Cancel(); // 막힌 출력 뒤에 놓이지 않게 취소를 먼저 전달한다.
                }
                catch (ObjectDisposedException)
                {
                    // 끝난 뒤에 눌린 것이다. 취소할 계산이 남아 있지 않다.
                }

                progressOut.Post("멈추는 중입니다. 한 번 더 누르면 바로 끝냅니다...");
            },
            second: () => c.ForceExit(130)))
        {
            try
            {
                var result = c.Generate(request, OnProgress, cts.Token);
                return (result, stopped || result.StoppedByUser, clock.Elapsed);
            }
            finally
            {
                // 명령이 결과를 출력하기 전에 진행 줄 쓰기가 확실히 끝나야 하므로, 여기서(Ctrl+C 처리가 아직
                // 설치된 가운데) 남은 줄을 버리고 쓰는 스레드를 기다린다. 이 기다림이 끝난 뒤에야 처리를 닫는다.
                progressOut.Dispose();
            }
        }
    }

    private static int? ExcludeNight(CliContext c, List<StaffMemberEntity> staff, HashSet<uint> delegates, string text)
    {
        foreach (string token in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var matches = uint.TryParse(token, out uint id)
                ? staff.Where(s => s.Id == id).ToList()
                : staff.Where(s => s.Name == token).ToList();
            if (matches.Count != 1)
            {
                c.Term.Notice(matches.Count == 0
                    ? $"--exclude-night: 이 달에 일하는 직원 중에 '{token}'이(가) 없습니다. 이름이나 번호를 `staff` 명령으로 확인해 주세요."
                    : $"--exclude-night: 이름이 같은 직원이 {matches.Count}명이라 '{token}'만으로는 구분할 수 없습니다. 번호(`staff` 명령에 나옴)를 써 주세요.");
                return ExitCode.Usage;
            }

            if (matches[0].Role == NurseRole.Leader)
            {
                c.Term.Notice($"--exclude-night: '{matches[0].Name}'은(는) 리더라 추가 밤 근무자 선택과 상관없습니다.");
                return ExitCode.Usage;
            }

            delegates.Remove(matches[0].Id);
        }

        return null;
    }

    internal static FairnessEffort? ParseFairness(string text) => text.Trim().ToLowerInvariant() switch
    {
        "fast" or "빠르게" => FairnessEffort.Fast,
        "normal" or "보통" => FairnessEffort.Normal,
        "thorough" or "꼼꼼하게" => FairnessEffort.Thorough,
        _ => null,
    };

    // 다음 달 첫 며칠을 이어 갈 수 있는지 볼 때 이미 입력된 다음 달 희망 휴무도 쓴다(앱과 같다).
    private static List<WantedOffEntity> WantedOffsWithNextMonth(DatabaseService db, int year, int month)
    {
        var following = new DateTime(year, month, 1).AddMonths(1);
        return [.. db.GetWantedOffs(year, month), .. db.GetWantedOffs(following.Year, following.Month)];
    }

    private static int CreateSeed() => Math.Max(1, unchecked((int)(DateTime.UtcNow.Ticks & 0x7FFFFFFF)));

    private static string NextMonthNote(int year, int month)
    {
        int next = new DateTime(year, month, 1).AddMonths(1).Month;
        return $"다만 {next}월 1~{CpSatSolverSettings.LookaheadDays}일까지 규칙을 지키며 이어지는 근무표는 찾지 못했습니다. " +
               $"이대로면 {next}월 근무표를 만들지 못할 수 있으니, {next}월 희망 휴무와 추가 밤 근무자를 확인하고 다시 만들어 보세요.";
    }

    /// <summary>안내 줄을 백그라운드 스레드에서만 쓰게 바꾼다. 출력이 막혀 쓰기가 끝나지 않아도
    /// 부른 쪽(계산 콜백, Ctrl+C 처리)은 멈추지 않는다. 막힌 동안 쌓인 줄은 차례로 남기되, 개수는 제한한다.
    /// 명령 흐름이 끝내는 순서를 정확히 보려고 시험이 직접 다루므로 보이게 둔다(InternalsVisibleTo).</summary>
    internal sealed class BackgroundNotice : IDisposable
    {
        private const int BoundedCapacity = 256;
        private readonly Terminal _term;
        private readonly BlockingCollection<string> _lines;
        private readonly Thread _writer;
        // 쓰는 스레드가 줄을 꺼낸 뒤 끝내기인지 살피고 쓰기까지를 한 덩어리로 잠근다. 끝내기가 이 사이에
        // 끼어들어 꺼낸 줄이 뒤늦게 남는 일을 막는다: 끝내기는 이 잠금을 얻을 때까지 기다린다.
        private readonly object _writing = new();
        private volatile bool _finished;

        public BackgroundNotice(Terminal term)
        {
            _term = term;
            // 계산이 오래 걸려 출력이 계속 막혀도 메모리를 무한히 쓰지 않게 줄을 제한한다. 가득 차면 가장 오래된
            // 진행 줄을 버리고 최신 줄을 남긴다. 진행 줄은 1초에 한 번이므로 이 크기면 실제로는 버려지지 않는다.
            _lines = new BlockingCollection<string>(BoundedCapacity);
            _writer = new Thread(() =>
            {
                try
                {
                    foreach (string line in _lines.GetConsumingEnumerable())
                    {
                        lock (_writing)
                        {
                            if (_finished)
                            {
                                // 끝내기가 이 덩어리 앞에 이르렀으면 계산이 이미 끝난 뒤라 아무 줄도 더 쓰지 않는다.
                                return;
                            }

                            _term.Notice(line);
                        }
                    }
                }
                catch (Exception)
                {
                    // 출력이 망가져 쓰기에 실패하면 이 스레드에서 예외를 밖으로 던지지 않는다. 처리되지 않은
                    // 스레드 예외는 과정 전체를 끝내므로, 조용히 비우고 이 스레드만 끝낸다.
                    while (_lines.TryTake(out _) && !_lines.IsAddingCompleted)
                    {
                    }
                }
            })
            { IsBackground = true, Name = "nurse-scheduler-cli-notice" };
            _writer.Start();
        }

        public void Post(string line)
        {
            // 가득 차면 가장 오래된 줄을 버려 최신 진행 상황이 남는다. 이미 끝냈으면 버린다.
            // CompleteAdding 뒤의 TryAdd는 예외를 던지므로 끝났는지를 먼저 살피고, 그래도 끝내기와 겨주다가
            // 이기면 TryAdd가 던지는 예외를 조용히 넘겨 버린다. 어느 때 부르든 예외로는 끝나지 않는다.
            while (!_finished && !_lines.IsAddingCompleted)
            {
                bool added;
                try
                {
                    added = _lines.TryAdd(line);
                }
                catch (InvalidOperationException)
                {
                    return;
                }

                if (added)
                {
                    return;
                }

                if (!_lines.TryTake(out _))
                {
                    return;
                }
            }
        }

        public void Dispose()
        {
            if (_finished)
            {
                return;
            }

            // 계산이 끝났으면 아직 오류 출력에 남지 않은 진행 줄은 버린다. 결과나 질문 뒤에 오래된 진행 줄이
            // 이어서 남으면 지금 계산의 진행 상황으로 오해할 수 있다.
            _finished = true;
            _lines.CompleteAdding();
            while (_lines.TryTake(out _))
            {
            }

            // 쓰는 스레드가 지금 쓰기 중이면 그 쓰기가 끝나기를 기다린다. 이 잠금을 얻은 뒤로는 이 클래스가
            // 오류 출력에 새로 쓰는 일은 없다. 그다음 쓰는 스레드가 완전히 끝나기를 시간 없이 기다린다.
            // 기다림은 출력이 막혀도 포기하지 않는다: Ctrl+C 처리가 아직 설치되어 있어(이 기다림을
            // Ctrl+C 처리 안에서 하므로) 기다리는 동안에도 첫 Ctrl+C는 조용히 지나가고, 두 번째는 바로 끝낸다.
            lock (_writing)
            {
            }

            _writer.Join();
        }
    }
}
