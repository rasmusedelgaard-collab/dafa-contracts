using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dafa.Contracts.Api.Controllers;

/// <summary>
/// Release 5 routes for every signed-in user (docs/CONTRACT_V5.md): holiday cover, the template
/// placeholder catalogue and deleting a draft. Who may do what is decided in the services.
/// </summary>
[Route("api")]
public class Release5Controller : ApiControllerBase
{
    private readonly CoverService _cover;
    private readonly TemplateFieldService _templateFields;
    private readonly ContractCommandService _commands;

    public Release5Controller(CoverService cover, TemplateFieldService templateFields, ContractCommandService commands)
    {
        _cover = cover;
        _templateFields = templateFields;
        _commands = commands;
    }

    // ---------- cover (section 2) ----------

    [HttpGet("cover")]
    public async Task<ActionResult<List<CoverDto>>> Cover([FromQuery] string? scope, [FromQuery] bool? includePast, CancellationToken cancellationToken) =>
        await _cover.ListAsync(scope, includePast == true, cancellationToken);

    [HttpGet("cover/team")]
    public async Task<ActionResult<TeamCoverDto>> TeamCover(CancellationToken cancellationToken) =>
        await _cover.TeamAsync(cancellationToken);

    [HttpPost("cover")]
    public async Task<ActionResult<CoverDto>> CreateCover([FromBody] CoverInput input, CancellationToken cancellationToken)
    {
        var cover = await _cover.CreateAsync(input, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, cover);
    }

    [HttpPut("cover/{id:guid}")]
    public async Task<ActionResult<CoverDto>> UpdateCover(Guid id, [FromBody] CoverInput input, CancellationToken cancellationToken) =>
        await _cover.UpdateAsync(id, input, cancellationToken);

    [HttpDelete("cover/{id:guid}")]
    public async Task<IActionResult> DeleteCover(Guid id, CancellationToken cancellationToken)
    {
        await _cover.DeleteAsync(id, cancellationToken);
        return NoContent();
    }

    // ---------- template fields (section 7) ----------

    [HttpGet("template-fields")]
    public async Task<ActionResult<TemplateFieldCatalogDto>> TemplateFields(CancellationToken cancellationToken) =>
        await _templateFields.GetCatalogAsync(cancellationToken);

    // ---------- drafts (section 4) ----------

    /// <summary>Deletes a draft: creator, owner or administrator; 409 not-draft otherwise.</summary>
    [HttpDelete("contracts/{id:guid}")]
    public async Task<IActionResult> DeleteDraft(Guid id, CancellationToken cancellationToken)
    {
        await _commands.DeleteDraftAsync(id, cancellationToken);
        return NoContent();
    }
}

/// <summary>
/// Release 5 administration: the audit log with changes, filters, facets and export, and the
/// outbox with the HTML and text of every e-mail. Role Admin only (from the database on every
/// request). A message's HTML leaves the server only inside the JSON of these routes; it is never
/// served as a page, so it can never run in the app's own origin.
/// </summary>
[Route("api/admin")]
[Authorize(Roles = "Admin")]
public class AdminRelease5Controller : ApiControllerBase
{
    private readonly AuditLogService _audit;
    private readonly OutboxService _outbox;

    public AdminRelease5Controller(AuditLogService audit, OutboxService outbox)
    {
        _audit = audit;
        _outbox = outbox;
    }

    // ---------- audit (section 5) ----------

    [HttpGet("audit")]
    public async Task<ActionResult<PagedDto<AuditEventDto>>> Audit([FromQuery] AuditQuery query, CancellationToken cancellationToken) =>
        await _audit.QueryAsync(query, cancellationToken);

    [HttpGet("audit/facets")]
    public async Task<ActionResult<AuditFacetsDto>> AuditFacets(CancellationToken cancellationToken) =>
        await _audit.FacetsAsync(cancellationToken);

    [HttpGet("audit/export")]
    public async Task<IActionResult> AuditExport([FromQuery] AuditQuery query, CancellationToken cancellationToken)
    {
        var bytes = await _audit.ExportCsvAsync(query, cancellationToken);
        return File(bytes, "text/csv; charset=utf-8", _audit.ExportFileName());
    }

    // ---------- outbox (section 6.3) ----------

    [HttpGet("outbox/messages")]
    public async Task<ActionResult<PagedDto<OutboxItemDto>>> OutboxMessages([FromQuery] OutboxQuery query, CancellationToken cancellationToken) =>
        await _outbox.ListAsync(query, cancellationToken);

    [HttpGet("outbox/messages/{id:guid}")]
    public async Task<ActionResult<OutboxDetailDto>> OutboxMessage(Guid id, CancellationToken cancellationToken) =>
        await _outbox.GetAsync(id, cancellationToken);

    [HttpPost("outbox/messages/{id:guid}/resend")]
    public async Task<ActionResult<OutboxItemDto>> ResendOutboxMessage(Guid id, CancellationToken cancellationToken)
    {
        var item = await _outbox.ResendAsync(id, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, item);
    }
}
