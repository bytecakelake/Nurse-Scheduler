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

    public int MaxConsecutiveDays { get; set; } = 4;

    public string RoleDisplayName => Role switch
    {
        NurseRole.Leader => "리더",
        NurseRole.General => "일반",
        NurseRole.Newbie => "신규",
        _ => string.Empty
    };

    public string TeamDisplayName => Team == NurseTeam.Team1 ? "1팀" : "2팀";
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

