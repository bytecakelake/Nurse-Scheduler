using System.Diagnostics;
using System.Text;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Cli.Tests;

/// <summary>입출력을 글자로 받는 가짜 터미널. 입력이 한 줄도 없으면 대화할 수 없는 입력(파이프)처럼 동작한다.</summary>
internal sealed class FakeTerminal : Terminal
{
    private readonly StringWriter _out;
    private readonly TextWriter _err;
    private Action? _first;
    private Action? _second;

    private FakeTerminal(StringWriter output, StringWriter error, string? answers)
        : this(output, error, new StringReader(answers ?? string.Empty), answers is not null)
    {
    }

    private FakeTerminal(StringWriter output, StringWriter error, TextReader input, bool interactive = true)
        : base(output, error, input, interactive)
    {
        _out = output;
        _err = error;
    }

    /// <summary>오류 출력을 직접 바꾼 터미널. 쓰기가 막히는 출력을 흉내 낼 때 쓴다.</summary>
    internal FakeTerminal(TextWriter error)
        : base(new StringWriter(), error, new StringReader(string.Empty), interactive: false)
    {
        _out = (StringWriter)Out;
        _err = error;
    }

    /// <summary>대화할 수 없는 입력(파이프나 파일).</summary>
    public static FakeTerminal Piped() => new(new StringWriter(), new StringWriter(), null);

    /// <summary>터미널. 답은 줄마다 질문 한 번에 쓰인다.</summary>
    public static FakeTerminal Answering(params string[] answers) =>
        new(new StringWriter(), new StringWriter(), string.Concat(answers.Select(a => a + "\n")));

    /// <summary>질문에 답하기 직전에 동작을 한 번 끼워 넣는 터미널. 묻는 동안 다른 프로그램이 데이터를 바꾼 것과 같다.</summary>
    public static FakeTerminal AnsweringAfterAction(string answer, Action action) =>
        new(new StringWriter(), new StringWriter(), new ActingReader(new StringReader(answer + "\n"), action));

    public string Output => _out.ToString();

    public string Errors => _err.ToString() ?? string.Empty;

    public int InterruptHandlers { get; private set; }

    public override IDisposable OnInterrupt(Action first, Action second)
    {
        (_first, _second) = (first, second);
        InterruptHandlers++;
        return new Release(this);
    }

    /// <summary>Ctrl+C를 누른 것처럼 처음 누름 처리를 부른다.</summary>
    public void PressInterrupt() => _first!();

    public void PressInterruptAgain() => _second!();

    public bool HandlerInstalled => _first is not null;

    /// <summary>처음 읽기 전에 동작을 한 번 실행하는 읽기. 질문에 답하는 사이 데이터를 바꾸는 용도다.</summary>
    private sealed class ActingReader(TextReader inner, Action action) : TextReader
    {
        private bool _acted;

        public override int Peek()
        {
            Act();
            return inner.Peek();
        }

        public override int Read()
        {
            Act();
            return inner.Read();
        }

        public override string? ReadLine()
        {
            Act();
            return inner.ReadLine();
        }

        private void Act()
        {
            if (!_acted)
            {
                _acted = true;
                action();
            }
        }
    }

    private sealed class Release(FakeTerminal terminal) : IDisposable
    {
        public void Dispose() => terminal._first = terminal._second = null;
    }
}

/// <summary>정해 신호 뒤에 쓰기를 멈추 두는 문자 쓰기. 소비자가 읽지 않는 파이프에 쓰기가 막힌 것을 흉내 낸다.</summary>
internal sealed class GatedErrWriter : StringWriter
{
    private readonly SemaphoreSlim _resume = new(0, 1);
    private readonly TimeSpan _holdLimit;
    private volatile bool _hold;

    public GatedErrWriter() : this(TimeSpan.FromSeconds(30))
    {
    }

    /// <summary>막힌 쓰기가 스스로 풀리는 한도를 정해 둔다. 막힌 채로 명령이 끝나는 흉내에 쓴다.</summary>
    public GatedErrWriter(TimeSpan holdLimit) => _holdLimit = holdLimit;

    /// <summary>첫 막힌 쓰기가 시작됐다는 신호.</summary>
    public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Hold() => _hold = true;

    public void Release()
    {
        _hold = false;
        _resume.Release();
    }

    public override void Write(string? value)
    {
        Gate();
        base.Write(value);
    }

    public override void WriteLine(string? value)
    {
        Gate();
        base.WriteLine(value);
    }

    private void Gate()
    {
        if (!_hold)
        {
            return;
        }

        Blocked.TrySetResult();
        _resume.Wait(_holdLimit);
    }
}

/// <summary>진행 줄(두 칸 들여쓴 줄, 안내 스레드만 쓴다)을 쓸 때 예외를 던지는 문자 쓰기. 출력이 망가진 것을 흉내 낸다.</summary>
internal sealed class ThrowingErrWriter : StringWriter
{
    private static void ThrowIfProgress(string? value)
    {
        if (value is not null && value.StartsWith("  ", StringComparison.Ordinal))
        {
            throw new IOException("오류 출력을 쓸 수 없습니다.");
        }
    }

    public override void Write(string? value)
    {
        ThrowIfProgress(value);
        base.Write(value);
    }

    public override void WriteLine(string? value)
    {
        ThrowIfProgress(value);
        base.WriteLine(value);
    }
}

/// <summary>명령마다 새 데이터베이스 연결을 여는 시험 환경. 실제 실행처럼 명령 하나가 끝나면 연결을 닫는다.</summary>
internal sealed class CliHarness : IDisposable
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"cli_test_{Guid.NewGuid():N}");

    public string DbPath => Path.Combine(Folder, "roster.db");

    public Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> Engine { get; set; } = CliTestRosters.Generate;

    public int EngineCalls { get; private set; }

    public int? ForcedExit { get; private set; }

    public CliHarness(bool withStaff = true)
    {
        Directory.CreateDirectory(Folder);
        using var db = new DatabaseService(DbPath);
        if (withStaff)
        {
            CliTestRosters.AddStaffTo(db);
        }
    }

    public DatabaseService Open() => new(DbPath);

    /// <summary>명령이 쓸 데이터베이스 연결을 연다. 시험이 읽기 실패를 끼워 넣으려고 바꾼다.</summary>
    public Func<string, DatabaseService> OpenForCommand { get; set; } = path => new DatabaseService(path);

    public (int Code, FakeTerminal Term) Run(string[]? answers, params string[] args)
    {
        var term = answers is null ? FakeTerminal.Piped() : FakeTerminal.Answering(answers);
        int code = CliApp.Run(args, term, () => new CliContext(OpenForCommand(DbPath), term)
        {
            Generate = (request, progress, token) =>
            {
                EngineCalls++;
                return Engine(request, progress, token);
            },
            Today = () => new DateTime(2026, 4, 20),
            WorkingDirectory = Folder,
            ForceExit = code => ForcedExit = code,
        });
        return (code, term);
    }

    public (int Code, FakeTerminal Term) Run(params string[] args) => Run(null, args);

    /// <summary>질문에 답하기 직전에 다른 연결이 데이터를 바꾸는 동작을 끼워 넣어 실행한다.</summary>
    public (int Code, FakeTerminal Term) RunAfterAction(string answer, Action action, params string[] args) =>
        RunAfterAction(answer, action, null, args);

    /// <summary>
    /// 질문에 답하기 직전에 <paramref name="action"/>을, 저장 잠금을 잡기 전에 <paramref name="beforeSave"/>를 실행한다.
    /// 후자는 근무표를 만들고 저장 정보를 적는 때(<c>Today</c>)에 불러, 만든 뒤 잠금 전의 바뀜을 흉내 낸다.
    /// </summary>
    public (int Code, FakeTerminal Term) RunAfterAction(string answer, Action action, Action? beforeSave, params string[] args)
    {
        var term = FakeTerminal.AnsweringAfterAction(answer, action);
        int code = CliApp.Run(args, term, () => new CliContext(Open(), term)
        {
            Generate = (request, progress, token) =>
            {
                EngineCalls++;
                return Engine(request, progress, token);
            },
            Today = () =>
            {
                beforeSave?.Invoke();
                return new DateTime(2026, 4, 20);
            },
            WorkingDirectory = Folder,
            ForceExit = code => ForcedExit = code,
        });
        return (code, term);
    }

    public Dictionary<uint, Dictionary<int, string>> Saved(int year, int month)
    {
        using var db = Open();
        return RosterIo.LoadSaved(db, year, month);
    }

    public DatabaseService.RosterRevision Revision(int year, int month)
    {
        using var db = Open();
        return db.GetRosterRevision(year, month);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public class CliCommandTests
{
    private const string Month = "2026-05";

    [Fact]
    public void Generate_SavesWithoutAskingAndCheckPasses()
    {
        using var cli = new CliHarness();

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Ok, code);
        Assert.Contains("2026-05 근무표를 만들어 저장했습니다", term.Output);
        Assert.Equal(1, cli.EngineCalls);
        var saved = cli.Saved(2026, 5);
        Assert.Equal(10, saved.Count);
        Assert.All(saved.Values, days => Assert.Equal(31, days.Count));
        using (var db = cli.Open())
        {
            var info = db.GetSavedRosterInfo(2026, 5)!;
            Assert.Equal(RosterOrigin.Generated, info.Origin);
            Assert.Equal("2026-04-20", info.MadeOn);
        }

        var (checkCode, check) = cli.Run("check", Month);
        Assert.Equal(ExitCode.Ok, checkCode);
        Assert.Contains("직원 10명", check.Output);
    }

    [Fact]
    public void Generate_UsesAppSettingsUnlessOptionsOverride()
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            Assert.Null(db.SetSetting(AppSettings.DefaultFairnessName, "thorough"));
            Assert.Null(db.SetSetting(AppSettings.FixedSeedName, "77"));
        }

        ScheduleRequest? seen = null;
        cli.Engine = (request, progress, token) =>
        {
            seen = request;
            return CliTestRosters.Generate(request, progress, token);
        };

        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        Assert.Equal(FairnessEffort.Thorough, seen!.Options.FairnessEffort);
        Assert.Equal(77, seen.Options.FixedSeed);

        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month, "--fairness", "fast", "--seed", "5", "--replace").Code);
        Assert.Equal(FairnessEffort.Fast, seen.Options.FairnessEffort);
        Assert.Equal(5, seen.Options.FixedSeed);
    }

    [Fact]
    public void Generate_RejectsBadOptionsBeforeTouchingAnything()
    {
        using var cli = new CliHarness();

        Assert.Equal(ExitCode.Usage, cli.Run("generate", "2026-13").Code);
        Assert.Equal(ExitCode.Usage, cli.Run("generate", Month, "--fairness", "max").Code);
        Assert.Equal(ExitCode.Usage, cli.Run("generate", Month, "--seed", "abc").Code);
        var (code, term) = cli.Run("generate", Month, "--exclude-night", "없는사람");
        Assert.Equal(ExitCode.Usage, code);
        Assert.Contains("없는사람", term.Errors);
        Assert.Equal(ExitCode.Usage, cli.Run("generate", Month, "--exclude-night", "김수간 (L1)").Code); // 리더
        Assert.Equal(0, cli.EngineCalls);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public void Check_AfterGenerateWithShortTenureStaffExcludedFromNights_ReportsNoTenureOrderViolation()
    {
        using var cli = new CliHarness(withStaff: false);
        using (var db = cli.Open())
        {
            // 팀마다 리더 하나와 근속이 모두 다른 일반 직원. 1팀에서 근속이 가장 짧은 둘은 밤 근무에서 뺀다.
            (string Name, NurseRole Role, int Team, int Tenure)[] people =
            [
                ("김수간", NurseRole.Leader, 1, 100), ("긴1", NurseRole.General, 1, 60), ("긴2", NurseRole.General, 1, 50),
                ("긴3", NurseRole.General, 1, 40), ("긴4", NurseRole.General, 1, 30), ("짧은1", NurseRole.General, 1, 5), ("짧은2", NurseRole.General, 1, 6),
                ("한수간", NurseRole.Leader, 2, 100), ("다1", NurseRole.General, 2, 70), ("다2", NurseRole.General, 2, 60),
                ("다3", NurseRole.General, 2, 50), ("다4", NurseRole.General, 2, 40), ("다5", NurseRole.General, 2, 30), ("다6", NurseRole.General, 2, 20),
            ];
            foreach (var (name, role, team, tenure) in people)
            {
                Assert.Null(db.AddStaff(new StaffMemberEntity { TenureMonths = tenure, Name = name, Role = role, TeamId = team, MaxConsecutiveDays = 4 }));
            }
        }

        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month, "--exclude-night", "짧은1,짧은2").Code);
        var (checkCode, check) = cli.Run("check", Month);
        Assert.Equal(ExitCode.Ok, checkCode);
        Assert.DoesNotContain("근속 순서", check.Output + check.Errors);
    }

    [Fact]
    public void Generate_ExcludeNight_RemovesThatStaffFromNightDelegates()
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            // 한 사람이 한 달에 밤 근무를 7회까지만 하므로 팀마다 추가 밤 근무자가 4명 이상이어야 둘을 뺄 수 있다.
            foreach (int team in new[] { 1, 2 })
            {
                foreach (int k in new[] { 1, 2 })
                {
                    Assert.Null(db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = $"추가{team}-{k}", Role = NurseRole.General, TeamId = team }));
                }
            }
        }

        ScheduleRequest? seen = null;
        cli.Engine = (request, progress, token) =>
        {
            seen = request;
            return CliTestRosters.Generate(request, progress, token);
        };

        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month, "--exclude-night", "이간호 (G1),3").Code);

        Assert.DoesNotContain(seen!.LeaderNightDelegates, id => id is 2 or 3);
        Assert.Equal(10, seen.LeaderNightDelegates.Count);
    }

    [Fact]
    public void Generate_WithTooFewStaff_FailsWithoutCalculating()
    {
        using var cli = new CliHarness(withStaff: false);

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("최소 6명", term.Errors);
        Assert.Equal(0, cli.EngineCalls);
    }

    [Fact]
    public void Generate_PreCheckFailure_ExplainsAndKeepsSavedRoster()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var before = cli.Revision(2026, 5);
        using (var db = cli.Open())
        {
            // 한 팀 전원이 같은 날 쉬겠다고 하면 근무자가 없어 불가능하다.
            foreach (var staff in db.GetAllStaff().Where(s => s.TeamId == 1))
            {
                db.SetWantedOff(staff.Id, 2026, 5, 6);
            }
        }

        var (code, term) = cli.Run("generate", Month, "--replace");

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("조건이 갖춰지지 않았습니다", term.Errors);
        Assert.Equal(1, cli.EngineCalls);
        Assert.Equal(before, cli.Revision(2026, 5));
    }

    [Fact]
    public void Generate_ExistingMonth_NonInteractiveRefusesUnlessReplace()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var before = cli.Revision(2026, 5);

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Declined, code);
        Assert.Contains("--replace", term.Errors);
        Assert.Equal(1, cli.EngineCalls); // 거절은 계산하기 전에 한다.
        Assert.Equal(before, cli.Revision(2026, 5));

        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month, "--replace").Code);
        Assert.Equal(2, cli.EngineCalls);
        Assert.NotEqual(before, cli.Revision(2026, 5));
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData("예", true)]
    [InlineData("n", false)]
    [InlineData("", false)]
    [InlineData("글쎄", false)]
    public void Generate_ExistingMonth_InteractiveAsksBeforeCalculating(string answer, bool replaced)
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var before = cli.Revision(2026, 5);

        var (code, term) = cli.Run([answer], "generate", Month);

        Assert.Contains("이미 저장되어 있습니다", term.Errors);
        Assert.Equal(replaced ? ExitCode.Ok : ExitCode.Declined, code);
        Assert.Equal(replaced ? 2 : 1, cli.EngineCalls);
        Assert.Equal(replaced, before != cli.Revision(2026, 5));
    }

    [Fact]
    public void Generate_NoSolution_SavesNothingAndKeepsSavedRoster()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var before = cli.Revision(2026, 5);
        cli.Engine = (_, _, _) => new ScheduleResult { IsFeasible = false, ErrorMessage = "규칙을 모두 지키는 근무표가 없습니다.", DiagnosticBottlenecks = ["김간호 5일 희망 휴무와 부딪힙니다"] };

        var (code, term) = cli.Run("generate", Month, "--replace");

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("규칙을 모두 지키는 근무표가 없습니다", term.Errors);
        Assert.Contains("김간호 5일 희망 휴무와 부딪힙니다", term.Errors);
        Assert.Contains("저장된 근무표는 그대로입니다", term.Errors);
        Assert.Equal(before, cli.Revision(2026, 5));
    }

    [Fact]
    public void Generate_NoSolutionAndInputChangedWhileCalculating_ReportsChangeInsteadOfStaleReasons()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var before = cli.Revision(2026, 5);
        cli.Engine = (_, _, _) =>
        {
            using var other = cli.Open(); // 계산하는 동안 앱에서 희망 휴무를 넣은 것과 같다.
            other.SetWantedOff(1, 2026, 5, 20);
            return new ScheduleResult { IsFeasible = false, ErrorMessage = "낡은 이유", DiagnosticBottlenecks = ["낡은 원인"] };
        };

        var (code, term) = cli.Run("generate", Month, "--replace");

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("희망 휴무", term.Errors);
        Assert.DoesNotContain("낡은", term.Errors);
        Assert.Contains("저장된 근무표를 그대로 보여 줍니다", term.Errors);
        Assert.DoesNotContain("저장된 근무표는 그대로입니다", term.Errors);
        Assert.Equal(before, cli.Revision(2026, 5));
    }

    [Fact]
    public void Generate_NoSolutionAndTeamRenamedWhileCalculating_ReportsChange()
    {
        using var cli = new CliHarness();
        cli.Engine = (_, _, _) =>
        {
            using var other = cli.Open();
            Assert.Null(other.RenameTeam(1, "새 팀 이름"));
            return new ScheduleResult { IsFeasible = false, ErrorMessage = "낡은 이유", DiagnosticBottlenecks = ["- 낡은 원인"] };
        };

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("팀", term.Errors);
        Assert.DoesNotContain("낡은", term.Errors);
    }

    [Fact]
    public void Generate_NoSolutionWithoutChange_PrintsEachCauseWithOneDash()
    {
        using var cli = new CliHarness();
        cli.Engine = (_, _, _) => new ScheduleResult { IsFeasible = false, ErrorMessage = "이유", DiagnosticBottlenecks = ["- 원인 하나", "원인 둘"] };

        var (_, term) = cli.Run("generate", Month);

        Assert.Contains("  - 원인 하나", term.Errors);
        Assert.Contains("  - 원인 둘", term.Errors);
        Assert.DoesNotContain("- - ", term.Errors);
    }

    [Theory]
    [InlineData("0001-01")]
    [InlineData("9999-12")]
    public void MonthsWhoseNeighbourIsOutOfDateRange_AreUsageErrors(string month)
    {
        using var cli = new CliHarness();
        string file = Path.Combine(cli.Folder, "x.xlsx");
        File.WriteAllText(file, "x");

        foreach (string[] args in new string[][] { ["generate", month], ["check", month], ["export", month], ["import", month, file], ["staff", month] })
        {
            var (code, term) = cli.Run(args);
            Assert.True(ExitCode.Usage == code, $"{args[0]} {month}: {code}");
            Assert.Contains("범위", term.Errors);
        }
    }

    [Theory]
    [InlineData("0001-02")]
    [InlineData("9999-11")]
    public void MonthsNextToTheEdge_DoNotThrow(string month)
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Failed, cli.Run("check", month).Code);
        Assert.Equal(ExitCode.Failed, cli.Run("export", month).Code);
    }

    [Fact]
    public void Generate_ResultThatBreaksHardRules_IsNotSaved()
    {
        using var cli = new CliHarness();
        cli.Engine = (request, _, _) => new ScheduleResult
        {
            Year = request.Year,
            Month = request.Month,
            IsFeasible = true,
            // 모두 밤 근무인 근무표는 하드 제약을 어긴다.
            Assignments = request.WorkingStaff.ToDictionary(s => s.Id, _ => Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Night)),
        };

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("근무 규칙을", term.Errors);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public void Generate_InputChangedWhileCalculating_IsNotSaved()
    {
        using var cli = new CliHarness();
        cli.Engine = (request, progress, token) =>
        {
            var result = CliTestRosters.Generate(request, progress, token);
            using var other = cli.Open(); // 계산하는 동안 앱에서 희망 휴무를 넣은 것과 같다.
            other.SetWantedOff(1, 2026, 5, 20);
            return result;
        };

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("희망 휴무", term.Errors);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public void Generate_OnlyTheOffOnlyCarryoverFlagChangedWhileCalculating_IsNotSaved()
    {
        using var cli = new CliHarness();
        // 4월: 1번 직원이 20·21일 밤 근무 뒤 월말까지 휴무만 이어졌다(휴무 이틀 이상, 마지막 4일은 휴무).
        using (var app = cli.Open())
        {
            app.ReplaceSavedSchedule(2026, 4, new() { [1] = new() { [20] = ShiftCodes.Night, [21] = ShiftCodes.Night } });
        }

        cli.Engine = (request, progress, token) =>
        {
            Assert.True(request.Carryover[1].OffOnlySinceLastNightAtMonthEnd);
            var result = CliTestRosters.Generate(request, progress, token);
            using var other = cli.Open(); // 계산하는 동안 4월 25일에 낮 근무가 들어갔다: 연속 근무, 밤 근무, 휴무 일수, 마지막 4일은 그대로이고 휴무만 이어졌는지만 달라진다.
            other.ReplaceSavedSchedule(2026, 4, new() { [1] = new() { [20] = ShiftCodes.Night, [21] = ShiftCodes.Night, [25] = ShiftCodes.Day } });
            return result;
        };

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("전월", term.Errors);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public void Generate_SavedByAppWhileCalculating_KeepsAppsRoster()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var fromApp = Enumerable.Range(1, 10).ToDictionary(id => (uint)id, _ => Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Day));
        cli.Engine = (request, progress, token) =>
        {
            var result = CliTestRosters.Generate(request, progress, token);
            using var app = cli.Open(); // 앱이 먼저 같은 달을 저장했다.
            app.ReplaceSavedSchedule(2026, 5, fromApp.ToDictionary(p => p.Key, p => new Dictionary<int, string>(p.Value)));
            return result;
        };

        var (code, term) = cli.Run("generate", Month, "--replace");

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("다른 곳에서 2026년 5월 근무표가 바뀌어", term.Errors);
        var kept = cli.Saved(2026, 5);
        Assert.Equal(fromApp.Count, kept.Count);
        Assert.All(fromApp, p => Assert.Equal(p.Value, kept[p.Key]));
    }

    [Fact]
    public void Generate_Interrupt_WithoutRosterFound_SavesNothing()
    {
        using var cli = new CliHarness();
        FakeTerminal? term = null;
        cli.Engine = (request, _, token) =>
        {
            term!.PressInterrupt();
            Assert.True(token.IsCancellationRequested);
            return new ScheduleResult { IsFeasible = false, StoppedByUser = true };
        };
        term = FakeTerminal.Piped();
        int code = CliApp.Run(["generate", Month], term, () => new CliContext(cli.Open(), term) { Generate = cli.Engine });

        Assert.Equal(ExitCode.Declined, code);
        Assert.Contains("생성을 취소했습니다", term.Errors);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData("n", false)]
    public void Generate_Interrupt_WithRosterFound_AsksWhetherToSave(string answer, bool saved)
    {
        using var cli = new CliHarness();
        var term = FakeTerminal.Answering(answer);
        Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> engine = (request, progress, token) =>
        {
            var found = CliTestRosters.Generate(request, progress, CancellationToken.None);
            term.PressInterrupt();
            found.StoppedByUser = true;
            return found;
        };

        int code = CliApp.Run(["generate", Month], term, () => new CliContext(cli.Open(), term) { Generate = engine, Today = () => new DateTime(2026, 4, 20) });

        Assert.Equal(saved ? ExitCode.Ok : ExitCode.Declined, code);
        Assert.Contains("지금까지 찾은 근무표", term.Errors);
        Assert.Equal(saved, cli.Saved(2026, 5).Count > 0);
        if (saved)
        {
            using var db = cli.Open();
            Assert.Equal(ScheduleStopReason.StoppedByUser, db.GetSavedRosterInfo(2026, 5)!.StopReason);
        }
    }

    [Fact]
    public void Generate_Interrupt_NonInteractive_DoesNotSavePartialResult()
    {
        using var cli = new CliHarness();
        var term = FakeTerminal.Piped();
        Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> engine = (request, progress, token) =>
        {
            var found = CliTestRosters.Generate(request, progress, CancellationToken.None);
            term.PressInterrupt();
            found.StoppedByUser = true;
            return found;
        };

        int code = CliApp.Run(["generate", Month], term, () => new CliContext(cli.Open(), term) { Generate = engine });

        Assert.Equal(ExitCode.Declined, code);
        Assert.Contains("저장하지 않았습니다", term.Errors);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public void Generate_SecondInterrupt_ForcesExit()
    {
        using var cli = new CliHarness();
        var term = FakeTerminal.Piped();
        int? forced = null;
        Func<ScheduleRequest, Action<ScheduleProgress>, CancellationToken, ScheduleResult> engine = (_, _, _) =>
        {
            term.PressInterrupt();
            term.PressInterruptAgain();
            return new ScheduleResult { IsFeasible = false, StoppedByUser = true };
        };

        CliApp.Run(["generate", Month], term, () => new CliContext(cli.Open(), term) { Generate = engine, ForceExit = code => forced = code });

        Assert.Equal(130, forced);
        Assert.False(term.HandlerInstalled); // 끝난 뒤에는 원래 Ctrl+C 동작으로 돌아간다.
    }

    [Fact]
    public async Task Generate_Interrupt_WhileErrorOutputBlocked_StillCancels()
    {
        using var cli = new CliHarness();
        var err = new GatedErrWriter();
        var term = new FakeTerminal(err);
        var engineStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cli.Engine = (request, progress, token) =>
        {
            engineStarted.SetResult();
            using var reg = token.Register(() => cancelled.TrySetResult());
            var result = CliTestRosters.Generate(request, progress, CancellationToken.None);
            // 소비자가 읽지 않는 파이프처럼, 진행 줄을 쓰다가 막힌다.
            err.Hold();
            progress(new ScheduleProgress { Assignments = result.Assignments, SolutionCount = 1 });
            Assert.True(cancelled.Task.Wait(TimeSpan.FromSeconds(10)), "첫 Ctrl+C가 계산 취소를 전달해야 한다.");
            err.Release();
            return new ScheduleResult { IsFeasible = false, StoppedByUser = true };
        };

        var run = Task.Run(() => CliApp.Run(["generate", Month], term, () => new CliContext(cli.Open(), term) { Generate = cli.Engine }));
        await engineStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await err.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10)); // 진행 줄이 쓰기에서 막혔다.
        term.PressInterrupt();

        Assert.Equal(ExitCode.Declined, await run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("생성을 취소했습니다", term.Errors);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public async Task Generate_ErrorOutputThrows_RunStillFinishes()
    {
        // 출력이 망가져 쓰기마다 예외를 던져도, 안내 스레드가 예외를 밖으로 던지면 과정 전체가 함께 끝난다.
        // 끝나지 않고 명령이 제 결과 코드까지 가는지 확인한다.
        using var cli = new CliHarness();
        var term = new FakeTerminal(new ThrowingErrWriter());
        cli.Engine = (request, progress, _) =>
        {
            var result = CliTestRosters.Generate(request, progress, CancellationToken.None);
            progress(new ScheduleProgress { Assignments = result.Assignments, SolutionCount = 1 });
            return new ScheduleResult { IsFeasible = true, Assignments = result.Assignments, Seed = result.Seed };
        };

        var run = Task.Run(() => CliApp.Run(["generate", Month], term, () => new CliContext(cli.Open(), term) { Generate = cli.Engine }));

        int code = await run.WaitAsync(TimeSpan.FromSeconds(15)); // 끝나지 않으면 TimeoutException으로 끝난다.
        Assert.Equal(ExitCode.Ok, code);
        Assert.NotEmpty(cli.Saved(2026, 5));
    }

    [Fact]
    public async Task Generate_ErrorOutputThrows_DuringInterrupt_StillCancels()
    {
        // 출력이 예외를 던지는 가운데 Ctrl+C를 눌러도 취소는 그대로 전달되고 저장하지 않는다.
        using var cli = new CliHarness();
        var term = new FakeTerminal(new ThrowingErrWriter());
        var engineStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cli.Engine = (request, progress, token) =>
        {
            engineStarted.SetResult();
            using var reg = token.Register(() => cancelled.TrySetResult());
            var result = CliTestRosters.Generate(request, progress, CancellationToken.None);
            term.PressInterrupt();
            progress(new ScheduleProgress { Assignments = result.Assignments, SolutionCount = 1 });
            Assert.True(cancelled.Task.Wait(TimeSpan.FromSeconds(10)), "첫 Ctrl+C가 계산 취소를 전달해야 한다.");
            return new ScheduleResult { IsFeasible = false, StoppedByUser = true };
        };

        var run = Task.Run(() => CliApp.Run(["generate", Month], term, () => new CliContext(cli.Open(), term) { Generate = cli.Engine }));
        await engineStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        int code = await run.WaitAsync(TimeSpan.FromSeconds(15)); // 끝나지 않으면 TimeoutException으로 끝난다.
        Assert.Equal(ExitCode.Declined, code);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public async Task Generate_Interrupt_QueuedProgressIsDiscardedWhenFinished()
    {
        // 계산이 끝나면 아직 오류 출력에 쓰지 못한 진행 줄은 버린다. 결과 뒤에 오래된 진행 줄이 이어서 남으면
        // 지금 계산의 진행 상황으로 오해한다. 막힌 쓰기를 풀 때까지 기다리지도 않는다(두 번째 Ctrl+C의 길).
        using var cli = new CliHarness();
        var err = new GatedErrWriter(TimeSpan.FromSeconds(0.3)); // 막힌 쓰기는 곧 스스로 풀린다(한 줄이 몇 번의 쓰기로 이루어져도 짧게 유지한다).
        var term = new FakeTerminal(err);
        var engineStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var postProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cli.Engine = (request, progress, token) =>
        {
            engineStarted.SetResult();
            using var reg = token.Register(() => cancelled.TrySetResult());
            err.Hold(); // 소비자가 읽지 않는 파이프처럼 진행 줄을 쓰다가 막아 둔다.
            var assignments = request.WorkingStaff.ToDictionary(
                s => s.Id, s => new Dictionary<int, string> { [1] = ShiftCodes.Day });
            progress(new ScheduleProgress { Assignments = assignments, SolutionCount = 1 }); // 안내 스레드가 이 줄을 쓰다가 막힌다.
            Assert.True(postProgress.Task.Wait(TimeSpan.FromSeconds(10)), "시험의 진행 신호를 기다리지 못했다.");
            Assert.True(cancelled.Task.Wait(TimeSpan.FromSeconds(10)), "첫 Ctrl+C가 계산 취소를 전달해야 한다.");
            return new ScheduleResult { IsFeasible = false, StoppedByUser = true }; // 쓰기가 막힌 채로 계산이 끝난다.
        };

        var run = Task.Run(() => CliApp.Run(["generate", Month], term, () => new CliContext(cli.Open(), term) { Generate = cli.Engine }));
        await engineStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await err.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10)); // 진행 줄이 쓰기에서 막혔다.
        term.PressInterrupt(); // 첫 Ctrl+C: 취소를 먼저 전달하고, 안내 줄은 막힌 쓰기 뒤에 쌓인다.
        postProgress.SetResult();

        int code = await run.WaitAsync(TimeSpan.FromSeconds(30)); // 막힌 쓰기가 스스로 풀리는 0.3초를 포함한다.
        Assert.Equal(ExitCode.Declined, code);
        // 명령은 진행 줄을 쓰는 스레드가 끝나기를 기다린 뒤에야 끝나므로, 이 시점의 오류 출력이 최종이다.
        // 뒤늦게 쓰는 일은 없다.
        string errors = term.Errors;
        await Task.Delay(500);
        Assert.Equal(errors, term.Errors);

        // 막힌 동안 쓰던 진행 줄은 남고, 그 뒤에 쌓였던 줄(멈추는 중 안내)은 버려져 결과 뒤에 남지 않는다.
        // 마지막 안내는 결과여야 한다(오래된 진행 줄이 결과 뒤에 이어서 남으면 안 된다).
        Assert.Contains("더 공정한 근무표를 찾는 중", errors, StringComparison.Ordinal);
        Assert.DoesNotContain("멈추는 중입니다", errors, StringComparison.Ordinal);
        string[] lines = [.. errors.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0)];
        Assert.Equal("생성을 취소했습니다. 바뀐 것은 없습니다.", lines[^1]);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public async Task Generate_Interrupt_HandlerStaysInstalledWhileProgressWriterFinishes()
    {
        // 계산이 끝난 뒤에도 진행 출력 정리는 남아 있다: 쓰는 스레드가 막힌 쓰기 중이면 명령은 그 기다림에서
        // 멈춘다. 그 기다림 동안 Ctrl+C 처리가 아직 설치되어 있어야 첫 Ctrl+C가 조용히 지나가고(취소할 계산도,
        // 남을 안내도 없다), 두 번째가 바로 끝내는 길이 된다. 처리를 먼저 닫아 버리면 막힌 기다림에서 벗어날 길이 없다.
        using var cli = new CliHarness();
        var err = new GatedErrWriter(); // 스스로 풀리지 않는 막힌 쓰기. 시험이 풀어 준다.
        var term = new FakeTerminal(err);
        var engineStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engineCanReturn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int? forced = null;
        cli.Engine = (request, progress, _) =>
        {
            engineStarted.SetResult();
            var assignments = request.WorkingStaff.ToDictionary(
                s => s.Id, s => new Dictionary<int, string> { [1] = ShiftCodes.Day });
            err.Hold();
            progress(new ScheduleProgress { Assignments = assignments, SolutionCount = 1 }); // 안내 스레드가 이 줄을 쓰다가 막힌다.
            // 쓰는 스레드가 막힌 쓰기에 들어갔음을 시험이 확인한 뒤에만 돌아온다. 그래야 계산이 끝난 뒤의
            // 정리(Dispose)가 쓰는 스레드를 기다리는 상태가 확실하다.
            Assert.True(engineCanReturn.Task.Wait(TimeSpan.FromSeconds(10)), "시험의 통과 신호를 기다리지 못했다.");
            return new ScheduleResult { IsFeasible = false, StoppedByUser = true }; // 쓰기가 막힌 채로 계산이 끝난다.
        };

        var run = Task.Run(() => CliApp.Run(["generate", Month], term, () => new CliContext(cli.Open(), term) { Generate = cli.Engine, ForceExit = code => forced = code }));
        await engineStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await err.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10)); // 안내 스레드가 쓰기에서 막혔다.
        engineCanReturn.SetResult();
        await Task.Delay(1_000); // 계산은 곧 끝나고, 명령은 막힌 쓰기 뒤의 정리에서 기다린다.

        Assert.False(run.IsCompleted, "쓰는 스레드가 막힌 쓰기 중인 동안에는 명령이 끝나지 않는다.");
        Assert.True(term.HandlerInstalled, "정리를 기다리는 동안에도 Ctrl+C 처리가 설치되어 있어야 한다.");
        term.PressInterrupt(); // 기다림 중의 첫 Ctrl+C: 예외도 멈춤도 없이 조용히 지나간다.
        Assert.False(run.IsCompleted);
        term.PressInterruptAgain(); // 두 번째 Ctrl+C: 바로 끝내는 길이다.
        Assert.Equal(130, forced);

        err.Release(); // 막힌 쓰기를 풀면 명령이 마저 진행된다.
        int code = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ExitCode.Declined, code);
        Assert.Contains("생성을 취소했습니다", term.Errors, StringComparison.Ordinal);
        Assert.DoesNotContain("멈추는 중입니다", term.Errors, StringComparison.Ordinal); // 기다림 중에 쌓으려던 안내는 버려진다.
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public async Task BackgroundNotice_Dispose_DropsQueuedLinesAndWaitsForInFlightWrite()
    {
        // 끝내기는 큐에 남은 줄을 버리고, 지금 쓰기 중인 줄이 끝나기를 기다린 뒤에야 끝난다. 꺼낸 줄을 쓰기 직전에
        // 두고 끝내기와 겨주던 창(꺼냄·살핌·쓰기 사이)이 있으면 오래된 줄이 결과 뒤에 남으므로, 그 세 동작을 한
        // 덩어리로 잠근다. 그래서 기다림이 끝난 뒤에는 이 클래스가 오류 출력에 새로 쓰는 일이 없다.
        var err = new GatedErrWriter(); // 스스로 풀리지 않는 막힌 쓰기. 시험이 풀어 준다.
        var term = new FakeTerminal(err);
        var notice = new GenerateCommand.BackgroundNotice(term);
        err.Hold();
        notice.Post("쓰다가 막은 줄"); // 안내 스레드가 이 줄을 쓰다가 막힌다.
        await err.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        notice.Post("큐에 남은 줄");

        var dispose = Task.Run(notice.Dispose);
        await Task.Delay(500);
        Assert.False(dispose.IsCompleted, "쓰는 스레드가 막힌 쓰기 중이면 기다려야 한다.");

        err.Release();
        await dispose.WaitAsync(TimeSpan.FromSeconds(10));
        string errors = term.Errors;
        Assert.Contains("쓰다가 막은 줄", errors, StringComparison.Ordinal); // 쓰기 중이던 줄은 남는다.
        Assert.DoesNotContain("큐에 남은 줄", errors, StringComparison.Ordinal); // 큐에 남았던 줄은 버려진다.

        // 기다림이 끝난 뒤에는 더는 쓰지 않는다.
        notice.Post("끝난 뒤의 줄");
        await Task.Delay(300);
        Assert.DoesNotContain("끝난 뒤의 줄", term.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void BackgroundNotice_PostAfterDispose_DropsQuietly()
    {
        // 끝낸 뒤에 쌓는 것(Ctrl+C 처리가 정리 뒤에도 살아 있는 동안 눌리는 경우)은 예외가 아니라 조용한 버림이다.
        var term = FakeTerminal.Piped();
        var notice = new GenerateCommand.BackgroundNotice(term);
        notice.Dispose();
        notice.Post("끝난 뒤의 줄");
        Assert.DoesNotContain("끝난 뒤의 줄", term.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BackgroundNotice_PostWhileDisposing_NeverThrows()
    {
        // 끝내기(CompleteAdding)와 동시에 여러 스레드가 줄을 쌓아도 예외로 끝나지 않는다. TryAdd가 끝내기와
        // 겨주다가 이겨 CompleteAdding 뒤의 TryAdd가 되어도 조용히 버려야 한다.
        var notice = new GenerateCommand.BackgroundNotice(FakeTerminal.Piped());
        var posters = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 2000; i++)
            {
                notice.Post($"줄 {i}");
            }
        })).ToArray();
        var dispose = Task.Run(notice.Dispose);

        await Task.WhenAll([.. posters, dispose]).WaitAsync(TimeSpan.FromSeconds(30));
        notice.Post("끝난 뒤의 줄"); // 끝난 뒤에도 예외가 아니다.
    }

    [Fact]
    public async Task Generate_Interrupt_RealProcess_BlockedErrorOutput_StillCancels()
    {
        // 실제 하위 프로세스에서 다시 본다(문제 #55의 재현과 같다). 표준 오류를 소비자가 읽지 않는 파이프에
        // 연결해 가득 채운 뒤 실제 SIGINT를 보낸다. 계산만 정해 둔 동작으로 바꿔 끼우고 터미널, Ctrl+C 처리,
        // 진행 줄 출력, 명령 흐름, 종료 코드는 실제 명령줄 코드다(tests/CliInterruptProbe 설명 참고).
        // 실제 신호와 파이프(FIONREAD)가 필요하므로 Linux에서만 돌린다. macOS arm64는 가변 인자인 ioctl을 고정 인자 P/Invoke로
        // 부르면 인자를 잘못 읽고, BSD의 FIONREAD는 파이프 쓰기 쪽 내용을 알려 주지 않을 수 있다.
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string appHost = Path.Combine(AppContext.BaseDirectory, "CliInterruptProbe");
        string dll = appHost + ".dll";
        Assert.True(File.Exists(appHost) || File.Exists(dll), "탐침 실행 파일이 시험 출력에 함께 놓여 있어야 합니다.");

        var launch = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (File.Exists(appHost))
        {
            launch.FileName = appHost;
        }
        else
        {
            launch.FileName = "dotnet";
            launch.ArgumentList.Add(dll);
        }

        using var probe = new Process { StartInfo = launch };
        probe.Start();
        string output;
        string errors;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            output = await probe.StandardOutput.ReadToEndAsync().WaitAsync(limit.Token);
            errors = await probe.StandardError.ReadToEndAsync().WaitAsync(limit.Token);
            await probe.WaitForExitAsync(limit.Token);
        }
        finally
        {
            if (!probe.HasExited)
            {
                probe.Kill();
                probe.WaitForExit();
            }
        }

        Assert.True(
            probe.ExitCode == 0,
            $"탐침이 실패했습니다(종료 코드 {probe.ExitCode}).\n표준 출력:\n{output}\n표준 오류:\n{errors}");
        Assert.Contains("PASS: 첫", output, StringComparison.Ordinal);
        Assert.Contains("PASS: 두 번째", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_NoSavedRoster_Fails()
    {
        using var cli = new CliHarness();

        var (code, term) = cli.Run("check", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("저장되어 있지 않습니다", term.Errors);
    }

    [Fact]
    public void Check_ReportsHardViolationsAndFails()
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            // 직원 1이 한 달 내내 밤 근무인 근무표.
            db.ReplaceSavedSchedule(2026, 5, new() { [1] = Enumerable.Range(1, 31).ToDictionary(d => d, _ => ShiftCodes.Night) });
        }

        var (code, term) = cli.Run("check", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("[규칙 위반", term.Output);
        Assert.Contains("김수간 (L1)", term.Output);
    }

    // 2.1.0이 더한 하드 제약(밤 근무 묶음 사이 근무일, 밤 7회)을 어기는 손으로 만든 근무표: 1일 N, 4~6일 N, 9~11일 N, 14일 N(밤 8회, 묶음 사이에 휴무만 있다).
    private static Dictionary<uint, Dictionary<int, string>> NewRuleBreakingRoster(int days = 31)
    {
        int[] nights = [1, 4, 5, 6, 9, 10, 11, 14];
        return Enumerable.Range(1, 10).ToDictionary(
            id => (uint)id,
            id => Enumerable.Range(1, days).ToDictionary(d => d, d => id == 2 && nights.Contains(d) ? ShiftCodes.Night : ShiftCodes.Off));
    }

    private static bool HasNewRuleWarning(string text) =>
        text.Contains(RosterValidator.NightGapRule) || text.Contains(RosterValidator.NightCapRule);

    [Theory]
    [InlineData("abc123", false)] // 2.0.0이 저장한 근무표(접두사 없는 지문)
    [InlineData(null, false)] // 부가 정보가 없는 근무표
    [InlineData("v2", true)] // 2.1.0 이후의 근무표(지금 방식의 지문)
    public void Check_NewRulesApplyOnlyToRostersMadeBy210OrLater(string? fingerprint, bool shown)
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            var info = fingerprint is null ? null : new SavedRosterInfoEntity
            {
                MadeOn = "2026-04-20",
                Origin = RosterOrigin.Generated,
                Fingerprint = fingerprint == "v2" ? RosterFingerprint.Compute(2026, 5, db.GetAllStaff(), db.GetTeams()) : fingerprint,
            };
            db.ReplaceSavedSchedule(2026, 5, NewRuleBreakingRoster(), info);
        }

        var (_, check) = cli.Run("check", Month);

        Assert.Equal(shown, HasNewRuleWarning(check.Output));
    }

    [Fact]
    public void Import_In210_ChecksTheImportedRosterWithTheNewRules()
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            // 2.0.0이 저장한 4월 근무표를 내보낸 파일이라도, 2.1.0에서 불러오면 새 근무표라 새 규칙으로 검사한다.
            db.ReplaceSavedSchedule(2026, 4, NewRuleBreakingRoster(30), new SavedRosterInfoEntity { MadeOn = "2026-03-20", Fingerprint = "abc123" });
        }

        string file = Path.Combine(cli.Folder, "legacy.xlsx");
        var exported = cli.Run("export", "2026-04", file);
        Assert.True(exported.Code == ExitCode.Ok, exported.Term.Errors + exported.Term.Output);
        Assert.False(HasNewRuleWarning(cli.Run("check", "2026-04").Term.Output));

        var (importCode, import) = cli.Run("import", "2026-06", file);

        Assert.Equal(ExitCode.Ok, importCode);
        Assert.Contains("확인할 내용", import.Output);
        using var db2 = cli.Open();
        Assert.Equal(RosterRuleSet.Current, RosterRuleSets.For(db2.GetSavedRosterInfo(2026, 6)));
        Assert.True(HasNewRuleWarning(cli.Run("check", "2026-06").Term.Output));
    }

    [Fact]
    public void Generate_RefusesARosterThatOnlyTheNewRulesBreak_AndSavesNothing()
    {
        // 규칙을 지키는 근무표에서 같은 팀 두 사람의 하루 근무를 맞바꿔, 2.0.0 규칙으로는 통과하고 새 규칙으로만 어기는 근무표를 만든다.
        using var cli = new CliHarness();
        int Hard(ScheduleRequest r, Dictionary<uint, Dictionary<int, string>> a, RosterRuleSet rules) =>
            RosterValidator.ValidateRoster(r.Year, r.Month, r.StaffMembers, a, rules, r.WantedRequests, r.LeaderNightDelegates, r.Carryover, r.Teams).Count(w => w.IsHardViolation);
        bool found = false;
        cli.Engine = (request, progress, token) =>
        {
            var result = CliTestRosters.Generate(request, progress, token);
            var people = request.StaffMembers.Where(s => s.Role != NurseRole.Leader).ToList();
            foreach (var a in people)
            {
                foreach (var b in people.Where(s => s.Id > a.Id && s.TeamId == a.TeamId))
                {
                    for (int d = 1; d <= 31 && !found; d++)
                    {
                        var copy = result.Assignments.ToDictionary(p => p.Key, p => new Dictionary<int, string>(p.Value));
                        (copy[a.Id][d], copy[b.Id][d]) = (copy[b.Id][d], copy[a.Id][d]);
                        if (Hard(request, copy, RosterRuleSet.Legacy) == 0 && Hard(request, copy, RosterRuleSet.Current) > 0)
                        {
                            result.Assignments = copy;
                            found = true;
                        }
                    }
                }
            }

            return result;
        };

        var (code, _) = cli.Run("generate", Month);

        Assert.True(found, "2.0.0 규칙으로만 통과하는 근무표를 찾지 못했습니다.");
        Assert.Equal(ExitCode.Failed, code);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public void Check_NeverChangesTheSavedRoster()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var before = cli.Revision(2026, 5);

        cli.Run("check", Month);
        cli.Run("check", "2026-04");

        Assert.Equal(before, cli.Revision(2026, 5));
        Assert.Empty(cli.Saved(2026, 4));
    }

    [Fact]
    public void Export_WritesFileThatImportReadsBack()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var saved = cli.Saved(2026, 5);
        string file = Path.Combine(cli.Folder, "out.xlsx");

        var (code, term) = cli.Run("export", Month, file);

        Assert.Equal(ExitCode.Ok, code);
        Assert.True(File.Exists(file));
        Assert.Contains(Path.GetFullPath(file), term.Output);

        // 다른 달로 불러와도(같은 날 수) 같은 근무가 읽힌다.
        var (importCode, import) = cli.Run("import", "2026-07", file);
        Assert.Equal(ExitCode.Ok, importCode);
        Assert.Contains("직원 10명의 근무를 읽었습니다", import.Output);
        var imported = cli.Saved(2026, 7);
        Assert.Equal(saved.Keys.Order(), imported.Keys.Order());
        using var db = cli.Open();
        Assert.Equal(RosterOrigin.Imported, db.GetSavedRosterInfo(2026, 7)!.Origin);
    }

    [Fact]
    public void Export_DefaultName_GoesToWorkingDirectory()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);

        Assert.Equal(ExitCode.Ok, cli.Run("export", Month).Code);

        Assert.True(File.Exists(Path.Combine(cli.Folder, "근무표_2026-05.xlsx")));
    }

    [Fact]
    public void Export_WithoutSavedRoster_Fails()
    {
        using var cli = new CliHarness();

        var (code, term) = cli.Run("export", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("내보낼 스케줄이 없습니다", term.Errors);
        Assert.Empty(Directory.GetFiles(cli.Folder, "*.xlsx"));
    }

    [Fact]
    public void Export_ExistingFile_IsNeverOverwrittenWithoutConsent()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        string file = Path.Combine(cli.Folder, "out.xlsx");
        File.WriteAllText(file, "내 파일");

        var (refused, term) = cli.Run("export", Month, file);
        Assert.Equal(ExitCode.Declined, refused);
        Assert.Contains("--replace", term.Errors);
        Assert.Equal("내 파일", File.ReadAllText(file));

        Assert.Equal(ExitCode.Declined, cli.Run(["n"], "export", Month, file).Code);
        Assert.Equal("내 파일", File.ReadAllText(file));

        Assert.Equal(ExitCode.Ok, cli.Run(["y"], "export", Month, file).Code);
        Assert.NotEqual("내 파일", File.ReadAllText(file));

        File.WriteAllText(file, "내 파일");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file, "--replace").Code);
        Assert.NotEqual("내 파일", File.ReadAllText(file));
    }

    [Fact]
    public void Export_UnwritableFolder_FailsWithReason()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);

        var (code, term) = cli.Run("export", Month, Path.Combine(cli.Folder, "없는폴더", "out.xlsx"));

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("스케줄 파일을 저장하지 못했습니다", term.Errors);
    }

    [Fact]
    public void Import_MissingFile_FailsAndKeepsSavedRoster()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var before = cli.Revision(2026, 5);

        var (code, term) = cli.Run("import", Month, Path.Combine(cli.Folder, "없음.xlsx"), "--replace");

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("존재하지 않습니다", term.Errors);
        Assert.Equal(before, cli.Revision(2026, 5));
    }

    [Fact]
    public void Import_NotAnExcelFile_FailsAndKeepsSavedRoster()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var before = cli.Revision(2026, 5);
        string file = Path.Combine(cli.Folder, "text.xlsx");
        File.WriteAllText(file, "엑셀이 아닙니다");

        var (code, _) = cli.Run("import", Month, file, "--replace");

        Assert.Equal(ExitCode.Failed, code);
        Assert.Equal(before, cli.Revision(2026, 5));
    }

    [Fact]
    public void Import_ExistingMonth_AsksAndNeverReplacesWithoutConsent()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        string file = Path.Combine(cli.Folder, "out.xlsx");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file).Code);
        var before = cli.Revision(2026, 5);

        Assert.Equal(ExitCode.Declined, cli.Run("import", Month, file).Code);
        Assert.Equal(ExitCode.Declined, cli.Run(["n"], "import", Month, file).Code);
        Assert.Equal(before, cli.Revision(2026, 5));

        Assert.Equal(ExitCode.Ok, cli.Run(["y"], "import", Month, file).Code);
        Assert.NotEqual(before, cli.Revision(2026, 5));
        using var db = cli.Open();
        Assert.Equal(RosterOrigin.Imported, db.GetSavedRosterInfo(2026, 5)!.Origin);
    }

    [Fact]
    public void Import_WrongMonth_IsRejected()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code); // 31일
        string file = Path.Combine(cli.Folder, "out.xlsx");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file).Code);

        var (code, term) = cli.Run("import", "2026-06", file); // 30일

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("다른 달의 파일", term.Errors);
        Assert.Empty(cli.Saved(2026, 6));
    }

    [Fact]
    public void Import_LastDayKnownChangesWhileAsking_StillSaves()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        string file = Path.Combine(cli.Folder, "out.xlsx");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file).Code);
        var before = cli.Revision(2026, 5);
        var (code, term) = cli.RunAfterAction("y", () =>
        {
            using var other = cli.Open();
            other.ReplaceSavedSchedule(2026, 4, new() { [2] = new() { [30] = ShiftCodes.Off } });
        }, "import", Month, file);
        Assert.Equal(ExitCode.Ok, code);
        Assert.DoesNotContain("전월 말 근무", term.Errors);
    }

    // 계산하는 동안 4월 30일 휴무가 저장되어 전월 마지막 날 근무를 알게 된다. 연속 근무, 밤 근무, 휴무 일수, 마지막 4일은 그대로다.
    private static (int Code, FakeTerminal Term) GenerateWhileLearningLastDay(CliHarness cli, uint staffId, bool feasible, params string[] extra)
    {
        cli.Engine = (request, progress, token) =>
        {
            var result = feasible
                ? CliTestRosters.Generate(request, progress, token)
                : new ScheduleResult { IsFeasible = false, ErrorMessage = "규칙을 모두 지키는 근무표가 없습니다.", DiagnosticBottlenecks = ["5월 3일에는 저녁 근무자를 채울 수 없습니다."] };
            using var other = cli.Open();
            other.ReplaceSavedSchedule(2026, 4, new() { [staffId] = new() { [30] = ShiftCodes.Off } });
            return result;
        };
        return cli.Run(["generate", Month, .. extra]);
    }

    [Fact]
    public void Generate_OnlyLastDayKnownChangedForAnExtraNightWorker_IsNotSaved()
    {
        using var cli = new CliHarness();
        var (code, term) = GenerateWhileLearningLastDay(cli, 2, feasible: true);
        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("전월", term.Errors);
        Assert.Empty(cli.Saved(2026, 5));
    }

    [Fact]
    public void Generate_OnlyLastDayKnownChangedForALeader_StillSaves()
    {
        using var cli = new CliHarness();
        var (code, term) = GenerateWhileLearningLastDay(cli, 1, feasible: true);
        Assert.Equal(ExitCode.Ok, code);
        Assert.DoesNotContain("전월", term.Errors);
        Assert.NotEmpty(cli.Saved(2026, 5));
    }

    [Fact]
public void Generate_OnlyLastDayKnownChangedForAWorkerLeftOutOfExtraNights_StillSaves()
    {
        using var cli = new CliHarness();
        uint extra;
        using (var db = cli.Open()) // 열 명만으로는 한 사람을 빼면 추가 밤 근무자가 모자라 팀마다 한 명을 더 등록한다.
        {
            Assert.Null(db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "여분간호", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 }));
            Assert.Null(db.AddStaff(new StaffMemberEntity { TenureMonths = 24, Name = "둘째간호", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 }));
            extra = db.GetAllStaff().Single(s => s.Name == "여분간호").Id;
        }

        var (code, term) = GenerateWhileLearningLastDay(cli, extra, feasible: true, "--exclude-night", "여분간호");
        Assert.True(code == ExitCode.Ok, term.Errors);
        Assert.NotEmpty(cli.Saved(2026, 5));
    }

    [Fact]
    public void Generate_OnlyLastDayKnownChangedWhenInfeasible_ReportsTheReasons()
    {
        using var cli = new CliHarness();
        var (code, term) = GenerateWhileLearningLastDay(cli, 2, feasible: false);
        Assert.Equal(ExitCode.Failed, code);
        Assert.DoesNotContain("전월", term.Errors);
        Assert.Contains("저녁 근무자를 채울 수 없습니다", term.Errors);
    }

    [Fact]
    public void Import_WantedOffRemovedWhileAsking_DoesNotSaveTheStaleRoster()
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            db.SetWantedOff(1, 2026, 5, 20); // 만든 근무표의 W와 희망 휴무가 짝이 되게 한다.
        }

        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        string file = Path.Combine(cli.Folder, "out.xlsx");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file).Code);
        var before = cli.Revision(2026, 5);

        // 묻는 동안 다른 인스턴스가 그 희망 휴무를 지운 것과 같다.
        var (code, term) = cli.RunAfterAction(
            "y", () =>
            {
                using var other = cli.Open();
                other.RemoveWantedOff(1, 2026, 5, 20);
            },
            "import", Month, file);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("불러오는 동안 희망 휴무가 바뀌어 저장하지 않았습니다.", term.Errors);
        Assert.Equal(before, cli.Revision(2026, 5));
        var saved = cli.Saved(2026, 5);
        Assert.Equal(ShiftCodes.WantedOff, saved[1][20]); // 짝이 있던 때의 W가 그대로다.
        using (var db = cli.Open())
        {
            Assert.Equal(RosterOrigin.Generated, db.GetSavedRosterInfo(2026, 5)!.Origin);
        }
    }

    [Fact]
    public void Import_WantedOffAddedWhileAsking_DoesNotSaveTheStaleRoster()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        string file = Path.Combine(cli.Folder, "out.xlsx");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file).Code);
        var before = cli.Revision(2026, 5);

        // 묻는 동안 다른 인스턴스가 희망 휴무를 새로 넣은 것과 같다.
        var (code, term) = cli.RunAfterAction(
            "y", () =>
            {
                using var other = cli.Open();
                other.SetWantedOff(1, 2026, 5, 20);
            },
            "import", Month, file);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("불러오는 동안 희망 휴무가 바뀌어 저장하지 않았습니다.", term.Errors);
        Assert.Equal(before, cli.Revision(2026, 5));
        var saved = cli.Saved(2026, 5);
        Assert.NotEqual(ShiftCodes.WantedOff, saved[1][20]); // 희망 휴무로 읽지 않은 날의 W는 저장하지 않는다.
    }

    [Fact]
    public void Import_WantedOffAddedWhileAskingAndRemovedBeforeTheLock_SavesWhatTheStartSnapshotSays()
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            db.SetWantedOff(1, 2026, 5, 20);
        }

        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        string file = Path.Combine(cli.Folder, "out.xlsx");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file).Code); // 파일의 W는 희망 휴무와 짝이다.
        using (var db = cli.Open())
        {
            db.RemoveWantedOff(1, 2026, 5, 20); // 가져오기를 시작할 때는 신청이 없다. 그래서 W는 휴무로 읽는다.
        }

        // 묻는 동안 희망 휴무가 생겼다가 잠금 직전에 사라진다. 잠금 안의 검사는 처음과 같으니 통과하지만,
        // 저장하는 근무표는 처음 입력으로 만든 것이어야 한다(신청이 없는 날에 W가 남으면 안 된다).
        var (code, term) = cli.RunAfterAction(
            "y",
            () =>
            {
                using var other = cli.Open();
                other.SetWantedOff(1, 2026, 5, 20);
            },
            () =>
            {
                using var other = cli.Open();
                other.RemoveWantedOff(1, 2026, 5, 20);
            },
            "import", Month, file);

        Assert.Equal(ExitCode.Ok, code);
        var saved = cli.Saved(2026, 5);
        Assert.Equal(ShiftCodes.Off, saved[1][20]);
        using var check = cli.Open();
        Assert.Empty(check.GetWantedOffs(2026, 5));
    }

    [Fact]
    public void Import_ARetiredPersonsNameChangedBeforeTheLock_RefusesAndKeepsTheSavedRoster()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        string file = Path.Combine(cli.Folder, "out.xlsx");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file).Code);
        using (var db = cli.Open())
        {
            Assert.Null(db.RetireStaff(10, 2026, 4)); // 이 달에는 일하지 않지만 행을 맞추는 데 쓰는 직원.
        }

        var before = cli.Revision(2026, 5);
        var existing = cli.Saved(2026, 5);

        var (code, term) = cli.RunAfterAction(
            "y",
            () => { },
            () =>
            {
                using var other = cli.Open();
                var retired = other.GetAllStaff().First(s => s.Id == 10);
                retired.Name = "개명한 사람";
                Assert.Null(other.UpdateStaff(retired));
            },
            "import", Month, file);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("불러오는 동안 직원 정보가 바뀌어 저장하지 않았습니다.", term.Errors);
        Assert.Equal(before, cli.Revision(2026, 5));
        Assert.Equal(existing, cli.Saved(2026, 5));
    }

    [Fact]
    public void Import_WorkShiftOnAWantedOffDay_SavesItAndWarnsWithTheCell()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        string file = Path.Combine(cli.Folder, "out.xlsx");
        Assert.Equal(ExitCode.Ok, cli.Run("export", Month, file).Code); // 파일에는 1번 직원의 근무가 있다.
        var generated = cli.Saved(2026, 5)[1];
        int day = generated.First(p => ShiftCodes.IsWorking(p.Value)).Key;
        string work = generated[day];
        string name;
        using (var db = cli.Open())
        {
            name = db.GetAllStaff().First(s => s.Id == 1).Name;
            db.SetWantedOff(1, 2026, 5, day); // 근무가 있는 날을 나중에 희망 휴무로 신청했다.
        }

        var (code, term) = cli.Run(["y"], "import", Month, file);

        Assert.Equal(ExitCode.Ok, code);
        Assert.Equal(work, cli.Saved(2026, 5)[1][day]); // 막지 않고 저장했다.
        Assert.Contains($"희망 휴무인데 근무가 있는 칸: {name} {day}일 {work}", term.Output);
        Assert.Contains("확인할 내용", term.Output);
    }

    [Fact]
    public void Export_WorkShiftOnADayThatNowHasAWantedOff_WarnsOnStderrButStillWritesTheFile()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
        var generated = cli.Saved(2026, 5)[1];
        int day = generated.First(p => ShiftCodes.IsWorking(p.Value)).Key;
        string work = generated[day];
        string name;
        using (var db = cli.Open())
        {
            name = db.GetAllStaff().First(s => s.Id == 1).Name;
            db.SetWantedOff(1, 2026, 5, day); // 근무표를 만든 뒤에 신청했다.
        }

        string file = Path.Combine(cli.Folder, "out.xlsx");
        var (code, term) = cli.Run("export", Month, file);

        Assert.Equal(ExitCode.Ok, code);
        Assert.True(File.Exists(file));
        Assert.Contains($"경고: 희망 휴무로 신청한 날에 근무가 저장되어 있습니다(1칸): {name} {day}일 {work}", term.Errors);
        Assert.DoesNotContain("경고", term.Output);
    }

    [Fact]
    public void Export_WithoutAnyWantedOffClash_PrintsNoWarning()
    {
        using var cli = new CliHarness();
        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);

        var (code, term) = cli.Run("export", Month, Path.Combine(cli.Folder, "out.xlsx"));

        Assert.Equal(ExitCode.Ok, code);
        Assert.DoesNotContain("경고", term.Errors);
    }

    [Fact]
    public void Staff_ListsEveryoneOrOnlyThoseWorkingInTheMonth()
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            Assert.Null(db.RetireStaff(2, 2026, 3));
        }

        var all = cli.Run("staff");
        Assert.Equal(ExitCode.Ok, all.Code);
        Assert.Contains("직원 10명", all.Term.Output);
        Assert.Contains("이간호 (G1)", all.Term.Output);
        Assert.Contains("퇴사(2026-03까지 근무)", all.Term.Output);

        var may = cli.Run("staff", Month);
        Assert.Contains("직원 9명", may.Term.Output);
        Assert.DoesNotContain("이간호 (G1)", may.Term.Output);
    }

    [Fact]
    public void Staff_ShowsTheTenureMonths_OrADashWhenNotEntered()
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            var person = db.GetAllStaff().Single(s => s.Id == 2);
            person.TenureMonths = 38;
            Assert.Null(db.UpdateStaff(person));
            person = db.GetAllStaff().Single(s => s.Id == 3);
            person.TenureMonths = null;
            Assert.Null(db.UpdateStaff(person));
        }

        var output = cli.Run("staff").Term.Output;

        Assert.Contains("근속 월수", output);
        Assert.Contains("이간호 (G1)\t1팀\t일반\t38\t재직", output);
        Assert.Contains("박간호 (G2)\t1팀\t일반\t-\t재직", output);
    }

    [Fact]
    public void Generate_WhenAnExtraNightWorkerHasNoTenure_NamesThemAndDoesNotCalculate()
    {
        using var cli = new CliHarness();
        using (var db = cli.Open())
        {
            var person = db.GetAllStaff().Single(s => s.Id == 3);
            person.TenureMonths = null;
            Assert.Null(db.UpdateStaff(person));
        }

        var (code, term) = cli.Run("generate", Month);

        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("'박간호 (G2)'", term.Errors);
        Assert.Contains("근속 월수", term.Errors);
        Assert.Equal(0, cli.EngineCalls);

        // 근속 월수를 입력하면 만든다.
        using (var db = cli.Open())
        {
            var person = db.GetAllStaff().Single(s => s.Id == 3);
            person.TenureMonths = 24;
            Assert.Null(db.UpdateStaff(person));
        }

        Assert.Equal(ExitCode.Ok, cli.Run("generate", Month).Code);
    }

    [Fact]
    public void Staff_EmptyDatabase_SaysSo()
    {
        using var cli = new CliHarness(withStaff: false);

        var (code, term) = cli.Run("staff");

        Assert.Equal(ExitCode.Ok, code);
        Assert.Contains("등록된 직원이 없습니다", term.Output);
    }

    [Fact]
    public void VersionAndHelp_NeedNoDatabase()
    {
        var term = FakeTerminal.Piped();
        Assert.Equal(ExitCode.Ok, CliApp.Run(["version"], term, () => throw new InvalidOperationException("데이터베이스를 열면 안 됩니다")));
        Assert.Equal($"nurse-scheduler {AppVersion.Current}{Environment.NewLine}", term.Output); // 앱과 같은 버전이다.

        var help = FakeTerminal.Piped();
        Assert.Equal(ExitCode.Ok, CliApp.Run([], help, () => throw new InvalidOperationException()));
        Assert.Contains("generate <연-월>", help.Output);

        var one = FakeTerminal.Piped();
        Assert.Equal(ExitCode.Ok, CliApp.Run(["export", "--help"], one, () => throw new InvalidOperationException()));
        Assert.Contains("덮어쓸지 묻습니다", one.Output);
    }

    [Fact]
    public void UnknownCommand_IsAUsageError()
    {
        var term = FakeTerminal.Piped();

        Assert.Equal(ExitCode.Usage, CliApp.Run(["굽기"], term, () => throw new InvalidOperationException()));
        Assert.Contains("알 수 없는 명령", term.Errors);
    }

    [Fact]
    public void Questions_AreNeverAskedOnANonInteractiveInput()
    {
        var term = FakeTerminal.Piped();

        Assert.False(term.IsInteractive);
        Assert.False(term.Confirm("묻지 않아야 합니다"));
        Assert.Equal(string.Empty, term.Errors);
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData(" YES ", true)]
    [InlineData("네", true)]
    [InlineData("아니오", false)]
    [InlineData("yy", false)]
    public void Terminal_ReadsOnlyClearYesAsYes(string answer, bool yes) => Assert.Equal(yes, Terminal.IsYes(answer));

    [Fact]
    public void Terminal_WritesKoreanToItsWriterAsUtf8()
    {
        var buffer = new MemoryStream();
        var writer = new StreamWriter(buffer, new UTF8Encoding(false)) { AutoFlush = true };
        var term = new Terminal(writer, TextWriter.Null, TextReader.Null, interactive: false);

        term.Line("근무표");

        Assert.Equal("근무표" + Environment.NewLine, Encoding.UTF8.GetString(buffer.ToArray()));
    }
}
