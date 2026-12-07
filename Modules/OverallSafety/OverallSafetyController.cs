using ControlTower.Models;
using ControlTower.Services;
using Microsoft.AspNetCore.Mvc;

namespace ControlTower.Controllers;

// Dashboards > Overall Safety Monitoring (port of ThingWorx RE_SafetyHelper_TH). Read-only.
[ApiController]
[Route("api/[controller]")]
public class OverallSafetyController : ControllerBase
{
    private readonly OverallSafetyService _service;

    public OverallSafetyController(OverallSafetyService service)
    {
        _service = service;
    }

    // Tiles of every area + SYSTEM rows (ThingWorx GetPannelInfo + GetOverAll).
    [HttpGet("status")]
    public ActionResult<OverallSafetyStatusDto> GetStatus() => Ok(_service.GetStatus());

    // Tags of one area with value and quality (ThingWorx GetPannelTAGInfo). Query string because
    // area codes can contain a space ("LPG YARD").
    [HttpGet("tags")]
    public ActionResult<List<OverallSafetyAreaTagDto>> GetAreaTags([FromQuery] string area)
    {
        var tags = _service.GetAreaTags(area ?? "");
        return tags is null ? NotFound(new { message = $"Unknown area '{area}'" }) : Ok(tags);
    }
}
