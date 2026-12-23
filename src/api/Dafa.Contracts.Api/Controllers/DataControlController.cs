using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dafa.Contracts.Api.Controllers;

/// <summary>Manage > Data control (December 2026). Admin only.</summary>
[Route("api/admin/data-control")]
[Authorize(Roles = "Admin")]
public class DataControlController : ApiControllerBase
{
    private readonly DataControlService _control;

    public DataControlController(DataControlService control)
    {
        _control = control;
    }

    /// <summary>Every document with its values compared with the current rules; the page filters and counts.</summary>
    [HttpGet("")]
    public async Task<ActionResult<DataControlDto>> List(CancellationToken cancellationToken) =>
        await _control.ListAsync(cancellationToken);

    /// <summary>The table as CSV, for the documents the page shows.</summary>
    [HttpPost("export")]
    public async Task<IActionResult> Export([FromBody] DataControlExportInput input, CancellationToken cancellationToken) =>
        File(await _control.ExportCsvAsync(input.Ids, cancellationToken), "text/csv; charset=utf-8", "dafa-data-control.csv");

    /// <summary>Asks the owner to follow up: a task on the document and a notification.</summary>
    [HttpPost("{contractId:guid}/follow-up")]
    public async Task<ActionResult<DataControlFollowUpDto>> AskOwner(Guid contractId, [FromBody] DataControlFollowUpInput input, CancellationToken cancellationToken) =>
        await _control.AskOwnerAsync(contractId, input, cancellationToken);
}
