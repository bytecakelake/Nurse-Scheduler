using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Excel;
using Xunit;

namespace NurseScheduler.Tests;

public class ExcelServiceTests
{
    [Fact]
    public void ExportAndImportMonthlySchedule_RoundTripsAccurately()
    {
        var excelService = new RosterExcelService();
        string tempFile = Path.Combine(Path.GetTempPath(), $"test_roster_{Guid.NewGuid()}.xlsx");

        var staff = new List<StaffMemberEntity>
        {
            new() { Id = 1, Name = "김수간", Role = NurseRole.Leader, Team = NurseTeam.Team1 },
            new() { Id = 2, Name = "이간호", Role = NurseRole.General, Team = NurseTeam.Team1 },
        };

        var assignments = new Dictionary<uint, Dictionary<int, string>>
        {
            [1] = new() { [1] = ShiftCodes.Day, [2] = ShiftCodes.Night, [3] = ShiftCodes.Off },
            [2] = new() { [1] = ShiftCodes.Evening, [2] = ShiftCodes.Day, [3] = ShiftCodes.Night }
        };

        try
        {
            // Export
            excelService.ExportScheduleToExcel(tempFile, 2026, 6, staff, assignments);
            Assert.True(File.Exists(tempFile));

            // Import
            var imported = excelService.ImportScheduleFromExcel(tempFile, 2026, 6, staff);

            Assert.True(imported.ContainsKey(1));
            Assert.True(imported.ContainsKey(2));

            Assert.Equal(ShiftCodes.Day, imported[1][1]);
            Assert.Equal(ShiftCodes.Night, imported[1][2]);
            Assert.Equal(ShiftCodes.Off, imported[1][3]);

            Assert.Equal(ShiftCodes.Evening, imported[2][1]);
            Assert.Equal(ShiftCodes.Day, imported[2][2]);
            Assert.Equal(ShiftCodes.Night, imported[2][3]);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                try { File.Delete(tempFile); } catch { }
            }
        }
    }
}

