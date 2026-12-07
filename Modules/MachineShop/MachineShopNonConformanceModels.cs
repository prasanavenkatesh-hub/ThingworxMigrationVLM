namespace ControlTower.Models;

// Machine Shop > Non Conformance (ThingWorx RE_non_conformance_mu / RE_Crank_case_TH.getNonConformanceData).

public record MachineShopNcMachineInfo(string Name, bool HasSource, bool HasCells);

public class MachineShopNcOptions
{
    public List<MachineShopNcMachineInfo> Machines { get; set; } = new();
    public string DefaultMachine { get; set; } = "";
    public int MaxRangeDays { get; set; }
    public int CustomDefaultDaysBack { get; set; }
}

// One non-conforming reading (ThingWorx grid: OPN NO, PARAMETER, VALUE, DATE TIME; Cell and QR code added).
public class MachineShopNcRow
{
    public string ProcessCode { get; set; } = "";
    public string PartParaCode { get; set; } = "";
    public string Description { get; set; } = "";
    // Reading as stored ("0.036"), or "Not OK" for a go / no-go gauge.
    public string Value { get; set; } = "";
    public double Reading { get; set; }
    public bool IsAttribute { get; set; }
    public double? Lsl { get; set; }
    public double? Usl { get; set; }
    public string? Cell { get; set; }
    public string? QrCode { get; set; }
    public DateTime ReadTime { get; set; }
}

public class MachineShopNcData
{
    public string Machine { get; set; } = "";
    public bool HasSource { get; set; }
    public bool HasCells { get; set; }
    public string Range { get; set; } = "";
    public string Shift { get; set; } = "N/A";
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public List<MachineShopNcRow> Rows { get; set; } = new();
    // True when more than MaxRows readings matched (only the newest MaxRows are returned).
    public bool Truncated { get; set; }
    public int MaxRows { get; set; }
}
