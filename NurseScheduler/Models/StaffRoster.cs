using System.Collections.Generic;
using System.Linq;

namespace NurseScheduler.Models;

/// <summary>
/// 누가 어느 달에 일하는지를 정하는 유일한 곳. 근무표 만들기, 사전 점검, 진단, 규칙 검사, 엑셀, 이월, 희망 휴무 화면, 로그가 모두 여기서 답을 얻는다.
/// 퇴사는 마지막으로 근무하는 달(<see cref="StaffMemberEntity.LastWorkMonth"/>)로 정한다. 그 달까지는 근무표에 들어가고 그다음 달부터 빠진다.
/// 달 중간 퇴사는 다루지 않는다.
/// </summary>
public static class StaffRoster
{
    /// <summary>달을 한 정수로 나타낸다(연 × 100 + 월). 크기를 그대로 비교할 수 있다.</summary>
    public static int MonthKey(int year, int month) => year * 100 + month;

    /// <summary>마지막 근무 달로 정할 수 있는 달인지(1~9999년, 1~12월).</summary>
    public static bool IsValidMonth(int year, int month) => year is >= 1 and <= 9999 && month is >= 1 and <= 12;

    public static (int Year, int Month) NextMonth(int year, int month) => month == 12 ? (year + 1, 1) : (year, month + 1);

    /// <summary>그 달에 일하는지. 마지막 근무 달이 없거나 그 달이 마지막 근무 달 이전이면 일한다.</summary>
    public static bool WorksIn(StaffMemberEntity staff, int year, int month) =>
        staff.LastWorkMonth is not { } last || MonthKey(year, month) <= last;

    /// <summary>그 달에 일하는 직원을 받은 순서대로 돌려준다.</summary>
    public static List<StaffMemberEntity> WorkingIn(IEnumerable<StaffMemberEntity> staff, int year, int month) =>
        staff.Where(s => WorksIn(s, year, month)).ToList();

    /// <summary>
    /// 그 달 근무표에 보일 직원: 그 달에 일하는 직원과, 저장된 근무표에 줄이 있는 직원.
    /// 퇴사를 나중에 입력하거나 앞당겨 저장된 근무표에 더는 일하지 않는 직원이 남아 있어도 그 줄을 지우지 않고 규칙 검사기가 알리게 한다.
    /// </summary>
    public static List<StaffMemberEntity> InRoster(IEnumerable<StaffMemberEntity> staff, int year, int month, IEnumerable<uint> rosterStaffIds)
    {
        var inRoster = rosterStaffIds.ToHashSet();
        return staff.Where(s => WorksIn(s, year, month) || inRoster.Contains(s.Id)).ToList();
    }
}
