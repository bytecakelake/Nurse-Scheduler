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
    /// Imports monthly schedule assignments from an Excel file.
    /// Strictly imports schedule shifts mapped to existing staff; does not modify staff master data.
    /// </summary>
    public Dictionary<uint, Dictionary<int, string>> ImportScheduleFromExcel(
        string filePath,
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> staffMembers)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);
        var staffByName = staffMembers.ToDictionary(s => s.Name, s => s.Id);
        var staffById = staffMembers.ToDictionary(s => s.Id);

        var result = new Dictionary<uint, Dictionary<int, string>>();

        var excelRows = MiniExcel.Query(filePath, useHeaderRow: true).ToList();

        foreach (IDictionary<string, object?> row in excelRows)
        {
            if (row == null) continue;

            uint? matchedStaffId = null;

            if (row.TryGetValue("ID", out var idObj) && idObj != null && uint.TryParse(idObj.ToString(), out uint id) && staffById.ContainsKey(id))
            {
                matchedStaffId = id;
            }
            else if (row.TryGetValue("이름", out var nameObj) && nameObj != null && staffByName.TryGetValue(nameObj.ToString()?.Trim() ?? string.Empty, out uint foundId))
            {
                matchedStaffId = foundId;
            }

            if (matchedStaffId == null)
            {
                // Likely a summary row or unknown staff, skip
                continue;
            }

            var dayMap = new Dictionary<int, string>();

            for (int day = 1; day <= daysInMonth; day++)
            {
                string key = $"{day}일";
                string shift = ShiftCodes.Off;

                if (row.TryGetValue(key, out var val) && val != null)
                {
                    string raw = val.ToString()?.Trim().ToUpperInvariant() ?? ShiftCodes.Off;
                    if (ShiftCodes.AllShifts.Contains(raw) || raw == ShiftCodes.WantedOff)
                    {
                        shift = raw;
                    }
                }

                dayMap[day] = shift;
            }

            result[matchedStaffId.Value] = dayMap;
        }

        return result;
    }
}

