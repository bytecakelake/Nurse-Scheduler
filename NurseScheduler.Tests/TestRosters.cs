using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Google.OrTools.Sat;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>뷰모델 테스트가 쓰는 근무표와 대기 도구. 솔버는 월마다 한 번만 돌린다.</summary>
internal static class TestRosters
{
    private static readonly ConcurrentDictionary<(int Month, int Seed), Lazy<ScheduleResult>> SolvedByMonth = new();

    /// <summary>데이터베이스를 열고, 직원이 없으면 테스트용 직원 10명(번호 1~10, 팀마다 리더 1·일반 3·신규 1)을 등록한다. 앱의 새 데이터베이스에는 직원이 없다.</summary>
    public static DatabaseService OpenWithStaff(string path)
    {
        var db = new DatabaseService(path);
        if (db.GetAllStaff().Count == 0)
        {
            AddStaffTo(db);
        }

        return db;
    }

    /// <summary>직원이 없는 데이터베이스에 <see cref="OpenWithStaff"/>의 직원 10명을 등록한다.</summary>
    public static void AddStaffTo(DatabaseService db)
    {
        (string Name, NurseRole Role, int TeamId)[] people =
        [
            ("김수간 (L1)", NurseRole.Leader, 1),
            ("이간호 (G1)", NurseRole.General, 1),
            ("박간호 (G2)", NurseRole.General, 1),
            ("최간호 (G3)", NurseRole.General, 1),
            ("정신규 (N1)", NurseRole.Newbie, 1),
            ("한수간 (L2)", NurseRole.Leader, 2),
            ("윤간호 (G4)", NurseRole.General, 2),
            ("장간호 (G5)", NurseRole.General, 2),
            ("임간호 (G6)", NurseRole.General, 2),
            ("강신규 (N2)", NurseRole.Newbie, 2),
        ];
        foreach (var (name, role, teamId) in people)
        {
            Assert.Null(db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = name, Role = role, TeamId = teamId, MaxConsecutiveDays = 4 }));
        }
    }

    /// <summary>테스트용 직원(희망 휴무 없음, 전월 없음)의 2026년 <paramref name="month"/>월 근무표. 규칙을 모두 지키고, 시드가 다르면 배치도 다르다.</summary>
    public static ScheduleResult Solved(int month, int seed = 42) => Copy(SolvedByMonth.GetOrAdd((month, seed), key => new Lazy<ScheduleResult>(() => SolveMonth(key.Month, key.Seed))).Value);

    private static ScheduleResult SolveMonth(int month, int seed)
    {
        string path = Path.Combine(Path.GetTempPath(), $"test_rosters_{Guid.NewGuid()}.db");
        ScheduleResult solved;
        try
        {
            using var db = TestRosters.OpenWithStaff(path);
            var staff = db.GetAllStaff();
            solved = new CpSatSchedulerEngine().GenerateSchedule(new ScheduleRequest
            {
                Year = 2026,
                Month = month,
                StaffMembers = staff,
                LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
                Carryover = db.GetCarryover(2026, month, staff),
                RandomSeed = seed,
                Options = Repeatable(),
            });
        }
        finally
        {
            File.Delete(path);
        }

        Assert.True(solved.IsFeasible);
        Assert.DoesNotContain(solved.Warnings, w => w.IsHardViolation);
        solved.IsFairnessSkipped = false; // 화면 테스트에는 공정성 단계까지 마친 결과로 준다.
        return solved;
    }

    // 같은 입력은 한 번만 풀고 나머지 시험은 그 결과를 쓴다. 입력마다 따로 계산하므로 서로 다른 입력은 병렬로 푼다.
    private static readonly ConcurrentDictionary<string, Lazy<ScheduleResult>> SolvedByRequest = new();

    /// <summary>
    /// 실제 CP-SAT로 푼 결과. 시험 입력이 완전히 같으면(직원, 팀, 희망 휴무, 이월, 추가 밤 근무자, 시드, 설정) 한 번만 풀고 복사본을 준다.
    /// 시험이 이미 규칙을 지키는 근무표만 필요할 때 쓴다. 솔버 자체를 시험하는 곳에서는 쓰지 않는다.
    /// </summary>
    public static ScheduleResult SolveOnce(ScheduleRequest request)
    {
        string key = JsonSerializer.Serialize(new
        {
            request.Year,
            request.Month,
            request.StaffMembers,
            request.Teams,
            request.WantedRequests,
            request.LeaderNightDelegates,
            request.Carryover,
            request.RandomSeed,
            request.Options,
        });
        var lazy = SolvedByRequest.GetOrAdd(key, _ => new Lazy<ScheduleResult>(() => new CpSatSchedulerEngine().GenerateSchedule(request, null, CancellationToken.None)));
        return Copy(lazy.Value);
    }

    /// <summary>
    /// 뷰모델의 만들기 동작으로 쓰는 진짜 솔버. 앱이 매번 새로 뽑는 시드와 설정 대신 같은 시드와 <see cref="Repeatable"/> 설정으로 풀어
    /// 같은 입력이면 어느 시험에서나 같은 근무표가 나오고 한 번만 계산한다. 취소와 중간 결과는 다루지 않는다(그런 시험은 <see cref="ControlledGenerator"/>를 쓴다).
    /// </summary>
    public static ScheduleResult Generate(ScheduleRequest request, Action<ScheduleProgress> onProgress, CancellationToken cancellationToken)
    {
        var fixedRequest = new ScheduleRequest
        {
            Year = request.Year,
            Month = request.Month,
            StaffMembers = request.StaffMembers,
            Teams = request.Teams,
            WantedRequests = request.WantedRequests,
            LeaderNightDelegates = request.LeaderNightDelegates,
            Carryover = request.Carryover,
            RandomSeed = 42,
            Options = Repeatable(),
        };
        var result = SolveOnce(fixedRequest);
        result.StoppedByUser = cancellationToken.IsCancellationRequested && result.IsFeasible;
        return result;
    }

    /// <summary>
    /// 규칙을 지키는 근무표가 나오는지만 보는 솔버 시험의 설정. 작업 하나와 아주 작은 공정성 계산량으로 푼다.
    /// 하드 제약은 설정과 상관없이 똑같이 지키므로 공정성 단계를 오래 돌릴 이유가 없다.
    /// </summary>
    public static GenerationOptions Quick() => new() { Workers = 1, FairnessBudget = 0.05 };

    // 작업 하나와 정해진 계산량으로 풀어 같은 환경에서는 PC 속도와 상관없이 같은 근무표가 나온다.
    private static GenerationOptions Repeatable() => new() { Workers = 1, FairnessBudget = 1 };

    /// <summary>
    /// 테스트용 직원의 2026년 <paramref name="month"/>월 근무표 가운데 마지막 7일이 <paramref name="ends"/>(직원 순서대로, O는 휴무)인 것.
    /// 마지막 날들을 못 박아 어떤 탐색 순서로 풀어도 다음 달을 이어 갈 수 있는지가 같다.
    /// </summary>
    public static ScheduleResult SolvedEndingWith(int month, string[] ends)
    {
        string path = Path.Combine(Path.GetTempPath(), $"test_rosters_{Guid.NewGuid()}.db");
        try
        {
            using var db = TestRosters.OpenWithStaff(path);
            var staff = db.GetAllStaff();
            int days = DateTime.DaysInMonth(2026, month);
            var request = new ScheduleRequest
            {
                Year = 2026,
                Month = month,
                StaffMembers = staff,
                LeaderNightDelegates = staff.Where(s => s.Role != NurseRole.Leader).Select(s => s.Id).ToHashSet(),
            };
            var built = RosterModel.Build(request, diagnosticMode: false);
            for (int i = 0; i < staff.Count; i++)
            {
                for (int k = 0; k < 7; k++)
                {
                    string shift = ends[i][k] == 'O' ? ShiftCodes.Off : ends[i][k].ToString();
                    built.Model.Add(built.X[(staff[i].Id, days - 6 + k, shift)] == 1);
                }
            }

            var solver = new CpSolver { StringParameters = "num_workers:1 stop_after_first_solution:true random_seed:1" };
            var status = solver.Solve(built.Model);
            Assert.True(status is CpSolverStatus.Feasible or CpSolverStatus.Optimal, status.ToString());
            var assignments = built.ExtractAssignments(v => solver.BooleanValue(v));
            Assert.DoesNotContain(RosterValidator.ValidateRoster(2026, month, staff, assignments, RosterRuleSet.Current, [], request.LeaderNightDelegates, new Dictionary<uint, PreviousMonthCarryover>()), w => w.IsHardViolation);
            return new ScheduleResult { Year = 2026, Month = month, IsFeasible = true, Assignments = assignments, StopReason = ScheduleStopReason.Balanced };
        }
        finally
        {
            File.Delete(path);
        }
    }

    public static ScheduleResult Copy(ScheduleResult source) => new()
    {
        PreCheckFailed = source.PreCheckFailed,
        Year = source.Year,
        Month = source.Month,
        IsFeasible = source.IsFeasible,
        ErrorMessage = source.ErrorMessage,
        Error = source.Error,
        DiagnosticBottlenecks = [.. source.DiagnosticBottlenecks],
        Assignments = source.Assignments.ToDictionary(pair => pair.Key, pair => new Dictionary<int, string>(pair.Value)),
        Warnings = [.. source.Warnings],
        IsOptimal = source.IsOptimal,
        StoppedByUser = source.StoppedByUser,
        IsFairnessSkipped = source.IsFairnessSkipped,
        StopReason = source.StopReason,
        NextMonthNotGuaranteed = source.NextMonthNotGuaranteed,
        Seed = source.Seed,
        Relaxation = source.Relaxation,
    };

    /// <summary>
    /// 흐름이 멈춘 것으로 보는 한도. 시험이 PC 속도에 기대지 않도록 정상으로 끝나는 시험은 이 한도에 닿지 않고,
    /// 닿으면 어딘가 영영 기다리는 것이므로 실패한다.
    /// </summary>
    public static readonly TimeSpan Stalled = ReadStalled();

    /// <summary>
    /// 감시 한도를 초 단위로 바꾸는 환경 변수. 멈춘 시험을 보고하는 회귀 시험(<c>UiWatchdogTests</c>)이 자식 프로세스에서만 줄여 쓴다.
    /// 일반 실행에서는 설정하지 않는다. 정상 시험이 한도에 닿으면 실패하기 때문이다.
    /// </summary>
    internal const string StalledSecondsVariable = "NURSE_SCHEDULER_TEST_STALLED_SECONDS";

    private static TimeSpan ReadStalled()
        => double.TryParse(Environment.GetEnvironmentVariable(StalledSecondsVariable), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.FromMinutes(5);

    // 대답을 기다리는 대화상자가 이만큼(20ms 간격 기준 5초) 살펴보는 동안 그대로이면 아무도 대답하지 않는 것으로 본다.
    internal const int UnansweredChecks = 250;

    /// <summary>쌓여 있던 화면 스레드의 코드가 모두 실행된 뒤에 돌아온다(알림은 받은 차례대로 실행되므로).</summary>
    public static async Task SettleAsync() => await Task.Yield();

    /// <summary>
    /// 흐름이 끝나기를 기다린다. 대답이 필요한 대화상자가 떠 있는데 아무도 대답하지 않으면 5분을 기다리지 않고
    /// 어느 대화상자인지 밝히며 실패한다. 계산하는 중에는 얼마든지 기다린다.
    /// </summary>
    public static Task Within(Task task, RosterViewModel? vm = null) => Within(task, vm?.Dialog);

    /// <summary>위와 같되, 대화상자를 띄우는 곳(<paramref name="host"/>)을 직접 준다.</summary>
    public static async Task Within(Task task, DialogHostViewModel? host)
    {
        var overall = Stopwatch.StartNew();
        var watch = new UnansweredDialogWatch();
        while (!task.IsCompleted)
        {
            Assert.True(overall.Elapsed < Stalled, "흐름이 5분 안에 끝나지 않았습니다.");
            watch.Check(host);
            await Task.WhenAny(task, Task.Delay(20));
        }

        await task;
    }

    /// <summary>저장이나 읽기를 정한 대로 실패시키는 데이터베이스를 열고 직원을 채운다.</summary>
    public static DatabaseService OpenFailing(string path, out AutoSaveTests.FailingDatabase failing)
    {
        failing = new AutoSaveTests.FailingDatabase(path);
        AddStaffTo(failing);
        return failing;
    }

    /// <summary>
    /// <paramref name="condition"/>이 참이 되기를 기다린다. 5분이 지나면 멈춘 것으로 보고 실패한다.
    /// <paramref name="host"/>를 주면 대답이 필요한 대화상자가 떠 있는데 아무도 대답하지 않을 때 몇 초 안에 그 대화상자를 밝히며 실패한다.
    /// </summary>
    public static async Task WaitUntil(Func<bool> condition, DialogHostViewModel? host = null)
    {
        var timer = Stopwatch.StartNew();
        var watch = new UnansweredDialogWatch(checksBeforeFail: UnansweredChecks * 4);
        while (!condition())
        {
            Assert.True(timer.Elapsed < Stalled, "기다리던 상태가 되지 않았습니다.");
            watch.Check(host);
            await Task.Delay(5);
        }
    }

    /// <summary>생성하기 대화상자가 뜨기를 기다린다.</summary>
    public static async Task<GenerateDialogViewModel> SetupDialogAsync(RosterViewModel vm)
    {
        await WaitUntil(() => vm.Dialog.Current is GenerateDialogViewModel, vm.Dialog);
        return (GenerateDialogViewModel)vm.Dialog.Current!;
    }

    /// <summary>
    /// 만들기를 시작하고 끝까지 기다린다. 생성하기 대화상자에서 시작을 누르고, 만들 수 없음·확인 안내가 뜨면 닫는다.
    /// 저장 실패 대화상자가 뜨면 거기서 멈추고 돌려준다(대답은 시험이 한다).
    /// </summary>
    public static async Task GenerateAsync(RosterViewModel vm)
    {
        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await SetupDialogAsync(vm);
        Assert.True(setup.CanStart, "생성하기 대화상자가 시작을 막고 있습니다: " + string.Join(" / ", setup.Checks.Where(c => c.IsBlocking).Select(c => $"{c.Title}: {c.Detail}")));
        setup.Start();
        await FinishAsync(vm, running);
    }

    /// <summary>시작한 만들기가 끝나기를 기다리며 결과 대화상자를 닫는다.</summary>
    public static async Task FinishAsync(RosterViewModel vm, Task running)
    {
        var timer = Stopwatch.StartNew();
        var watch = new UnansweredDialogWatch(checksBeforeFail: UnansweredChecks * 10); // 2ms 간격이므로 5초
        while (!running.IsCompleted)
        {
            Assert.True(timer.Elapsed < Stalled, "만들기가 5분 안에 끝나지 않았습니다.");
            switch (vm.Dialog.Current)
            {
                case GenerationFailedDialogViewModel failed:
                    failed.Cancel();
                    watch.Check(null); // 여기서 대답하는 대화상자이므로 대답 없음으로 세지 않는다.
                    break;
                case NoticeDialogViewModel notice:
                    notice.Cancel();
                    watch.Check(null);
                    break;
                // 대답을 기다리는 저장 실패 대화상자에서만 돌아간다. 방금 대답한 대화상자는 그 대답의 처리가
                // 화면 스레드에 아직 남아 있을 수 있으므로(부하가 크면 다음 차례로 밀린다) 만들기가 끝나기를 계속 기다린다.
                case SaveFailedDialogViewModel saveFailed when !saveFailed.Result.IsCompleted:
                    return;
                case SaveFailedDialogViewModel:
                    watch.Check(null);
                    break;
                default:
                    watch.Check(vm.Dialog);
                    break;
            }

            await Task.Delay(2);
        }

        await running;
        CloseNotice(vm);
    }

    /// <summary>확인 안내가 떠 있으면 확인을 누른다.</summary>
    public static void CloseNotice(RosterViewModel vm)
    {
        if (vm.Dialog.Current is NoticeDialogViewModel notice)
        {
            notice.Cancel();
        }
    }

    /// <summary>계산하는 중 대화상자가 뜨기를 기다린다.</summary>
    public static async Task<RunningDialogViewModel> RunningDialogAsync(RosterViewModel vm)
    {
        await WaitUntil(() => vm.Dialog.Current is RunningDialogViewModel, vm.Dialog);
        return (RunningDialogViewModel)vm.Dialog.Current!;
    }

    /// <summary>
    /// 그 달을 모두 휴무로 저장해 전월 근무표가 있는 상태를 만든다. 전월이 없을 때와 이월이 같아서 만들기 결과는 바뀌지 않는다.
    /// </summary>
    public static void SavePreviousMonthAllOff(DatabaseService db, int year, int month)
    {
        var previous = new DateTime(year, month, 1).AddMonths(-1);
        db.ReplaceSavedSchedule(
            previous.Year,
            previous.Month,
            db.GetAllStaff().ToDictionary(s => s.Id, s => Enumerable.Range(1, DateTime.DaysInMonth(previous.Year, previous.Month)).ToDictionary(day => day, _ => ShiftCodes.Off)));
    }

    /// <summary>
    /// 파일을 불러온다. 읽은 내용을 보이는 대화상자가 뜨면 <paramref name="accept"/>로 대답한다.
    /// 파일을 읽지 못해 대화상자가 뜨지 않으면 그대로 끝난다.
    /// </summary>
    public static async Task ImportAsync(RosterViewModel vm, string path, bool accept = true, Action<ImportDialogViewModel>? inspect = null)
    {
        await FinishImportAsync(vm, vm.ImportFromExcelCommand.ExecuteAsync(path), accept, inspect);
    }

    public static async Task FinishImportAsync(RosterViewModel vm, Task running, bool accept = true, Action<ImportDialogViewModel>? inspect = null)
    {
        await WaitUntil(() => running.IsCompleted || vm.Dialog.Current is ImportDialogViewModel, vm.Dialog);
        if (vm.Dialog.Current is ImportDialogViewModel dialog)
        {
            inspect?.Invoke(dialog);
            if (accept)
            {
                dialog.Save();
            }
            else
            {
                dialog.Cancel();
            }
        }

        while (!running.IsCompleted)
        {
            if (vm.Dialog.Current is NoticeDialogViewModel notice)
            {
                notice.Cancel();
            }

            await Task.Delay(2);
        }

        await running;
        CloseNotice(vm);
    }
}

/// <summary>허락할 때까지 파일 읽기를 붙잡아 두어, 읽는 중인 상태를 확인할 수 있게 한다.</summary>
internal sealed class HeldExcelService : RosterExcelService
{
    private readonly ManualResetEventSlim _release = new();

    public void Let() => _release.Set();

    public override RosterImportResult ImportScheduleFromExcel(string filePath, int year, int month, IReadOnlyList<StaffMemberEntity> staffMembers)
    {
        Assert.True(_release.Wait(TestRosters.Stalled));
        return base.ImportScheduleFromExcel(filePath, year, month, staffMembers);
    }
}

/// <summary>다른 프로그램이 잠근 파일을 흉내 낸다. 실제 잠금은 운영체제마다 다르게 동작한다.</summary>
internal sealed class LockedExcelService : RosterExcelService
{
    public override RosterImportResult ImportScheduleFromExcel(string filePath, int year, int month, IReadOnlyList<StaffMemberEntity> staffMembers) =>
        throw new IOException("잠긴 파일 시험");
}

/// <summary>솔버를 대신해 정해 둔 결과를 돌려주고, 필요하면 멈춰 세워 계산 중 상태를 만든다.</summary>
internal sealed class ControlledGenerator
{
    private readonly ManualResetEventSlim _release = new(initialState: true);
    private bool _untilStopped;
    private int _calls;

    /// <summary>돌려줄 결과. 없으면 요청한 달의 규칙을 지키는 근무표다.</summary>
    public ScheduleResult? Result { get; set; }

    /// <summary>끝내기 전에 솔버의 중간 결과로 알릴 근무표.</summary>
    public Dictionary<uint, Dictionary<int, string>>? Intermediate { get; set; }

    public int Calls => _calls;

    /// <summary>마지막 호출이 받은 요청.</summary>
    public ScheduleRequest? LastRequest { get; private set; }

    /// <summary>마지막 호출이 받은 진행 알림. 끝난 뒤에 늦게 알리는 경우를 흉내 내는 데 쓴다.</summary>
    public Action<ScheduleProgress>? LastProgress { get; private set; }

    /// <summary>다음 호출이 <see cref="Let"/>을 기다리게 한다.</summary>
    public void Hold()
    {
        _untilStopped = false;
        _release.Reset();
    }

    /// <summary>다음 호출이 멈추기 요청을 기다리게 한다. 멈추면 결과에 멈춤 표시를 달아 돌려준다.</summary>
    public void HoldUntilStopped()
    {
        _untilStopped = true;
        _release.Reset();
    }

    public void Let() => _release.Set();

    public ScheduleResult Generate(ScheduleRequest request, Action<ScheduleProgress> onProgress, CancellationToken cancellationToken)
    {
        LastRequest = request;
        LastProgress = onProgress;
        Interlocked.Increment(ref _calls); // 호출 수가 늘었으면 LastProgress도 이번 호출의 것이다.
        if (Intermediate is not null)
        {
            onProgress(new ScheduleProgress { SolutionCount = 1, Assignments = Intermediate });
        }

        if (_untilStopped)
        {
            cancellationToken.WaitHandle.WaitOne(TestRosters.Stalled);
        }
        else
        {
            _release.Wait(TestRosters.Stalled);
        }

        var result = Result is null ? TestRosters.Solved(request.Month) : TestRosters.Copy(Result);
        result.StoppedByUser = cancellationToken.IsCancellationRequested && result.IsFeasible;
        return result;
    }
}

/// <summary>
/// 대답이 필요한 대화상자에 아무도 대답하지 않는 것을 알아차린다. 시간이 아니라 살펴본 횟수로 센다:
/// 화면 스레드가 바빠 살펴보지 못한 시간이나 계산이 느린 것은 세지 않고, 계산 중 대화상자는 대답을 기다리는 것이 아니다.
/// </summary>
internal sealed class UnansweredDialogWatch(int checksBeforeFail = TestRosters.UnansweredChecks)
{
    private object? _seen;
    private int _unchanged;

    public void Check(DialogHostViewModel? host)
    {
        var current = host?.Current;
        if (current is null or RunningDialogViewModel || !ReferenceEquals(current, _seen))
        {
            _seen = current is RunningDialogViewModel ? null : current;
            _unchanged = 0;
        }
        else if (++_unchanged > checksBeforeFail)
        {
            Assert.Fail($"{current.GetType().Name} 대화상자가 떠 있는데 시험이 대답하지 않았습니다(제목: {current.Title}).");
        }
    }
}
