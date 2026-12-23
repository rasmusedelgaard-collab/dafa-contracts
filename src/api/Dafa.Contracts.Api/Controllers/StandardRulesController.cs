using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dafa.Contracts.Api.Controllers;

/// <summary>The DAFA standard check of a form that is being filled in (December 2026). Stores nothing.</summary>
[Route("api")]
public class StandardCheckController : ApiControllerBase
{
    private readonly StandardRuleService _rules;

    public StandardCheckController(StandardRuleService rules)
    {
        _rules = rules;
    }

    [HttpPost("contracts/standard-check")]
    public async Task<ActionResult<List<Deviation>>> Check([FromBody] ContractInput input, CancellationToken cancellationToken) =>
        await _rules.CheckAsync(input, cancellationToken);
}

/// <summary>Settings > DAFA standard. Admin only.</summary>
[Route("api/admin/standard-rules")]
[Authorize(Roles = "Admin")]
public class AdminStandardRulesController : ApiControllerBase
{
    private readonly StandardRuleService _rules;

    public AdminStandardRulesController(StandardRuleService rules)
    {
        _rules = rules;
    }

    [HttpGet("")]
    public async Task<ActionResult<List<StandardRuleDto>>> All(CancellationToken cancellationToken) =>
        await _rules.GetAllAsync(cancellationToken);

    [HttpPost("")]
    public async Task<ActionResult<StandardRuleDto>> Create([FromBody] StandardRuleInput input, CancellationToken cancellationToken) =>
        await _rules.CreateAsync(input, cancellationToken);

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<StandardRuleDto>> Update(Guid id, [FromBody] StandardRuleInput input, CancellationToken cancellationToken) =>
        await _rules.UpdateAsync(id, input, cancellationToken);

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await _rules.DeleteAsync(id, cancellationToken);
        return NoContent();
    }
}
