using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>근속이 서로 다른 직원으로, 밤 근무에서 뺀 직원이 있는 근무표를 만들어 저장한 뒤 다시 불러와도 근속 순서 위반이 없는지.</summary>
public class NightTenureRosterTests : IDisposable
{
    private const int Year = 2026;
    private const int Month = 5;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"night_tenure_roster_{Guid.NewGuid():N}");
    private readonly DatabaseService _db;

    public NightTenureRosterTests()
    {
        Directory.CreateDirectory(_directory);
        _db = new DatabaseService(Path.Combine(_directory, "tenure.db"));
        (string Name, NurseRole Role, int Team, int Tenure)[] people =
        [
            ("김수간", NurseRole.Leader, 1, 100), ("긴1", NurseRole.General, 1, 60), ("긴2", NurseRole.General, 1, 50),
            ("긴3", NurseRole.General, 1, 40), ("긴4", NurseRole.General, 1, 30), ("짧은1", NurseRole.General, 1, 5), ("짧은2", NurseRole.General, 1, 6),
            ("한수간", NurseRole.Leader, 2, 100), ("다1", NurseRole.General, 2, 70), ("다2", NurseRole.General, 2, 60),
            ("다3", NurseRole.General, 2, 50), ("다4", NurseRole.General, 2, 40), ("다5", NurseRole.General, 2, 30), ("다6", NurseRole.General, 2, 20),
        ];
        foreach (var (name, role, team, tenure) in people)
        {
            Assert.Null(_db.AddStaff(new StaffMemberEntity { TenureMonths = tenure, Name = name, Role = role, TeamId = team, MaxConsecutiveDays = 4 }));
        }
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [UiFact]
    public async Task SavedRoster_WithShortTenureStaffExcludedFromNights_ShowsNoTenureOrderViolation()
    {
        var vm = new RosterViewModel(_db, TestRosters.Generate) { SelectedYear = Year, SelectedMonth = Month };
        foreach (var member in vm.StaffList.Where(s => s.Name is "짧은1" or "짧은2"))
        {
            vm.SetNightChoice(member.Id, false);
        }

        await TestRosters.Within(TestRosters.GenerateAsync(vm), vm);
        Assert.False(vm.HasError, vm.StatusMessage);
        Assert.DoesNotContain(vm.ValidationWarnings, w => w.RuleName == RosterValidator.TenureOrderRule);

        // 저장된 근무표를 다시 불러오면 추가 밤 근무자 선택을 모르므로, 밤 근무가 있는 사람끼리만 견준다.
        var reloaded = new RosterViewModel(_db, TestRosters.Generate) { SelectedYear = Year, SelectedMonth = Month };
        reloaded.LoadSavedSchedule();
        Assert.True(reloaded.HasRoster);
        Assert.DoesNotContain(reloaded.ValidationWarnings, w => w.RuleName == RosterValidator.TenureOrderRule);
        Assert.Empty(reloaded.ValidationWarnings);
    }
}
