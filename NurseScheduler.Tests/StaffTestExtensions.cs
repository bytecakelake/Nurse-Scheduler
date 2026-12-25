using NurseScheduler.Services;
using Xunit;

namespace NurseScheduler.Tests;

internal static class StaffTestExtensions
{
    /// <summary>재직 중인 직원은 바로 지울 수 없으므로, 먼저 오래전 달까지 근무한 것으로 퇴사 처리한 뒤 지운다.</summary>
    public static void RemoveStaff(this DatabaseService db, uint id)
    {
        Assert.Null(db.RetireStaff(id, 2000, 1));
        Assert.Null(db.DeleteStaff(id));
    }
}
