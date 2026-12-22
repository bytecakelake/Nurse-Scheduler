using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MiniExcelLibs;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Excel;

public class RosterExcelService
{
    /// <summary>
    /// Exports the monthly roster to an Excel file with shift columns and summary rows.
    /// </summary>
    public void ExportScheduleToExcel(
        string filePath,
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> staffMembers,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);
        var rows = new List<Dictionary<string, object?>>();

        // Build header & staff rows
        foreach (var staff in staffMembers)
        {
            var row = new Dictionary<string, object?>
            {
                ["ID"] = staff.Id,
                ["이름"] = staff.Name,
                ["팀"] = staff.Team.ToString(),
                ["역할"] = staff.Role.ToString()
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
        RosterExcelStyler.Apply(buffer, dayHeaders);

        WriteReplacing(filePath, buffer);
    }

    /// <summary>같은 폴더의 임시 파일에 먼저 쓰고 대상 파일로 바꿔 끼운다. 실패하면 임시 파일을 지운다.</summary>
    private static void WriteReplacing(string filePath, MemoryStream content)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tempPath, content.ToArray());
            File.Move(tempPath, filePath, overwrite: true);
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
    /// 읽을 수 없는 파일이거나 쓸 만한 행이 없으면 <see cref="RosterImportException"/>을 던지고,
    /// 일부만 건너뛰었으면 건너뛴 내용을 결과에 담아 돌려준다.
    /// </summary>
    public RosterImportResult ImportScheduleFromExcel(
        string filePath,
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> staffMembers)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);
        var staffByName = staffMembers.GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.First().Id);
        var staffById = staffMembers.ToDictionary(s => s.Id);

        List<IDictionary<string, object?>> rows = ReadRows(filePath);

        ValidateColumns(rows, daysInMonth);

        var assignments = new Dictionary<uint, Dictionary<int, string>>();
        var unmatchedRows = new List<string>();
        var duplicateRows = new List<string>();
        var unknownCodes = new List<string>();

        foreach (var row in rows)
        {
            string? idText = CellText(row, "ID")?.Trim();
            string name = CellText(row, "이름")?.Trim() ?? string.Empty;

            // 빈 행과 내보내기가 맨 아래에 붙이는 일별 집계 행은 직원 행이 아니다.
            if ((string.IsNullOrEmpty(idText) && string.IsNullOrEmpty(name)) || name.StartsWith(SummaryRowPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            uint? matchedStaffId = null;
            if (uint.TryParse(idText, out uint id) && staffById.ContainsKey(id))
            {
                matchedStaffId = id;
            }
            else if (staffByName.TryGetValue(name, out uint foundId))
            {
                matchedStaffId = foundId;
            }

            if (matchedStaffId is not uint staffId)
            {
                unmatchedRows.Add(string.IsNullOrEmpty(name) ? $"ID {idText}" : name);
                continue;
            }

            string staffName = staffById[staffId].Name;
            if (assignments.ContainsKey(staffId))
            {
                duplicateRows.Add(staffName);
                continue;
            }

            var dayMap = new Dictionary<int, string>();
            for (int day = 1; day <= daysInMonth; day++)
            {
                string raw = CellText(row, $"{day}일")?.Trim().ToUpperInvariant() ?? string.Empty;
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
                    unknownCodes.Add($"{staffName} {day}일 '{raw}'");
                }
            }

            assignments[staffId] = dayMap;
        }

        if (assignments.Count == 0)
        {
            throw new RosterImportException(unmatchedRows.Count == 0
                ? "파일에 직원 행이 없어 불러오지 않았습니다."
                : $"파일의 이름·ID와 일치하는 직원이 없어 불러오지 않았습니다. (맞지 않는 행 {unmatchedRows.Count}개)");
        }

        return new RosterImportResult(
            assignments,
            unmatchedRows,
            duplicateRows,
            unknownCodes,
            staffMembers.Where(s => !assignments.ContainsKey(s.Id)).ToList());
    }

    private static string? CellText(IDictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var value) ? value?.ToString() : null;

    private const string SummaryRowPrefix = "일일 ";

    private static List<IDictionary<string, object?>> ReadRows(string filePath)
    {
        try
        {
            // 엑셀이 열어 둔 파일도 읽을 수 있게 공유를 허용해 직접 연다. 확장자가 아니라 내용으로 xlsx인지 가린다.
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var rows = new List<IDictionary<string, object?>>();
            // NativeAOT에서는 dynamic 바인딩이 실패하므로 object로 받아 형식을 확인한다.
            foreach (object? item in MiniExcel.Query(stream, useHeaderRow: true))
            {
                if (item is IDictionary<string, object?> row)
                {
                    rows.Add(row);
                }
            }

            return rows;
        }
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException))
        {
            throw new RosterImportException("엑셀(.xlsx) 파일이 아니거나 손상되어 읽을 수 없습니다.", e);
        }
    }

    // 이름·ID 열과 1일부터 이어지는 날짜 열이 있어야 하고, 날짜 열 수가 선택한 달의 일수와 같아야 한다.
    private static void ValidateColumns(List<IDictionary<string, object?>> rows, int daysInMonth)
    {
        var headers = rows.SelectMany(row => row.Keys).ToHashSet();
        if (!headers.Contains("이름") && !headers.Contains("ID"))
        {
            throw new RosterImportException("'이름' 또는 'ID' 열이 없어 근무표 파일로 읽을 수 없습니다.");
        }

        var days = headers
            .Where(header => header.EndsWith('일') && int.TryParse(header.AsSpan(0, header.Length - 1), out _))
            .Select(header => int.Parse(header.AsSpan(0, header.Length - 1)))
            .Where(day => day >= 1)
            .Distinct()
            .Order()
            .ToList();

        if (days.Count == 0 || !days.SequenceEqual(Enumerable.Range(1, days.Count)))
        {
            throw new RosterImportException("'1일', '2일'처럼 1일부터 이어지는 날짜 열이 없어 근무표 파일로 읽을 수 없습니다.");
        }

        if (days.Count != daysInMonth)
        {
            throw new RosterImportException($"파일은 {days.Count}일까지 있는데 선택한 달은 {daysInMonth}일까지여서 다른 달의 파일로 보고 불러오지 않았습니다.");
        }
    }
}

/// <summary>엑셀 불러오기 결과. 건너뛴 내용을 함께 담아 화면이 사용자에게 알릴 수 있게 한다.</summary>
public sealed record RosterImportResult(
    Dictionary<uint, Dictionary<int, string>> Assignments,
    IReadOnlyList<string> UnmatchedRows,
    IReadOnlyList<string> DuplicateRows,
    IReadOnlyList<string> UnknownCodes,
    IReadOnlyList<StaffMemberEntity> MissingStaff);

/// <summary>불러올 수 없는 파일이다. 메시지는 사용자에게 그대로 보여 줄 수 있다.</summary>
public sealed class RosterImportException(string message, Exception? inner = null) : Exception(message, inner);
