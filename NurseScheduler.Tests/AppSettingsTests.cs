using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using SQLite.Framework;
using SQLite.Framework.Exceptions;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>저장되는 앱 설정: 기본값, 바로 적용, 다시 읽기, 읽을 수 없는 값, 저장 실패, 만들기에 반영. 솔버는 돌리지 않는다.</summary>
public class AppSettingsTests : IDisposable
{
    // 코어 수를 정해 두어 시험이 이 PC의 코어 수에 기대지 않게 한다.
    private const int Cores = 6;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"app_settings_{Guid.NewGuid():N}");
    private readonly string _dbPath;
    private DatabaseService _db;

    public AppSettingsTests()
    {
        Directory.CreateDirectory(_directory);
        _dbPath = Path.Combine(_directory, "settings.db");
        _db = TestRosters.OpenWithStaff(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private SettingsViewModel NewSettings() => new(_db, processorCount: Cores);

    private void Restart()
    {
        _db.Dispose();
        _db = TestRosters.OpenWithStaff(_dbPath);
    }

    // 열려 있는 데이터베이스는 그대로 두고 다른 연결로 표를 지워, 저장소가 거부하는 상황을 만든다.
    private void DropSettingsTableBehindTheApp()
    {
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build());
        raw.OpenConnection();
        raw.Execute("DROP TABLE AppSettingEntity");
    }

    // 열려 있는 데이터베이스는 그대로 두고 다른 연결로 문장을 실행한다.
    private void RawBehindTheApp(string statement)
    {
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build());
        raw.OpenConnection();
        raw.Execute(statement);
    }

    private void RawExecute(params string[] statements)
    {
        _db.Dispose();
        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build()))
        {
            raw.OpenConnection();
            foreach (string statement in statements)
            {
                raw.Execute(statement);
            }
        }

        _db = TestRosters.OpenWithStaff(_dbPath);
    }

    private static AppSettings Read(Dictionary<string, string> stored, int cores = Cores) => AppSettings.FromStored(stored, cores);

    // 기본값 ----------------------------------------------------------------

    [Fact]
    public void NewDatabase_HasDefaultsAndStoresNothing()
    {
        var vm = NewSettings();

        Assert.Equal(TableDensity.Auto, vm.TableDensity);
        Assert.Equal(FairnessEffort.Normal, vm.DefaultFairness);
        Assert.Null(vm.Workers);
        Assert.Null(vm.FixedSeed);
        Assert.Null(vm.FairnessBudget);
        Assert.False(vm.HasError);
        Assert.Empty(_db.GetSettings());
        Assert.Equal(AppSettings.Default, vm.Current);
    }

    [Fact]
    public void DefaultsMapToTheAutomaticGenerationOptions()
    {
        var options = AppSettings.Default.ToGenerationOptions();

        Assert.Equal(FairnessEffort.Normal, options.FairnessEffort);
        Assert.Null(options.Workers);
        Assert.Null(options.FixedSeed);
        Assert.Null(options.FairnessBudget);
        Assert.Empty(CpSatSolverSettings.Validate(options, Cores));
    }

    // 모르는 설정 ----------------------------------------------------------------

    [Fact]
    public void ADatabaseWithAnUnknownSetting_KeepsItAndIgnoresIt()
    {
        RawExecute("INSERT INTO AppSettingEntity (Name, Value) VALUES ('from-a-newer-version', 'x')");

        var vm = NewSettings();
        Assert.True(vm.SetDefaultFairness(FairnessEffort.Fast));

        Assert.Equal(AppSettings.Default with { DefaultFairness = FairnessEffort.Fast }, vm.Current);
        Assert.Equal("x", _db.GetSettings()["from-a-newer-version"]);
        Assert.True(vm.SetDefaultFairness(FairnessEffort.Normal));
        ResetAll(vm);
        Assert.Equal("x", _db.GetSettings()["from-a-newer-version"]);
    }

    private static void ResetAll(SettingsViewModel vm)
    {
        vm.ResetGenerationCommand.Execute(null);
    }

    // 저장과 다시 읽기 ----------------------------------------------------------------

    [Fact]
    public void ChangedSettings_AreStoredAndReadBackAfterARestart()
    {
        var vm = NewSettings();

        Assert.True(vm.SetTableDensity(TableDensity.Wide));
        Assert.True(vm.SetDefaultFairness(FairnessEffort.Thorough));
        Assert.True(vm.SetWorkers(4));
        Assert.True(vm.SetFixedSeed(-7));
        Assert.True(vm.SetFairnessBudget(2.5));

        // 바꾼 값은 곧바로 현재 값이다.
        var expected = new AppSettings
        {
            TableDensity = TableDensity.Wide,
            DefaultFairness = FairnessEffort.Thorough,
            Workers = 4,
            FixedSeed = -7,
            FairnessBudget = 2.5,
        };
        Assert.Equal(expected, vm.Current);

        Restart();

        Assert.Equal(expected, NewSettings().Current);
    }

    [Fact]
    public void ChangingTheDensity_NotifiesSoTheTableCanFollowAtOnce()
    {
        var vm = NewSettings();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.True(vm.SetTableDensity(TableDensity.Narrow));

        Assert.Contains(nameof(SettingsViewModel.TableDensity), changed);
        Assert.Equal(TableDensity.Narrow, vm.TableDensity);
    }

    [Fact]
    public void ChangingBackToTheDefault_RemovesTheStoredRow()
    {
        var vm = NewSettings();

        Assert.True(vm.SetWorkers(3));
        Assert.True(vm.SetWorkers(null));

        Assert.Empty(_db.GetSettings());
    }

    [Fact]
    public void SettingsOnlyChangeTheirOwnRow()
    {
        var vm = NewSettings();
        vm.SetWorkers(3);
        vm.SetFixedSeed(11);

        vm.SetWorkers(5);

        var stored = _db.GetSettings();
        Assert.Equal(2, stored.Count);
        Assert.Equal("5", stored[AppSettings.WorkersName]);
        Assert.Equal("11", stored[AppSettings.FixedSeedName]);
    }

    // 읽을 수 없는 저장 값 ----------------------------------------------------------------

    [Theory]
    [InlineData(AppSettings.TableDensityName, "huge")]
    [InlineData(AppSettings.TableDensityName, "")]
    [InlineData(AppSettings.TableDensityName, "WIDE")]
    [InlineData(AppSettings.DefaultFairnessName, "slow")]
    [InlineData(AppSettings.DefaultFairnessName, "2")]
    [InlineData(AppSettings.WorkersName, "0")]
    [InlineData(AppSettings.WorkersName, "-1")]
    [InlineData(AppSettings.WorkersName, "7")]
    [InlineData(AppSettings.WorkersName, "auto")]
    [InlineData(AppSettings.WorkersName, "2.5")]
    [InlineData(AppSettings.WorkersName, "99999999999")]
    [InlineData(AppSettings.FixedSeedName, "random")]
    [InlineData(AppSettings.FixedSeedName, "1.5")]
    [InlineData(AppSettings.FixedSeedName, "99999999999")]
    [InlineData(AppSettings.FairnessBudgetName, "0")]
    [InlineData(AppSettings.FairnessBudgetName, "0.009")]
    [InlineData(AppSettings.FairnessBudgetName, "600.5")]
    [InlineData(AppSettings.FairnessBudgetName, "NaN")]
    [InlineData(AppSettings.FairnessBudgetName, "Infinity")]
    [InlineData(AppSettings.FairnessBudgetName, "abc")]
    [InlineData(AppSettings.FairnessBudgetName, "1,5")]
    public void InvalidStoredValue_FallsBackToTheDefaultWithoutAnErrorOrRewriting(string name, string value)
    {
        RawExecute($"INSERT INTO AppSettingEntity (Name, Value) VALUES ('{name}', '{value}')");
        var before = _db.GetSettings();

        var vm = NewSettings();

        Assert.Equal(AppSettings.Default, vm.Current);
        Assert.False(vm.HasError);
        Assert.Equal(before, _db.GetSettings());
        Assert.Equal(value, _db.GetSettings()[name]);

        // 다른 설정을 바꿔도 읽을 수 없던 값은 그대로 두고, 그 설정을 사용자가 바꿀 때만 덮어쓴다.
        string other = name == AppSettings.TableDensityName ? AppSettings.DefaultFairnessName : AppSettings.TableDensityName;
        if (other == AppSettings.TableDensityName)
        {
            vm.SetTableDensity(TableDensity.Narrow);
        }
        else
        {
            vm.SetDefaultFairness(FairnessEffort.Fast);
        }

        Assert.Equal(value, _db.GetSettings()[name]);
    }

    [Fact]
    public void OneInvalidStoredValue_DoesNotSpoilTheOthers()
    {
        var settings = Read(new()
        {
            [AppSettings.TableDensityName] = "narrow",
            [AppSettings.DefaultFairnessName] = "slow",
            [AppSettings.WorkersName] = "4",
            [AppSettings.FixedSeedName] = "oops",
            [AppSettings.FairnessBudgetName] = "3",
        });

        Assert.Equal(new AppSettings
        {
            TableDensity = TableDensity.Narrow,
            DefaultFairness = FairnessEffort.Normal,
            Workers = 4,
            FixedSeed = null,
            FairnessBudget = 3,
        }, settings);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("6", 6)]
    [InlineData("7", null)]
    [InlineData("0", null)]
    public void StoredWorkers_FollowTheValidatedRangeOfThisComputer(string stored, int? expected)
    {
        Assert.Equal(expected, Read(new() { [AppSettings.WorkersName] = stored }, Cores).Workers);
    }

    [Fact]
    public void StoredWorkers_FromAComputerWithMoreCores_FallBackToAutomaticOnASmallerOne()
    {
        var stored = new Dictionary<string, string> { [AppSettings.WorkersName] = "12" };

        Assert.Equal(12, Read(stored, 16).Workers);
        Assert.Null(Read(stored, 4).Workers);
    }

    [Theory]
    [InlineData("0.01", 0.01)]
    [InlineData("600", 600.0)]
    [InlineData("12.5", 12.5)]
    public void StoredBudgetAtTheEdgesOfTheRange_IsKept(string stored, double expected)
    {
        Assert.Equal(expected, Read(new() { [AppSettings.FairnessBudgetName] = stored }).FairnessBudget);
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(int.MaxValue)]
    public void AnyWholeNumberCanBeAFixedSeed(int seed)
    {
        var vm = NewSettings();

        Assert.True(vm.SetFixedSeed(seed));

        Restart();
        Assert.Equal(seed, NewSettings().FixedSeed);
    }

    [Fact]
    public void NumbersAreStoredAndReadTheSameUnderACultureWithADecimalComma()
    {
        var saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            // 이 환경에서 de-DE가 실제로 소수점 쉼표를 쓰는지 먼저 확인한다.
            Assert.Equal("2,5", 2.5.ToString());

            var vm = NewSettings();
            Assert.True(vm.SetFairnessBudget(2.5));
            Assert.True(vm.SetFixedSeed(-1234567));
            Assert.True(vm.SetWorkers(4));

            var stored = _db.GetSettings();
            Assert.Equal("2.5", stored[AppSettings.FairnessBudgetName]);
            Assert.Equal("-1234567", stored[AppSettings.FixedSeedName]);
            Assert.Equal("4", stored[AppSettings.WorkersName]);

            Restart();
            var next = NewSettings();
            Assert.Equal(2.5, next.FairnessBudget);
            Assert.Equal(-1234567, next.FixedSeed);
            Assert.Equal(4, next.Workers);

            // 쉼표로 쓴 값은 이 앱이 쓴 값이 아니므로 읽을 수 없는 값이다.
            Assert.Null(Read(new() { [AppSettings.FairnessBudgetName] = "2,5" }).FairnessBudget);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void BudgetKeepsItsExactValueAcrossARestart()
    {
        var vm = NewSettings();
        Assert.True(vm.SetFairnessBudget(0.1 + 0.2));

        Restart();

        Assert.Equal(0.1 + 0.2, NewSettings().FairnessBudget);
    }

    // 범위를 벗어난 입력 ----------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(Cores + 1)]
    public void WorkersOutsideTheRange_AreRejectedWithTheValidatorsReasonAndNotStored(int workers)
    {
        var vm = NewSettings();
        vm.SetWorkers(2);

        Assert.False(vm.SetWorkers(workers));

        Assert.Equal(2, vm.Workers);
        Assert.Equal("2", _db.GetSettings()[AppSettings.WorkersName]);
        Assert.True(vm.HasError);
        Assert.StartsWith("CPU 코어 설정을 저장하지 않았습니다.", vm.ErrorMessage);
        Assert.Contains($"1~{Cores} 사이여야 합니다(지금 {workers})", vm.ErrorMessage);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.005)]
    [InlineData(600.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void BudgetOutsideTheRange_IsRejectedAndNotStored(double budget)
    {
        var vm = NewSettings();

        Assert.False(vm.SetFairnessBudget(budget));

        Assert.Null(vm.FairnessBudget);
        Assert.Empty(_db.GetSettings());
        Assert.Contains("공정성 계산량은 0.01~600 사이여야 합니다", vm.ErrorMessage);
    }

    [Fact]
    public void AnUndefinedChoice_IsRejectedAndNotStored()
    {
        var vm = NewSettings();

        Assert.False(vm.SetDefaultFairness((FairnessEffort)9));
        Assert.False(vm.SetTableDensity((TableDensity)9));

        Assert.Equal(AppSettings.Default, vm.Current);
        Assert.Empty(_db.GetSettings());
        Assert.True(vm.HasError);
    }

    [Fact]
    public void ARejectedValueMessage_GoesAwayAfterTheNextSuccessfulChange()
    {
        var vm = NewSettings();
        vm.SetWorkers(0);
        Assert.True(vm.HasError);

        Assert.True(vm.SetWorkers(2));

        Assert.False(vm.HasError);
        Assert.Empty(vm.ErrorMessage);
    }

    // 저장 실패 ----------------------------------------------------------------

    [Fact]
    public void WhenTheStoreRefuses_TheErrorObjectIsReturnedAndTheShownValueStays()
    {
        var vm = NewSettings();
        vm.SetTableDensity(TableDensity.Wide);
        DropSettingsTableBehindTheApp();

        Assert.False(vm.SetTableDensity(TableDensity.Narrow));

        Assert.Equal(TableDensity.Wide, vm.TableDensity);
        Assert.StartsWith("표 밀도 설정을 저장하지 못했습니다.", vm.ErrorMessage);
        Assert.Contains("(원인: ", vm.ErrorMessage);
        var error = _db.SetSetting(AppSettings.WorkersName, "3");
        Assert.NotNull(error);
        Assert.Equal(SettingsErrors.SaveFailedCode, error.Code);
        Assert.IsType<SQLiteException>(error.Cause, exactMatch: false);
        Assert.Equal(AppSettings.WorkersName, error.Log["name"]);
    }

    [Fact]
    public void WhenTheStoreRefusesAReset_TheCurrentValuesStayAndTheErrorShows()
    {
        var vm = NewSettings();
        vm.SetWorkers(3);
        DropSettingsTableBehindTheApp();

        vm.ResetGenerationCommand.Execute(null);

        Assert.Equal(3, vm.Workers);
        Assert.StartsWith("근무표 만들기 설정을 저장하지 못했습니다.", vm.ErrorMessage);
    }

    [Fact]
    public void AResetThatFailsLate_ChangesNothing()
    {
        var vm = NewSettings();
        vm.SetDefaultFairness(FairnessEffort.Thorough);
        vm.SetWorkers(3);
        vm.SetFixedSeed(8);
        vm.SetFairnessBudget(2);
        vm.SetTableDensity(TableDensity.Narrow);
        var before = _db.GetSettings();

        // 앞의 설정은 지워지지만 계산량을 지울 때 저장소가 거부한다.
        RawBehindTheApp(
            "CREATE TRIGGER refuse_budget_delete BEFORE DELETE ON AppSettingEntity WHEN OLD.Name = 'fairness-budget' " +
            "BEGIN SELECT RAISE(ABORT, 'refused'); END");

        vm.ResetGenerationCommand.Execute(null);

        Assert.Equal(before, _db.GetSettings());
        Assert.Equal(FairnessEffort.Thorough, vm.DefaultFairness);
        Assert.Equal(3, vm.Workers);
        Assert.Equal(8, vm.FixedSeed);
        Assert.Equal(2, vm.FairnessBudget);
        Assert.StartsWith("근무표 만들기 설정을 저장하지 못했습니다.", vm.ErrorMessage);
        Assert.DoesNotContain("CPU 코어", vm.ErrorMessage);
        Assert.DoesNotContain("계산량", vm.ErrorMessage);
    }

    [Fact]
    public void SaveFailureIsWrittenToTheLogWithoutTheExceptionMessage()
    {
        string logFolder = Path.Combine(_directory, "logs");
        using var log = new NurseScheduler.Services.Logging.DiagnosticLog(logFolder);
        var vm = new SettingsViewModel(_db, log, Cores);
        DropSettingsTableBehindTheApp();

        vm.SetFixedSeed(5);
        log.Flush();

        string text = string.Concat(Directory.GetFiles(logFolder).Select(File.ReadAllText));
        Assert.Contains("settings.save-failed", text);
        Assert.Contains("name=fixed-seed", text);
        Assert.DoesNotContain(_directory, text);
    }

    // 초기화 ----------------------------------------------------------------

    [Fact]
    public void ResetGeneration_ReturnsFairnessCoresSeedAndEffortButNotTheDensity()
    {
        var vm = NewSettings();
        vm.SetTableDensity(TableDensity.Narrow);
        vm.SetDefaultFairness(FairnessEffort.Thorough);
        vm.SetWorkers(2);
        vm.SetFixedSeed(9);
        vm.SetFairnessBudget(4);

        vm.ResetGenerationCommand.Execute(null);

        Assert.Equal(new AppSettings { TableDensity = TableDensity.Narrow }, vm.Current);
        Assert.Equal(["table-density"], _db.GetSettings().Keys);
    }

    [Fact]
    public void ResettingSomethingNeverSet_ChangesNothing()
    {
        var vm = NewSettings();

        ResetAll(vm);

        Assert.Equal(AppSettings.Default, vm.Current);
        Assert.False(vm.HasError);
        Assert.Empty(_db.GetSettings());
    }

    // 만들기에 반영 ----------------------------------------------------------------

    private sealed class RequestRecorder
    {
        public List<ScheduleRequest> Requests { get; } = [];

        public ScheduleResult Generate(ScheduleRequest request, Action<ScheduleProgress> progress, CancellationToken token)
        {
            Requests.Add(request);
            return new ScheduleResult { Year = request.Year, Month = request.Month, IsFeasible = false, ErrorMessage = "시험용 결과" };
        }
    }

    private async System.Threading.Tasks.Task<ScheduleRequest> GenerateOnceAsync(RosterViewModel vm, RequestRecorder recorder)
    {
        vm.SelectedYear = 2026;
        vm.SelectedMonth = 6;
        await TestRosters.GenerateAsync(vm);
        return Assert.Single(recorder.Requests);
    }

    private RosterViewModel NewRoster(SettingsViewModel settings, RequestRecorder recorder) => new(_db, recorder.Generate, settings: settings);

    [Fact]
    public async System.Threading.Tasks.Task Generation_UsesTheStoredSettings()
    {
        var settings = NewSettings();
        settings.SetDefaultFairness(FairnessEffort.Thorough);
        settings.SetWorkers(3);
        settings.SetFixedSeed(1234);
        settings.SetFairnessBudget(7.5);
        var recorder = new RequestRecorder();

        var request = await GenerateOnceAsync(NewRoster(settings, recorder), recorder);

        Assert.Equal(FairnessEffort.Thorough, request.Options.FairnessEffort);
        Assert.Equal(3, request.Options.Workers);
        Assert.Equal(1234, request.Options.FixedSeed);
        Assert.Equal(7.5, request.Options.FairnessBudget);
        Assert.Equal(1234, CpSatSolverSettings.ResolveSeed(request));
    }

    [Fact]
    public async System.Threading.Tasks.Task Generation_WithoutAFixedSeed_UsesTheSeedOfTheRequest()
    {
        var recorder = new RequestRecorder();

        var request = await GenerateOnceAsync(NewRoster(NewSettings(), recorder), recorder);

        Assert.Null(request.Options.FixedSeed);
        Assert.Equal(FairnessEffort.Normal, request.Options.FairnessEffort);
        Assert.Null(request.Options.Workers);
        Assert.Null(request.Options.FairnessBudget);
        Assert.Equal(request.RandomSeed, CpSatSolverSettings.ResolveSeed(request));
    }

    [Fact]
    public async System.Threading.Tasks.Task AChangeWhileCalculating_AffectsOnlyTheNextGeneration()
    {
        var settings = NewSettings();
        var generator = new ControlledGenerator();
        var vm = new RosterViewModel(_db, generator.Generate, settings: settings) { SelectedYear = 2026, SelectedMonth = 6 };
        generator.Hold();

        var running = vm.GenerateScheduleCommand.ExecuteAsync(null);
        (await TestRosters.SetupDialogAsync(vm)).Start();
        await TestRosters.WaitUntil(() => generator.Calls == 1, vm.Dialog);
        Assert.True(settings.SetWorkers(2));
        Assert.True(settings.SetDefaultFairness(FairnessEffort.Fast));
        generator.Let();
        await TestRosters.FinishAsync(vm, running);

        Assert.Null(generator.LastRequest!.Options.Workers);
        Assert.Equal(FairnessEffort.Normal, generator.LastRequest.Options.FairnessEffort);

        await TestRosters.GenerateAsync(vm);

        Assert.Equal(2, generator.Calls);
        Assert.Equal(2, generator.LastRequest.Options.Workers);
        Assert.Equal(FairnessEffort.Fast, generator.LastRequest.Options.FairnessEffort);
    }

    [Fact]
    public async System.Threading.Tasks.Task AFairnessChoiceForOneGeneration_HoldsOnlyForThatGenerationAndKeepsTheDefault()
    {
        var settings = NewSettings();
        settings.SetDefaultFairness(FairnessEffort.Fast);
        var recorder = new RequestRecorder();
        var vm = NewRoster(settings, recorder);
        Assert.Null(vm.OneTimeFairness);

        vm.SelectedYear = 2026;
        vm.SelectedMonth = 6;
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Equal(FairnessEffort.Fast, setup.Fairness); // 대화상자는 저장된 기본값에서 시작한다.
        setup.FairnessIndex = 2;
        setup.Start();
        await TestRosters.FinishAsync(vm, generation);
        var request = Assert.Single(recorder.Requests);

        Assert.Equal(FairnessEffort.Thorough, request.Options.FairnessEffort);
        Assert.Equal("fast", _db.GetSettings()[AppSettings.DefaultFairnessName]);
        Assert.Equal(FairnessEffort.Fast, settings.DefaultFairness);

        // 다음 만들기는 다시 기본값에서 시작한다.
        Assert.Null(vm.OneTimeFairness);
        await TestRosters.GenerateAsync(vm);
        Assert.Equal(FairnessEffort.Fast, recorder.Requests[1].Options.FairnessEffort);
    }

    [Fact]
    public async System.Threading.Tasks.Task StoredValuesThatCannotBeRead_GenerateWithTheAutomaticOptions()
    {
        RawExecute(
            "INSERT INTO AppSettingEntity (Name, Value) VALUES ('workers', '9999')",
            "INSERT INTO AppSettingEntity (Name, Value) VALUES ('fairness-budget', '-1')",
            "INSERT INTO AppSettingEntity (Name, Value) VALUES ('default-fairness', 'slow')");
        var recorder = new RequestRecorder();
        var vm = NewRoster(NewSettings(), recorder);

        var request = await GenerateOnceAsync(vm, recorder);

        Assert.Empty(CpSatSolverSettings.Validate(request.Options, Environment.ProcessorCount));
        Assert.Null(request.Options.Workers);
        Assert.Null(request.Options.FairnessBudget);
        Assert.Equal(FairnessEffort.Normal, request.Options.FairnessEffort);
    }

    [Fact]
    public void MainViewModel_ExposesTheSettingsOfTheSameDatabase()
    {
        _db.SetSetting(AppSettings.TableDensityName, "wide");
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);

        Assert.Equal(TableDensity.Wide, main.SettingsVm.TableDensity);
    }

    [Fact]
    public void MainViewModel_RosterAndSettingsPageShareTheSameSettings()
    {
        var main = new MainViewModel(() => { }, _db, generate: TestRosters.Generate);

        Assert.Same(main.SettingsVm, main.RosterVm.Settings);
    }
}
