using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using EstateTrack.Api.Data;
using EstateTrack.Api.Data.Entities;
using EstateTrack.Api.Domain;
using EstateTrack.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstateTrack.Api.Services;

public sealed partial class WorkspaceService(EstateDbContext db, LoginRateLimiter rateLimiter)
{
    private const int SessionHours = 12;

    private static readonly string[] ValidStatuses = ["Present", "Half-day", "Absent"];
    private static readonly string[] StaffEditors = ["Estate Clerk", "Estate Manager", "Administrator"];
    private static readonly string[] Approvers = ["Estate Manager", "Administrator"];
    private static readonly string[] SheetManagers = ["Estate Clerk", "Estate Manager", "Administrator"];

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DateRegex();

    [GeneratedRegex(@"^[A-Z0-9-]+$", RegexOptions.IgnoreCase)]
    private static partial Regex WorkerIdRegex();

    [GeneratedRegex(@"^WS-[A-Z0-9]{1,10}$")]
    private static partial Regex SheetIdRegex();

    private static void Allow(AuthenticatedUser user, string[] allowedRoles, string action)
    {
        if (!allowedRoles.Contains(user.Role, StringComparer.Ordinal))
        {
            throw new ApiException(403, $"{user.Role} cannot {action}");
        }
    }

    private static string CleanText(string? value, int maxLength, string label, bool required = false)
    {
        var trimmed = (value ?? "").Trim();
        if (required && trimmed.Length == 0)
        {
            throw new ApiException(400, $"{label} is required");
        }

        if (trimmed.Length > maxLength)
        {
            throw new ApiException(400, $"{label} is too long");
        }

        return trimmed;
    }

    private static WorkerRecord ToModel(WorkerEntity w) => new()
    {
        Id = w.Id,
        Name = w.Name,
        Division = w.Division,
        Rate = w.Rate,
        Active = w.Active,
        Seed = w.Seed,
        Nic = w.Nic,
        Epf = w.Epf,
        Etf = w.Etf,
    };

    private static WageSheet ToModel(WageSheetEntity s) => new()
    {
        Id = s.Id,
        Division = s.Division,
        Start = s.Start,
        End = s.End,
        Status = s.Status,
        Rows = JsonSerializer.Deserialize<List<WageSheetRow>>(s.RowsJson, EstateCalculations.JsonOptions) ?? [],
        Note = s.Note,
        CreatedBy = s.CreatedBy,
        CreatedAt = s.CreatedAt?.ToString("O"),
        DecidedBy = s.DecidedBy,
        DecidedAt = s.DecidedAt?.ToString("O"),
    };

    // ---------- Auth ----------

    public async Task<LoginResponse> LoginAsync(LoginRequest? request, CancellationToken ct = default)
    {
        var role = request?.Role ?? "";
        if (!EstateCalculations.Roles.Contains(role, StringComparer.Ordinal))
        {
            throw new ApiException(400, "Choose a valid account");
        }

        rateLimiter.EnsureNotLocked(role);

        var user = await db.Users.FirstOrDefaultAsync(u => u.Role == role, ct)
            ?? throw new ApiException(401, "Incorrect PIN");

        var expectedHash = Convert.FromHexString(user.PinHash);
        var suppliedHash = Convert.FromHexString(EstateDbInitializer.HashPin(request?.Pin ?? "", user.Salt));
        if (!CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash))
        {
            rateLimiter.RecordFailure(role);
            throw new ApiException(401, "Incorrect PIN");
        }

        rateLimiter.Reset(role);

        var now = DateTimeOffset.UtcNow;
        var expired = await db.Sessions.Where(s => s.ExpiresAt < now).ToListAsync(ct);
        if (expired.Count > 0)
        {
            db.Sessions.RemoveRange(expired);
        }

        var token = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var expiresAt = now.AddHours(SessionHours);

        db.Sessions.Add(new SessionEntity
        {
            TokenHash = EstateDbInitializer.Sha256Hex(token),
            Role = role,
            ExpiresAt = expiresAt,
        });
        await db.SaveChangesAsync(ct);

        return new LoginResponse(token, role, user.Name, expiresAt.ToString("O"));
    }

    public async Task<AuthenticatedUser> AuthenticateAsync(string? authorizationHeader, CancellationToken ct = default)
    {
        var token = authorizationHeader is not null && authorizationHeader.StartsWith("Bearer ", StringComparison.Ordinal)
            ? authorizationHeader["Bearer ".Length..]
            : "";

        if (string.IsNullOrEmpty(token))
        {
            throw new ApiException(401, "Sign in required");
        }

        var tokenHash = EstateDbInitializer.Sha256Hex(token);
        var session = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.TokenHash == tokenHash, ct);
        if (session is null || session.ExpiresAt < DateTimeOffset.UtcNow)
        {
            throw new ApiException(401, "Session expired. Sign in again.");
        }

        return new AuthenticatedUser(session.Role, EstateCalculations.People[session.Role], tokenHash);
    }

    public async Task LogoutAsync(AuthenticatedUser user, CancellationToken ct = default)
    {
        var session = await db.Sessions.FirstOrDefaultAsync(s => s.TokenHash == user.TokenHash, ct);
        if (session is not null)
        {
            db.Sessions.Remove(session);
            await db.SaveChangesAsync(ct);
        }
    }

    // ---------- Reads ----------

    public async Task<WorkspaceResponse> GetWorkspaceAsync(AuthenticatedUser user, CancellationToken ct = default)
    {
        var workers = (await db.Workers.AsNoTracking().OrderBy(w => w.Sort).ToListAsync(ct))
            .Select(ToModel)
            .ToList();

        var changes = (await db.Entries.AsNoTracking().ToListAsync(ct))
            .ToDictionary(
                e => e.Date + "/" + e.WorkerId,
                e => new EntryValue(e.Status, e.Kg, e.Block),
                StringComparer.Ordinal);

        var sheets = (await db.Sheets.AsNoTracking().OrderBy(s => s.Sort).ToListAsync(ct))
            .Select(ToModel)
            .ToList();

        var settings = await db.Settings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.ValueJson, ct);
        var rates = settings.TryGetValue("rates", out var ratesJson)
            ? JsonSerializer.Deserialize<PayRates>(ratesJson, EstateCalculations.JsonOptions) ?? EstateCalculations.DefaultRates
            : EstateCalculations.DefaultRates;
        var language = settings.TryGetValue("language", out var langJson)
            ? JsonSerializer.Deserialize<string>(langJson, EstateCalculations.JsonOptions) ?? "English"
            : "English";

        var activity = (await db.Activity.AsNoTracking()
            .OrderByDescending(a => a.Seq)
            .Take(200)
            .ToListAsync(ct))
            .Select(a => new ActivityItem(a.Id, a.Title, a.Detail, a.View, a.Date))
            .ToList();

        return new WorkspaceResponse(workers, changes, sheets, rates, language, activity, user.Role);
    }

    // ---------- Mutations ----------

    public async Task<WorkerRecord> SaveWorkerAsync(AuthenticatedUser user, WorkerInput? input, string? existingId = null, CancellationToken ct = default)
    {
        Allow(user, StaffEditors, "edit workers");
        if (input is null)
        {
            throw new ApiException(400, "Worker details are required");
        }

        WorkerEntity? existing = null;
        if (existingId is not null)
        {
            existing = await db.Workers.FirstOrDefaultAsync(w => w.Id == existingId, ct)
                ?? throw new ApiException(404, "Worker not found");
        }

        var id = existing?.Id ?? CleanText(input.Id, 20, "Worker ID", required: true);
        if (!WorkerIdRegex().IsMatch(id))
        {
            throw new ApiException(400, "Worker ID may contain letters, numbers and dashes");
        }

        var division = input.Division ?? existing?.Division ?? "";
        if (!EstateCalculations.Divisions.Contains(division, StringComparer.Ordinal))
        {
            throw new ApiException(400, "Choose a valid division");
        }

        var rate = input.Rate ?? existing?.Rate ?? double.NaN;
        if (!double.IsFinite(rate) || rate <= 0 || rate > 100_000)
        {
            throw new ApiException(400, "Daily pay must be between 1 and 100,000");
        }

        var name = CleanText(input.Name ?? existing?.Name, 80, "Name", required: true);
        var active = input.Active ?? existing?.Active ?? true;
        var nic = CleanText(input.Nic ?? existing?.Nic, 40, "NIC");
        var epf = CleanText(input.Epf ?? existing?.Epf, 40, "EPF number");
        var etf = CleanText(input.Etf ?? existing?.Etf, 40, "ETF number");

        if (existing is null)
        {
            if (await db.Workers.AnyAsync(w => w.Id == id, ct))
            {
                throw new ApiException(409, "A worker with this ID already exists");
            }

            var minSort = await db.Workers.AnyAsync(ct)
                ? await db.Workers.MinAsync(w => w.Sort, ct)
                : 0;

            existing = new WorkerEntity
            {
                Id = id,
                Sort = minSort - 1,
                Name = name,
                Division = division,
                Rate = rate,
                Active = active,
                Nic = nic,
                Epf = epf,
                Etf = etf,
            };
            db.Workers.Add(existing);
        }
        else
        {
            existing.Name = name;
            existing.Division = division;
            existing.Rate = rate;
            existing.Active = active;
            existing.Nic = nic;
            existing.Epf = epf;
            existing.Etf = etf;
        }

        await db.SaveChangesAsync(ct);
        return ToModel(existing);
    }

    public async Task<object> DeleteWorkerAsync(AuthenticatedUser user, string id, CancellationToken ct = default)
    {
        Allow(user, Approvers, "delete workers");

        var worker = await db.Workers.FirstOrDefaultAsync(w => w.Id == id, ct)
            ?? throw new ApiException(404, "Worker not found");

        if (await db.Entries.AnyAsync(e => e.WorkerId == id, ct))
        {
            throw new ApiException(409, "This worker has recorded entries. Deactivate them instead.");
        }

        var sheets = await db.Sheets.AsNoTracking().ToListAsync(ct);
        if (sheets.Any(s => ToModel(s).Rows.Any(r => r.Id == id)))
        {
            throw new ApiException(409, "This worker appears on a wage sheet. Deactivate them instead.");
        }

        if (worker.Seed is not null)
        {
            throw new ApiException(409, "Workers with attendance history cannot be deleted. Deactivate them instead.");
        }

        db.Workers.Remove(worker);
        await db.SaveChangesAsync(ct);
        return new { deleted = id };
    }

    public async Task<object> SaveEntriesAsync(AuthenticatedUser user, List<EntryInput>? entries, CancellationToken ct = default)
    {
        if (entries is null || entries.Count == 0 || entries.Count > 1000)
        {
            throw new ApiException(400, "Send between 1 and 1000 entries");
        }

        var known = (await db.Workers.AsNoTracking().Select(w => w.Id).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var cleaned = new List<(string Date, string WorkerId, string Status, double Kg, string Block)>(entries.Count);
        foreach (var input in entries)
        {
            if (input is null || !DateRegex().IsMatch(input.Date ?? "") || !EstateCalculations.TryParseDate(input.Date, out _))
            {
                throw new ApiException(400, "Each entry needs a valid date");
            }

            if (string.IsNullOrEmpty(input.WorkerId) || !known.Contains(input.WorkerId))
            {
                throw new ApiException(400, $"Unknown worker {input.WorkerId}");
            }

            if (string.IsNullOrEmpty(input.Status) || !ValidStatuses.Contains(input.Status, StringComparer.Ordinal))
            {
                throw new ApiException(400, "Attendance must be Present, Half-day or Absent");
            }

            var kg = input.Status == "Absent" ? 0.0 : input.Kg;
            if (!double.IsFinite(kg) || kg < 0 || kg > 500)
            {
                throw new ApiException(400, "Harvest weight must be between 0 and 500 kg");
            }

            var block = CleanText(input.Block, 40, "Field block");
            cleaned.Add((input.Date!, input.WorkerId, input.Status, kg, block));
        }

        var stamp = DateTimeOffset.UtcNow;
        var pendingByKey = new Dictionary<(string Date, string WorkerId), AttendanceEntryEntity>();

        foreach (var e in cleaned)
        {
            var key = (e.Date, e.WorkerId);
            if (!pendingByKey.TryGetValue(key, out var existing))
            {
                existing = await db.Entries.FindAsync([e.Date, e.WorkerId], ct);
            }

            if (existing is null)
            {
                existing = new AttendanceEntryEntity
                {
                    Date = e.Date,
                    WorkerId = e.WorkerId,
                    Status = e.Status,
                    Kg = e.Kg,
                    Block = e.Block,
                    UpdatedAt = stamp,
                    UpdatedBy = user.Role,
                };
                db.Entries.Add(existing);
                pendingByKey[key] = existing;
            }
            else
            {
                existing.Status = e.Status;
                existing.Kg = e.Kg;
                existing.Block = e.Block;
                existing.UpdatedAt = stamp;
                existing.UpdatedBy = user.Role;
                pendingByKey[key] = existing;
            }
        }

        await db.SaveChangesAsync(ct);
        return new { saved = cleaned.Count };
    }

    public async Task<WageSheet> CreateSheetAsync(AuthenticatedUser user, CreateSheetRequest? input, CancellationToken ct = default)
    {
        Allow(user, SheetManagers, "generate wage sheets");
        var division = input?.Division ?? "";
        if (!EstateCalculations.Divisions.Contains(division, StringComparer.Ordinal))
        {
            throw new ApiException(400, "Choose a valid division");
        }

        var start = input?.Start ?? "";
        var end = input?.End ?? "";
        if (!DateRegex().IsMatch(start) || !DateRegex().IsMatch(end) ||
            !EstateCalculations.TryParseDate(start, out var startDate) ||
            !EstateCalculations.TryParseDate(end, out var endDate) ||
            endDate < startDate ||
            endDate > startDate.AddDays(365))
        {
            throw new ApiException(400, "Choose a pay period of up to one year");
        }

        var existingSheets = await db.Sheets.AsNoTracking().ToListAsync(ct);
        if (existingSheets.Any(s =>
            s.Status != "Rejected" &&
            s.Division == division &&
            string.CompareOrdinal(s.Start, end) <= 0 &&
            string.CompareOrdinal(s.End, start) >= 0))
        {
            throw new ApiException(409, "An existing wage sheet covers this division and pay period.");
        }

        var divisionWorkers = (await db.Workers.AsNoTracking()
            .Where(w => w.Division == division)
            .OrderBy(w => w.Sort)
            .ToListAsync(ct))
            .Select(ToModel);

        var changes = (await db.Entries.AsNoTracking().ToListAsync(ct))
            .ToDictionary(
                e => e.Date + "/" + e.WorkerId,
                e => new EntryValue(e.Status, e.Kg, e.Block),
                StringComparer.Ordinal);

        var ratesSetting = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == "rates", ct);
        var rates = ratesSetting is not null
            ? JsonSerializer.Deserialize<PayRates>(ratesSetting.ValueJson, EstateCalculations.JsonOptions) ?? EstateCalculations.DefaultRates
            : EstateCalculations.DefaultRates;

        var rows = EstateCalculations.SheetRows(divisionWorkers, changes, start, end, rates);
        if (rows.Count == 0)
        {
            throw new ApiException(400, "Record attendance for this division before generating a wage sheet.");
        }

        var id = !string.IsNullOrEmpty(input?.Id) && SheetIdRegex().IsMatch(input.Id)
            ? input.Id
            : "WS-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3));

        if (await db.Sheets.AnyAsync(s => s.Id == id, ct))
        {
            throw new ApiException(409, "Wage sheet ID already exists");
        }

        var minSort = existingSheets.Count > 0 ? existingSheets.Min(s => s.Sort) : 0;
        var entity = new WageSheetEntity
        {
            Id = id,
            Sort = minSort - 1,
            Division = division,
            Start = start,
            End = end,
            Status = "Pending review",
            RowsJson = JsonSerializer.Serialize(rows, EstateCalculations.JsonOptions),
            CreatedBy = user.Role,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        db.Sheets.Add(entity);
        await db.SaveChangesAsync(ct);
        return ToModel(entity);
    }

    public async Task<WageSheet> DecideSheetAsync(AuthenticatedUser user, string id, DecideSheetRequest? input, CancellationToken ct = default)
    {
        Allow(user, Approvers, "approve or reject wage sheets");
        var status = input?.Status ?? "";
        if (status is not ("Approved" or "Rejected"))
        {
            throw new ApiException(400, "Status must be Approved or Rejected");
        }

        var entity = await db.Sheets.FirstOrDefaultAsync(s => s.Id == id, ct)
            ?? throw new ApiException(404, "Wage sheet not found");

        if (entity.Status != "Pending review")
        {
            throw new ApiException(409, $"This wage sheet is already {entity.Status.ToLowerInvariant()}");
        }

        var reason = CleanText(input?.Note, 300, "Reason");
        if (status == "Rejected" && reason.Length == 0)
        {
            throw new ApiException(400, "Give a reason for rejecting the wage sheet");
        }

        entity.Status = status;
        entity.Note = reason.Length > 0 ? reason : null;
        entity.DecidedBy = user.Role;
        entity.DecidedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(ct);
        return ToModel(entity);
    }

    public async Task<object> DeleteSheetAsync(AuthenticatedUser user, string id, CancellationToken ct = default)
    {
        Allow(user, SheetManagers, "delete wage sheets");

        var entity = await db.Sheets.FirstOrDefaultAsync(s => s.Id == id, ct)
            ?? throw new ApiException(404, "Wage sheet not found");

        if (entity.Status == "Approved")
        {
            throw new ApiException(409, "Approved wage sheets cannot be deleted");
        }

        db.Sheets.Remove(entity);
        await db.SaveChangesAsync(ct);
        return new { deleted = id };
    }

    public async Task<SettingsResponse> SaveSettingsAsync(AuthenticatedUser user, SettingsInput? input, CancellationToken ct = default)
    {
        PayRates? savedRates = null;
        string? savedLanguage = null;

        if (input?.Rates is not null)
        {
            Allow(user, Approvers, "change pay rules");
            savedRates = CleanRates(input.Rates);
            var json = JsonSerializer.Serialize(savedRates, EstateCalculations.JsonOptions);
            var existing = await db.Settings.FirstOrDefaultAsync(s => s.Key == "rates", ct);
            if (existing is null)
            {
                db.Settings.Add(new SettingEntity { Key = "rates", ValueJson = json });
            }
            else
            {
                existing.ValueJson = json;
            }
        }

        if (input?.Language is not null)
        {
            if (!EstateCalculations.SupportedLanguages.Contains(input.Language, StringComparer.Ordinal))
            {
                throw new ApiException(400, "Unsupported language");
            }

            savedLanguage = input.Language;
            var json = JsonSerializer.Serialize(savedLanguage, EstateCalculations.JsonOptions);
            var existing = await db.Settings.FirstOrDefaultAsync(s => s.Key == "language", ct);
            if (existing is null)
            {
                db.Settings.Add(new SettingEntity { Key = "language", ValueJson = json });
            }
            else
            {
                existing.ValueJson = json;
            }
        }

        if (savedRates is not null || savedLanguage is not null)
        {
            await db.SaveChangesAsync(ct);
        }

        return new SettingsResponse { Rates = savedRates, Language = savedLanguage };
    }

    public async Task<ActivityItem> AddActivityAsync(ActivityInput? input, CancellationToken ct = default)
    {
        var rawId = CleanText(input?.Id, 64, "Activity ID");
        var id = rawId.Length > 0 ? rawId : Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var title = CleanText(input?.Title, 120, "Title", required: true);
        var detail = CleanText(input?.Detail, 200, "Detail");
        var rawView = CleanText(input?.View, 40, "View");
        var view = rawView.Length > 0 ? rawView : "Settings";
        var date = input?.Date is not null && DateRegex().IsMatch(input.Date) && EstateCalculations.TryParseDate(input.Date, out _)
            ? input.Date
            : DateTimeOffset.UtcNow.ToString("yyyy-MM-dd");

        if (!await db.Activity.AnyAsync(a => a.Id == id, ct))
        {
            db.Activity.Add(new ActivityEntity
            {
                Id = id,
                Title = title,
                Detail = detail,
                View = view,
                Date = date,
            });
            await db.SaveChangesAsync(ct);
        }

        return new ActivityItem(id, title, detail, view, date);
    }

    private static PayRates CleanRates(PayRatesInput input)
    {
        static double ValidateRate(double? value, string key, double max)
        {
            if (value is null || !double.IsFinite(value.Value) || value.Value < 0 || value.Value > max)
            {
                throw new ApiException(400, $"Rate \"{key}\" must be between 0 and {max}");
            }

            return value.Value;
        }

        return new PayRates(
            Norm: ValidateRate(input.Norm, "norm", 500),
            Bonus: ValidateRate(input.Bonus, "bonus", 10_000),
            Employee: ValidateRate(input.Employee, "employee", 100),
            Employer: ValidateRate(input.Employer, "employer", 100),
            Etf: ValidateRate(input.Etf, "etf", 100));
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
