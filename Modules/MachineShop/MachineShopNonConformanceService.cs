using System.Globalization;
using System.Text.RegularExpressions;
using ControlTower.Models;
using Dapper;
using Microsoft.Data.SqlClient;

namespace ControlTower.Services;

// Machine Shop > Non Conformance (read-only). Port of the ThingWorx mashup RE_non_conformance_mu and its Things:
//   RE_Machine_name_DT (machine tabs)                       -> MachineShop:NonConformance:Machines
//   RE_Crank_case_TH.getNonConformanceData (THIS SHIFT / TODAY / CUSTOM) +
//     getNonConfrmParameterByQueryNotOk (Crank Case LH) / getNonConfrmParameterByQueryNotOkCoverLH (Cover LH) -> GetDataAsync
//   RE_CrankCase_Helper_DB_TH.getNonConfrmParameterByQuery[CoverLH] (SQL): JobReading + JobParameter (limits, process code)
//     + PartParameter (description), IsProcessParameter <> 'Y' (Cover LH)
//   RE_Crank_case_TH.getNonConfrmRowCount                   -> "Total Rows" (rows.length on screen)
// A reading is listed when it is below its LSL or above its USL (ThingWorx Cover LH rule).
// Differences from ThingWorx (agreed 2026-12-03, README lists them):
//   - A reading is matched to its JobParameter on JobSerialno + PartParaCode + LineName, one row per reading
//     (ThingWorx: JobSerialno + PartParaCode only, so job numbers repeated across cells listed a reading ~3-4 times;
//     Crank Case LH matched on PartParaCode only, i.e. once per job ever recorded). One PartParameter description per
//     code (the table holds some codes twice).
//   - Crank Case LH uses the Cover LH rule. ThingWorx tested "Reading > LSL || Reading < USL" (true for almost every
//     reading) and listed readings of 0. Its database has no LineName, so it has no Cell column.
//   - Go / no-go gauges (LSL / USL = AttributeLsl / AttributeUsl) are listed when Not OK (reading <> 1); ThingWorx never
//     listed them (0 lies inside -1.5 .. 1.5).
//   - THIS SHIFT / TODAY / CUSTOM use ShiftConfiguration (ThingWorx: hard-coded shift times, calendar day 00:00 .. now,
//     CUSTOM = date-only pickers taken as midnight .. midnight). CUSTOM = production days From .. To.
//   - The reading is shown as stored (ThingWorx rounded to 2 decimals), Cell and QR code columns added, newest first.
public class MachineShopNonConformanceService
{
    private static readonly Regex SafeName = new(@"^[A-Za-z0-9_\- ]{1,128}$", RegexOptions.Compiled);
    private static readonly Regex CellNumber = new(@"Cell-?(\d+)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    public const string RangeShift = "shift";
    public const string RangeToday = "today";
    public const string RangeCustom = "custom";

    private readonly MachineShopSettings _settings;
    private readonly MachineShopNonConformanceSettings _nc;
    private readonly string _connectionString;
    private readonly IConfiguration _configuration;
    private readonly MachineShopPdiService _pdi;

    public MachineShopNonConformanceService(IConfiguration configuration, MachineShopPdiService pdi)
    {
        _configuration = configuration;
        _settings = configuration.GetSection("MachineShop").Get<MachineShopSettings>() ?? new MachineShopSettings();
        _nc = _settings.NonConformance;
        _connectionString = configuration.GetConnectionString("SharedDataConnection") ?? "";
        _pdi = pdi;
    }

    private List<string> ShiftNames() =>
        _configuration.GetSection("ShiftConfiguration:Shifts").GetChildren().Select(s => s.Key).ToList();

    public MachineShopNcMachine? FindMachine(string? name) =>
        _nc.Machines.FirstOrDefault(m => string.Equals(m.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool HasSource(MachineShopNcMachine m) => !string.IsNullOrWhiteSpace(m.Database);

    public MachineShopNcOptions GetOptions() => new()
    {
        Machines = _nc.Machines.Select(m => new MachineShopNcMachineInfo(m.Name, HasSource(m), m.HasCells)).ToList(),
        DefaultMachine = _nc.DefaultMachine,
        MaxRangeDays = Math.Max(1, _nc.MaxRangeDays),
        CustomDefaultDaysBack = Math.Max(0, _nc.CustomDefaultDaysBack)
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
        var max = Math.Max(1, _nc.MaxRangeDays);
        if ((toDay.Date - fromDay.Date).TotalDays >= max) return $"Select at most {max} days.";
        return null;
    }

    // Window and the "Current Shift" text: THIS SHIFT = the ShiftConfiguration shift running now, TODAY = the production
    // day so far, CUSTOM = production days From .. To.
    public (DateTime From, DateTime To, string Shift) Window(string range, DateTime? fromDay, DateTime? toDay, DateTime now)
    {
        if (range == RangeCustom)
            return (DayWindow(fromDay!.Value.Date).Start, DayWindow(toDay!.Value.Date).End, "N/A");
        var day = ProductionDay(now);
        if (range == RangeShift)
            foreach (var shift in ShiftNames())
            {
                var (s, e) = _pdi.ShiftWindow(day, shift);
                if (now >= s && now < e) return (s, e, shift);
            }
        var (ds, de) = DayWindow(day);
        return (ds, de, "N/A");
    }

    private record ReadingRow(DateTime ReadTime, string? ProcessCode, string PartParaCode, string? Description, double Reading,
        double? Lsl, double? Usl, string? QrCode, string? Line);

    public async Task<MachineShopNcData> GetDataAsync(string machineName, string range, DateTime? fromDay, DateTime? toDay)
    {
        var machine = FindMachine(machineName) ?? throw new ArgumentException($"Unknown machine '{machineName}'.");
        var now = DateTime.Now;
        var (from, to, shift) = Window(range, fromDay, toDay, now);
        var maxRows = Math.Max(1, _nc.MaxRows);
        var result = new MachineShopNcData
        {
            Machine = machine.Name, HasSource = HasSource(machine), HasCells = machine.HasCells, Range = range, Shift = shift,
            From = DateTime.SpecifyKind(from, DateTimeKind.Unspecified), To = DateTime.SpecifyKind(to, DateTimeKind.Unspecified),
            MaxRows = maxRows
        };
        var queryTo = to < now ? to : now;
        if (!result.HasSource || from >= queryTo) return result;

        var db = $"[{Checked(machine.Database.Trim())}].[dbo]";
        const string readTime = "(CAST(r.ReadingDate AS DATETIME) + CAST(r.ReadingTime AS DATETIME))";
        const string collate = "COLLATE DATABASE_DEFAULT";
        // Cell machines: match the reading's JobParameter on its cell too, prefer the cell's own PartParameter row.
        var lineMatch = machine.HasCells ? $"AND jp.LineName {collate} = r.LineName {collate}" : "";
        var descOrder = machine.HasCells ? $"ORDER BY CASE WHEN pp.LineName {collate} = r.LineName {collate} THEN 0 ELSE 1 END" : "";
        var line = machine.HasCells ? "r.LineName" : "CAST(NULL AS NVARCHAR(100))";
        var processFilter = _nc.ExcludeProcessParameters ? "AND ISNULL(p.IsProcessParameter, '') <> 'Y'" : "";
        var sql = $@"
SELECT TOP (@take) {readTime} AS ReadTime, p.ProcessCode, r.PartParaCode, d.PartParaDescription AS Description, r.Reading,
       p.LSLValue AS Lsl, p.USLValue AS Usl, r.QRCode AS QrCode, {line} AS Line
FROM {db}.[JobReading] r
CROSS APPLY (SELECT TOP 1 jp.ProcessCode, jp.LSLValue, jp.USLValue, jp.IsProcessParameter FROM {db}.[JobParameter] jp
             WHERE jp.JobSerialno = r.JobSerialno AND jp.PartParaCode {collate} = r.PartParaCode {collate} {lineMatch}) p
OUTER APPLY (SELECT TOP 1 pp.PartParaDescription FROM {db}.[PartParameter] pp
             WHERE pp.PartParaCode {collate} = r.PartParaCode {collate} {descOrder}) d
WHERE r.ReadingDate >= @dayFrom AND r.ReadingDate <= @dayTo
  AND {readTime} >= @from AND {readTime} < @to
  AND r.Reading IS NOT NULL {processFilter}
  AND 1 = CASE WHEN p.LSLValue = @attrLsl AND p.USLValue = @attrUsl THEN CASE WHEN r.Reading <> 1 THEN 1 ELSE 0 END
               WHEN r.Reading < p.LSLValue OR r.Reading > p.USLValue THEN 1 ELSE 0 END
ORDER BY ReadTime DESC, r.PartParaCode;";

        await using var conn = new SqlConnection(_connectionString);
        var rows = (await conn.QueryAsync<ReadingRow>(sql, new
        {
            take = maxRows + 1, dayFrom = from.Date, dayTo = queryTo.Date, from, to = queryTo,
            attrLsl = _nc.AttributeLsl, attrUsl = _nc.AttributeUsl
        }, commandTimeout: _settings.QueryTimeoutSeconds)).ToList();

        result.Truncated = rows.Count > maxRows;
        result.Rows = rows.Take(maxRows).Select(r =>
        {
            var attribute = r.Lsl == _nc.AttributeLsl && r.Usl == _nc.AttributeUsl;
            return new MachineShopNcRow
            {
                ProcessCode = r.ProcessCode?.Trim() ?? "",
                PartParaCode = r.PartParaCode.Trim(),
                Description = string.IsNullOrWhiteSpace(r.Description) ? r.PartParaCode.Trim() : r.Description.Trim(),
                Reading = r.Reading,
                Value = attribute ? "Not OK" : r.Reading.ToString("0.#####", CultureInfo.InvariantCulture),
                IsAttribute = attribute,
                Lsl = r.Lsl, Usl = r.Usl,
                Cell = CellName(r.Line),
                QrCode = r.QrCode?.Trim(),
                ReadTime = DateTime.SpecifyKind(r.ReadTime, DateTimeKind.Unspecified)
            };
        }).ToList();
        return result;
    }

    // "J1-CoverLH-Cell-2" -> "CELL 2" (ThingWorx showed the last 6 characters, "Cell-2").
    private static string? CellName(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var m = CellNumber.Match(line.Trim());
        return m.Success ? $"CELL {m.Groups[1].Value}" : line.Trim();
    }
}
