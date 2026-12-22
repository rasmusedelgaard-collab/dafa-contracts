using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace Dafa.Contracts.Api.Controllers;

/// <summary>December 2026: the cross-document "Tasks and obligations" page.</summary>
[Route("api/obligations")]
public class ObligationsController : ApiControllerBase
{
    private readonly ObligationOverviewService _overview;

    public ObligationsController(ObligationOverviewService overview)
    {
        _overview = overview;
    }

    /// <summary>?scope=mine|department|all &amp;status=open|overdue|due30|nodue|done|all &amp;q= &amp;responsibleId= &amp;page= &amp;pageSize= ; ?entityId= (repeatable) is the entity scope.</summary>
    [HttpGet]
    public async Task<ActionResult<ObligationListDto>> List([FromQuery] ObligationQuery query, CancellationToken cancellationToken)
    {
        return await _overview.ListAsync(query, EntityScope.From(Request), cancellationToken);
    }

    [HttpPost("complete")]
    public async Task<ActionResult<BulkObligationResultDto>> CompleteMany([FromBody] BulkCompleteObligationsInput input, CancellationToken cancellationToken)
    {
        return await _overview.CompleteManyAsync(input, cancellationToken);
    }

    [HttpPost("reassign")]
    public async Task<ActionResult<BulkObligationResultDto>> ReassignMany([FromBody] BulkReassignObligationsInput input, CancellationToken cancellationToken)
    {
        return await _overview.ReassignManyAsync(input, cancellationToken);
    }
}
