using System;
using System.Collections.Generic;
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

/// <summary>저장되는 앱 설정: 기본값, 예전 파일, 다시 시작, 읽을 수 없는 값, 저장 실패, 만들기에 반영. 솔버는 돌리지 않는다.</summary>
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
        _db = new DatabaseService(_dbPath);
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
        _db = new DatabaseService(_dbPath);
    }

    // 열려 있는 데이터베이스는 그대로 두고 다른 연결로 표를 지워, 저장소가 거부하는 상황을 만든다.
    private void DropSettingsTableBehindTheApp()
    {
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build());
        raw.OpenConnection();
        raw.Execute("DROP TABLE AppSettingEntity");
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

        _db = new DatabaseService(_dbPath);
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
        Assert.False(vm.RestartRequired);
        Assert.False(vm.HasError);
        Assert.Empty(_db.GetSettings());
        Assert.Equal(AppSettings.Default, vm.Applied);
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

    // 예전 파일 ----------------------------------------------------------------

    [Fact]
    public void OlderDatabaseWithoutTheSettingsTable_OpensWithoutLosingDataAndAcceptsSettings()
    {
        _db.SetWantedOff(1, 2026, 6, 3);
        _db.ReplaceSavedSchedule(2026, 6, new() { [1] = new() { [1] = ShiftCodes.Day } });
        _db.SetShiftColor(ShiftCodes.Mid, new RgbColor(0x11, 0x22, 0x33));
        RawExecute("DROP TABLE AppSettingEntity");

        var vm = NewSettings();

        Assert.Equal(AppSettings.Default, vm.Current);
        Assert.NotEmpty(_db.GetAllStaff());
        Assert.Single(_db.GetWantedOffs(2026, 6));
        Assert.Single(_db.GetSavedSchedule(2026, 6));
        Assert.Equal("#112233", _db.GetShiftColors()[ShiftCodes.Mid]);
        Assert.True(vm.SetTableDensity(TableDensity.Narrow));
        Assert.Equal("narrow", _db.GetSettings()[AppSettings.TableDensityName]);
    }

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
        vm.ResetFairnessCommand.Execute(null);
        vm.ResetAdvancedCommand.Execute(null);
    }

    // 다시 시작 ----------------------------------------------------------------

    [Fact]
    public void ChangedSettings_AreStoredAndApplyAfterARestart()
    {
        var vm = NewSettings();

        Assert.True(vm.SetTableDensity(TableDensity.Wide));
        Assert.True(vm.SetDefaultFairness(FairnessEffort.Thorough));
        Assert.True(vm.SetWorkers(4));
        Assert.True(vm.SetFixedSeed(-7));
        Assert.True(vm.SetFairnessBudget(2.5));

        // 지금 쓰는 값은 그대로이고, 저장된 값이 다르므로 다시 시작해야 한다.
        Assert.Equal(AppSettings.Default, vm.Applied);
        Assert.True(vm.RestartRequired);
        Assert.Equal(TableDensity.Wide, vm.TableDensity);

        Restart();
        var next = NewSettings();

        Assert.Equal(TableDensity.Wide, next.Applied.TableDensity);
        Assert.Equal(FairnessEffort.Thorough, next.Applied.DefaultFairness);
        Assert.Equal(4, next.Applied.Workers);
        Assert.Equal(-7, next.Applied.FixedSeed);
        Assert.Equal(2.5, next.Applied.FairnessBudget);
        Assert.False(next.RestartRequired);
    }

    [Fact]
    public void ChangingBackToTheStartingValue_NeedsNoRestart()
    {
        var vm = NewSettings();

        Assert.True(vm.SetWorkers(3));
        Assert.True(vm.RestartRequired);
        Assert.True(vm.SetWorkers(null));

        Assert.False(vm.RestartRequired);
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
        Assert.False(vm.RestartRequired);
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
        Assert.Equal(seed, NewSettings().Applied.FixedSeed);
    }

    [Fact]
    public void BudgetKeepsItsExactValueAcrossARestart()
    {
        var vm = NewSettings();
        Assert.True(vm.SetFairnessBudget(0.1 + 0.2));

        Restart();

        Assert.Equal(0.1 + 0.2, NewSettings().Applied.FairnessBudget);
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

        vm.ResetAdvancedCommand.Execute(null);

        Assert.Equal(3, vm.Workers);
        Assert.StartsWith("CPU 코어 설정을 저장하지 못했습니다.", vm.ErrorMessage);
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
    public void ResetAdvanced_ReturnsOnlyCoresSeedAndEffortToTheirDefaults()
    {
        var vm = NewSettings();
        vm.SetTableDensity(TableDensity.Narrow);
        vm.SetDefaultFairness(FairnessEffort.Thorough);
        vm.SetWorkers(2);
        vm.SetFixedSeed(9);
        vm.SetFairnessBudget(4);

        vm.ResetAdvancedCommand.Execute(null);

        Assert.Equal(new AppSettings { TableDensity = TableDensity.Narrow, DefaultFairness = FairnessEffort.Thorough }, vm.Current);
        Assert.Equal(["default-fairness", "table-density"], _db.GetSettings().Keys.Order());
    }

    [Fact]
    public void ResetFairness_ReturnsOnlyTheFairnessDefault()
    {
        var vm = NewSettings();
        vm.SetDefaultFairness(FairnessEffort.Fast);
        vm.SetWorkers(2);

        vm.ResetFairnessCommand.Execute(null);

        Assert.Equal(new AppSettings { Workers = 2 }, vm.Current);
        Assert.Equal(["workers"], _db.GetSettings().Keys);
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

    [Fact]
    public async System.Threading.Tasks.Task Generation_UsesTheStoredSettingsFromStartup()
    {
        var settings = NewSettings();
        settings.SetDefaultFairness(FairnessEffort.Thorough);
        settings.SetWorkers(3);
        settings.SetFixedSeed(1234);
        settings.SetFairnessBudget(7.5);
        Restart();
        var recorder = new RequestRecorder();
        var vm = new RosterViewModel(_db, recorder.Generate);

        var request = await GenerateOnceAsync(vm, recorder);

        Assert.Equal(FairnessEffort.Thorough, request.Options.FairnessEffort);
        Assert.Equal(3, request.Options.Workers);
        Assert.Equal(1234, request.Options.FixedSeed);
        Assert.Equal(7.5, request.Options.FairnessBudget);
        // 화면의 시드 값도 실제로 쓴 시드다.
        Assert.Equal(1234, request.RandomSeed);
        Assert.Equal(1234, vm.RandomSeed);
        Assert.Equal(1234, CpSatSolverSettings.ResolveSeed(request));
    }

    [Fact]
    public async System.Threading.Tasks.Task Generation_WithoutAFixedSeed_StillUsesTheSeedOfTheRosterPage()
    {
        var recorder = new RequestRecorder();
        var vm = new RosterViewModel(_db, recorder.Generate);
        vm.RandomizeSeedCommand.Execute(null);

        var request = await GenerateOnceAsync(vm, recorder);

        Assert.Null(request.Options.FixedSeed);
        Assert.Equal(FairnessEffort.Normal, request.Options.FairnessEffort);
        Assert.Null(request.Options.Workers);
        Assert.Null(request.Options.FairnessBudget);
        Assert.Equal(request.RandomSeed, CpSatSolverSettings.ResolveSeed(request));
        Assert.Equal(request.RandomSeed, vm.RandomSeed);
    }

    [Fact]
    public async System.Threading.Tasks.Task ChangesAfterStartup_DoNotReachGenerationUntilARestart()
    {
        var recorder = new RequestRecorder();
        var vm = new RosterViewModel(_db, recorder.Generate);
        var settings = NewSettings();
        settings.SetWorkers(2);
        settings.SetDefaultFairness(FairnessEffort.Fast);

        var request = await GenerateOnceAsync(vm, recorder);
        Assert.Null(request.Options.Workers);
        Assert.Equal(FairnessEffort.Normal, request.Options.FairnessEffort);

        var restartedRecorder = new RequestRecorder();
        var restarted = new RosterViewModel(_db, restartedRecorder.Generate);
        var next = await GenerateOnceAsync(restarted, restartedRecorder);
        Assert.Equal(2, next.Options.Workers);
        Assert.Equal(FairnessEffort.Fast, next.Options.FairnessEffort);
    }

    [Fact]
    public async System.Threading.Tasks.Task AFairnessChoiceForOneGeneration_DoesNotChangeTheStoredDefault()
    {
        var settings = NewSettings();
        settings.SetDefaultFairness(FairnessEffort.Fast);
        Restart();
        var recorder = new RequestRecorder();
        var vm = new RosterViewModel(_db, recorder.Generate);
        Assert.Equal(FairnessEffort.Fast, vm.FairnessEffort);

        vm.FairnessEffort = FairnessEffort.Thorough;
        var request = await GenerateOnceAsync(vm, recorder);

        Assert.Equal(FairnessEffort.Thorough, request.Options.FairnessEffort);
        Assert.Equal("fast", _db.GetSettings()[AppSettings.DefaultFairnessName]);
        Restart();
        Assert.Equal(FairnessEffort.Fast, new RosterViewModel(_db, new RequestRecorder().Generate).FairnessEffort);
    }

    [Fact]
    public async System.Threading.Tasks.Task StoredValuesThatCannotBeRead_GenerateWithTheAutomaticOptions()
    {
        RawExecute(
            "INSERT INTO AppSettingEntity (Name, Value) VALUES ('workers', '9999')",
            "INSERT INTO AppSettingEntity (Name, Value) VALUES ('fairness-budget', '-1')",
            "INSERT INTO AppSettingEntity (Name, Value) VALUES ('default-fairness', 'slow')");
        var recorder = new RequestRecorder();
        var vm = new RosterViewModel(_db, recorder.Generate);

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
        var main = new MainViewModel(() => { }, _db);

        Assert.Equal(TableDensity.Wide, main.SettingsVm.TableDensity);
    }
}
