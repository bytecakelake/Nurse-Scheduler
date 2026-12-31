using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Excel;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;
using SQLite.Framework.Exceptions;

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

    /// <summary>내보내기 흐름의 끝. 먼저 내보내기가 만들기로 돌아갈 때 오류를 놓치지 않으려고 알려 준다.</summary>
    private enum ExportOutcome
    {
        /// <summary>파일을 썼다.</summary>
        Exported,

        /// <summary>사용자가 대화상자를 취소했거나 덮어쓰기를 거절해 아무것도 쓰지 않았다.</summary>
        Cancelled,

        /// <summary>쓰지 못했다. 이유는 확인 대화상자나 알림으로 이미 보였다.</summary>
        Failed,
    }

    // 내보내기 대화상자를 띄우고, 내보내기를 누르면 파일을 쓴다. 쓴 뒤에는 파일과 폴더를 열 수 있는 알림을 보인다.
    private async Task<ExportOutcome> ExportFlowAsync()
    {
        if (RosterRows.Count == 0)
        {
            ShowError(FileErrors.ExportEmpty());
            return ExportOutcome.Failed;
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
        return choice == ExportChoice.Export ? await WriteExportAsync(dialog.Path) : ExportOutcome.Cancelled;
    }

    // 이미 있는 파일은 사용자가 덮어쓰기를 고를 때만 바꾼다. 묻고 난 뒤에 생긴 파일도 같다(서비스가 있으면 쓰지 않고 알려 준다).
    private async Task<ExportOutcome> WriteExportAsync(string path)
    {
        var mode = ExportWriteMode.CreateNew;
        if (File.Exists(path))
        {
            if (!await ConfirmReplaceExportAsync(path))
            {
                return ExportOutcome.Cancelled;
            }

            mode = ExportWriteMode.Replace;
        }

        while (true)
        {
            try
            {
                return WriteExport(path, mode);
            }
            catch (ExportTargetExistsException)
            {
                if (!await ConfirmReplaceExportAsync(path))
                {
                    return ExportOutcome.Cancelled;
                }

                mode = ExportWriteMode.Replace;
            }
        }
    }

    private Task<bool> ConfirmReplaceExportAsync(string path) =>
        new PromptViewModel(Dialog).AskAsync(
            "같은 이름의 파일이 있습니다",
            $"{Path.GetFileName(path)} 파일이 이미 있습니다.\n덮어쓰면 그 파일의 내용은 사라지고 지금 근무표로 바뀝니다.\n저장할 곳: {path}",
            "덮어쓰기");

    // 파일을 쓰고 알린다. 쓰지 못하면 이유를 알리고 기존 파일은 그대로 둔다. 이미 있는 파일을 mode가 허락하지 않으면 던진다.
    private ExportOutcome WriteExport(string path, ExportWriteMode mode)
    {
        try
        {
            _excelService.ExportScheduleToExcel(path, ShownYear, ShownMonth, RosterRows.Select(row => row.Staff).ToList(), CurrentAssignments(), Colors.Palette, mode);
        }
        catch (ExportTargetExistsException)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowError(FileErrors.ExportWriteFailed(path, e));
            return ExportOutcome.Failed;
        }

        Announce("파일로 내보냈습니다", false, ("파일 열기", () => OpenPath(path)), ("폴더 열기", () => OpenPath(Path.GetDirectoryName(Path.GetFullPath(path)) ?? path)));
        return ExportOutcome.Exported;
    }

    /// <summary>화면에 보이는 근무표를 그 경로에 내보낸다. 이미 있는 파일은 바꾸지 않고 <see cref="ExportTargetExistsException"/>을 던진다.</summary>
    public void ExportScheduleToExcel(string targetPath)
    {
        if (RosterRows.Count == 0)
        {
            ShowError(FileErrors.ExportEmpty());
            return;
        }

        WriteExport(targetPath, ExportWriteMode.CreateNew);
    }

    // 방금 띄운 오류 확인 대화상자가 있으면 사용자가 확인할 때까지 기다린다. 닫는 것은 그 대화상자를 띄운 쪽(CloseNoticeAsync)이 한다.
    private async Task AcknowledgeNoticeAsync()
    {
        if (Dialog.Current is NoticeDialogViewModel notice)
        {
            await notice.Result;
            Dialog.Close(notice);
        }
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

    /// <summary>
    /// 파일 메뉴의 불러오기. 파일을 고르면 읽고, 읽은 내용을 보이는 대화상자를 띄운다. 저장할 달은 파일 선택 창을 열 때 고른 달이고,
    /// 파일을 고르는 동안에도 작업 중이라 달 이동, 생성하기, 다른 불러오기를 할 수 없다.
    /// </summary>
    [RelayCommand]
    private async Task ShowImportAsync()
    {
        if (!CanImport || PickImportFile is null)
        {
            return;
        }

        IsInFlow = true;
        try
        {
            if (await PickImportFile() is { } path)
            {
                await RunImportAsync(path, SelectedYear, SelectedMonth);
            }
        }
        finally
        {
            IsInFlow = false;
            ReloadDeferred();
        }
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
    // 확인하려고 저장소를 읽다 실패하면(SQLiteException) 저장하지 않고 띄운 대화상자를 닫은 뒤 알린다. 저장한 뒤의 읽기 실패는
    // 저장한 쪽(SaveImported)이 '저장됨 · 표시 못 함'으로 알린다.
    private async Task RunImportAsync(string filePath, int year, int month)
    {
        try
        {
            // 직원과 팀은 저장소에서 새로 읽는다. 화면에 불러 둔 목록은 읽지 못해 비었거나 오래되었을 수 있다.
            if (RefreshStaffAndTeams(reloadRoster: false) is { } unread)
            {
                ShowError(StorageErrors.ReadRosterFailed(year, month, StorageErrors.ReadFailedWhile.Importing, unread));
                return;
            }

            await ReadAndImportAsync(filePath, year, month);
        }
        catch (SQLiteException e)
        {
            if (Dialog.Current is ImportDialogViewModel shown)
            {
                Dialog.Close(shown);
            }

            ShowError(StorageErrors.ReadRosterFailed(year, month, StorageErrors.ReadFailedWhile.Importing, e));
        }
    }

    private async Task ReadAndImportAsync(string filePath, int year, int month)
    {
        // 읽는 동안 고른 달이나 직원이 바뀌면 읽은 내용이 지금 화면과 맞지 않는다.
        int selectedYear = SelectedYear;
        int selectedMonth = SelectedMonth;
        var allStaff = StaffList.ToList();
        var staff = WorkingStaff(year, month);
        var teams = MonthTeams(year, month);

        // 희망 휴무도 직원, 팀과 함께 읽기 전에 잡아 둔다. W를 정리하는 것, 저장할 근무표를 채우는 것, 저장 잠금 안의 검사가
        // 모두 이 한 목록을 쓰므로, 그사이 바뀌었다 돌아온 희망 휴무로 어긋난 근무표가 검사를 지나가지 못한다.
        var wantedOffs = _databaseService.GetWantedOffs(year, month);
        var wantedDays = wantedOffs
            .Select(item => (item.StaffMemberId, item.Day))
            .ToHashSet();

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

            if (IsGenerating || !InputsUnchanged(year, month, staff, teams) || (SelectedYear, SelectedMonth) != (selectedYear, selectedMonth)
                || !IsSameWantedOffs(wantedOffs, _databaseService.GetWantedOffs(year, month)))
            {
                // 달이 바뀌었거나 계산이 시작된 것이 아니라 입력만 바뀌었으면 바뀐 입력을 이름으로 알린다(묻고 난 뒤와 같다).
                bool onlyInputs = !IsGenerating && (SelectedYear, SelectedMonth) == (selectedYear, selectedMonth);
                var changedWhileReading = onlyInputs ? ChangedImportInputs(year, month, allStaff, staff, teams, wantedOffs) : 0;
                ShowError(changedWhileReading != 0 ? FileErrors.ImportChangedWhileAsking(changedWhileReading) : FileErrors.ImportChangedWhileReading());
                return;
            }

            // 희망 휴무로 신청하지 않은 날의 W는 받아들이지 않고 휴무로 둔다. 읽기 전에 잡은 목록을
            // 저장까지 그대로 쓰므로, 묻는 동안 바뀐 희망 휴무로는 읽은 근무표가 맞지 않다(아래에서 본다).
            var unrequestedWanted = new List<string>();
            foreach (var (staffId, dayMap) in result.Assignments)
            {
                foreach (var day in dayMap.Where(pair => pair.Value == ShiftCodes.WantedOff && !wantedDays.Contains((staffId, pair.Key))).Select(pair => pair.Key).ToList())
                {
                    dayMap[day] = ShiftCodes.Off;
                    unrequestedWanted.Add($"{allStaff.First(s => s.Id == staffId).Name} {day}일");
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

            var expected = _databaseService.GetRosterRevision(year, month);
            var dialog = new ImportDialogViewModel(month, Path.GetFileName(filePath), $"직원 {result.Assignments.Count}명의 근무를 읽었습니다", notes, expected.Count != 0, PickImportFile is not null);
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

            // 묻고 난 뒤에도 희망 휴무가 그대로인지 본다. W를 정리할 때 읽은 목록을 쓰므로 바뀌었으면 저장하지 않는다.
            var changed = ChangedImportInputs(year, month, allStaff, staff, teams, wantedOffs);
            bool teamNamesStale = !IsShowingCurrentTeams();
            if (changed != 0 || teamNamesStale)
            {
                LoadStaffAndSetupMonth(); // 바뀐 직원과 팀 이름을 화면에 새로 불러온다. 팀 이름만 바뀐 것은 저장을 막지 않는다.
            }

            if (changed != 0 || (SelectedYear, SelectedMonth) != (selectedYear, selectedMonth))
            {
                ShowError(changed != 0 ? FileErrors.ImportChangedWhileAsking(changed) : FileErrors.ImportChangedWhileReading());
                return;
            }

            SaveImported(result, year, month, allStaff, staff, teams, wantedOffs, expected);
            return;
        }
    }

    // 읽은 근무표를 그 달의 근무표로 저장한다. 손으로 만든 이전 달 근무표도 이월에 쓰도록, 규칙을 어긴 파일도 경고와 함께 저장한다.
    // 희망 휴무는 W를 정리할 때 읽은 목록이다. 저장 잠금 안에서 입력을 다시 읽어, 묻고 난 뒤에 바뀌었으면 저장하지 않는다.
    private void SaveImported(RosterImportResult result, int year, int month, List<StaffMemberEntity> allStaff, List<StaffMemberEntity> staff, List<TeamEntity> teams,
        List<WantedOffEntity> wantedOffs, DatabaseService.RosterRevision expected)
    {
        bool shown = (year, month) == (SelectedYear, SelectedMonth);

        // 보이는 달이든 아니든 읽기 전에 잡은 직원과 희망 휴무로 저장할 근무표를 채운다(DisplaySchedule이 채우는 것과 같다).
        // 화면은 저장한 뒤에 채우므로, 저장하지 못하면 화면은 그대로다.
        var assignments = DisplayAssignments(result.Assignments, year, month, staff, wantedOffs);

        // 저장할 근무표에서 알릴 내용도 저장 전에 같은 입력으로 센다. 저장한 뒤에 저장소나 화면 상태를 다시 읽으면 그사이 바뀐 값으로
        // 저장한 근무표에 있던 어긋남을 놓칠 수 있고, 읽기에 실패하면 저장한 근무표를 실패로 알리게 된다.
        int issueCount;
        var clashes = new List<string>();
        RosterRelaxation relaxation;
        try
        {
            // 휴무와 연속 근무 완화를 추정한다.
            relaxation = RelaxationPlanner.Infer(year, month, staff, assignments, Teams, _databaseService.GetCarryover(year, month, staff));
            issueCount = CountImportedIssues(year, month, allStaff, staff, teams, wantedOffs, assignments, relaxation);
            var wantedDays = wantedOffs.Select(item => (item.StaffMemberId, item.Day)).ToHashSet();
            foreach (var member in StaffRoster.InRoster(staff, year, month, assignments.Keys))
            {
                foreach (var (day, code) in assignments[member.Id].OrderBy(pair => pair.Key))
                {
                    if (ShiftCodes.IsWorking(code) && wantedDays.Contains((member.Id, day)))
                    {
                        clashes.Add($"{member.Name} {day}일 {code}");
                    }
                }
            }
        }
        catch (Exception e)
        {
            ShowError(StorageErrors.SaveRosterFailed(year, month, SavedRosterShownAfterFailure(year, month), e));
            return;
        }

        var info = new SavedRosterInfoEntity
        {
            MadeOn = DateTime.Today.ToString("yyyy-MM-dd"),
            Origin = RosterOrigin.Imported,
            StopReason = ScheduleStopReason.None,
            Fingerprint = RosterFingerprint.Compute(year, month, staff, teams),
            Relaxations = relaxation.Encode(),
        };
        var error = SaveRoster(year, month, assignments, info, expected, () =>
        {
            // 잠금 안에서 입력을 다시 읽어, 근무표를 채울 때 쓴 입력과 견준다. 행을 맞추는 데 쓴 이 달에 일하지 않는 직원도 본다.
            // 팀은 번호만 비교한다(만들기와 같다). 바뀐 입력은 이름으로 알린다.
            var changed = ChangedImportInputs(year, month, allStaff, staff, teams, wantedOffs);
            return changed != 0 ? FileErrors.ImportChangedWhileAsking(changed) : null;
        });
        if (error is not null)
        {
            RestoreAfterFailedSave(year, month); // 다른 쪽이 먼저 저장했을 수 있으므로 화면을 저장된 근무표로 맞춘다.
            ShowError(error);
            return;
        }

        _log.Info(
            "roster.imported",
            ("year", year),
            ("month", month),
            ("matchedStaff", result.Assignments.Count),
            ("skippedRows", result.UnmatchedRows.Count + result.ConflictRows.Count + result.AmbiguousRows.Count + result.DuplicateRows.Count));

        // 희망 휴무인 날에 근무가 있는 칸은 가져오기를 막지 않고 경고로 알린다. 화면에 보이지 않는 달(생성하기 대화상자의 전월 불러오기)도 같다.
        // 화면을 채우지 못한 경우에도 이 경고를 함께 알려야 하므로 화면을 채우기 전에 문장을 만들어 둔다.
        string warning = string.Empty;
        if (issueCount > 0)
        {
            warning = $"확인할 내용 {issueCount}건이 있습니다";
            var notes = new List<string>();
            AddNote(notes, "희망 휴무인데 근무가 있는 칸", clashes);
            warning += notes.Count > 0 ? $". {notes[0]}" : string.Empty;
        }

        // 저장은 끝났다. 화면을 채우다 실패해도 저장 실패로 알리지 않는다. 한 번 더 채워 보고(잠깐의 읽기 실패는 이때 풀린다),
        // 그래도 안 되면 저장했지만 보이지 못했다고 경고와 함께 알린다.
        if (shown)
        {
            try
            {
                try
                {
                    DisplaySchedule(assignments, year, month, rules: RosterRuleSet.Current);
                }
                catch (Exception)
                {
                    DisplaySchedule(assignments, year, month, rules: RosterRuleSet.Current);
                }
            }
            catch (Exception e)
            {
                ShowSavedNotShown(year, month);
                ShowError(FileErrors.ImportSavedButNotShown(year, month, e, warning));
                return;
            }
        }

        string message = $"{month}월 근무표를 불러와 저장했습니다";
        if (!relaxation.IsNone)
        {
            message += ". " + RelaxationTexts.ImportNote(year, month, relaxation, id => staff.FirstOrDefault(s => s.Id == id)?.Name ?? $"직원 {id}");
        }

        if (warning.Length > 0)
        {
            message += $". {warning}";
            if (!shown)
            {
                message += $". {month}월 근무표를 열면 볼 수 있습니다";
            }
        }

        Announce(message);
    }

    // 화면에 보이지 않는 달의 저장에 쓸 근무표. DisplaySchedule이 채우는 것과 같다: 그 달에 일하는 모든 직원의 날마다
    // 칸이 있고, 파일에 없는 직원은 모든 날을 휴무로 두며, 희망 휴무로 신청한 날의 휴무 칸은 W로 저장한다.
    // 희망 휴무는 W를 정리할 때 읽은 목록을 그대로 쓴다. 저장 잠금 안의 검사도 같은 목록을 기준으로 하므로, 여기서 다시 읽으면
    // 묻고 난 뒤의 바뀐 희망 휴무가 채운 칸과 검사가 어긋난다.
    private Dictionary<uint, Dictionary<int, string>> DisplayAssignments(Dictionary<uint, Dictionary<int, string>> assignments, int year, int month, List<StaffMemberEntity> staff, List<WantedOffEntity> wantedOffs)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);
        var wantedDays = wantedOffs
            .Select(item => (item.StaffMemberId, item.Day))
            .ToHashSet();
        var filled = new Dictionary<uint, Dictionary<int, string>>(assignments.Count);
        foreach (var person in StaffRoster.InRoster(staff, year, month, assignments.Keys))
        {
            assignments.TryGetValue(person.Id, out var read);
            var dayMap = new Dictionary<int, string>(daysInMonth);
            for (int d = 1; d <= daysInMonth; d++)
            {
                string code = read is not null && read.TryGetValue(d, out var saved) ? saved : ShiftCodes.Off;
                if (wantedDays.Contains((person.Id, d)) && ShiftCodes.IsOff(code))
                {
                    code = ShiftCodes.WantedOff;
                }

                dayMap[d] = code;
            }

            filled[person.Id] = dayMap;
        }

        return filled;
    }

    // 화면에 보이지 않는 달에 저장한 근무표의 확인할 내용 건수. 옆 창이 보이는 달에 세는 것과 같은 규칙(규칙 위반, 희망 휴무와 어긋난 근무)을
    // 근무표를 채울 때 쓴 직원과 희망 휴무로 센다. 화면과 옆 창은 건드리지 않는다.
    private int CountImportedIssues(int year, int month, List<StaffMemberEntity> allStaff, List<StaffMemberEntity> staff, List<TeamEntity> teams,
        List<WantedOffEntity> wantedOffs, Dictionary<uint, Dictionary<int, string>> assignments, RosterRelaxation relaxation)
    {
        var rows = StaffRoster.InRoster(staff, year, month, assignments.Keys);
        var warnings = RosterValidator.ValidateRoster(
            year,
            month,
            rows,
            assignments,
            RosterRuleSet.Current, // 불러온 근무표는 2.1.0 이후의 근무표다.
            wantedOffs,
            rows.Where(member => member.Role != NurseRole.Leader).Select(member => member.Id).ToHashSet(),
            _databaseService.GetCarryover(year, month, rows),
            Teams,
            savedRoster: true,
            relaxation: relaxation);
        return RosterIssueFinder.Find(year, month, allStaff, teams, assignments, wantedOffs, warnings, null).Count;
    }

    // 불러온 근무표를 채울 때 쓴 입력(그 달에 일하는 직원, 행을 맞추는 데 쓴 모든 직원, 팀 번호, 희망 휴무) 중 지금 저장소와 다른 것.
    // 팀은 번호만 비교한다(만들기와 같다).
    private GenerationErrors.ChangedInput ChangedImportInputs(int year, int month, List<StaffMemberEntity> allStaff, List<StaffMemberEntity> staff,
        List<TeamEntity> teams, List<WantedOffEntity> wantedOffs)
    {
        GenerationErrors.ChangedInput changed = 0;
        if (!IsSameStaff(staff, _databaseService.GetStaffWorkingIn(year, month)) || !IsSameStaff(allStaff, _databaseService.GetAllStaff()))
        {
            changed |= GenerationErrors.ChangedInput.Staff;
        }

        if (!IsSameTeams(teams, SavedMonthTeams(year, month)))
        {
            changed |= GenerationErrors.ChangedInput.Teams;
        }

        if (!IsSameWantedOffs(wantedOffs, _databaseService.GetWantedOffs(year, month)))
        {
            changed |= GenerationErrors.ChangedInput.WantedOffs;
        }

        return changed;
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
