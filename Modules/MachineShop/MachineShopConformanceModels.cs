namespace ControlTower.Models;

// Machine Shop > Conformance (ThingWorx RE_Gauge_ConfNonConf_MU / RE_GaugingReport_DB_TH.getGaugeConfNonConfChart,
// getGaugeConfNonConfMonthlyChart, getConfSummaryTable).

public class MachineShopCfOptions
{
    public List<MachineShopNcMachineInfo> Machines { get; set; } = new();
    public string DefaultMachine { get; set; } = "";
    public List<int> Cells { get; set; } = new();
    public int MaxRangeDays { get; set; }
    public int DefaultDaysBack { get; set; }
}

// One production day or one month. Readings = readings counted once each; Parts = distinct QR codes; Ok / Nok = readings
// inside / outside LSL - USL (go / no-go gauges: 1 = OK, anything else Not OK). Percentages are null when nothing was read.
public class MachineShopCfPoint
{
    public DateTime Date { get; set; }
    public int Readings { get; set; }
    public int Parts { get; set; }
    public int Ok { get; set; }
    public int Nok { get; set; }
    public double? OkPercent { get; set; }
    public double? NokPercent { get; set; }
}

public class MachineShopCfData
{
    public string Machine { get; set; } = "";
    public bool HasSource { get; set; }
    public bool HasCells { get; set; }
    public string Role { get; set; } = "";
    // 0 = all cells.
    public int Cell { get; set; }
    public bool Critical { get; set; }
    public bool NonCritical { get; set; }
    public DateTime FromDay { get; set; }
    public DateTime ToDay { get; set; }
    public List<MachineShopCfPoint> Days { get; set; } = new();
    // Financial year months up to the running one (Date = first day of the month).
    public List<MachineShopCfPoint> Months { get; set; } = new();
}
