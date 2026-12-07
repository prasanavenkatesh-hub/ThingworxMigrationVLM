using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ControlTower.Models;
using Dapper;
using Microsoft.Data.SqlClient;

namespace ControlTower.Services;

// Machine Shop > Conformance (read-only). Port of the ThingWorx mashup RE_Gauge_ConfNonConf_MU and its Thing
// RE_GaugingReport_DB_TH:
//   RE_Machine_name_DT (machine tabs)                          -> MachineShop:Conformance:Machines
//   cell / Operator / critical drop-downs (Thing properties)   -> Cells, role, critical / nonCritical
//   getWeekAgoDate (date range opens on the last 7 days)       -> DefaultDaysBack
//   getGaugeConfNonConfChart[CoverLH] (Conformance / Non Conformance Chart, one point per day of the range)
//   getGaugeConfNonConfMonthlyChart[CoverLH] (Monthly charts, April of the running financial year .. now)
//   getConfSummaryTable (Summary pop-up: per day produced / OK / OK % / NOK / NOK %)  -> built by the page from Days
//   get[All]Readings{Operator|Inspector}CoverLH (SQL): JobReading + JobParameter (+ CriticalPartParameter when only one
//     of Critical / Non Critical is chosen), ProcessCode [NOT] LIKE '%QF%', LineName LIKE '%Cell-n', IsProcessParameter <> 'Y'.
// A reading is conforming when LSL <= reading <= USL; the % = conforming (or non-conforming) readings / all readings.
// Differences from ThingWorx (agreed 2026-12-03, README lists them):
//   - A reading is matched to its JobParameter on JobSerialno + PartParaCode + LineName, one row per reading
//     (ThingWorx: JobSerialno + PartParaCode, which counted Cover LH readings ~2.8 times).
//   - Go / no-go gauges (LSL / USL = AttributeLsl / AttributeUsl) are non-conforming when the reading is not 1
//     (ThingWorx counted 0 as conforming: it lies inside -1.5 .. 1.5).
//   - Production days / months from ShiftConfiguration (ThingWorx: calendar days from 00:00).
//   - Days without readings are a gap in both charts (ThingWorx dropped 0 % days from the conformance series only, so
//     its Summary paired OK and NOK figures of different days); percentages with 2 decimals (ThingWorx: whole numbers).
//   - Nothing chosen in Critical / Non Critical is refused by the page (ThingWorx showed nothing); both = all parameters,
//     also those without a CriticalPartParameter row. ALL CELLS added; Crank Case LH supported (no cells; ThingWorx: none).
//   - Parts (distinct QR codes) reported next to the reading counts.
public class MachineShopConformanceService
{
    private static readonly Regex SafeName = new(@"^[A-Za-z0-9_\- ]{1,128}$", RegexOptions.Compiled);
    public const string RoleOperator = "operator";
    public const string RoleInspector = "inspector";

    private readonly MachineShopSettings _settings;
    private readonly MachineShopConformanceSettings _cf;
    private readonly string _connectionString;
    private readonly IConfiguration _configuration;
    private readonly MachineShopPdiService _pdi;
    private readonly ConcurrentDictionary<string, (MachineShopCfPoint Point, DateTime Expires)> _monthCache = new();

    public MachineShopConformanceService(IConfiguration configuration, MachineShopPdiService pdi)
    {
        _configuration = configuration;
        _settings = configuration.GetSection("MachineShop").Get<MachineShopSettings>() ?? new MachineShopSettings();
        _cf = _settings.Conformance;
        _connectionString = configuration.GetConnectionString("SharedDataConnection") ?? "";
        _pdi = pdi;
    }

    private List<string> ShiftNames() =>
        _configuration.GetSection("ShiftConfiguration:Shifts").GetChildren().Select(s => s.Key).ToList();

    public MachineShopNcMachine? FindMachine(string? name) =>
        _cf.Machines.FirstOrDefault(m => string.Equals(m.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool HasSource(MachineShopNcMachine m) => !string.IsNullOrWhiteSpace(m.Database);

    public bool IsCell(int cell) => cell == 0 || _cf.Cells.Contains(cell);

    public MachineShopCfOptions GetOptions() => new()
    {
        Machines = _cf.Machines.Select(m => new MachineShopNcMachineInfo(m.Name, HasSource(m), m.HasCells)).ToList(),
        DefaultMachine = _cf.DefaultMachine,
        Cells = _cf.Cells.ToList(),
        MaxRangeDays = Math.Max(1, _cf.MaxRangeDays),
        DefaultDaysBack = Math.Max(0, _cf.DefaultDaysBack)
    };

    private static string Checked(string name) =>
        SafeName.IsMatch(name) ? name : throw new InvalidOperationException($"Invalid database name '{name}'.");

    // Production day window: first shift start .. last shift end.
    private (DateTime Start, DateTime End) DayWindow(DateTime day)
    {
        var shifts = ShiftNames();
        return (_pdi.ShiftWindow(day, shifts[0]).Start, _pdi.ShiftWindow(day, shifts[^1]).End);
    }

    public DateTime ProductionDay(DateTime now) => now >= DayWindow(now.Date).Start ? now.Date : now.Date.AddDays(-1);

    public string? CheckRange(DateTime fromDay, DateTime toDay, DateTime now)
    {
        if (toDay.Date < fromDay.Date) return "From must not be after To.";
        if (fromDay.Date > ProductionDay(now)) return "From must not be in the future.";
        var max = Math.Max(1, _cf.MaxRangeDays);
        if ((toDay.Date - fromDay.Date).TotalDays >= max) return $"Select at most {max} days.";
        return null;
    }

    private record AggRow(DateTime Key, int Readings, int Parts, int Ok);

    // Counts per production day (byMonth = false) or per month of the production day, for readings in [from, to).
    private async Task<List<AggRow>> AggregateAsync(MachineShopNcMachine machine, string role, bool critical, bool nonCritical,
        int cell, DateTime from, DateTime to, bool byMonth)
    {
        if (from >= to) return new List<AggRow>();
        var db = $"[{Checked(machine.Database.Trim())}].[dbo]";
        const string readTime = "(CAST(r.ReadingDate AS DATETIME) + CAST(r.ReadingTime AS DATETIME))";
        const string collate = "COLLATE DATABASE_DEFAULT";
        var lineMatch = machine.HasCells ? $"AND jp.LineName {collate} = r.LineName {collate}" : "";
        var cellFilter = machine.HasCells && cell > 0 ? "AND r.LineName LIKE @cellPattern" : "";
        var roleFilter = role == RoleInspector ? "p.ProcessCode LIKE @inspector" : "p.ProcessCode NOT LIKE @inspector";
        var processFilter = _cf.ExcludeProcessParameters ? "AND ISNULL(p.IsProcessParameter, '') <> 'Y'" : "";
        // Only one of Critical / Non Critical: filter on CriticalPartParameter (ThingWorx joined it in that case only).
        var critJoin = critical == nonCritical ? "" :
            $"OUTER APPLY (SELECT TOP 1 c.CriticalParameter FROM {db}.[CriticalPartParameter] c WHERE c.PartParaCode {collate} = r.PartParaCode {collate}) c";
        var critFilter = critical == nonCritical ? "" : $"AND c.CriticalParameter = {(critical ? 1 : 0)}";
        var key = byMonth ? "DATEFROMPARTS(YEAR(PDay), MONTH(PDay), 1)" : "PDay";
        var sql = $@"
WITH x AS (
    SELECT CAST(DATEADD(minute, -@offset, {readTime}) AS date) AS PDay, r.QRCode,
           CASE WHEN p.LSLValue = @attrLsl AND p.USLValue = @attrUsl THEN CASE WHEN r.Reading = 1 THEN 1 ELSE 0 END
                WHEN r.Reading >= p.LSLValue AND r.Reading <= p.USLValue THEN 1 ELSE 0 END AS Ok
    FROM {db}.[JobReading] r
    CROSS APPLY (SELECT TOP 1 jp.ProcessCode, jp.LSLValue, jp.USLValue, jp.IsProcessParameter FROM {db}.[JobParameter] jp
                 WHERE jp.JobSerialno = r.JobSerialno AND jp.PartParaCode {collate} = r.PartParaCode {collate} {lineMatch}) p
    {critJoin}
    WHERE r.ReadingDate >= @dayFrom AND r.ReadingDate <= @dayTo
      AND {readTime} >= @from AND {readTime} < @to
      AND r.Reading IS NOT NULL AND p.LSLValue IS NOT NULL AND p.USLValue IS NOT NULL
      AND {roleFilter} {processFilter} {cellFilter} {critFilter})
SELECT {key} AS [Key], COUNT(*) AS Readings, COUNT(DISTINCT QRCode) AS Parts, SUM(Ok) AS Ok
FROM x GROUP BY {key};";

        var offset = (int)Math.Round((DayWindow(from.Date).Start - from.Date).TotalMinutes);
        await using var conn = new SqlConnection(_connectionString);
        return (await conn.QueryAsync<AggRow>(sql, new
        {
            offset, attrLsl = _cf.AttributeLsl, attrUsl = _cf.AttributeUsl,
            dayFrom = from.Date, dayTo = to.Date, from, to,
            inspector = _cf.InspectorProcessPattern,
            cellPattern = _cf.CellPattern.Replace("{n}", cell.ToString())
        }, commandTimeout: _settings.QueryTimeoutSeconds)).ToList();
    }

    private static MachineShopCfPoint Point(DateTime date, AggRow? row)
    {
        var p = new MachineShopCfPoint { Date = DateTime.SpecifyKind(date, DateTimeKind.Unspecified) };
        if (row == null || row.Readings == 0) return p;
        p.Readings = row.Readings;
        p.Parts = row.Parts;
        p.Ok = row.Ok;
        p.Nok = row.Readings - row.Ok;
        p.OkPercent = Math.Round(p.Ok * 100.0 / p.Readings, 2);
        p.NokPercent = Math.Round(p.Nok * 100.0 / p.Readings, 2);
        return p;
    }

    public async Task<MachineShopCfData> GetDataAsync(string machineName, string role, bool critical, bool nonCritical,
        int cell, DateTime fromDay, DateTime toDay)
    {
        var machine = FindMachine(machineName) ?? throw new ArgumentException($"Unknown machine '{machineName}'.");
        var now = DateTime.Now;
        var result = new MachineShopCfData
        {
            Machine = machine.Name, HasSource = HasSource(machine), HasCells = machine.HasCells, Role = role,
            Cell = machine.HasCells ? cell : 0, Critical = critical, NonCritical = nonCritical,
            FromDay = DateTime.SpecifyKind(fromDay.Date, DateTimeKind.Unspecified),
            ToDay = DateTime.SpecifyKind(toDay.Date, DateTimeKind.Unspecified)
        };
        var today = ProductionDay(now);
        if (!result.HasSource)
        {
            for (var d = fromDay.Date; d <= toDay.Date; d = d.AddDays(1)) result.Days.Add(Point(d, null));
            return result;
        }
        cell = result.Cell;

        // Daily: every production day of the range (future days stay empty).
        var dayRows = (await AggregateAsync(machine, role, critical, nonCritical, cell,
            DayWindow(fromDay.Date).Start, Min(DayWindow(toDay.Date).End, now), false)).ToDictionary(r => r.Key.Date);
        for (var d = fromDay.Date; d <= toDay.Date; d = d.AddDays(1))
            result.Days.Add(Point(d, dayRows.GetValueOrDefault(d)));

        result.Months = await MonthsAsync(machine, role, critical, nonCritical, cell, today, now);
        return result;
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    // Financial year months up to the running one. Finished months are cached; the running month is always queried.
    private async Task<List<MachineShopCfPoint>> MonthsAsync(MachineShopNcMachine machine, string role, bool critical,
        bool nonCritical, int cell, DateTime today, DateTime now)
    {
        var startMonth = Math.Clamp(_cf.FinancialYearStartMonth, 1, 12);
        var current = new DateTime(today.Year, today.Month, 1);
        var fyStart = new DateTime(today.Month >= startMonth ? today.Year : today.Year - 1, startMonth, 1);
        var months = new List<DateTime>();
        for (var m = fyStart; m <= current; m = m.AddMonths(1)) months.Add(m);

        string Key(DateTime m) => $"{machine.Name}|{role}|{critical}|{nonCritical}|{cell}|{m:yyyy-MM}";
        var points = new Dictionary<DateTime, MachineShopCfPoint>();
        foreach (var m in months.Where(m => m < current))
            if (_monthCache.TryGetValue(Key(m), out var hit) && hit.Expires > now) points[m] = hit.Point;

        var firstMissing = months.First(m => !points.ContainsKey(m));   // the running month is never cached
        var rows = (await AggregateAsync(machine, role, critical, nonCritical, cell,
            DayWindow(firstMissing).Start, now, true)).ToDictionary(r => r.Key.Date);
        var expires = now.AddMinutes(Math.Max(1, _cf.MonthCacheMinutes));
        foreach (var m in months.Where(m => m >= firstMissing))
        {
            points[m] = Point(m, rows.GetValueOrDefault(m));
            if (m < current) _monthCache[Key(m)] = (points[m], expires);
        }
        return months.Select(m => points[m]).ToList();
    }
}
