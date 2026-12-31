using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SQLite.Framework.Attributes;

namespace NurseScheduler.Models;

/// <summary>저장된 근무표를 어떻게 얻었는지.</summary>
public enum RosterOrigin
{
    /// <summary>솔버로 만들었다.</summary>
    Generated = 1,

    /// <summary>엑셀 파일에서 불러왔다.</summary>
    Imported = 2
}

/// <summary>
/// 저장된 근무표 한 달의 부가 정보. 근무표와 같은 트랜잭션으로 쓴다.
/// 이 기록이 없는 달(개발 중인 빌드가 저장한 근무표)도 근무표는 그대로 열려야 하므로, 읽는 쪽은 없을 때를 처리한다.
/// 직원 이름과 팀 이름은 담지 않는다.
/// </summary>
public class SavedRosterInfoEntity
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(Name = "Idx_SavedRosterInfo_Month")]
    public int Year { get; set; }

    [Required]
    public int Month { get; set; }

    /// <summary>만든 날(yyyy-MM-dd, 현지 날짜).</summary>
    [Required]
    public string MadeOn { get; set; } = string.Empty;

    [Required]
    public RosterOrigin Origin { get; set; } = RosterOrigin.Generated;

    /// <summary>만들기가 끝난 이유. 불러온 근무표는 <see cref="ScheduleStopReason.None"/>이다.</summary>
    [Required]
    public ScheduleStopReason StopReason { get; set; }

    /// <summary>근무표를 만들 때의 직원과 팀 정보의 지문(<see cref="RosterFingerprint"/>). 지금 값과 다르면 정보가 바뀐 것이다.</summary>
    [Required]
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>
    /// 휴무 기준 완화를 쓴 근무표의 완화 기록(<see cref="RosterRelaxation.Encode"/>). 없으면 빈 글이다.
    /// 완화 종류가 늘어도 열을 더하지 않고 이 글의 항목만 더한다. 새 파일의 열과 이전 버전의 파일에 더하는 열은 같은 모양(`TEXT NOT NULL DEFAULT ''`)이다.
    /// </summary>
    [Required]
    [System.ComponentModel.DefaultValue("")]
    public string Relaxations { get; set; } = string.Empty;

    /// <summary>저장된 완화 기록을 읽은 값. 기록이 없으면 완화 없음이다.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public RosterRelaxation Relaxation => RosterRelaxation.Parse(Relaxations);
}

/// <summary>저장된 근무표를 검사할 때 쓰는 규칙 모음. 새 하드 제약은 그 규칙을 아는 버전이 만든 근무표에만 적용한다.</summary>
public enum RosterRuleSet
{
    /// <summary>2.0.0의 규칙. 밤 근무 묶음 사이 근무일, 밤 근무 월 7회 제한, 추가 밤 근무자의 근속 순서, 휴무 기준(토요일과 일요일 수 + 1일)이 없다.</summary>
    Legacy = 0,

    /// <summary>2.1.0 이후의 규칙(Legacy에 위 세 가지와 휴무 기준(토요일과 일요일 수 + 1일)을 더한 것).</summary>
    Current = 1,
}

/// <summary>
/// 저장된 근무표를 어느 규칙 모음으로 검사할지 정하는 유일한 곳. 부가 정보의 지문 접두사(<see cref="RosterFingerprint.CurrentPrefix"/>)로 가린다:
/// 접두사가 있으면 2.1.0 이후에 만들거나 불러온 근무표(<see cref="RosterRuleSet.Current"/>)이고,
/// 접두사가 없는 옛 지문이나 부가 정보가 없는 근무표는 2.0.0 이전에 저장된 것이라 <see cref="RosterRuleSet.Legacy"/>다.
/// 새로 만드는 근무표를 저장하기 전에 검사할 때는 이 정보가 없으므로 호출하는 쪽이 <see cref="RosterRuleSet.Current"/>를 직접 넘긴다.
/// </summary>
public static class RosterRuleSets
{
    public static RosterRuleSet For(SavedRosterInfoEntity? info) =>
        info is not null && info.Fingerprint.StartsWith(RosterFingerprint.CurrentPrefix, StringComparison.Ordinal)
            ? RosterRuleSet.Current
            : RosterRuleSet.Legacy;
}

/// <summary>
/// 근무표 규칙에 영향을 주는 직원과 팀 정보의 짧은 지문. 이름은 규칙과 무관하므로 넣지 않는다(이름만 바뀌어도 근무표는 맞다).
/// 그 달에 일하는 직원의 번호, 역할, 팀 번호, 최대 연속 근무일, 같은 팀 안의 근속 순위와 팀 번호 목록을 본다.
/// 같은 팀 추가 밤 근무자의 밤 근무 순서는 근속의 순서로 정해지므로 근속 월수 자체가 아니라 순위만 넣는다(해마다 모두의 근속이 늘어도 지문은 그대로다).
/// 근속 월수가 규칙에 들어오기 전 버전(2.0.0)의 지문은 접두사가 없고 근속 월수를 담지 않는다. 그 근무표는 근속 월수 없이 만들었으므로
/// <see cref="Matches"/>가 옛 방식으로 견주어, 업그레이드만으로 저장된 달이 정보가 바뀐 것으로 보이지 않게 한다.
/// </summary>
public static class RosterFingerprint
{
    /// <summary>근속 월수를 담은 지문의 접두사. 이 접두사가 없는 지문은 옛 방식(근속 월수 없음)이다.</summary>
    public const string CurrentPrefix = "v2:";

    /// <summary>지금 방식의 지문. 근속 월수가 없는 직원은 빈 칸으로 담는다.</summary>
    public static string Compute(int year, int month, System.Collections.Generic.IEnumerable<StaffMemberEntity> staff, System.Collections.Generic.IEnumerable<TeamEntity> teams) =>
        CurrentPrefix + Hash(year, month, staff, teams, withTenure: true);

    /// <summary>저장된 지문이 지금의 직원과 팀 정보와 같은지. 접두사가 없는 옛 지문은 근속 월수를 빼고 견준다.</summary>
    public static bool Matches(string saved, int year, int month, System.Collections.Generic.IEnumerable<StaffMemberEntity> staff, System.Collections.Generic.IEnumerable<TeamEntity> teams) =>
        saved.StartsWith(CurrentPrefix, StringComparison.Ordinal)
            ? saved == Compute(year, month, staff, teams)
            : saved == Hash(year, month, staff, teams, withTenure: false);

    /// <summary>
    /// 같은 팀 리더가 아닌 직원 사이에서 근속 월수의 순위(같으면 같은 순위, 짧은 쪽이 0). 근속 월수가 없는 직원은 따로 한 순위("-")이고 리더는 "L"이다.
    /// 순서만 보므로 모두의 근속이 같이 늘어도 지문은 그대로이고, 순서가 바뀌면 달라진다.
    /// </summary>
    private static string TenureRank(StaffMemberEntity member, System.Collections.Generic.IReadOnlyList<StaffMemberEntity> working)
    {
        if (member.Role == NurseRole.Leader)
        {
            return "L";
        }

        if (member.TenureMonths is not { } own)
        {
            return "-";
        }

        return working
            .Where(o => o.Role != NurseRole.Leader && o.TeamId == member.TeamId && o.TenureMonths is not null && o.TenureMonths < own)
            .Select(o => o.TenureMonths!.Value)
            .Distinct()
            .Count()
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Hash(int year, int month, System.Collections.Generic.IEnumerable<StaffMemberEntity> staff, System.Collections.Generic.IEnumerable<TeamEntity> teams, bool withTenure)
    {
        var text = new StringBuilder();
        var working = StaffRoster.WorkingIn(staff, year, month).OrderBy(s => s.Id).ToList();
        foreach (var s in working)
        {
            text.Append('s').Append(s.Id).Append(':').Append((int)s.Role).Append(':').Append(s.TeamId).Append(':').Append(s.MaxConsecutiveDays);
            if (withTenure)
            {
                text.Append(':').Append(TenureRank(s, working));
            }

            text.Append(';');
        }

        foreach (var t in teams.OrderBy(t => t.Id))
        {
            text.Append('t').Append(t.Id).Append(';');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())), 0, 8);
    }
}
