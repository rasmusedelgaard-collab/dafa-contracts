using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dafa.Contracts.Api.Controllers;

/// <summary>Payment terms master data (December 2026): the active list for every user.</summary>
[Route("api")]
public class PaymentTermsController : ApiControllerBase
{
    private readonly PaymentTermService _terms;

    public PaymentTermsController(PaymentTermService terms)
    {
        _terms = terms;
    }

    [HttpGet("payment-terms")]
    public async Task<ActionResult<List<PaymentTermDto>>> Active(CancellationToken cancellationToken) =>
        await _terms.GetActiveAsync(cancellationToken);
}

/// <summary>Payment terms in Settings. Admin only; file import and sync go through admin/imports and admin/sync-sources.</summary>
[Route("api/admin")]
[Authorize(Roles = "Admin")]
public class AdminPaymentTermsController : ApiControllerBase
{
    private readonly PaymentTermService _terms;

    public AdminPaymentTermsController(PaymentTermService terms)
    {
        _terms = terms;
    }

    [HttpGet("payment-terms")]
    public async Task<ActionResult<List<PaymentTermDto>>> All(CancellationToken cancellationToken) =>
        await _terms.GetAllAsync(cancellationToken);

    [HttpPost("payment-terms")]
    public async Task<ActionResult<PaymentTermDto>> Create([FromBody] PaymentTermInput input, CancellationToken cancellationToken) =>
        await _terms.CreateAsync(input, cancellationToken);

    [HttpPut("payment-terms/{id:guid}")]
    public async Task<ActionResult<PaymentTermDto>> Update(Guid id, [FromBody] PaymentTermInput input, CancellationToken cancellationToken) =>
        await _terms.UpdateAsync(id, input, cancellationToken);

    [HttpDelete("payment-terms/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await _terms.DeleteAsync(id, cancellationToken);
        return NoContent();
    }
}
