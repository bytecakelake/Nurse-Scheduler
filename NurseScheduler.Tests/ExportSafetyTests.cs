using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Excel;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 내보내기는 사용자가 덮어쓰기를 고르지 않은 기존 파일을 바꾸지 않는다. 확인한 뒤에 같은 이름의 파일이 생겨도 마찬가지다.
/// 먼저 내보내기(생성하기 대화상자)는 오류를 사용자가 확인하기 전에 대화상자를 바꾸지 않고, 취소하거나 거절하면 만들지 않는다.
/// </summary>
public class ExportSafetyTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;
    private static readonly byte[] Precious = [0x50, 0x4B, 1, 2, 3, 4, 5, 6, 7, 8, 9]; // 사용자의 다른 파일이라 읽을 수 없는 내용이어도 된다.

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"export_safety_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public ExportSafetyTests()
    {
        Directory.CreateDirectory(_directory);
        _db = TestRosters.OpenWithStaff(Path.Combine(_directory, "export.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string DefaultPath => Path.Combine(_directory, "근무표_2026-05.xlsx");

    private async Task<(RosterViewModel Vm, ControlledGenerator Gen)> WithRosterAsync(RosterExcelService? excel = null)
    {
        var gen = new ControlledGenerator();
        var vm = new RosterViewModel(_db, gen.Generate, excel) { SelectedYear = Year, SelectedMonth = Month, ExportFolder = _directory };
        await TestRosters.Within(TestRosters.GenerateAsync(vm), vm);
        Assert.True(vm.HasRoster);
        return (vm, gen);
    }

    // 파일 메뉴의 내보내기를 열고 내보내기를 누른다. 다음 대화상자나 흐름의 끝까지 기다린다.
    private static async Task<Task> PressExportAsync(RosterViewModel vm)
    {
        var run = vm.ShowExportCommand.ExecuteAsync(null);
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ExportDialogViewModel, vm.Dialog);
        ((ExportDialogViewModel)vm.Dialog.Current!).Buttons.Last().Invoke();
        await TestRosters.WaitUntil(() => run.IsCompleted || vm.Dialog.Current is not ExportDialogViewModel, vm.Dialog);
        return run;
    }

    private static async Task<PromptViewModel> PromptAsync(RosterViewModel vm, Task run)
    {
        await TestRosters.WaitUntil(() => run.IsCompleted || vm.Dialog.Current is PromptViewModel, vm.Dialog);
        Assert.False(run.IsCompleted, "덮어쓰기를 묻기 전에 흐름이 끝났습니다.");
        return Assert.IsType<PromptViewModel>(vm.Dialog.Current);
    }

    private static IReadOnlyList<List<string>> Sheet(string path) => XlsxTestFile.ReadFirstSheet(path);

    // ---- 서비스 --------------------------------------------------------------------------------------------------

    [Fact]
    public void Service_DefaultCall_DoesNotReplaceAnExistingFile()
    {
        string path = DefaultPath;
        File.WriteAllBytes(path, Precious);

        var error = Record.Exception(() => new RosterExcelService().ExportScheduleToExcel(path, Year, Month, _db.GetAllStaff(), TestRosters.Solved(Month).Assignments));

        Assert.IsType<ExportTargetExistsException>(error);
        Assert.Equal(Precious, File.ReadAllBytes(path));
        Assert.DoesNotContain(".tmp", string.Concat(Directory.GetFiles(_directory)));
    }

    private void ExportTo(string path, ExportWriteMode mode) =>
        new RosterExcelService().ExportScheduleToExcel(path, Year, Month, _db.GetAllStaff(), TestRosters.Solved(Month).Assignments, mode: mode);

    private string[] Leftovers() => Directory.GetFiles(_directory).Select(Path.GetFileName).Where(n => n!.EndsWith(".tmp", StringComparison.Ordinal)).ToArray()!;

    [Fact]
    public void Service_CreateNew_WritesAReadableWorkbookWhenNothingIsThere()
    {
        ExportTo(DefaultPath, ExportWriteMode.CreateNew);

        Assert.Contains(Sheet(DefaultPath), row => row.Contains(_db.GetAllStaff()[0].Name));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void Service_Replace_SwapsTheWholeFileAndLeavesNoTemporaryFile()
    {
        File.WriteAllBytes(DefaultPath, Precious);

        ExportTo(DefaultPath, ExportWriteMode.Replace);

        Assert.Contains(Sheet(DefaultPath), row => row.Contains(_db.GetAllStaff()[0].Name));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void Service_Replace_OnAMissingTarget_JustCreatesIt()
    {
        ExportTo(DefaultPath, ExportWriteMode.Replace);

        Assert.True(File.Exists(DefaultPath));
    }

    [Fact]
    public void Service_CreateNew_OverAnExistingFile_ThrowsAndKeepsEveryByte()
    {
        // 서비스는 쓰기 전에 존재 여부를 따로 보지 않고 옮기기 자체의 검사에 맡기므로, 확인한 뒤에 생긴 파일도 이 경로로 막힌다.
        File.WriteAllBytes(DefaultPath, Precious);

        var error = Assert.Throws<ExportTargetExistsException>(() => ExportTo(DefaultPath, ExportWriteMode.CreateNew));

        Assert.Equal(DefaultPath, error.Path);
        Assert.Equal(Precious, File.ReadAllBytes(DefaultPath));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void Service_CreateNew_OverADirectory_IsAnOrdinaryWriteFailure_NotAQuestion()
    {
        Directory.CreateDirectory(DefaultPath);

        var error = Record.Exception(() => ExportTo(DefaultPath, ExportWriteMode.CreateNew));

        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.IsNotType<ExportTargetExistsException>(error);
        Assert.Empty(Leftovers());
    }

    [Theory]
    [InlineData(ExportWriteMode.CreateNew)]
    [InlineData(ExportWriteMode.Replace)]
    public void Service_TargetLockedByAnotherProgram_NeverLeavesAHalfWrittenFile(ExportWriteMode mode)
    {
        File.WriteAllBytes(DefaultPath, Precious);
        Exception? error;
        using (new FileStream(DefaultPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            error = Record.Exception(() => ExportTo(DefaultPath, mode));
        }

        // 윈도에서는 열어 둔 파일을 바꿀 수 없어 실패하고, 유닉스에서는 이름 바꾸기가 열린 파일과 상관없이 성공한다.
        // 어느 쪽이든 기존 파일은 옛 내용이거나 완전한 새 파일이고, 임시 파일은 남지 않는다.
        if (error is not null)
        {
            Assert.True(error is IOException or UnauthorizedAccessException, error.ToString());
            Assert.Equal(Precious, File.ReadAllBytes(DefaultPath));
        }
        else
        {
            Assert.Equal(ExportWriteMode.Replace, mode);
            Assert.Contains(Sheet(DefaultPath), row => row.Contains(_db.GetAllStaff()[0].Name));
        }

        Assert.Empty(Leftovers());
    }

    // ---- 화면: 내보내기 --------------------------------------------------------------------------------------------

    [UiFact]
    public async Task Export_OverAnExistingFile_AsksFirst_AndRefusalKeepsEveryByte()
    {
        var (vm, _) = await WithRosterAsync();
        File.WriteAllBytes(DefaultPath, Precious);

        var run = await PressExportAsync(vm);
        var prompt = await PromptAsync(vm, run);
        Assert.Contains("근무표_2026-05.xlsx", prompt.Message);
        prompt.Cancel();
        await TestRosters.Within(run, vm);

        Assert.Equal(Precious, File.ReadAllBytes(DefaultPath));
        Assert.False(vm.Dialog.IsOpen);
        Assert.DoesNotContain(".tmp", string.Concat(Directory.GetFiles(_directory)));
    }

    // 공유 호스트의 PropertyChanged 구독자 수. 닫힌 질문 객체를 호스트가 붙들고 있는지 본다.
    private static int Subscribers(DialogHostViewModel host)
    {
        var field = typeof(CommunityToolkit.Mvvm.ComponentModel.ObservableObject).GetField(nameof(host.PropertyChanged), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        return ((Delegate?)field!.GetValue(host))?.GetInvocationList().Length ?? 0;
    }

    [UiFact]
    public async Task Export_RefusedOverwriteRepeatedly_LeavesNoSubscriptionOnTheSharedHost()
    {
        var (vm, _) = await WithRosterAsync();
        File.WriteAllBytes(DefaultPath, Precious);
        int before = Subscribers(vm.Dialog);
        var busyChanges = new List<string?>();
        vm.PropertyChanged += (_, e) => busyChanges.Add(e.PropertyName);

        for (int i = 0; i < 5; i++)
        {
            var run = await PressExportAsync(vm);
            var prompt = await PromptAsync(vm, run);
            Assert.True(prompt.IsOpen);
            prompt.Cancel();
            await TestRosters.Within(run, vm);
            Assert.False(prompt.IsOpen);
        }

        Assert.Equal(before, Subscribers(vm.Dialog));
        Assert.False(vm.IsBusy);
        Assert.Contains(nameof(RosterViewModel.IsBusy), busyChanges); // 바쁨 알림은 그대로 온다.
    }

    [UiFact]
    public async Task Prompt_ReportsIsOpenWhileAsking_AndReleasesTheHostAfterwards()
    {
        var host = new DialogHostViewModel();
        int before = Subscribers(host); // 만들기 전에 센다. 생성자가 구독해 두면 잡힌다.
        var prompt = new PromptViewModel(host);
        var changes = new List<string?>();
        prompt.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        var ask = prompt.AskAsync("질문", "묻습니다", "예");
        Assert.True(prompt.IsOpen);
        prompt.Cancel();
        Assert.False(await ask);

        Assert.False(prompt.IsOpen);
        Assert.Equal(2, changes.Count(name => name == nameof(PromptViewModel.IsOpen)));
        Assert.Equal(before, Subscribers(host));
    }

    [UiFact]
    public async Task Export_OverAnExistingFile_ExplicitAcceptReplacesItWithAReadableWorkbook()
    {
        var (vm, _) = await WithRosterAsync();
        File.WriteAllBytes(DefaultPath, Precious);

        var run = await PressExportAsync(vm);
        var prompt = await PromptAsync(vm, run);
        prompt.AcceptCommand.Execute(null);
        await TestRosters.Within(run, vm);

        Assert.NotEqual(Precious, File.ReadAllBytes(DefaultPath));
        Assert.Contains(Sheet(DefaultPath), row => row.Contains(_db.GetAllStaff()[0].Name));
        Assert.False(vm.HasError);
        Assert.Equal("파일로 내보냈습니다", vm.StatusMessage);
        Assert.DoesNotContain(".tmp", string.Concat(Directory.GetFiles(_directory)));
    }

    [UiFact]
    public async Task Export_ToANewPath_NeedsNoQuestion()
    {
        var (vm, _) = await WithRosterAsync();

        var run = await PressExportAsync(vm);
        await TestRosters.Within(run, vm);

        Assert.True(File.Exists(DefaultPath));
        Assert.Equal("파일로 내보냈습니다", vm.StatusMessage);
    }

    [UiFact]
    public async Task Export_FileCreatedAfterTheCheck_IsNotReplacedWithoutAsking()
    {
        var excel = new LateCreatingService(Precious);
        var (vm, _) = await WithRosterAsync(excel);
        excel.CreateBeforeNextWrite = true;

        var run = await PressExportAsync(vm);
        var prompt = await PromptAsync(vm, run);
        Assert.Equal(Precious, File.ReadAllBytes(DefaultPath)); // 묻는 동안 그대로다.
        prompt.Cancel();
        await TestRosters.Within(run, vm);

        Assert.Equal(Precious, File.ReadAllBytes(DefaultPath));
        Assert.DoesNotContain(".tmp", string.Concat(Directory.GetFiles(_directory)));
    }

    [UiFact]
    public async Task Export_FileCreatedAfterTheCheck_ExplicitAcceptReplacesIt()
    {
        var excel = new LateCreatingService(Precious);
        var (vm, _) = await WithRosterAsync(excel);
        excel.CreateBeforeNextWrite = true;

        var run = await PressExportAsync(vm);
        var prompt = await PromptAsync(vm, run);
        prompt.AcceptCommand.Execute(null);
        await TestRosters.Within(run, vm);

        Assert.NotEqual(Precious, File.ReadAllBytes(DefaultPath));
        Assert.Contains(Sheet(DefaultPath), row => row.Contains(_db.GetAllStaff()[0].Name));
    }

    [UiFact]
    public async Task Export_WriteFailure_ShowsTheErrorAndKeepsWhatIsThere()
    {
        var (vm, _) = await WithRosterAsync();
        Directory.CreateDirectory(DefaultPath); // 같은 이름의 폴더라 쓸 수 없다.
        File.WriteAllText(Path.Combine(DefaultPath, "keep.txt"), "기존");

        var run = await PressExportAsync(vm);
        await TestRosters.WaitUntil(() => run.IsCompleted || vm.Dialog.Current is NoticeDialogViewModel, vm.Dialog);

        Assert.True(vm.HasError);
        Assert.Contains("저장하지 못했습니다", vm.StatusMessage);
        Assert.Equal("기존", File.ReadAllText(Path.Combine(DefaultPath, "keep.txt")));
        TestRosters.CloseNotice(vm);
        await TestRosters.Within(run, vm);
        Assert.DoesNotContain(".tmp", Directory.GetFiles(_directory).Concat(Directory.GetFiles(DefaultPath)).Select(Path.GetFileName).Aggregate("", (a, b) => a + b));
    }

    [UiFact]
    public async Task Export_MissingFolder_ShowsTheErrorAndCreatesNothing()
    {
        var (vm, _) = await WithRosterAsync();
        vm.ExportFolder = Path.Combine(_directory, "없는폴더");

        var run = await PressExportAsync(vm);
        await TestRosters.WaitUntil(() => run.IsCompleted || vm.Dialog.Current is NoticeDialogViewModel, vm.Dialog);

        Assert.True(vm.HasError);
        Assert.False(Directory.Exists(vm.ExportFolder));
        TestRosters.CloseNotice(vm);
        await TestRosters.Within(run, vm);
    }

    // ---- 화면: 만들기 전에 먼저 내보내기 ---------------------------------------------------------------------------

    private async Task<(RosterViewModel Vm, ControlledGenerator Gen, Task Generation, GenerateDialogViewModel Setup)> StartExportFirstAsync(RosterExcelService? excel = null)
    {
        var (vm, gen) = await WithRosterAsync(excel);
        int before = gen.Calls;
        var generation = vm.GenerateScheduleCommand.ExecuteAsync(null);
        var setup = await TestRosters.SetupDialogAsync(vm);
        Assert.Equal(before, gen.Calls);
        setup.ExportFirstCommand.Execute(null);
        await TestRosters.WaitUntil(() => vm.Dialog.Current is ExportDialogViewModel, vm.Dialog);
        return (vm, gen, generation, setup);
    }

    [UiFact]
    public async Task ExportFirst_WriteFailure_KeepsTheErrorOnScreenUntilConfirmed()
    {
        Directory.CreateDirectory(DefaultPath);
        var (vm, gen, generation, _) = await StartExportFirstAsync();
        int calls = gen.Calls;

        ((ExportDialogViewModel)vm.Dialog.Current!).Buttons.Last().Invoke();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is NoticeDialogViewModel or GenerateDialogViewModel, vm.Dialog);
        var notice = Assert.IsType<NoticeDialogViewModel>(vm.Dialog.Current);
        await Task.Delay(100); // 곧바로 생성하기 대화상자가 덮어쓰지 않는다.
        Assert.Same(notice, vm.Dialog.Current);
        Assert.True(vm.HasError);
        Assert.Contains("저장하지 못했습니다", notice.Message);
        Assert.False(generation.IsCompleted);

        notice.Cancel(); // 확인
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerateDialogViewModel, vm.Dialog);
        Assert.Equal(calls, gen.Calls); // 오류 뒤에도 만들지 않았다.
        ((GenerateDialogViewModel)vm.Dialog.Current!).Cancel();
        await TestRosters.Within(generation, vm);
        Assert.Equal(calls, gen.Calls);
    }

    [UiFact]
    public async Task ExportFirst_Cancel_ReturnsToTheDialogWithoutExportingOrGenerating()
    {
        var (vm, gen, generation, _) = await StartExportFirstAsync();
        int calls = gen.Calls;

        ((ExportDialogViewModel)vm.Dialog.Current!).Cancel();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerateDialogViewModel, vm.Dialog);
        await Task.Delay(50);

        Assert.False(File.Exists(DefaultPath));
        Assert.Equal(calls, gen.Calls);
        Assert.IsType<GenerateDialogViewModel>(vm.Dialog.Current);
        Assert.False(generation.IsCompleted);
        ((GenerateDialogViewModel)vm.Dialog.Current!).Cancel();
        await TestRosters.Within(generation, vm);
        Assert.Equal(calls, gen.Calls);
    }

    [UiFact]
    public async Task ExportFirst_RefusedOverwrite_ReturnsToTheDialogWithoutGenerating()
    {
        File.WriteAllBytes(DefaultPath, Precious);
        var (vm, gen, generation, _) = await StartExportFirstAsync();
        int calls = gen.Calls;

        ((ExportDialogViewModel)vm.Dialog.Current!).Buttons.Last().Invoke();
        var prompt = await PromptAsync(vm, generation);
        prompt.Cancel();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerateDialogViewModel, vm.Dialog);
        await Task.Delay(50);

        Assert.Equal(Precious, File.ReadAllBytes(DefaultPath));
        Assert.Equal(calls, gen.Calls);
        Assert.False(generation.IsCompleted);
        ((GenerateDialogViewModel)vm.Dialog.Current!).Cancel();
        await TestRosters.Within(generation, vm);
        Assert.Equal(calls, gen.Calls);
    }

    [UiFact]
    public async Task ExportFirst_Success_ReturnsToTheDialog_AndTheSavedRosterIsUntouched()
    {
        var (vm, gen, generation, _) = await StartExportFirstAsync();
        int calls = gen.Calls;
        var saved = _db.GetSavedSchedule(Year, Month).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).OrderBy(c => c).ToList();

        ((ExportDialogViewModel)vm.Dialog.Current!).Buttons.Last().Invoke();
        await TestRosters.WaitUntil(() => vm.Dialog.Current is GenerateDialogViewModel, vm.Dialog);

        Assert.True(File.Exists(DefaultPath));
        Assert.Equal(calls, gen.Calls);
        ((GenerateDialogViewModel)vm.Dialog.Current!).Cancel();
        await TestRosters.Within(generation, vm);
        Assert.Equal(saved, _db.GetSavedSchedule(Year, Month).Select(c => (c.StaffMemberId, c.Day, c.ShiftCode)).OrderBy(c => c).ToList());
    }

    /// <summary>쓰기 직전에 같은 이름의 파일을 만들어 확인과 쓰기 사이에 파일이 생기는 경우를 흉내 낸다.</summary>
    private sealed class LateCreatingService(byte[] content) : RosterExcelService
    {
        public bool CreateBeforeNextWrite { get; set; }

        public override void ExportScheduleToExcel(string filePath, int year, int month, IReadOnlyList<StaffMemberEntity> allStaff, IReadOnlyDictionary<uint, Dictionary<int, string>> assignments, ShiftPalette? palette = null, ExportWriteMode mode = ExportWriteMode.CreateNew)
        {
            if (CreateBeforeNextWrite)
            {
                CreateBeforeNextWrite = false;
                File.WriteAllBytes(filePath, content);
            }

            base.ExportScheduleToExcel(filePath, year, month, allStaff, assignments, palette, mode);
        }
    }
}
