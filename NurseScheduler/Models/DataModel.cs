using System;
using System.ComponentModel.DataAnnotations;
using SQLite.Framework.Attributes;

public class Role
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(IsUnique = true)]
    public required string Name { get; set; }
    
}

public class Team
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(IsUnique = true)]
    public required string Name { get; set; }
}

public class Shift
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [Indexed(IsUnique = true)]
    public required string Code { get; set; }

    [Required]
    [Indexed(IsUnique = true)]
    public required string Name { get; set; }


    public bool IsWorking { get; set; }
}

public class StaffMember
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    public required string Name { get; set; }

    [Required]
    [ReferencesTable(typeof(Role))]
    [Indexed(Name = "Idx_StaffMember_RoleId")]
    public required uint RoleId { get; set; }

    [Required]
    [ReferencesTable(typeof(Team))]
    [Indexed(Name = "Idx_StaffMember_TeamId")]
    public required uint TeamId { get; set; }

}

public class WantefOffRequest
{
    [Key]
    [AutoIncrement]
    public uint Id { get; set; }

    [Required]
    [ReferencesTable(typeof(StaffMember))]
    public required uint StaffMemberId { get; set; }

    [Required]
    public required DateOnly RequestDate{ get; set; }

    [Required]
    [ReferencesTable(typeof(Shift))]
    public required uint ShiftId { get; set; }
}




// Deprecated: see DomainModels.cs
