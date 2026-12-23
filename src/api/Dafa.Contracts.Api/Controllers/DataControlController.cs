using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dafa.Contracts.Api.Controllers;

/// <summary>
/// Manage > Data control (December 2026). Admin only. Takes the shared contract filter, sort (also
/// "standard": most serious first, the default) and paging, plus check (all, outside, open, within,
/// missing) and field (a compared field).
/// </summary>
[Route("api/admin/data-control")]
[Authorize(Roles = "Admin")]
public class DataControlController : ApiControllerBase
{
    private readonly DataControlService _control;

    public DataControlController(DataControlService control)
    {
        _control = control;
    }

    [HttpGet("")]
    public async Task<ActionResult<DataControlDto>> List([FromQuery] string? check, [FromQuery] string? field, CancellationToken cancellationToken) =>
        await _control.ListAsync(QueryFilter.From(Request), check, field, cancellationToken);

    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string? check, [FromQuery] string? field, CancellationToken cancellationToken) =>
        File(await _control.ExportCsvAsync(QueryFilter.From(Request), check, field, cancellationToken), "text/csv; charset=utf-8", "dafa-data-control.csv");
}
