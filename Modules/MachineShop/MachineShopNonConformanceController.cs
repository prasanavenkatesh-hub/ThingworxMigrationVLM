using System.Globalization;
using ControlTower.Models;
using ControlTower.Services;
using Microsoft.AspNetCore.Mvc;

namespace ControlTower.Controllers;

// Machine Shop > Non Conformance (ThingWorx RE_non_conformance_mu). Read-only.
[ApiController]
[Route("api/machineshop/nonconformance")]
public class MachineShopNonConformanceController : ControllerBase
{
    private readonly MachineShopNonConformanceService _nc;
    private readonly ILogger<MachineShopNonConformanceController> _logger;

    public MachineShopNonConformanceController(MachineShopNonConformanceService nc, ILogger<MachineShopNonConformanceController> logger)
    {
        _nc = nc;
        _logger = logger;
    }

    [HttpGet("options")]
    public ActionResult<MachineShopNcOptions> GetOptions() => Ok(_nc.GetOptions());

    // range = shift | today | custom (from / to = production days yyyy-MM-dd).
    [HttpGet("data")]
    public async Task<ActionResult<MachineShopNcData>> GetData([FromQuery] string? machine, [FromQuery] string? range,
        [FromQuery] string? from, [FromQuery] string? to)
    {
        if (_nc.FindMachine(machine) == null) return NotFound($"Unknown machine '{machine}'.");
        DateTime? fromDay = null, toDay = null;
        if (range == MachineShopNonConformanceService.RangeCustom)
        {
            if (!TryDay(from, out var f) || !TryDay(to, out var t)) return BadRequest("from and to must be yyyy-MM-dd.");
            if (_nc.CheckRange(f, t, DateTime.Now) is string error) return BadRequest(error);
            fromDay = f;
            toDay = t;
        }
        else if (range != MachineShopNonConformanceService.RangeShift && range != MachineShopNonConformanceService.RangeToday)
            return BadRequest("range must be shift, today or custom.");
        try
        {
            return Ok(await _nc.GetDataAsync(machine!, range!, fromDay, toDay));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Non conformance data failed for {Machine}", machine);
            return Problem(ex.Message);
        }
    }

    private static bool TryDay(string? value, out DateTime day) =>
        DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
}
