using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace EstateTrack.Api.Data.Entities;

[Table("users")]
public sealed class UserEntity
{
    [Key]
    [MaxLength(50)]
    public required string Role { get; set; }

    [MaxLength(100)]
    public required string Name { get; set; }

    [MaxLength(64)]
    public required string Salt { get; set; }

    [MaxLength(128)]
    public required string PinHash { get; set; }
}

[Table("sessions")]
public sealed class SessionEntity
{
    [Key]
    [MaxLength(64)]
    public required string TokenHash { get; set; }

    [MaxLength(50)]
    public required string Role { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public UserEntity? User { get; set; }
}

[Table("workers")]
public sealed class WorkerEntity
{
    [Key]
    [MaxLength(20)]
    public required string Id { get; set; }

    public int Sort { get; set; }

    [MaxLength(80)]
    public required string Name { get; set; }

    [MaxLength(50)]
    public required string Division { get; set; }

    public double Rate { get; set; }

    public bool Active { get; set; } = true;

    public int? Seed { get; set; }

    [MaxLength(40)]
    public string Nic { get; set; } = "";

    [MaxLength(40)]
    public string Epf { get; set; } = "";

    [MaxLength(40)]
    public string Etf { get; set; } = "";
}

[Table("entries")]
public sealed class AttendanceEntryEntity
{
    [MaxLength(10)]
    public required string Date { get; set; }

    [MaxLength(20)]
    public required string WorkerId { get; set; }

    [MaxLength(20)]
    public required string Status { get; set; }

    public double Kg { get; set; }

    [MaxLength(40)]
    public string Block { get; set; } = "";

    public DateTimeOffset UpdatedAt { get; set; }

    [MaxLength(50)]
    public required string UpdatedBy { get; set; }

    public WorkerEntity? Worker { get; set; }
}

[Table("sheets")]
public sealed class WageSheetEntity
{
    [Key]
    [MaxLength(20)]
    public required string Id { get; set; }

    public int Sort { get; set; }

    [MaxLength(50)]
    public required string Division { get; set; }

    [MaxLength(10)]
    public required string Start { get; set; }

    [MaxLength(10)]
    public required string End { get; set; }

    [MaxLength(30)]
    public required string Status { get; set; }

    public required string RowsJson { get; set; }

    [MaxLength(300)]
    public string? Note { get; set; }

    [MaxLength(50)]
    public string? CreatedBy { get; set; }

    public DateTimeOffset? CreatedAt { get; set; }

    [MaxLength(50)]
    public string? DecidedBy { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }
}

[Table("settings")]
public sealed class SettingEntity
{
    [Key]
    [MaxLength(50)]
    public required string Key { get; set; }

    public required string ValueJson { get; set; }
}

[Table("activity")]
public sealed class ActivityEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Seq { get; set; }

    [MaxLength(64)]
    public required string Id { get; set; }

    [MaxLength(120)]
    public required string Title { get; set; }

    [MaxLength(200)]
    public string Detail { get; set; } = "";

    [MaxLength(40)]
    public required string View { get; set; }

    [MaxLength(10)]
    public required string Date { get; set; }
}

[Table("events")]
public sealed class SyncEventEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Sequence { get; set; }

    [MaxLength(36)]
    public required string EventId { get; set; }

    [MaxLength(250)]
    public required string StreamId { get; set; }

    [MaxLength(36)]
    public string? PreviousEventId { get; set; }

    public required string Body { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }
}
