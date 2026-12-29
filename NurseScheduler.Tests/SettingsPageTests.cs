using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.Services.Update;
using NurseScheduler.ViewModels;
using SQLite.Framework;
using Velopack;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>설정 화면(화면·생성·프로그램 정보)의 화면 로직. 직원 데이터와는 무관하다.</summary>
public class SettingsPageTests : IDisposable
{
    private sealed class FakeUpdater(bool installed, string? latest = null, bool fail = false) : IAppUpdater
    {
        public bool IsInstalled => installed;

        public string? CurrentVersion => installed ? "1.0.0" : null;

        public Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken)
        {
            if (fail)
            {
                throw new IOException("연결 끊김");
            }

            UpdateInfo? info = latest is null
                ? null
                : new UpdateInfo(new VelopackAsset { Version = SemanticVersion.Parse(latest) }, false, null, []);
            return Task.FromResult(info);
        }

        public Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken cancellationToken) => Task.CompletedTask;

        public void ApplyAfterExit(UpdateInfo update)
        {
        }
    }

    private sealed class FakeOpener : IFolderOpener
    {
        public List<string> Opened { get; } = [];

        public Exception? Failure { get; init; }

        public void Open(string folder)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Opened.Add(folder);
        }
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"settings_page_{Guid.NewGuid():N}");
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    public SettingsPageTests()
    {
        Directory.CreateDirectory(_directory);
        _dbPath = Path.Combine(_directory, "page.db");
        _db = new DatabaseService(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private SettingsPageViewModel Page(FakeUpdater? updater = null, FakeOpener? opener = null, string? logFolder = null)
    {
        var settings = new SettingsViewModel(_db, processorCount: 8);
        var update = new UpdateViewModel(updater ?? new FakeUpdater(true), () => { });
        return new SettingsPageViewModel(settings, new ShiftColorsViewModel(_db), update, opener ?? new FakeOpener(), logFolder ?? Path.Combine(_directory, "logs"));
    }

    // 설정과 색을 저장하는 표를 없애 저장을 실패시킨다.
    private void BreakStorage()
    {
        using var raw = new SQLiteDatabase(new SQLiteOptionsBuilder(_dbPath).Build());
        raw.OpenConnection();
        raw.Execute("DROP TABLE AppSettingEntity");
        raw.Execute("DROP TABLE ShiftColorEntity");
    }

    // 표 밀도 ---------------------------------------------------------------

    [Fact]
    public void Density_ChoiceIsStoredAndFollowedByTheSetting()
    {
        var page = Page();
        Assert.Equal(0, page.DensityIndex);

        page.DensityIndex = 3;

        Assert.Equal(TableDensity.Narrow, page.Settings.TableDensity);
        Assert.Equal(TableDensity.Narrow, new SettingsViewModel(_db, processorCount: 8).TableDensity);
    }

    [Fact]
    public void Density_SaveFailureShowsTheReasonAndTheChoiceReturnsToTheValueInEffect()
    {
        var page = Page();
        int changes = 0;
        page.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(SettingsPageViewModel.DensityIndex) ? 1 : 0;
        BreakStorage();

        page.DensityIndex = 2;

        Assert.True(page.HasError);
        Assert.Equal(0, page.DensityIndex);
        Assert.Equal(TableDensity.Auto, page.Settings.TableDensity);
        Assert.True(changes > 0);
    }

    [Fact]
    public void ErrorIsClearedWhenTheItemChanges()
    {
        var page = Page();
        BreakStorage();
        page.DensityIndex = 1;
        Assert.True(page.HasError);

        page.SelectedTab = (int)SettingsTab.Generation;

        Assert.False(page.HasError);
        Assert.True(page.IsGenerationTab);
        Assert.False(page.IsViewTab);
    }

    // 근무 색상 -------------------------------------------------------------

    [Fact]
    public void Colors_ChoosingASwatchSavesItAndTheRowAndPaletteFollow()
    {
        var page = Page();
        var row = page.Colors.Rows.First(r => r.Code == ShiftCodes.Evening);
        row.IsOpen = true;

        row.ChooseSwatchCommand.Execute("#123abc");

        Assert.False(row.IsOpen);
        Assert.Equal("#123ABC", _db.GetShiftColors()[ShiftCodes.Evening]);
        Assert.Equal("#123ABC", page.Colors.Palette.Fill(ShiftCodes.Evening).Hex);
        Assert.Equal("#123ABC", row.Hex.Text);
    }

    [Fact]
    public void Colors_InvalidHexShowsTheReasonAtTheFieldAndKeepsTheCurrentColor()
    {
        var page = Page();
        var row = page.Colors.Rows.First(r => r.Code == ShiftCodes.Day);
        string before = page.Colors.Palette.Fill(ShiftCodes.Day).Hex;
        row.IsOpen = true;

        row.Hex.Text = "zz";
        Assert.False(row.Hex.HasError);
        row.Hex.Commit();

        Assert.True(row.Hex.HasError);
        Assert.True(row.IsOpen);
        Assert.Equal(before, page.Colors.Palette.Fill(ShiftCodes.Day).Hex);
        Assert.Empty(_db.GetShiftColors());

        row.Hex.Text = "#112233";
        Assert.False(row.Hex.HasError);
        row.Hex.Commit();
        Assert.Equal("#112233", page.Colors.Palette.Fill(ShiftCodes.Day).Hex);
        Assert.False(row.IsOpen);
    }

    [Fact]
    public void Colors_SameColorAsTheCurrentOneIsNotSavedAsCustom()
    {
        var page = Page();
        var row = page.Colors.Rows.First(r => r.Code == ShiftCodes.Day);

        row.Hex.Text = row.Hex.Text.ToLowerInvariant();
        row.Hex.Commit();

        Assert.Empty(_db.GetShiftColors());
    }

    [Fact]
    public void Colors_ResetAllRestoresTheDefaultsAndClearsTheStoredColors()
    {
        var page = Page();
        page.Colors.Rows[0].ChooseSwatchCommand.Execute("#E53935");
        Assert.NotEmpty(_db.GetShiftColors());

        page.Colors.ResetAllCommand.Execute(null);

        Assert.Empty(_db.GetShiftColors());
        Assert.Equal(ShiftPalette.Default.Fill(page.Colors.Rows[0].Code), page.Colors.Palette.Fill(page.Colors.Rows[0].Code));
    }

    [Fact]
    public void Colors_SaveFailureKeepsThePaletteAndShowsTheReasonOnThePage()
    {
        var page = Page();
        var row = page.Colors.Rows[0];
        var before = page.Colors.Palette;
        BreakStorage();

        row.ChooseSwatchCommand.Execute("#E53935");

        Assert.Equal(before, page.Colors.Palette);
        Assert.True(page.HasError);
        Assert.Contains("근무 색상", page.ErrorMessage);
    }

    [Fact]
    public void Colors_EveryDefaultColorIsOneOfTheSwatches()
    {
        Assert.All(Page().Colors.Rows, row => Assert.Single(row.Swatches, s => s.IsSelected));
    }

    [Fact]
    public void Colors_TheSwatchOfTheCurrentColorIsMarked()
    {
        var page = Page();
        var row = page.Colors.Rows[0];
        var swatch = row.Swatches[2];

        row.ChooseSwatchCommand.Execute(swatch.Hex);

        Assert.True(swatch.IsSelected);
        Assert.Single(row.Swatches, s => s.IsSelected);
        Assert.Contains("현재 색", swatch.AutomationName);
    }

    [Fact]
    public void Preview_UsesNeutralNamesAndEverySixCodes()
    {
        var rows = ShiftPreviewSample.Rows;
        var codes = rows.SelectMany(r => r.Codes).ToHashSet();

        Assert.All(rows, r => Assert.Equal(ShiftPreviewSample.Days, r.Codes.Count));
        Assert.All(rows, r => Assert.StartsWith("예시", r.Name));
        Assert.Equal(new HashSet<string> { "D", "E", "N", "M", ShiftCodes.Off, "W" }, codes);
    }

    // 생성 ------------------------------------------------------------------

    [Fact]
    public void Generation_ChoicesFollowTheStoredSettings()
    {
        var page = Page();
        var g = page.Generation;
        Assert.Equal((1, 0, 0, 0), (g.FairnessIndex, g.WorkersChoice, g.SeedChoice, g.BudgetChoice));

        g.FairnessIndex = 2;
        g.WorkersChoice = 1;
        g.SeedChoice = 1;
        g.BudgetChoice = 1;

        Assert.Equal(FairnessEffort.Thorough, page.Settings.DefaultFairness);
        Assert.Equal(8, page.Settings.Workers);
        Assert.Equal(GenerationSettingsViewModel.StartSeed, page.Settings.FixedSeed);
        Assert.Equal(CpSatSolverSettings.FairnessBudget(FairnessEffort.Thorough), page.Settings.FairnessBudget);
        Assert.True(g.IsWorkersOwn && g.IsSeedFixed && g.IsBudgetOwn);

        g.WorkersChoice = 0;
        g.SeedChoice = 0;
        g.BudgetChoice = 0;

        Assert.Null(page.Settings.Workers);
        Assert.Null(page.Settings.FixedSeed);
        Assert.Null(page.Settings.FairnessBudget);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("9")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("1.5")]
    public void Generation_WorkersOutsideTheRangeAreRejectedAndTheLastValidValueStays(string text)
    {
        var page = Page();
        var g = page.Generation;
        g.WorkersChoice = 1;
        g.Workers.Text = "3";
        g.Workers.Commit();
        Assert.Equal(3, page.Settings.Workers);

        g.Workers.Text = text;
        g.Workers.Commit();

        Assert.True(g.Workers.HasError);
        Assert.Contains("1에서 8", g.Workers.Error);
        Assert.Equal(3, page.Settings.Workers);
        Assert.Equal(3, new SettingsViewModel(_db, processorCount: 8).Workers);
    }

    [Fact]
    public void Generation_TypingClearsTheErrorAndALaterChoiceOfAnotherItemKeepsTheValueInEffect()
    {
        var page = Page();
        var g = page.Generation;
        g.WorkersChoice = 1;
        g.Workers.Text = "99";
        g.Workers.Commit();
        Assert.True(g.Workers.HasError);

        g.Workers.Text = "4";
        Assert.False(g.Workers.HasError);

        g.Workers.Text = "99";
        g.Workers.Commit();
        page.SelectedTab = (int)SettingsTab.Info;

        Assert.False(g.Workers.HasError);
        Assert.Equal(g.Workers.Text, page.Settings.Workers!.Value.ToString());
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("99999999999")]
    public void Generation_SeedMustBeAnInteger(string text)
    {
        var page = Page();
        var g = page.Generation;
        g.SeedChoice = 1;

        g.Seed.Text = text;
        g.Seed.Commit();

        Assert.True(g.Seed.HasError);
        Assert.Equal(GenerationSettingsViewModel.StartSeed, page.Settings.FixedSeed);

        g.Seed.Text = "-5";
        g.Seed.Commit();
        Assert.Equal(-5, page.Settings.FixedSeed);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.001")]
    [InlineData("601")]
    [InlineData("2,5")]
    [InlineData("")]
    public void Generation_BudgetOutsideTheRangeIsRejected(string text)
    {
        var page = Page();
        var g = page.Generation;
        g.BudgetChoice = 1;
        double start = page.Settings.FairnessBudget!.Value;

        g.Budget.Text = text;
        g.Budget.Commit();

        Assert.True(g.Budget.HasError);
        Assert.Equal(start, page.Settings.FairnessBudget);

        g.Budget.Text = "2.5";
        g.Budget.Commit();
        Assert.Equal(2.5, page.Settings.FairnessBudget);
        Assert.False(g.Budget.HasError);
    }

    [Fact]
    public void Generation_BudgetHelpExplainsTheRange()
    {
        var help = Page().Generation.BudgetHelp;

        Assert.Contains("0.01", help);
        Assert.Contains("600", help);
        Assert.Contains("시간이 아니라", help);
    }

    [Fact]
    public void Generation_OneResetRestoresAllFourAndKeepsDensity()
    {
        var page = Page();
        var g = page.Generation;
        page.DensityIndex = 2;
        g.FairnessIndex = 0;
        g.WorkersChoice = 1;
        g.SeedChoice = 1;
        g.BudgetChoice = 1;
        g.Seed.Text = "x";
        g.Seed.Commit();

        g.ResetCommand.Execute(null);

        var s = page.Settings;
        Assert.Equal(FairnessEffort.Normal, s.DefaultFairness);
        Assert.Null(s.Workers);
        Assert.Null(s.FixedSeed);
        Assert.Null(s.FairnessBudget);
        Assert.Equal(TableDensity.Normal, s.TableDensity);
        Assert.False(g.Seed.HasError);
        Assert.Equal((1, 0, 0, 0), (g.FairnessIndex, g.WorkersChoice, g.SeedChoice, g.BudgetChoice));
    }

    [Fact]
    public void Generation_SaveFailureReturnsTheChoiceToTheValueInEffect()
    {
        var page = Page();
        var g = page.Generation;
        BreakStorage();

        g.WorkersChoice = 1;

        Assert.True(page.HasError);
        Assert.Equal(0, g.WorkersChoice);
        Assert.False(g.IsWorkersOwn);
        Assert.Null(page.Settings.Workers);
    }

    // 프로그램 정보 ---------------------------------------------------------

    [Fact]
    public void About_VersionComesFromTheAssembly()
    {
        var about = Page().About;

        Assert.Equal(AppVersion.Current, about.Version);
        Assert.NotEqual(string.Empty, about.Version);
        Assert.DoesNotContain('+', about.Version);
    }

    [Fact]
    public void About_NotInstalled_ShowsTheHintAndDoesNotCheck()
    {
        var about = Page(new FakeUpdater(false, "9.9.9")).About;

        Assert.True(about.HasUpdateHint);
        Assert.Equal(AboutViewModel.NotInstalledHint, about.UpdateHint);
        Assert.False(about.CheckUpdateCommand.CanExecute(null));
    }

    [UiFact]
    public async Task About_Check_ReportsLatestAvailableAndFailureInPlace()
    {
        var latest = Page(new FakeUpdater(true)).About;
        Assert.False(latest.HasUpdateHint);
        await latest.CheckUpdateCommand.ExecuteAsync(null);
        Assert.Equal("지금 최신 버전을 쓰고 있습니다.", latest.UpdateText);
        Assert.False(latest.IsUpdateError);

        var available = Page(new FakeUpdater(true, "9.9.9")).About;
        await available.CheckUpdateCommand.ExecuteAsync(null);
        Assert.Equal("새 버전 v9.9.9이 나왔습니다.", available.UpdateText);
        Assert.True(available.Update.CanOfferInstall);
        Assert.True(available.Update.IsVisible);

        var failed = Page(new FakeUpdater(true, fail: true)).About;
        await failed.CheckUpdateCommand.ExecuteAsync(null);
        Assert.True(failed.IsUpdateError);
        Assert.StartsWith("새 버전을 확인하지 못했습니다.", failed.UpdateText);
        Assert.False(failed.IsChecking);
    }

    [UiFact]
    public async Task About_Check_ShowsCheckingWhileRunningAndBlocksASecondCheck()
    {
        var gate = new TaskCompletionSource<UpdateInfo?>();
        var updater = new GateUpdater(gate.Task);
        var settings = new SettingsViewModel(_db, processorCount: 8);
        var held = new SettingsPageViewModel(settings, new ShiftColorsViewModel(_db), new UpdateViewModel(updater, () => { }), new FakeOpener(), _directory).About;

        var running = held.CheckUpdateCommand.ExecuteAsync(null);

        Assert.True(held.IsChecking);
        Assert.Contains("확인하는 중", held.UpdateText);
        Assert.False(held.CheckUpdateCommand.CanExecute(null));

        gate.SetResult(null);
        await running;
        Assert.False(held.IsChecking);
    }

    private sealed class GateUpdater(Task<UpdateInfo?> gate) : IAppUpdater
    {
        public bool IsInstalled => true;

        public string? CurrentVersion => "1.0.0";

        public Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken) => gate;

        public Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken cancellationToken) => Task.CompletedTask;

        public void ApplyAfterExit(UpdateInfo update)
        {
        }
    }

    [Fact]
    public void About_OpenLogFolder_CreatesTheFolderAndOpensIt()
    {
        string folder = Path.Combine(_directory, "new-logs", "deep");
        var opener = new FakeOpener();
        var about = Page(opener: opener, logFolder: folder).About;

        about.OpenLogFolderCommand.Execute(null);

        Assert.True(Directory.Exists(folder));
        Assert.Equal([folder], opener.Opened);
        Assert.False(about.IsLogError);
        Assert.Equal(string.Empty, about.LogText);
    }

    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(System.ComponentModel.Win32Exception))]
    public void About_OpenLogFolder_FailureBecomesAnErrorTextInPlace(Type kind)
    {
        string folder = Path.Combine(_directory, "logs-fail");
        var opener = new FakeOpener { Failure = (Exception)Activator.CreateInstance(kind, "열 수 없음")! };
        var about = Page(opener: opener, logFolder: folder).About;

        about.OpenLogFolderCommand.Execute(null);

        Assert.True(about.IsLogError);
        Assert.StartsWith("로그 폴더를 열지 못했습니다.", about.LogText);
        Assert.Contains(folder, about.LogText);
    }

    [Fact]
    public void About_OpenLogFolder_FolderThatCannotBeCreatedIsAnError()
    {
        string file = Path.Combine(_directory, "file");
        File.WriteAllText(file, "x");
        var about = Page(logFolder: Path.Combine(file, "logs")).About;

        about.OpenLogFolderCommand.Execute(null);

        Assert.True(about.IsLogError);
    }

    [Fact]
    public void About_ShowingThePageAgainClearsTheOldFolderResultAndError()
    {
        var page = Page(opener: new FakeOpener { Failure = new InvalidOperationException("x") });
        page.About.OpenLogFolderCommand.Execute(null);
        Assert.NotEqual(string.Empty, page.About.LogText);

        page.Show();

        Assert.Equal(string.Empty, page.About.LogText);
        Assert.False(page.About.IsLogError);
    }

    [Fact]
    public void OpenFailedError_KeepsThePathOutOfTheLogValues()
    {
        var error = LogFolderErrors.OpenFailed("/home/kim/logs", new IOException("x"));

        Assert.DoesNotContain(error.Log.Values, v => v?.ToString()?.Contains("kim") == true);
    }

    // 색 고르기를 닫는 방법 ----------------------------------------------------

    [Fact]
    public void ColorPopup_ClosingWithAValidHalfTypedValueAppliesIt()
    {
        var page = Page();
        var row = page.Colors.Rows[0];
        row.IsOpen = true;
        row.Hex.Text = "#123456";

        row.IsOpen = false;

        Assert.Equal("#123456", page.Colors.Palette.Fill(row.Code).Hex);
        Assert.Equal("#123456", _db.GetShiftColors()[row.Code]);
    }

    [Fact]
    public void ColorPopup_ClosingWithAnInvalidValueDropsItAndKeepsTheColor()
    {
        var page = Page();
        var row = page.Colors.Rows[0];
        string before = page.Colors.Palette.Fill(row.Code).Hex;
        row.IsOpen = true;
        row.Hex.Text = "#12";

        row.IsOpen = false;

        Assert.Equal(before, page.Colors.Palette.Fill(row.Code).Hex);
        Assert.Equal(before, row.Hex.Text);
        Assert.False(row.Hex.HasError);
        Assert.Empty(_db.GetShiftColors());
    }

    [Fact]
    public void ColorPopup_EscCancelsEvenAValidValue()
    {
        var page = Page();
        var row = page.Colors.Rows[0];
        string before = page.Colors.Palette.Fill(row.Code).Hex;
        row.IsOpen = true;
        row.Hex.Text = "#123456";

        row.Cancel();

        Assert.False(row.IsOpen);
        Assert.Equal(before, page.Colors.Palette.Fill(row.Code).Hex);
        Assert.Empty(_db.GetShiftColors());
    }

    [Fact]
    public void ColorPopup_ChangingTheItemClosesOpenPopups()
    {
        var page = Page();
        page.Colors.Rows[1].IsOpen = true;
        page.Colors.Rows[2].IsOpen = true;

        page.SelectedTab = (int)SettingsTab.Info;

        Assert.All(page.Colors.Rows, r => Assert.False(r.IsOpen));
    }

    // 업데이트 확인과 업데이트 시작이 겹칠 때 ------------------------------------

    private sealed class SequenceUpdater(params Task<UpdateInfo?>[] results) : IAppUpdater
    {
        private int _next;

        public bool IsInstalled => true;

        public string? CurrentVersion => "1.0.0";

        public TaskCompletionSource? DownloadGate { get; init; }

        public Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken) => results[_next++];

        public Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken cancellationToken) =>
            DownloadGate?.Task ?? Task.CompletedTask;

        public void ApplyAfterExit(UpdateInfo update)
        {
        }
    }

    private static UpdateInfo Info(string version) =>
        new(new VelopackAsset { Version = SemanticVersion.Parse(version) }, false, null, []);

    [UiFact]
    public async Task Update_ManualCheckFinishingWhileTheCloseQuestionIsOpenLeavesTheQuestionAlone()
    {
        var gate = new TaskCompletionSource<UpdateInfo?>();
        var updater = new SequenceUpdater(Task.FromResult<UpdateInfo?>(Info("2.0.0")), gate.Task);
        var update = new UpdateViewModel(updater, () => { });
        await update.CheckAsync();
        var running = update.CheckNowAsync();

        update.RequestInstallCommand.Execute(null);
        string question = update.Message;
        gate.SetResult(Info("3.0.0"));
        await running;

        Assert.True(update.IsConfirming);
        Assert.Equal(question, update.Message);
        Assert.True(update.IsVisible);
        update.CancelInstallCommand.Execute(null);
        Assert.Contains("v3.0.0", update.Message); // 질문을 취소하면 낡은 2.0.0 안내가 아니라 직접 확인이 찾은 3.0.0을 보인다.
        Assert.True(update.CanOfferInstall);
    }

    [UiFact]
    public async Task Update_ManualCheckFinishingWhileDownloadingKeepsTheDownloadMessageAndFile()
    {
        var gate = new TaskCompletionSource<UpdateInfo?>();
        var download = new TaskCompletionSource();
        var updater = new SequenceUpdater(Task.FromResult<UpdateInfo?>(Info("2.0.0")), gate.Task) { DownloadGate = download };
        var update = new UpdateViewModel(updater, () => { });
        await update.CheckAsync();
        var running = update.CheckNowAsync();
        update.RequestInstallCommand.Execute(null);
        var installing = update.ConfirmInstallCommand.ExecuteAsync(null);
        string message = update.Message;
        Assert.True(update.IsBusy);

        gate.SetResult(null);
        var result = await running;

        Assert.Equal(message, update.Message);
        Assert.True(update.IsBusy);
        Assert.True(update.IsVisible);
        download.SetResult();
        await installing;
        Assert.NotEqual(UpdateCheckOutcome.Failed, result.Outcome);
    }

    [UiFact]
    public async Task Update_LatestAfterAnEarlierOfferRemovesTheBannerAndTheOldAction()
    {
        var updater = new SequenceUpdater(Task.FromResult<UpdateInfo?>(Info("2.0.0")), Task.FromResult<UpdateInfo?>(null));
        var update = new UpdateViewModel(updater, () => { });
        await update.CheckAsync();
        Assert.True(update.CanOfferInstall);
        var changed = new List<string?>();
        update.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        var result = await update.CheckNowAsync();

        Assert.Equal(UpdateCheckOutcome.Latest, result.Outcome);
        Assert.False(update.IsVisible);
        Assert.False(update.CanOfferInstall);
        Assert.Contains(nameof(UpdateViewModel.CanOfferInstall), changed);
        Assert.False(update.RequestInstallCommand.CanExecute(null));
    }

    [UiFact]
    public async Task Update_CheckFailingAfterAnEarlierOfferKeepsTheOffer()
    {
        var updater = new SequenceUpdater(Task.FromResult<UpdateInfo?>(Info("2.0.0")), Task.FromException<UpdateInfo?>(new IOException("x")));
        var update = new UpdateViewModel(updater, () => { });
        await update.CheckAsync();

        var result = await update.CheckNowAsync();

        Assert.Equal(UpdateCheckOutcome.Failed, result.Outcome);
        Assert.True(update.CanOfferInstall);
    }

    [Fact]
    public void OpenFailed_TheFolderPathNeverReachesTheLogFile()
    {
        string folder = Path.Combine(_directory, "비밀-폴더", "logs");
        string logs = Path.Combine(_directory, "diag");
        using var log = new NurseScheduler.Services.Logging.DiagnosticLog(logs);
        var opener = new FakeOpener { Failure = new InvalidOperationException(folder) };
        var settings = new SettingsViewModel(_db, processorCount: 8);
        var page = new SettingsPageViewModel(settings, new ShiftColorsViewModel(_db), new UpdateViewModel(new FakeUpdater(true), () => { }), opener, folder, log);

        page.About.OpenLogFolderCommand.Execute(null);
        log.Dispose();

        Assert.True(page.About.IsLogError);
        Assert.Contains(folder, page.About.LogText);
        string all = string.Concat(Directory.GetFiles(logs, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Contains("log-folder.open-failed", all);
        Assert.DoesNotContain("비밀-폴더", all);
        Assert.DoesNotContain(_directory, all);
    }
}
