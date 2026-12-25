using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Excel;

namespace NurseScheduler.ViewModels;

// 파일 입출력: 파일 메뉴의 내보내기와 불러오기. 둘 다 대화상자를 거치고, 불러오기는 읽은 내용을 보인 뒤에 저장한다.
public partial class RosterViewModel
{
    /// <summary>내보낼 파일 이름을 바꿀 수 있게 파일 선택 창을 여는 동작(화면이 정한다). 인자는 지금 경로, 결과는 고른 경로이며 취소하면 null이다.</summary>
    public Func<string, Task<string?>>? PickExportPath { get; set; }

    /// <summary>불러올 파일을 고르는 창을 여는 동작(화면이 정한다). 취소하면 null이다.</summary>
    public Func<Task<string?>>? PickImportFile { get; set; }

    /// <summary>내보내기 대화상자가 처음 보이는 폴더. 문서 폴더가 없으면 사용자 폴더다.</summary>
    public string ExportFolder { get; set; } = DefaultExportFolder();

    private static string DefaultExportFolder()
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return string.IsNullOrEmpty(documents) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : documents;
    }

    /// <summary>제안하는 파일 이름. 연월이 들어가 달마다 겹치지 않는다.</summary>
    public string SuggestedExportName => $"근무표_{ShownYear}-{ShownMonth:D2}.xlsx";

    // ---- 내보내기 -----------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task ShowExportAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsInFlow = true;
        try
        {
            await ExportFlowAsync();
        }
        finally
        {
            IsInFlow = false;
            ReloadDeferred();
        }
    }

    // 내보내기 대화상자를 띄우고, 내보내기를 누르면 파일을 쓴다. 쓴 뒤에는 파일과 폴더를 열 수 있는 알림을 보인다.
    private async Task ExportFlowAsync()
    {
        if (RosterRows.Count == 0)
        {
            ShowError(FileErrors.ExportEmpty());
            return;
        }

        var palette = Colors.Palette;
        var rows = RosterRows.Take(ExportDialogViewModel.PreviewRows).Select(row => new PreviewRow(
            row.Staff.Name,
            row.Cells.Select(c => new PreviewCell(c.ShiftCode == ShiftCodes.Off ? "/" : c.ShiftCode, c.ShiftCode, palette.PrefersLightText(c.ShiftCode), c.ShiftCode == ShiftCodes.Mid)).ToList())).ToList();
        var days = Enumerable.Range(1, DateTime.DaysInMonth(ShownYear, ShownMonth)).ToList();
        string path = Path.Combine(ExportFolder, SuggestedExportName);
        var dialog = new ExportDialogViewModel(ShownMonth, rows, days, Math.Max(0, RosterRows.Count - rows.Count), path, PickExportPath);
        Dialog.Show(dialog);
        var choice = await dialog.Result;
        Dialog.Close(dialog);
        if (choice == ExportChoice.Export)
        {
            ExportToExcel(dialog.Path);
        }
    }

    [RelayCommand]
    private void ExportToExcel(string? targetPath = null)
    {
        if (RosterRows.Count == 0)
        {
            ShowError(FileErrors.ExportEmpty());
            return;
        }

        string path = targetPath ?? Path.Combine(ExportFolder, SuggestedExportName);

        try
        {
            _excelService.ExportScheduleToExcel(path, ShownYear, ShownMonth, RosterRows.Select(row => row.Staff).ToList(), CurrentAssignments(), Colors.Palette);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowError(FileErrors.ExportWriteFailed(path, e));
            return;
        }

        Announce("파일로 내보냈습니다", false, ("파일 열기", () => OpenPath(path)), ("폴더 열기", () => OpenPath(Path.GetDirectoryName(Path.GetFullPath(path)) ?? path)));
    }

    public void ExportScheduleToExcel(string targetPath)
    {
        ExportToExcel(targetPath);
    }

    // 운영체제로 파일이나 폴더를 연다. 열지 못하면 오류로 알린다.
    private void OpenPath(string path)
    {
        try
        {
            _opener.Open(path);
        }
        catch (IOException e)
        {
            ShowError(FileErrors.OpenFailed(path, e));
        }
    }

    // ---- 불러오기 -----------------------------------------------------------------------------------------------

    /// <summary>파일 메뉴의 불러오기. 파일을 고르면 읽고, 읽은 내용을 보이는 대화상자를 띄운다.</summary>
    [RelayCommand]
    private async Task ShowImportAsync()
    {
        if (!CanImport || PickImportFile is null || await PickImportFile() is not { } path)
        {
            return;
        }

        await ImportFromExcelCommand.ExecuteAsync(path);
    }

    public Task ImportScheduleFromExcel(string sourcePath) => ImportFromExcelCommand.ExecuteAsync(sourcePath);

    // 불러온 근무표는 읽은 직후 그 달의 근무표로 저장한다. 쓸 만한 내용이 없으면 화면의 근무표와 저장된 근무표를 그대로 둔다.
    // 파일은 화면이 멈추지 않게 다른 스레드에서 읽고, 읽는 동안에는 다시 불러올 수 없다.
    [RelayCommand]
    private async Task ImportFromExcelAsync(string filePath)
    {
        if (!CanImport)
        {
            ShowError(FileErrors.ImportBusy());
            return;
        }

        IsInFlow = true;
        try
        {
            await RunImportAsync(filePath, SelectedYear, SelectedMonth);
        }
        finally
        {
            IsInFlow = false;
            ReloadDeferred();
        }
    }

    // 생성하기 대화상자에서 전월 근무표를 불러온다. 화면에 보이는 달은 그대로이고, 끝나면 생성하기 대화상자로 돌아간다.
    private async Task ImportPreviousFlowAsync(int year, int month)
    {
        var previous = new DateTime(year, month, 1).AddMonths(-1);
        if (PickImportFile is not null && await PickImportFile() is { } path)
        {
            await RunImportAsync(path, previous.Year, previous.Month);
        }
    }

    // 파일을 읽어 무엇을 읽고 무엇을 건너뛰는지 보인 뒤, 불러와서 저장을 누르면 저장한다.
    private async Task RunImportAsync(string filePath, int year, int month)
    {
        // 읽는 동안 고른 달이나 직원이 바뀌면 읽은 내용이 지금 화면과 맞지 않는다.
        int selectedYear = SelectedYear;
        int selectedMonth = SelectedMonth;
        var allStaff = StaffList.ToList();
        var staff = WorkingStaff(year, month);
        var teams = MonthTeams(year, month);

        while (true)
        {
            if (!File.Exists(filePath))
            {
                ShowError(FileErrors.ImportNotFound());
                return;
            }

            RosterImportResult result;
            IsImporting = true;
            try
            {
                result = await Task.Run(() => _excelService.ImportScheduleFromExcel(filePath, year, month, allStaff));
            }
            catch (RosterImportException e)
            {
                ShowError(e.Error);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowError(FileErrors.ImportReadFailed(filePath, e));
                return;
            }
            finally
            {
                IsImporting = false;
            }

            if (IsGenerating || !InputsUnchanged(year, month, staff, teams) || (SelectedYear, SelectedMonth) != (selectedYear, selectedMonth))
            {
                ShowError(FileErrors.ImportChangedWhileReading());
                return;
            }

            // 희망 휴무로 신청하지 않은 날의 W는 받아들이지 않고 휴무로 둔다.
            var wantedDays = _databaseService.GetWantedOffs(year, month)
                .Select(item => (item.StaffMemberId, item.Day))
                .ToHashSet();
            var unrequestedWanted = new List<string>();
            foreach (var (staffId, dayMap) in result.Assignments)
            {
                foreach (var day in dayMap.Where(pair => pair.Value == ShiftCodes.WantedOff && !wantedDays.Contains((staffId, pair.Key))).Select(pair => pair.Key).ToList())
                {
                    dayMap[day] = ShiftCodes.Off;
                    unrequestedWanted.Add($"{StaffList.First(s => s.Id == staffId).Name} {day}일");
                }
            }

            var notes = new List<string>();
            AddNote(notes, "일치하는 직원이 없어 건너뛴 행", result.UnmatchedRows);
            AddNote(notes, "다른 직원의 근무일 수 있어 건너뛴 행(다른 PC에서 만든 파일일 수 있습니다)", result.ConflictRows);
            AddNote(notes, "같은 이름의 직원이 여럿이라 구분할 수 없어 건너뛴 행", result.AmbiguousRows);
            AddNote(notes, "이름이 달라도 ID가 같아 그 직원으로 읽은 행", result.RenamedRows);
            AddNote(notes, "같은 직원이 또 나와 건너뛴 행", result.DuplicateRows);
            AddNote(notes, "파일에 없어 휴무로 채운 직원", result.MissingStaff.Select(s => s.Name).ToList());
            AddNote(notes, "알 수 없는 근무 코드라 휴무로 읽은 칸", result.UnknownCodes);
            AddNote(notes, "희망 휴무로 신청하지 않아 휴무로 읽은 W", unrequestedWanted);

            if (Dialog.IsOpen)
            {
                ShowError(FileErrors.ImportPromptOpen());
                return;
            }

            bool replaces = _databaseService.HasSavedSchedule(year, month);
            var dialog = new ImportDialogViewModel(month, Path.GetFileName(filePath), $"직원 {result.Assignments.Count}명의 근무를 읽었습니다", notes, replaces, PickImportFile is not null);
            Dialog.Show(dialog);
            var choice = await dialog.Result;
            Dialog.Close(dialog);
            if (choice == ImportChoice.OtherFile)
            {
                if (PickImportFile is not null && await PickImportFile() is { } next)
                {
                    filePath = next;
                }

                continue;
            }

            if (choice == ImportChoice.Cancel)
            {
                return;
            }

            if (!InputsUnchanged(year, month, staff, teams) || (SelectedYear, SelectedMonth) != (selectedYear, selectedMonth))
            {
                ShowError(FileErrors.ImportChangedWhileAsking());
                return;
            }

            SaveImported(result, year, month, staff, teams);
            return;
        }
    }

    // 읽은 근무표를 그 달의 근무표로 저장한다. 손으로 만든 이전 달 근무표도 이월에 쓰도록, 규칙을 어긴 파일도 경고와 함께 저장한다.
    private void SaveImported(RosterImportResult result, int year, int month, List<StaffMemberEntity> staff, List<TeamEntity> teams)
    {
        bool shown = (year, month) == (SelectedYear, SelectedMonth);
        var assignments = result.Assignments;
        if (shown)
        {
            DisplaySchedule(result.Assignments, year, month);
            assignments = CurrentAssignments();
        }

        var info = new SavedRosterInfoEntity
        {
            MadeOn = DateTime.Today.ToString("yyyy-MM-dd"),
            Origin = RosterOrigin.Imported,
            StopReason = ScheduleStopReason.None,
            Fingerprint = RosterFingerprint.Compute(year, month, staff, teams),
        };
        var error = SaveRoster(year, month, assignments, info);
        if (error is not null)
        {
            RestoreAfterFailedSave(year, month);
            ShowError(error);
            return;
        }

        _log.Info(
            "roster.imported",
            ("year", year),
            ("month", month),
            ("matchedStaff", result.Assignments.Count),
            ("skippedRows", result.UnmatchedRows.Count + result.ConflictRows.Count + result.AmbiguousRows.Count + result.DuplicateRows.Count));

        string message = $"{month}월 근무표를 불러와 저장했습니다";
        if (shown && ValidationWarnings.Count > 0)
        {
            message += $". 확인할 내용 {Panel.Count}건이 있습니다";
        }

        Announce(message);
    }

    // 건너뛴 항목을 모두 늘어놓으면 길어지므로 앞의 3개만 보이고 나머지는 개수로 알린다.
    private static void AddNote(List<string> notes, string title, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        string shown = string.Join(", ", items.Take(3));
        notes.Add(items.Count > 3
            ? $"{title}: {shown} 외 {items.Count - 3}건"
            : $"{title}: {shown}");
    }
}
