using System.Globalization;
using System.Text.Json;
using EstateTrack.Api.Models;

namespace EstateTrack.Api.Domain;

public static class EstateCalculations
{
    public const string Today = "2026-11-18";
    public static readonly DateOnly TodayDate = DateOnly.ParseExact(Today, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static readonly string[] Divisions =
    [
        "Upper Division",
        "Middle Division",
        "Lower Division",
    ];

    public static readonly string[] Roles =
    [
        "Estate Manager",
        "Estate Clerk",
        "Field Supervisor",
        "Administrator",
    ];

    public static readonly IReadOnlyDictionary<string, string> People = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Estate Manager"] = "Anjali Perera",
        ["Estate Clerk"] = "Nimal Silva",
        ["Field Supervisor"] = "Kavitha Rajan",
        ["Administrator"] = "Dev Fernando",
    };

    public static readonly string[] SupportedLanguages = ["English", "සිංහල", "தமிழ்"];

    public static readonly PayRates DefaultRates = new(
        Norm: 18,
        Bonus: 65,
        Employee: 8,
        Employer: 12,
        Etf: 3);

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly string[] FirstNames =
    [
        "Kavitha", "Nimal", "Selvi", "Arun",
        "Malini", "Suresh", "Rani", "Sunil",
        "Lakshmi", "Kumar", "Amara", "Nalini",
        "Vijay", "Shanthi", "Ravi", "Meena",
    ];

    private static readonly string[] FamilyNames =
    [
        "Perera", "Rajendran", "Fernando", "Kumarasamy",
        "Silva", "Sundaram", "Mendis", "Nadarajah",
    ];

    private static readonly double[] Wave =
    [
        1.14, 0.97, 0.86, 0.94, 1.04, 0.9, 1.02,
        0.78, 0.94, 0.87, 1.08, 1.02, 0.99, 1.07,
    ];

    private static readonly CultureInfo GbCulture = CultureInfo.GetCultureInfo("en-GB");

    public static List<WorkerRecord> SeedWorkers()
    {
        var list = new List<WorkerRecord>(128);
        for (var i = 0; i < 128; i++)
        {
            list.Add(new WorkerRecord
            {
                Id = "ET-" + (1001 + i),
                Name = FirstNames[i % 16] + " " + FamilyNames[((i / 16) + i) % 8],
                Division = Divisions[i % 3],
                Rate = 1500,
                Active = true,
                Seed = i,
                Nic = "DEMO-" + (2001 + i),
                Epf = "E-" + (4500 + i),
                Etf = "T-" + (6100 + i),
            });
        }

        return list;
    }

    public static bool TryParseDate(string? value, out DateOnly parsed) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);

    public static string FormatDate(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Shift(string date, int days)
    {
        var parsed = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return FormatDate(parsed.AddDays(days));
    }

    public static List<string> Dates(string start, string end)
    {
        var startDate = DateOnly.ParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var endDate = DateOnly.ParseExact(end, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var result = new List<string>();
        for (var d = startDate; d <= endDate; d = d.AddDays(1))
        {
            result.Add(FormatDate(d));
        }

        return result;
    }

    public static string Pretty(string date)
    {
        var parsed = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return parsed.ToString("d MMM yyyy", GbCulture);
    }

    public static EntryValue Entry(WorkerRecord worker, string date, IReadOnlyDictionary<string, EntryValue> changes)
    {
        if (changes.TryGetValue(date + "/" + worker.Id, out var saved))
        {
            return saved;
        }

        var earliest = Shift(Today, -40);
        if (worker.Seed is null || string.CompareOrdinal(date, earliest) < 0 || string.CompareOrdinal(date, Today) > 0)
        {
            return new EntryValue("Unmarked", 0, "");
        }

        var parsed = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var day = parsed.DayNumber - TodayDate.DayNumber;
        var seed = worker.Seed.Value;
        var roll = (((seed * 37 + day * 7) % 128) + 128) % 128;
        var full = 114 - (Math.Abs(day * 3) % 8);
        var half = 6 + (Math.Abs(day) % 2);
        var status = roll < full ? "Present" : roll < full + half ? "Half-day" : "Absent";

        var waveIdx = ((day % Wave.Length) + Wave.Length) % Wave.Length;
        var rawKg = (18 + ((seed * 19 + Math.Abs(day) * 3) % 12)) * Wave[waveIdx] * (status == "Half-day" ? 0.5 : 1.0);
        var kg = status == "Absent" ? 0.0 : Math.Floor(rawKg + 0.5);
        return new EntryValue(status, kg, "Block " + (1 + (seed % 6)));
    }

    public static List<WageSheetRow> SheetRows(
        IEnumerable<WorkerRecord> workers,
        IReadOnlyDictionary<string, EntryValue> changes,
        string start,
        string end,
        PayRates rates)
    {
        var period = Dates(start, end);
        var rows = new List<WageSheetRow>();

        foreach (var w in workers)
        {
            double days = 0;
            double kg = 0;
            double extra = 0;

            foreach (var date in period)
            {
                var e = Entry(w, date, changes);
                var fraction = e.Status == "Present" ? 1.0 : e.Status == "Half-day" ? 0.5 : 0.0;
                days += fraction;
                kg += e.Kg;
                if (fraction > 0)
                {
                    extra += Math.Max(0, e.Kg - rates.Norm * fraction);
                }
            }

            if (days <= 0)
            {
                continue;
            }

            var basePay = days * w.Rate;
            var incentive = extra * rates.Bonus;
            var gross = basePay + incentive;

            rows.Add(new WageSheetRow(
                Id: w.Id,
                Name: w.Name,
                Division: w.Division,
                EpfNo: w.Epf,
                EtfNo: w.Etf,
                Days: days,
                Kg: kg,
                Base: basePay,
                Incentive: incentive,
                Gross: gross,
                Employee: (gross * rates.Employee) / 100.0,
                Employer: (gross * rates.Employer) / 100.0,
                Etf: (gross * rates.Etf) / 100.0,
                Net: gross * (1.0 - rates.Employee / 100.0)));
        }

        return rows;
    }

    public static WorkspaceResponse InitialState()
    {
        var workers = SeedWorkers();
        var end = Shift(Today, -1);
        var start = Shift(end, -6);
        var emptyChanges = new Dictionary<string, EntryValue>(StringComparer.Ordinal);

        var sheets = new List<WageSheet>();
        for (var i = 0; i < 2; i++)
        {
            var division = Divisions[i];
            sheets.Add(new WageSheet
            {
                Id = "WS-" + (1002 - i),
                Division = division,
                Start = start,
                End = end,
                Status = i == 0 ? "Pending review" : "Approved",
                Rows = SheetRows(workers.Where(w => w.Division == division), emptyChanges, start, end, DefaultRates),
            });
        }

        var activity = new List<ActivityItem>
        {
            new("sample-2", "Wage sheet ready for review", "Upper Division · " + Pretty(end), "Payroll", Today),
            new("sample-1", "Wage sheet approved", "Middle Division · " + Pretty(end), "Payroll", end),
        };

        return new WorkspaceResponse(
            Workers: workers,
            Changes: emptyChanges,
            Sheets: sheets,
            Rates: DefaultRates,
            Language: "English",
            Activity: activity,
            Role: "Estate Manager");
    }
}
