using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MiniExcelLibs;
using NurseScheduler.Models;
using NurseScheduler.Services.Errors;

namespace NurseScheduler.Services.Excel;

/// <summary>내보낼 곳에 이미 파일이 있을 때의 동작. 기존 파일은 사용자가 덮어쓰기를 고른 경우에만 바꾼다.</summary>
public enum ExportWriteMode
{
    /// <summary>파일이 없을 때만 쓴다. 있으면(확인한 뒤에 생긴 경우 포함) <see cref="ExportTargetExistsException"/>을 던지고 아무것도 바꾸지 않는다.</summary>
    CreateNew,

    /// <summary>사용자가 덮어쓰기를 고른 뒤에만 쓴다. 새 내용이 모두 쓰인 뒤에 한 번에 바꾸므로 실패하면 기존 파일이 그대로 남는다.</summary>
    Replace,
}

/// <summary>내보낼 곳에 이미 파일이 있어 쓰지 않았다. 입출력 오류의 하나이므로 다른 쓰기 실패와 같이 처리하되, 덮어쓸지 묻는 데 쓴다.</summary>
public sealed class ExportTargetExistsException(string path, Exception? inner = null)
    : IOException($"이미 있는 파일입니다: {path}", inner)
{
    public string Path { get; } = path;
}

public class RosterExcelService
{
    /// <summary>
    /// Exports the monthly roster to an Excel file with shift columns and summary rows.
    /// </summary>
    /// <param name="palette">근무 코드별 색. 없으면 기본색을 쓴다.</param>
    /// <param name="mode">기존 파일이 있을 때의 동작. 기본값은 기존 파일을 건드리지 않는 <see cref="ExportWriteMode.CreateNew"/>다.</param>
    public virtual void ExportScheduleToExcel(
        string filePath,
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> allStaff,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments,
        ShiftPalette? palette = null,
        ExportWriteMode mode = ExportWriteMode.CreateNew)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);

        // 그 달에 일하는 직원과, 퇴사 전에 저장한 근무표라 줄이 남은 직원을 모두 내보낸다.
        var staffMembers = StaffRoster.InRoster(allStaff, year, month, assignments.Keys);
        var rows = new List<Dictionary<string, object?>>();

        // Build header & staff rows
        foreach (var staff in staffMembers)
        {
            var row = new Dictionary<string, object?>
            {
                ["ID"] = staff.Id,
                ["이름"] = staff.Name,
                ["팀"] = staff.TeamDisplayName,
                ["역할"] = staff.RoleDisplayName
            };

            int dCount = 0, eCount = 0, nCount = 0, mCount = 0, offCount = 0;

            for (int day = 1; day <= daysInMonth; day++)
            {
                string shift = ShiftCodes.Off;
                if (assignments.TryGetValue(staff.Id, out var dayMap) && dayMap.TryGetValue(day, out var code))
                {
                    shift = code;
                }

                row[$"{day}일"] = shift;

                switch (shift)
                {
                    case ShiftCodes.Day: dCount++; break;
                    case ShiftCodes.Evening: eCount++; break;
                    case ShiftCodes.Night: nCount++; break;
                    case ShiftCodes.Mid: mCount++; break;
                    default: offCount++; break;
                }
            }

            row["D 합계"] = dCount;
            row["E 합계"] = eCount;
            row["N 합계"] = nCount;
            row["M 합계"] = mCount;
            row["OFF 합계"] = offCount;
            row["총 근무"] = dCount + eCount + nCount + mCount;

            rows.Add(row);
        }

        // Summary Rows for Daily Staffing Counts
        // Pre-create summary dictionaries with consistent schema
        Dictionary<string, object?> CreateSummaryRow(string title)
        {
            var r = new Dictionary<string, object?>
            {
                ["ID"] = "",
                ["이름"] = title,
                ["팀"] = "",
                ["역할"] = ""
            };
            for (int day = 1; day <= daysInMonth; day++)
            {
                r[$"{day}일"] = 0;
            }
            r["D 합계"] = "";
            r["E 합계"] = "";
            r["N 합계"] = "";
            r["M 합계"] = "";
            r["OFF 합계"] = "";
            r["총 근무"] = "";
            return r;
        }

        var dSummaryRow = CreateSummaryRow("일일 D 근무자 수");
        var eSummaryRow = CreateSummaryRow("일일 E 근무자 수");
        var nSummaryRow = CreateSummaryRow("일일 N 근무자 수");
        var mSummaryRow = CreateSummaryRow("일일 M 근무자 수");
        var offSummaryRow = CreateSummaryRow("일일 OFF 수");

        for (int day = 1; day <= daysInMonth; day++)
        {
            int dTotal = 0, eTotal = 0, nTotal = 0, mTotal = 0, offTotal = 0;

            foreach (var staff in staffMembers)
            {
                string shift = ShiftCodes.Off;
                if (assignments.TryGetValue(staff.Id, out var dayMap) && dayMap.TryGetValue(day, out var code))
                {
                    shift = code;
                }

                switch (shift)
                {
                    case ShiftCodes.Day: dTotal++; break;
                    case ShiftCodes.Evening: eTotal++; break;
                    case ShiftCodes.Night: nTotal++; break;
                    case ShiftCodes.Mid: mTotal++; break;
                    default: offTotal++; break;
                }
            }

            dSummaryRow[$"{day}일"] = dTotal;
            eSummaryRow[$"{day}일"] = eTotal;
            nSummaryRow[$"{day}일"] = nTotal;
            mSummaryRow[$"{day}일"] = mTotal;
            offSummaryRow[$"{day}일"] = offTotal;
        }

        Dictionary<string, object?>[] summaryRows = [dSummaryRow, eSummaryRow, nSummaryRow, mSummaryRow, offSummaryRow];
        rows.AddRange(summaryRows);

        // 메모리에서 저장과 색 입히기를 끝낸 뒤에야 파일을 건드려, 중간에 실패해도 기존 파일이 남는다.
        using var buffer = new MemoryStream();
        MiniExcel.SaveAs(buffer, rows);

        var dayHeaders = Enumerable.Range(1, daysInMonth).Select(day => $"{day}일").ToList();
        RosterExcelStyler.Apply(buffer, dayHeaders, palette ?? ShiftPalette.Default);

        Publish(filePath, buffer, mode);
    }

    /// <summary>
    /// 같은 폴더의 임시 파일에 먼저 다 쓴 뒤 대상 이름으로 옮긴다. 실패하면 임시 파일을 지운다.
    /// <see cref="ExportWriteMode.CreateNew"/>는 이미 있는 파일을 덮어쓰지 않는 옮기기(운영체제가 존재 여부를 검사하고 옮기는 한 동작)라서
    /// 확인한 뒤에 파일이 생겨도 그 파일을 바꾸지 않는다. <see cref="ExportWriteMode.Replace"/>는 한 번의 이름 바꾸기로 바꾸므로
    /// 다른 프로그램이 열어 두어 실패하면 기존 파일의 바이트가 그대로 남고, 성공하면 새 내용이 통째로 보인다.
    /// </summary>
    private static void Publish(string filePath, MemoryStream content, ExportWriteMode mode)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tempPath, content.ToArray());
            try
            {
                File.Move(tempPath, filePath, overwrite: mode == ExportWriteMode.Replace);
            }
            catch (IOException e) when (mode == ExportWriteMode.CreateNew && File.Exists(filePath))
            {
                throw new ExportTargetExistsException(filePath, e);
            }
        }
        catch
        {
            File.Delete(tempPath);
            throw;
        }
    }

    /// <summary>
    /// 월간 근무표 엑셀 파일을 읽는다. 기존 직원과 맞는 행의 근무만 가져오고 직원 정보는 건드리지 않는다.
    /// 파일에 월 정보가 없어서 날짜 열 수(1일~N일)가 선택한 달의 일수와 같은지로만 다른 달의 파일을 걸러낸다.
    /// 행은 ID와 이름을 함께 보고 직원을 찾는다. 다른 PC에서 만든 파일은 같은 ID가 다른 사람일 수 있으므로, 이름이 다른 직원의 것이거나
    /// ID의 직원이 파일의 다른 행에 있거나 파일에 ID와 이름이 어긋난 행이 있으면 ID만으로 맞추지 않는다.
    /// ID가 이 달에 일하지 않는 직원이면 이름이 무엇이든 그 직원의 행이므로, 이름이 달라도 이름으로 맞추지 않고 건너뛴다.
    /// 읽을 수 없는 파일이거나 쓸 만한 행이 없으면 <see cref="RosterImportException"/>을 던지고,
    /// 일부만 건너뛰었으면 건너뛴 내용을 결과에 담아 돌려준다.
    /// </summary>
    public virtual RosterImportResult ImportScheduleFromExcel(
        string filePath,
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> allStaff)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);

        // 그 달에 일하는 직원과만 맞춘다. 그 뒤에 퇴사한 직원도 일한 달의 파일에서는 맞고, 이미 퇴사한 달의 파일에서는 맞지 않는 행이 된다.
        var staffMembers = StaffRoster.WorkingIn(allStaff, year, month);
        var staffByName = staffMembers.ToLookup(s => s.Name);
        var staffById = staffMembers.ToDictionary(s => s.Id);
        var notWorkingById = allStaff.Where(s => !StaffRoster.WorksIn(s, year, month)).ToDictionary(s => s.Id);

        var rows = ReadRows(filePath);
        var columns = ReadColumns(rows, daysInMonth);

        var assignments = new Dictionary<uint, Dictionary<int, string>>();
        var unmatchedRows = new List<string>();
        var conflictRows = new List<string>();
        var ambiguousRows = new List<string>();
        var renamedRows = new List<string>();
        var duplicateRows = new List<string>();
        var unknownCodes = new List<string>();

        var staffRows = new List<(int ExcelRow, IDictionary<string, object?> Row, string? IdText, string Name)>();
        for (int index = 1; index < rows.Count; index++)
        {
            var row = rows[index];
            int excelRow = index + 1;

            // 모든 칸이 빈 행만 빈 행이다. 근무만 있고 이름·ID가 없는 행은 아래에서 알린다.
            if (row.Values.All(value => string.IsNullOrWhiteSpace(value?.ToString())))
            {
                continue;
            }

            string? idText = CellText(row, columns.Id)?.Trim();
            string name = CellText(row, columns.Name)?.Trim() ?? string.Empty;

            // 내보내기가 맨 아래에 붙이는 일별 집계 행은 직원 행이 아니다.
            if (name.StartsWith(SummaryRowPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            staffRows.Add((excelRow, row, idText, name));
        }

        StaffMemberEntity? StaffWithId(string? idText) =>
            uint.TryParse(idText, out uint id) ? staffById.GetValueOrDefault(id) : null;

        StaffMemberEntity? KnownWithId(string? idText) =>
            uint.TryParse(idText, out uint id) ? staffById.GetValueOrDefault(id) ?? notWorkingById.GetValueOrDefault(id) : null;

        // ID와 이름이 서로 다른 직원을 가리키는 행이 하나라도 있으면 다른 PC에서 만든 파일로 보고 ID만으로는 맞추지 않는다.
        // 이 달에 일하지 않는 직원의 ID도 그 직원을 가리키는 ID이므로, 이름이 일하는 다른 직원을 가리키면 어긋난 행이다.
        bool idsAreForeign = staffRows.Any(r =>
            KnownWithId(r.IdText) is { } byId && r.Name != byId.Name && staffByName[r.Name].Any() && !staffByName[r.Name].Contains(byId));
        var namesInFile = staffRows.Select(r => r.Name).ToHashSet();

        foreach (var (excelRow, row, idText, name) in staffRows)
        {
            if (string.IsNullOrEmpty(idText) && string.IsNullOrEmpty(name))
            {
                unmatchedRows.Add($"엑셀 {excelRow}행(이름·ID 없음)");
                continue;
            }

            StaffMemberEntity? staff;
            if (StaffWithId(idText) is { } byId)
            {
                if (name != byId.Name &&
                    (staffByName[name].Any() || idsAreForeign || namesInFile.Contains(byId.Name)))
                {
                    // ID의 직원이 이 행의 사람이라고 믿을 수 없다. 어느 쪽이 맞는지 알 수 없으므로 아무도 건드리지 않는다.
                    conflictRows.Add($"엑셀 {excelRow}행{(name.Length > 0 ? " " + name : string.Empty)}(ID {byId.Id}: {byId.Name})");
                    continue;
                }

                staff = byId;
                if (name.Length > 0 && name != byId.Name)
                {
                    renamedRows.Add($"엑셀 {excelRow}행 {name}→{byId.Name}");
                }
            }
            else if (uint.TryParse(idText, out uint leftId) && notWorkingById.TryGetValue(leftId, out var left))
            {
                if (idsAreForeign || (name != left.Name && staffByName[name].Any()))
                {
                    // ID는 이 달에 일하지 않는 직원을, 이름은 다른 직원을 가리키거나 이 파일의 ID를 믿을 수 없다. 둘 다 알리고 아무도 건드리지 않는다.
                    conflictRows.Add($"엑셀 {excelRow}행{(name.Length > 0 ? " " + name : string.Empty)}(ID {left.Id}: {left.Name}, 이 달에는 퇴사한 직원)");
                    continue;
                }

                // 이 달에는 일하지 않는 직원의 행이다. 퇴사한 뒤에 이름을 고쳤으면 파일의 이름이 지금 이름과 달라도 그 직원의 행이므로
                // 이름으로 보지 않고, 같은 이름의 다른 직원으로 맞추지도 않는다.
                unmatchedRows.Add(name.Length > 0
                    ? $"엑셀 {excelRow}행 {name}(이 달에는 퇴사한 직원)"
                    : $"엑셀 {excelRow}행(ID {idText}, 이 달에는 퇴사한 직원)");
                continue;
            }
            else
            {
                var sameName = staffByName[name].ToList();
                if (sameName.Count > 1)
                {
                    ambiguousRows.Add($"엑셀 {excelRow}행 {name}");
                    continue;
                }

                staff = sameName.FirstOrDefault();
            }

            if (staff is null)
            {
                unmatchedRows.Add(string.IsNullOrEmpty(name) ? $"엑셀 {excelRow}행(ID {idText})" : $"엑셀 {excelRow}행 {name}");
                continue;
            }

            if (assignments.ContainsKey(staff.Id))
            {
                duplicateRows.Add($"엑셀 {excelRow}행 {staff.Name}");
                continue;
            }

            var dayMap = new Dictionary<int, string>();
            for (int day = 1; day <= daysInMonth; day++)
            {
                string raw = CellText(row, columns.Days[day])?.Trim().ToUpperInvariant() ?? string.Empty;
                if (raw == string.Empty || raw == "/")
                {
                    dayMap[day] = ShiftCodes.Off;
                }
                else if (ShiftCodes.AllShifts.Contains(raw) || raw == ShiftCodes.WantedOff)
                {
                    dayMap[day] = raw;
                }
                else
                {
                    // 알 수 없는 코드는 휴무로 두되 사용자에게 알린다.
                    dayMap[day] = ShiftCodes.Off;
                    unknownCodes.Add($"{staff.Name} {day}일 '{raw}'");
                }
            }

            assignments[staff.Id] = dayMap;
        }

        if (assignments.Count == 0)
        {
            int skipped = unmatchedRows.Count + conflictRows.Count + ambiguousRows.Count;
            throw new RosterImportException(skipped == 0
                ? FileErrors.ImportNoStaffRows()
                : FileErrors.ImportNoMatchingStaff(skipped, conflictRows));
        }

        return new RosterImportResult(
            assignments,
            unmatchedRows,
            conflictRows,
            ambiguousRows,
            renamedRows,
            duplicateRows,
            unknownCodes,
            staffMembers.Where(s => !assignments.ContainsKey(s.Id)).ToList());
    }

    private static string? CellText(IDictionary<string, object?> row, string? column) =>
        column is not null && row.TryGetValue(column, out var value) ? value?.ToString() : null;

    private const string SummaryRowPrefix = "일일 ";

    // 근무표가 이만큼 길 수는 없다. 엉뚱한 큰 파일을 끝까지 읽느라 멈춘 것처럼 보이지 않게 여기서 멈춘다.
    private const int MaxRows = 1000;

    // 머리글 행을 포함한 모든 행을 열 문자(A, B, ...)를 키로 읽는다. 머리글만 있는 파일도 머리글을 읽을 수 있다.
    private static List<IDictionary<string, object?>> ReadRows(string filePath)
    {
        try
        {
            // 엑셀이 열어 둔 파일도 읽을 수 있게 공유를 허용해 직접 연다. 확장자가 아니라 내용으로 xlsx인지 가린다.
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var rows = new List<IDictionary<string, object?>>();
            // NativeAOT에서는 dynamic 바인딩이 실패하므로 object로 받아 형식을 확인한다.
            foreach (object? item in MiniExcel.Query(stream, useHeaderRow: false))
            {
                if (rows.Count > MaxRows)
                {
                    throw new RosterImportException(FileErrors.ImportTooManyRows(MaxRows));
                }

                if (item is IDictionary<string, object?> row)
                {
                    rows.Add(row);
                }
            }

            return rows;
        }
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException or RosterImportException))
        {
            throw new RosterImportException(FileErrors.ImportNotXlsx(e));
        }
    }

    private sealed record Columns(string? Name, string? Id, IReadOnlyDictionary<int, string> Days);

    // 머리글의 앞뒤 공백과 ID의 대소문자는 무시한다. 이름·ID 열 중 하나와 1일부터 이어지는 날짜 열이 있어야 하고,
    // 날짜 열 수가 선택한 달의 일수와 같아야 한다.
    private static Columns ReadColumns(List<IDictionary<string, object?>> rows, int daysInMonth)
    {
        if (rows.Count == 0)
        {
            throw new RosterImportException(FileErrors.ImportEmpty());
        }

        string? nameColumn = null;
        string? idColumn = null;
        var dayColumns = new Dictionary<int, string>();
        foreach (var (column, value) in rows[0])
        {
            string header = value?.ToString()?.Trim() ?? string.Empty;
            if (header == "이름")
            {
                nameColumn ??= column;
            }
            else if (header.Equals("ID", StringComparison.OrdinalIgnoreCase))
            {
                idColumn ??= column;
            }
            else if (header.EndsWith('일') && int.TryParse(header.AsSpan(0, header.Length - 1), out int day) && day >= 1)
            {
                if (!dayColumns.TryAdd(day, column))
                {
                    throw new RosterImportException(FileErrors.ImportDuplicateDayColumn(day));
                }
            }
        }

        if (nameColumn is null && idColumn is null)
        {
            throw new RosterImportException(FileErrors.ImportNoNameOrIdColumn());
        }

        if (dayColumns.Count == 0 || !dayColumns.Keys.Order().SequenceEqual(Enumerable.Range(1, dayColumns.Count)))
        {
            throw new RosterImportException(FileErrors.ImportNoDayColumns());
        }

        if (dayColumns.Count != daysInMonth)
        {
            throw new RosterImportException(FileErrors.ImportWrongMonth(dayColumns.Count, daysInMonth));
        }

        return new Columns(nameColumn, idColumn, dayColumns);
    }
}

/// <summary>엑셀 불러오기 결과. 건너뛴 내용을 함께 담아 화면이 사용자에게 알릴 수 있게 한다.</summary>
public sealed record RosterImportResult(
    Dictionary<uint, Dictionary<int, string>> Assignments,
    IReadOnlyList<string> UnmatchedRows,
    IReadOnlyList<string> ConflictRows,
    IReadOnlyList<string> AmbiguousRows,
    IReadOnlyList<string> RenamedRows,
    IReadOnlyList<string> DuplicateRows,
    IReadOnlyList<string> UnknownCodes,
    IReadOnlyList<StaffMemberEntity> MissingStaff);

/// <summary>불러올 수 없는 파일이다. 이유는 <see cref="Error"/>의 코드와 값에 있고, 문구는 화면 쪽이 만든다.</summary>
public sealed class RosterImportException(AppError error) : Exception(error.Code, error.Cause)
{
    public AppError Error { get; } = error;
}
