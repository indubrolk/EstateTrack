using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EstateTrack.Api.Data.Entities;
using EstateTrack.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace EstateTrack.Api.Data;

public static class EstateDbInitializer
{
    public static string HashPin(string pin, string saltHex)
    {
        var saltBytes = Convert.FromHexString(saltHex);
        var derived = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(pin),
            saltBytes,
            iterations: 100_000,
            hashAlgorithm: HashAlgorithmName.SHA256,
            outputLength: 32);
        return Convert.ToHexStringLower(derived);
    }

    public static string Sha256Hex(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexStringLower(hash);
    }

    public static async Task InitializeAsync(EstateDbContext db, string demoPin, CancellationToken cancellationToken = default)
    {
        if (db.Database.IsRelational())
        {
            var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken);
            if (pending.Any())
            {
                await db.Database.MigrateAsync(cancellationToken);
            }
            else
            {
                await db.Database.EnsureCreatedAsync(cancellationToken);
            }

            if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                await EnsurePostgresAppendOnlyTriggersAsync(db, cancellationToken);
            }
        }
        else
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }

        if (await db.Users.AnyAsync(cancellationToken))
        {
            return;
        }

        var state = EstateCalculations.InitialState();

        foreach (var role in EstateCalculations.Roles)
        {
            var salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            db.Users.Add(new UserEntity
            {
                Role = role,
                Name = EstateCalculations.People[role],
                Salt = salt,
                PinHash = HashPin(demoPin, salt),
            });
        }

        for (var i = 0; i < state.Workers.Count; i++)
        {
            var w = state.Workers[i];
            db.Workers.Add(new WorkerEntity
            {
                Id = w.Id,
                Sort = i,
                Name = w.Name,
                Division = w.Division,
                Rate = w.Rate,
                Active = w.Active,
                Seed = w.Seed,
                Nic = w.Nic,
                Epf = w.Epf,
                Etf = w.Etf,
            });
        }

        for (var i = 0; i < state.Sheets.Count; i++)
        {
            var s = state.Sheets[i];
            db.Sheets.Add(new WageSheetEntity
            {
                Id = s.Id,
                Sort = i,
                Division = s.Division,
                Start = s.Start,
                End = s.End,
                Status = s.Status,
                RowsJson = JsonSerializer.Serialize(s.Rows, EstateCalculations.JsonOptions),
            });
        }

        db.Settings.Add(new SettingEntity
        {
            Key = "rates",
            ValueJson = JsonSerializer.Serialize(state.Rates, EstateCalculations.JsonOptions),
        });
        db.Settings.Add(new SettingEntity
        {
            Key = "language",
            ValueJson = JsonSerializer.Serialize(state.Language, EstateCalculations.JsonOptions),
        });

        for (var i = state.Activity.Count - 1; i >= 0; i--)
        {
            var a = state.Activity[i];
            db.Activity.Add(new ActivityEntity
            {
                Id = a.Id,
                Title = a.Title,
                Detail = a.Detail,
                View = a.View,
                Date = a.Date,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task EnsurePostgresAppendOnlyTriggersAsync(EstateDbContext db, CancellationToken cancellationToken)
    {
        const string sql = """
            CREATE OR REPLACE FUNCTION prevent_events_mutation() RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'Records are append-only';
            END;
            $$ LANGUAGE plpgsql;

            DROP TRIGGER IF EXISTS events_no_update ON events;
            CREATE TRIGGER events_no_update
                BEFORE UPDATE ON events
                FOR EACH ROW EXECUTE FUNCTION prevent_events_mutation();

            DROP TRIGGER IF EXISTS events_no_delete ON events;
            CREATE TRIGGER events_no_delete
                BEFORE DELETE ON events
                FOR EACH ROW EXECUTE FUNCTION prevent_events_mutation();
            """;
        await db.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }
}
