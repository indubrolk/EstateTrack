using System.Text.Json.Serialization;

namespace EstateTrack.Api.Models;

public sealed record WorkerRecord
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Division { get; init; }
    public required double Rate { get; init; }
    public required bool Active { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Seed { get; init; }

    public string Nic { get; init; } = "";
    public string Epf { get; init; } = "";
    public string Etf { get; init; } = "";
}

public sealed record WorkerInput(
    string? Id,
    string? Name,
    string? Division,
    double? Rate,
    bool? Active,
    string? Nic,
    string? Epf,
    string? Etf);

public sealed record EntryValue(string Status, double Kg, string Block);

public sealed record EntryInput(
    string? Date,
    string? WorkerId,
    string? Status,
    double Kg,
    string? Block);

public sealed record EntriesRequest(List<EntryInput>? Entries);

public sealed record PayRates(
    double Norm,
    double Bonus,
    double Employee,
    double Employer,
    double Etf);

public sealed record PayRatesInput(
    double? Norm,
    double? Bonus,
    double? Employee,
    double? Employer,
    double? Etf);

public sealed record WageSheetRow(
    string Id,
    string Name,
    string Division,
    string EpfNo,
    string EtfNo,
    double Days,
    double Kg,
    double Base,
    double Incentive,
    double Gross,
    double Employee,
    double Employer,
    double Etf,
    double Net);

public sealed record WageSheet
{
    public required string Id { get; init; }
    public required string Division { get; init; }
    public required string Start { get; init; }
    public required string End { get; init; }
    public required string Status { get; init; }
    public required List<WageSheetRow> Rows { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CreatedBy { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CreatedAt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DecidedBy { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DecidedAt { get; init; }
}

public sealed record CreateSheetRequest(
    string? Id,
    string? Division,
    string? Start,
    string? End);

public sealed record DecideSheetRequest(string? Status, string? Note);

public sealed record SettingsInput(PayRatesInput? Rates, string? Language);

public sealed record SettingsResponse
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PayRates? Rates { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; init; }
}

public sealed record ActivityItem(
    string Id,
    string Title,
    string Detail,
    string View,
    string Date);

public sealed record ActivityInput(
    string? Id,
    string? Title,
    string? Detail,
    string? View,
    string? Date);

public sealed record LoginRequest(string? Role, string? Pin);

public sealed record LoginResponse(
    string Token,
    string Role,
    string Name,
    string ExpiresAt);

public sealed record AuthenticatedUser(string Role, string Name, string TokenHash);

public sealed record WorkspaceResponse(
    List<WorkerRecord> Workers,
    Dictionary<string, EntryValue> Changes,
    List<WageSheet> Sheets,
    PayRates Rates,
    string Language,
    List<ActivityItem> Activity,
    string Role);
