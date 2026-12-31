using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Scheduler;
using SQLite.Framework.Attributes;

namespace NurseScheduler.Models;

public enum NurseRole
{
    Leader = 1,
    General = 2,
    Newbie = 3
}

/// <summary>
/// 근무표를 만들 때 공정성을 얼마나 다듬을지. 어느 단계든 모든 하드 제약을 지키고 같은 규칙 검사를 거치며,
/// 첫 근무표를 찾는 과정은 같다. 저장할 수 있도록 값을 고정한다.
/// </summary>
public enum FairnessEffort
{
    /// <summary>빠르게: 적은 계산량만 쓰고 멈춘다.</summary>
    Fast = 1,

    /// <summary>보통: 모든 비교 그룹의 횟수 차이가 1회 이하가 되면 멈추고, 아니면 중간 계산량에서 멈춘다.</summary>
    Normal = 2,

    /// <summary>꼼꼼하게: 더 공정한 근무표가 없다는 증명이나 큰 계산량까지 계속한다.</summary>
    Thorough = 3
}

/// <summary>
/// 근무표 만들기 설정. 요청마다 받으며, 값이 없으면 자동값을 쓴다. 하드 제약은 여기서 바꿀 수 없다.
/// 범위는 <c>CpSatSolverSettings.Validate</c>가 확인한다.
/// </summary>
public sealed class GenerationOptions
{
    public FairnessEffort FairnessEffort { get; set; } = FairnessEffort.Normal;

    /// <summary>CPU 작업 수. 없으면 자동(코어 수와 상관없이 8~16), 정하면 1~코어 수.</summary>
    public int? Workers { get; set; }

    /// <summary>고정 시드. 없으면 요청의 <see cref="ScheduleRequest.RandomSeed"/>(만들 때마다 새로 정함)를 쓴다.</summary>
    public int? FixedSeed { get; set; }

    /// <summary>공정성 단계의 계산량(결정적 시간)을 직접 정한다. 없으면 공정성 단계의 기본값.</summary>
    public double? FairnessBudget { get; set; }

    /// <summary>휴무 기준을 지킬 수 없는 달에 완화를 쓸 수 있는지와 그 순서, 한도. 기본은 완화 없음이다.</summary>
    public RelaxationOptions Relaxation { get; set; } = new();
}

/// <summary>근무표 만들기가 끝난 이유. 근무표가 없으면 <see cref="None"/>.</summary>
public enum ScheduleStopReason
{
    None = 0,

    /// <summary>더 공정한 근무표가 없다고 증명했다.</summary>
    ProvenFairest = 1,

    /// <summary>모든 비교 그룹에서 근무별 횟수 차이가 1회 이하가 되어 멈췄다(보통).</summary>
    Balanced = 2,

    /// <summary>공정성 단계에 정한 계산량을 다 썼다.</summary>
    EffortLimit = 3,

    /// <summary>사용자가 멈춰 그때까지 찾은 가장 공정한 근무표를 돌려준다.</summary>
    StoppedByUser = 4
}

public static class ShiftCodes
{
    public const string Day = "D";
    public const string Evening = "E";
    public const string Night = "N";
    public const string Mid = "M";
    public const string Off = "OFF";
    public const string WantedOff = "W";

    public static readonly string[] WorkingShifts = [Day, Evening, Night, Mid];
    public static readonly string[] AllShifts = [Day, Evening, Night, Mid, Off];

    public static bool IsWorking(string? shift) =>
        shift == Day || shift == Evening || shift == Night || shift == Mid;

    public static bool IsOff(string? shift) =>
        shift == Off || shift == WantedOff || string.IsNullOrWhiteSpace(shift);

    /// <summary>화면 낭독기가 읽는 근무의 뜻.</summary>
    public static string Meaning(string? shift) => shift switch
    {
        Day => "낮",
        Evening => "저녁",
        Night => "밤",
        Mid => "월·금 근무",
        WantedOff => "희망 휴무",
        _ => "휴무",
    };
}

public class RoleEntity
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(IsUnique = true)]
    public required string Name { get; set; }
}

/// <summary>
/// 팀. 직원이 가리키는 <see cref="Id"/>는 만든 뒤 바뀌지 않고 지운 팀의 번호를 다시 쓰지 않으므로, 이름을 바꿔도 직원은 그대로 따라간다.
/// 팀의 순서는 번호 순서, 곧 만든 순서다.
/// 퇴사한 직원이 속했던 팀은 지워도 기록이 남아 <see cref="IsDeleted"/>만 켠다. 지난 근무표가 그 팀의 이름과 직원을 그대로 보여 주기 위해서다.
/// 어느 달에 어느 팀이 있는지는 <see cref="StaffRoster.TeamsIn"/>이 정한다.
/// </summary>
public class TeamEntity
{
    /// <summary>팀 이름의 최대 글자 수. 화면과 엑셀 열에 들어가는 길이를 제한한다.</summary>
    public const int MaxNameLength = 30;

    [Key]
    [AutoIncrement]
    public int Id { get; set; }

    /// <summary>이름은 지워지지 않은 팀 사이에서만 겹칠 수 없다. 지운 팀의 이름은 새 팀이 다시 쓸 수 있어 겹칠 수 있다.</summary>
    [Required]
    public required string Name { get; set; }

    /// <summary>지운 팀인지. 새 근무표와 직원의 팀 선택에는 나오지 않고, 그 팀 직원이 일하는 달의 근무표에만 남는다.</summary>
    public bool IsDeleted { get; set; }
}

public class StaffMemberEntity
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    public required string Name { get; set; }

    [Required]
    public NurseRole Role { get; set; } = NurseRole.General;

    /// <summary>소속 팀의 <see cref="TeamEntity.Id"/>.</summary>
    public int TeamId { get; set; }

    /// <summary>
    /// 소속 팀의 이름. 저장하지 않고 <see cref="NurseScheduler.Services.DatabaseService"/>가 직원을 읽을 때 채운다.
    /// </summary>
    [NotMapped]
    public string TeamDisplayName { get; set; } = string.Empty;

    /// <summary>
    /// 직원 목록에 보일 팀 이름. 지운 팀의 이름을 지우지 않은 팀이 쓰고 있으면 `내과(삭제한 팀)`이다.
    /// 저장하지 않고 <see cref="TeamDisplayName"/>과 함께 채운다. 엑셀은 이 이름이 아니라 <see cref="TeamDisplayName"/>을 쓴다.
    /// </summary>
    [NotMapped]
    public string TeamLabel { get; set; } = string.Empty;

    /// <summary>모든 직원에게 적용되는 연속 근무 상한(일).</summary>
    public const int ConsecutiveDaysLimit = 4;

    /// <summary>
    /// 이 직원의 최대 연속 근무일. 상한보다 짧게만 정할 수 있으며, 범위를 벗어난 값은 범위 안으로 맞춘다.
    /// </summary>
    public int MaxConsecutiveDays
    {
        get;
        set => field = Math.Clamp(value, 1, ConsecutiveDaysLimit);
    } = ConsecutiveDaysLimit;

    /// <summary>
    /// 마지막으로 근무하는 달(연 × 100 + 월, 예: 2026년 12월은 202612). 비어 있으면 재직 중이다.
    /// 이 달까지는 근무표에 들어가고 그다음 달부터 빠진다. 누가 어느 달에 일하는지는 <see cref="StaffRoster"/>가 정한다.
    /// </summary>
    public int? LastWorkMonth { get; set; }

    /// <summary>근속 월수의 상한. 화면과 저장소가 같은 범위를 쓴다.</summary>
    public const int MaxTenureMonths = 1200;

    /// <summary>
    /// 근속 월수. 사용자가 직접 입력하며 저절로 늘지 않는다. 비어 있으면 입력하지 않은 것이다.
    /// 같은 팀 추가 밤 근무자 사이의 밤 근무 순서(근속이 긴 사람이 더 많이 하지 않기)를 정하는 데만 쓴다.
    /// 이전 버전의 파일에 더하는 열이므로 기본값이 비어 있다.
    /// </summary>
    public int? TenureMonths { get; set; }

    /// <summary>퇴사 처리했는지(마지막 근무 달이 정해져 있는지). 처리한 달이 아직 오지 않았어도 true다.</summary>
    public bool IsRetired => LastWorkMonth is not null;

    /// <summary>화면과 안내에 쓸 마지막 근무 달(예: 2026년 12월). 재직 중이면 비어 있다.</summary>
    public string LastWorkMonthLabel => LastWorkMonth is { } key ? $"{key / 100}년 {key % 100}월" : string.Empty;

    public string RoleDisplayName => NurseNames.Role(Role);
}

/// <summary>화면과 엑셀이 함께 쓰는 역할의 한국어 이름.</summary>
public static class NurseNames
{
    public static string Role(NurseRole role) => role switch
    {
        NurseRole.Leader => "리더",
        NurseRole.General => "일반",
        NurseRole.Newbie => "신규",
        _ => string.Empty
    };
}

public class WantedOffEntity
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(Name = "Idx_WantedOff_Staff")]
    public uint StaffMemberId { get; set; }

    [Required]
    public int Year { get; set; }

    [Required]
    public int Month { get; set; }

    [Required]
    public int Day { get; set; }

    public string ShiftCode { get; set; } = ShiftCodes.Off;
}

/// <summary>
/// 연월별로 저장된 근무표의 한 칸.
/// </summary>
public class ConfirmedScheduleEntity
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(Name = "Idx_Schedule_YearMonthStaff")]
    public int Year { get; set; }

    [Required]
    public int Month { get; set; }

    [Required]
    public uint StaffMemberId { get; set; }

    [Required]
    public int Day { get; set; }

    [Required]
    public string ShiftCode { get; set; } = ShiftCodes.Off;
}

/// <summary>
/// Carryover state from the previous month for seamless transition modeling.
/// </summary>
public class PreviousMonthCarryover
{
    public uint StaffMemberId { get; set; }

    /// <summary>전월 마지막 날의 근무가 저장된 근무표에 실제로 있는지 여부.</summary>
    public bool HasKnownPreviousMonthLastDay { get; set; }

    /// <summary>
    /// Shifts on the last 4 days of previous month (index 0 = D-3, 1 = D-2, 2 = D-1, 3 = D-0 / last day)
    /// </summary>
    public List<string> Last4DaysShifts { get; set; } = [];

    /// <summary>
    /// Number of consecutive working days at the end of the previous month.
    /// </summary>
    public int ConsecutiveWorkDaysAtMonthEnd { get; set; }

    /// <summary>
    /// Number of consecutive night shifts at the end of the previous month (if month ended during or just after night).
    /// </summary>
    public int ConsecutiveNightsAtMonthEnd { get; set; }

    /// <summary>
    /// Number of consecutive OFF days following the latest night sequence at the end of the previous month.
    /// If month ended on Night, this is 0 (needs 2 OFFs at start of new month, unless continuing night <= 3).
    /// If month ended on 1 OFF following Night, this is 1 (needs 1 more mandatory OFF on Day 1).
    /// If >= 2 or no recent night, this is 2 (requirement already satisfied).
    /// </summary>
    public int OffDaysAfterLastNightAtMonthEnd { get; set; } = 2;

    /// <summary>
    /// 전월의 마지막 밤 근무 묶음이 월말 전에 끝났고 그 뒤로 월말까지 휴무(OFF, W)만 이어졌는지.
    /// 켜져 있으면 이번 달에는 낮·저녁·M 근무를 하루 이상 한 뒤에야 밤 근무를 다시 시작할 수 있다.
    /// 월말에 밤 근무가 이어지는 중이면(<see cref="ConsecutiveNightsAtMonthEnd"/> &gt; 0) 꺼져 있고, 그 묶음이 이번 달에 끝난 뒤의 규칙은 이번 달 근무로 판단한다.
    /// </summary>
    public bool OffOnlySinceLastNightAtMonthEnd { get; set; }
}

/// <summary>
/// Schedule generation request parameters.
/// </summary>
public class ScheduleRequest
{
    public int Year { get; set; }
    public int Month { get; set; }

    /// <summary>
    /// 직원 목록. 퇴사한 직원이 섞여 있어도 되며, 엔진과 사전 점검은 <see cref="WorkingStaff"/>만 쓴다.
    /// </summary>
    public List<StaffMemberEntity> StaffMembers { get; set; } = [];

    /// <summary>이 요청의 달에 일하는 직원. 만들기, 사전 점검, 진단, 규칙 검사, 로그가 모두 이 목록을 쓴다.</summary>
    public List<StaffMemberEntity> WorkingStaff => StaffRoster.WorkingIn(StaffMembers, Year, Month);

    /// <summary>이 요청의 달에 있는 팀. 만들기, 사전 점검, 진단, 규칙 검사, 로그가 모두 이 목록을 쓴다.</summary>
    public List<TeamEntity> MonthTeams => TeamRoster.Resolve(Teams, StaffMembers, Year, Month);

    /// <summary>
    /// 팀 목록(앞에 있는 팀이 먼저). 지운 팀과 직원이 없는 팀도 담아야 한다. 그 달에 어느 팀이 있는지는 <see cref="MonthTeams"/>가 정하고,
    /// 직원이 없는 팀은 사전 점검과 규칙 검사가 근무자가 없다고 알린다. 직원이 가리키는데 여기에 없는 팀은 직원의 팀 번호와 이름으로 덧붙여 쓴다.
    /// </summary>
    public List<TeamEntity> Teams { get; set; } = [];
    public List<WantedOffEntity> WantedRequests { get; set; } = [];
    public HashSet<uint> LeaderNightDelegates { get; set; } = [];
    public Dictionary<uint, PreviousMonthCarryover> Carryover { get; set; } = [];
    public int RandomSeed { get; set; } = 42;
    public GenerationOptions Options { get; set; } = new();
}

/// <summary>
/// Result candidate for a monthly schedule.
/// </summary>
public class ScheduleResult
{
    public int Year { get; set; }
    public int Month { get; set; }
    public int DaysInMonth => DateTime.DaysInMonth(Year, Month);
    public bool IsFeasible { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// 만들기가 프로그램 오류나 잘못된 설정으로 실패했을 때의 오류 객체. 문구는 화면이 만든다.
    /// "규칙을 지키는 근무표가 없음", 사전 점검 실패, 멈춤은 오류가 아니라 결과이므로 <see cref="ErrorMessage"/>에 문장으로 담고 이 값은 비워 둔다.
    /// </summary>
    public AppError? Error { get; set; }
    public List<string> DiagnosticBottlenecks { get; set; } = [];

    /// <summary>풀기 전에 사전 점검이 불가능한 조건을 찾아 멈췄는지. 로그가 "사전 점검 실패"와 "모든 규칙을 지키는 근무표가 없음"을 가르는 데 쓴다.</summary>
    public bool PreCheckFailed { get; set; }

    /// <summary>
    /// Mapping: StaffMemberId -> (Day -> ShiftCode)
    /// </summary>
    public Dictionary<uint, Dictionary<int, string>> Assignments { get; set; } = [];

    public List<ValidationWarning> Warnings { get; set; } = [];

    /// <summary>
    /// 솔버가 공정성 목표의 최적임을 증명했는지(또는 공정성 보장 허용치 안에서 종료했는지).
    /// </summary>
    public bool IsOptimal { get; set; }

    /// <summary>
    /// 사용자가 생성을 멈춰 그 시점의 최선해를 돌려받았는지(근무표를 찾기 전에 멈췄으면 근무표 없이 true).
    /// </summary>
    public bool StoppedByUser { get; set; }

    /// <summary>
    /// 규칙만 지키고 근무 횟수는 고르게 맞추지 못한 첫 근무표인지(공정성 단계가 근무표를 내기 전에 끝난 경우).
    /// </summary>
    public bool IsFairnessSkipped { get; set; }

    /// <summary>근무표를 돌려줄 때 만들기가 끝난 이유.</summary>
    public ScheduleStopReason StopReason { get; set; }

    /// <summary>
    /// 다음 달 첫 며칠에 규칙을 지켜 이어 갈 수 있다는 것을 확인하지 못한 채 이번 달만 규칙에 맞게 만들었는지.
    /// 이어 갈 수 있는 근무표가 없거나 정한 계산량 안에 찾지 못했을 때 true이고, 근무표가 없으면 false.
    /// </summary>
    public bool NextMonthNotGuaranteed { get; set; }

    /// <summary>솔버에 실제로 넘긴 시드.</summary>
    public int Seed { get; set; }

    /// <summary>휴무 기준을 완화해 만들었으면 쓴 완화. 완화 없이 만들었거나 근무표가 없으면 null이다.</summary>
    public RosterRelaxation? Relaxation { get; set; }
}

/// <summary>
/// 생성 중 솔버가 더 나은 해를 찾을 때마다 전달되는 중간 결과.
/// 근무 규칙(제약)은 모두 지키며, 공정성 점수만 아직 개선 중일 수 있다.
/// </summary>
public sealed class ScheduleProgress
{
    public int SolutionCount { get; init; }
    public double ElapsedSeconds { get; init; }

    /// <summary>공정성 목적값. 낮을수록 공정하고, 공정성을 재지 않은 첫 근무표는 무한대다.</summary>
    public double Objective { get; init; }
    public double BestBound { get; init; }
    public Dictionary<uint, Dictionary<int, string>> Assignments { get; init; } = [];
}

public class ValidationWarning
{
    public uint? StaffMemberId { get; set; }
    public string? StaffName { get; set; }
    public int? Day { get; set; }
    public string RuleName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool IsHardViolation { get; set; }
}

/// <summary>바꾼 앱 설정 하나. 이름과 글자 값만 담아 설정을 더해도 표를 바꾸지 않는다. 바꾸지 않은 설정은 행이 없다.</summary>
public class AppSettingEntity
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(IsUnique = true)]
    public required string Name { get; set; }

    /// <summary>글자로 저장한 값. 읽을 수 없는 값이 들어 있어도 앱은 그 설정만 기본값으로 연다.</summary>
    [Required]
    public required string Value { get; set; }
}

/// <summary>사용자가 바꾼 근무 코드 색. 바꾸지 않은 코드는 행이 없다.</summary>
public class ShiftColorEntity
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(IsUnique = true)]
    public required string Code { get; set; }

    /// <summary>#RRGGBB. 읽을 수 없는 값이 들어 있어도 앱은 기본색으로 연다.</summary>
    [Required]
    public required string Color { get; set; }
}
