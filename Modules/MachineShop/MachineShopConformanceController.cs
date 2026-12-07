using System.Globalization;
using ControlTower.Models;
using ControlTower.Services;
using Microsoft.AspNetCore.Mvc;

namespace ControlTower.Controllers;

// Machine Shop > Conformance (ThingWorx RE_Gauge_ConfNonConf_MU). Read-only.
[ApiController]
[Route("api/machineshop/conformance")]
public class MachineShopConformanceController : ControllerBase
{
    private readonly MachineShopConformanceService _cf;
    private readonly ILogger<MachineShopConformanceController> _logger;

    public MachineShopConformanceController(MachineShopConformanceService cf, ILogger<MachineShopConformanceController> logger)
    {
        _cf = cf;
        _logger = logger;
    }

    [HttpGet("options")]
    public ActionResult<MachineShopCfOptions> GetOptions() => Ok(_cf.GetOptions());

    // role = operator | inspector, cell = 0 (all) or a configured cell, critical / nonCritical = true | false (at least
    // one), from / to = production days yyyy-MM-dd.
    [HttpGet("data")]
    public async Task<ActionResult<MachineShopCfData>> GetData([FromQuery] string? machine, [FromQuery] string? role,
        [FromQuery] int cell, [FromQuery] bool critical, [FromQuery] bool nonCritical,
        [FromQuery] string? from, [FromQuery] string? to)
    {
        if (_cf.FindMachine(machine) == null) return NotFound($"Unknown machine '{machine}'.");
        if (role != MachineShopConformanceService.RoleOperator && role != MachineShopConformanceService.RoleInspector)
            return BadRequest("role must be operator or inspector.");
        if (!critical && !nonCritical) return BadRequest("Choose Critical, Non Critical or both.");
        if (!_cf.IsCell(cell)) return BadRequest($"Unknown cell {cell}.");
        if (!TryDay(from, out var f) || !TryDay(to, out var t)) return BadRequest("from and to must be yyyy-MM-dd.");
        if (_cf.CheckRange(f, t, DateTime.Now) is string error) return BadRequest(error);
        try
        {
            return Ok(await _cf.GetDataAsync(machine!, role, critical, nonCritical, cell, f, t));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Conformance data failed for {Machine}", machine);
            return Problem(ex.Message);
        }
    }

    private static bool TryDay(string? value, out DateTime day) =>
        DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
}
