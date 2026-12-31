using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using SQLite.Framework;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>휴무 기준 완화 설정(휴무 기준 완화, 먼저 쓸 완화, 휴무 줄이기 한도): 기본값, 저장과 다시 읽기, 읽을 수 없는 값, 기본값으로, 만들기 설정으로 전달, 이전 파일 열기.</summary>
public class RelaxationSettingsTests : IDisposable
{
    private const int Cores = 6;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"relax_settings_{Guid.NewGuid():N}");
    private readonly string _dbPath;
    private DatabaseService _db;

    public RelaxationSettingsTests()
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

    [Fact]
    public void Defaults_AreDialogOnly_OffDayDeviationFirst_AndOneDay_AndStoreNothing()
    {
        var vm = NewSettings();

        Assert.Equal(RelaxationMode.DialogOnly, vm.RelaxationMode);
        Assert.Equal(RelaxationKind.OffDayDeviation, vm.RelaxFirst);
        Assert.Equal(1, vm.RelaxOffDayLimit);
        Assert.Empty(_db.GetSettings());
    }

    [Fact]
    public void ChangedValues_AreSavedImmediately_AndSurviveARestart()
    {
        var vm = NewSettings();
        Assert.True(vm.SetRelaxationMode(RelaxationMode.Auto));
        Assert.True(vm.SetRelaxFirst(RelaxationKind.MidRemoval));
        Assert.True(vm.SetRelaxOffDayLimit(3));

        Assert.Equal("auto", _db.GetSettings()[AppSettings.RelaxationModeName]);
        Assert.Equal("mid", _db.GetSettings()[AppSettings.RelaxFirstName]);
        Assert.Equal("3", _db.GetSettings()[AppSettings.RelaxOffDayLimitName]);

        Restart();
        var again = NewSettings();
        Assert.Equal((RelaxationMode.Auto, RelaxationKind.MidRemoval, 3), (again.RelaxationMode, again.RelaxFirst, again.RelaxOffDayLimit));
    }

    [Fact]
    public void SettingBackToTheDefault_RemovesTheStoredRow()
    {
        var vm = NewSettings();
        vm.SetRelaxationMode(RelaxationMode.Auto);
        vm.SetRelaxFirst(RelaxationKind.MidRemoval);
        vm.SetRelaxOffDayLimit(2);

        vm.SetRelaxationMode(RelaxationMode.DialogOnly);
        vm.SetRelaxFirst(RelaxationKind.OffDayDeviation);
        vm.SetRelaxOffDayLimit(1);

        Assert.Empty(_db.GetSettings());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(-1)]
    public void ALimitOutsideOneToThree_IsRefused_AndNothingIsSaved(int limit)
    {
        var vm = NewSettings();
        vm.SetRelaxOffDayLimit(2);

        Assert.False(vm.SetRelaxOffDayLimit(limit));

        Assert.Equal(2, vm.RelaxOffDayLimit);
        Assert.True(vm.HasError);
        Assert.Equal("2", _db.GetSettings()[AppSettings.RelaxOffDayLimitName]);
    }

    [Fact]
    public void UnreadableStoredValues_ReadAsTheDefault_AndAreLeftAlone()
    {
        RawExecute(
            "INSERT INTO AppSettingEntity (Name, Value) VALUES ('relax-mode', 'sometimes')",
            "INSERT INTO AppSettingEntity (Name, Value) VALUES ('relax-first', '???')",
            "INSERT INTO AppSettingEntity (Name, Value) VALUES ('relax-off-limit', '9')");

        var vm = NewSettings();

        Assert.Equal((RelaxationMode.DialogOnly, RelaxationKind.OffDayDeviation, 1), (vm.RelaxationMode, vm.RelaxFirst, vm.RelaxOffDayLimit));
        Assert.Equal("9", _db.GetSettings()[AppSettings.RelaxOffDayLimitName]);
        Assert.False(vm.HasError);

        RawExecute("UPDATE AppSettingEntity SET Value = 'x' WHERE Name = 'relax-off-limit'");
        Assert.Equal(1, NewSettings().RelaxOffDayLimit);
    }

    [Fact]
    public void ResetGeneration_ReturnsTheRelaxationSettingsWithTheOthers_ButNotTheDensity()
    {
        var vm = NewSettings();
        vm.SetTableDensity(TableDensity.Wide);
        vm.SetDefaultFairness(FairnessEffort.Fast);
        vm.SetRelaxationMode(RelaxationMode.Auto);
        vm.SetRelaxFirst(RelaxationKind.MidRemoval);
        vm.SetRelaxOffDayLimit(3);

        vm.ResetGenerationCommand.Execute(null);

        Assert.Equal(new AppSettings { TableDensity = TableDensity.Wide }, vm.Current);
        Assert.Equal([AppSettings.TableDensityName], _db.GetSettings().Keys);
    }

    [Fact]
    public void AResetThatFailsLate_ChangesNoRelaxationSetting()
    {
        var vm = NewSettings();
        vm.SetRelaxationMode(RelaxationMode.Auto);
        vm.SetRelaxFirst(RelaxationKind.MidRemoval);
        vm.SetRelaxOffDayLimit(2);
        var before = _db.GetSettings();

        // 앞의 설정은 지워지지만 마지막 설정을 지울 때 저장소가 거부한다.
        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build()))
        {
            raw.OpenConnection();
            raw.Execute("CREATE TRIGGER refuse_limit_delete BEFORE DELETE ON AppSettingEntity WHEN OLD.Name = 'relax-off-limit' BEGIN SELECT RAISE(ABORT, 'refused'); END");
        }

        vm.ResetGenerationCommand.Execute(null);

        Assert.Equal(before, _db.GetSettings());
        Assert.Equal((RelaxationMode.Auto, RelaxationKind.MidRemoval, 2), (vm.RelaxationMode, vm.RelaxFirst, vm.RelaxOffDayLimit));
        Assert.StartsWith("근무표 만들기 설정을 저장하지 못했습니다.", vm.ErrorMessage);
    }

    [Theory]
    [InlineData(RelaxationMode.DialogOnly, false, false)]
    [InlineData(RelaxationMode.DialogOnly, true, true)]
    [InlineData(RelaxationMode.Auto, false, true)]
    [InlineData(RelaxationMode.Auto, true, true)]
    public void GenerationOptions_AllowRelaxationOnlyWhenAutomaticOrTurnedOnThisTime(RelaxationMode mode, bool thisTime, bool allowed)
    {
        var settings = AppSettings.Default with { RelaxationMode = mode, RelaxFirst = RelaxationKind.MidRemoval, RelaxOffDayLimit = 2 };

        var options = settings.ToGenerationOptions(relaxThisTime: thisTime);

        Assert.Equal(allowed, options.Relaxation.Allowed);
        Assert.Equal((RelaxationKind.MidRemoval, 2), (options.Relaxation.First, options.Relaxation.OffDayLimit));
        Assert.Empty(CpSatSolverSettings.Validate(options, Cores));
        Assert.False(AppSettings.Default.ToGenerationOptions().Relaxation.Allowed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Validate_RefusesALimitOutsideOneToThree(int limit)
    {
        var options = new GenerationOptions { Relaxation = new RelaxationOptions { OffDayLimit = limit } };

        var issue = Assert.Single(CpSatSolverSettings.Validate(options, Cores));
        Assert.Contains("휴무 줄이기 한도는 1~3일", issue);
    }

    [Fact]
    public void RelaxationOrder_PutsTheChosenFirstAndKeepsTheRestInTheDefaultOrder()
    {
        // 연속 근무일 늘리기는 선택에 없고 항상 마지막이다(계획자가 따로 붙인다).
        Assert.Equal([RelaxationKind.OffDayDeviation, RelaxationKind.MidRemoval], RelaxationOrder.From(RelaxationKind.OffDayDeviation));
        Assert.Equal([RelaxationKind.MidRemoval, RelaxationKind.OffDayDeviation], RelaxationOrder.From(RelaxationKind.MidRemoval));
        Assert.Equal(RelaxationOrder.Default, RelaxationOrder.From(RelaxationKind.ConsecutiveDays));
    }

    // 설정 화면의 고르는 칸

    [Fact]
    public void SettingsPageChoices_ReadAndWriteTheStoredSettings_AndResetWithTheButton()
    {
        var vm = NewSettings();
        var page = new GenerationSettingsViewModel(vm);
        Assert.Equal((0, 0, 0), (page.RelaxationModeIndex, page.RelaxFirstIndex, page.RelaxLimitIndex));

        page.RelaxationModeIndex = 1;
        page.RelaxFirstIndex = 1;
        page.RelaxLimitIndex = 2;

        Assert.Equal((RelaxationMode.Auto, RelaxationKind.MidRemoval, 3), (vm.RelaxationMode, vm.RelaxFirst, vm.RelaxOffDayLimit));
        Assert.Equal((1, 1, 2), (page.RelaxationModeIndex, page.RelaxFirstIndex, page.RelaxLimitIndex));

        page.RelaxFirstIndex = 2; // 선택은 둘뿐이다(휴무 줄이기, M 없애기). 범위 밖은 무시한다.
        Assert.Equal((1, RelaxationKind.MidRemoval), (page.RelaxFirstIndex, vm.RelaxFirst));

        page.ResetCommand.Execute(null);

        Assert.Equal((0, 0, 0), (page.RelaxationModeIndex, page.RelaxFirstIndex, page.RelaxLimitIndex));
        Assert.Empty(_db.GetSettings());
    }

    [Fact]
    public void SettingsPageChoices_ReturnToTheCurrentValueWhenSavingFails()
    {
        var vm = NewSettings();
        var page = new GenerationSettingsViewModel(vm);
        using (var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build()))
        {
            raw.OpenConnection();
            raw.Execute("DROP TABLE AppSettingEntity");
        }

        page.RelaxationModeIndex = 1;

        Assert.Equal(0, page.RelaxationModeIndex);
        Assert.Equal(RelaxationMode.DialogOnly, vm.RelaxationMode);
        Assert.True(vm.HasError);
    }

    [Fact]
    public void RelaxFirst_ReadsTheTwoStoredValues_AndLoadsRunOrAnythingElseAsTheDefault()
    {
        // #42가 저장한 값(없음 = 휴무 줄이기, mid)은 그대로 읽고, run은 연속 근무일 늘리기이며, 알 수 없는 값은 기본값으로 읽되 고치지 않는다.
        Assert.Equal(RelaxationKind.OffDayDeviation, NewSettings().RelaxFirst);

        RawExecute("INSERT INTO AppSettingEntity (Name, Value) VALUES ('relax-first', 'mid')");
        Assert.Equal(RelaxationKind.MidRemoval, NewSettings().RelaxFirst);

        // 개발 중에 저장됐을 수 있는 'run'은 알 수 없는 값과 같이 기본값으로 읽고 고치지 않는다.
        RawExecute("UPDATE AppSettingEntity SET Value = 'run' WHERE Name = 'relax-first'");
        Assert.Equal(RelaxationKind.OffDayDeviation, NewSettings().RelaxFirst);
        Assert.Equal(RelaxationKind.OffDayDeviation, NewSettings().Current.ToGenerationOptions().Relaxation.First);
        Assert.Equal("run", _db.GetSettings()[AppSettings.RelaxFirstName]);

        RawExecute("UPDATE AppSettingEntity SET Value = 'someday' WHERE Name = 'relax-first'");
        Assert.Equal(RelaxationKind.OffDayDeviation, NewSettings().RelaxFirst);
        Assert.Equal("someday", _db.GetSettings()[AppSettings.RelaxFirstName]);
    }

    [Fact]
    public void RelaxFirst_MidRemoval_SurvivesARestartAndIsResetWithTheGenerationSettings()
    {
        var vm = NewSettings();
        Assert.True(vm.SetRelaxFirst(RelaxationKind.MidRemoval));
        Restart();
        Assert.Equal(RelaxationKind.MidRemoval, NewSettings().RelaxFirst);

        var again = NewSettings();
        again.ResetGenerationCommand.Execute(null);
        Assert.Empty(_db.GetSettings());
    }
}
