using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using SQLite.Framework.Attributes;

namespace NurseScheduler.Models;

public enum NurseRole
{
    Leader = 1,
    General = 2,
    Newbie = 3
}

public enum NurseTeam
{
    Team1 = 1,
    Team2 = 2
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

public class TeamEntity
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(IsUnique = true)]
    public required string Name { get; set; }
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

    [Required]
    public NurseTeam Team { get; set; } = NurseTeam.Team1;

    /// <summary>모든 직원에게 적용되는 연속 근무 상한(일).</summary>
    public const int ConsecutiveDaysLimit = 4;

    /// <summary>
    /// 이 직원의 최대 연속 근무일. 상한보다 짧게만 정할 수 있으며, 범위를 벗어난 값(예전 버전이 저장한 5~7일)은 범위 안으로 맞춘다.
    /// </summary>
    public int MaxConsecutiveDays
    {
        get;
        set => field = Math.Clamp(value, 1, ConsecutiveDaysLimit);
    } = ConsecutiveDaysLimit;

    public string RoleDisplayName => NurseNames.Role(Role);

    public string TeamDisplayName => NurseNames.Team(Team);
}

/// <summary>화면과 엑셀이 함께 쓰는 역할과 팀의 한국어 이름.</summary>
public static class NurseNames
{
    public static string Role(NurseRole role) => role switch
    {
        NurseRole.Leader => "리더",
        NurseRole.General => "일반",
        NurseRole.Newbie => "신규",
        _ => string.Empty
    };

    public static string Team(NurseTeam team) => team == NurseTeam.Team1 ? "1팀" : "2팀";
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
/// 연월별로 저장된 근무표의 한 칸. 확정 단계가 있던 beta.1·1.0.0 데이터베이스와 같은 테이블이어야
/// 기존 근무표가 그대로 보이고 이전 버전도 파일을 열 수 있어서 이름을 바꾸지 않았다.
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

    // 직접 수정을 없앴지만, 이전 버전의 테이블은 이 열이 NOT NULL이고 기본값이 없어 열이 있어야 한다. 항상 false로 저장한다.
    public bool IsManualEdit { get; set; }

    public string? Note { get; set; }
}

/// <summary>
/// Carryover state from the previous month for seamless transition modeling.
/// </summary>
public class PreviousMonthCarryover
{
    public uint StaffMemberId { get; set; }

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
}

/// <summary>
/// Schedule generation request parameters.
/// </summary>
public class ScheduleRequest
{
    public int Year { get; set; }
    public int Month { get; set; }
    public List<StaffMemberEntity> StaffMembers { get; set; } = [];
    public List<WantedOffEntity> WantedRequests { get; set; } = [];
    public HashSet<uint> LeaderNightDelegates { get; set; } = [];
    public Dictionary<uint, PreviousMonthCarryover> Carryover { get; set; } = [];
    public int RandomSeed { get; set; } = 42;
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
    public List<string> DiagnosticBottlenecks { get; set; } = [];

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
    /// 규칙만 지키고 근무 횟수는 고르게 맞추지 못한 근무표인지(시간 한도 안에 원인 찾기에서만 근무표가 나온 경우).
    /// </summary>
    public bool IsFairnessSkipped { get; set; }

    /// <summary>
    /// 사용자가 생성을 멈춰 그 시점의 최선해를 돌려받았는지.
    /// </summary>
    public bool StoppedByUser { get; set; }
}

/// <summary>
/// 생성 중 솔버가 더 나은 해를 찾을 때마다 전달되는 중간 결과.
/// 근무 규칙(제약)은 모두 지키며, 공정성 점수만 아직 개선 중일 수 있다.
/// </summary>
public sealed class ScheduleProgress
{
    public int SolutionCount { get; init; }
    public double ElapsedSeconds { get; init; }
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
