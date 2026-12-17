using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dafa.Contracts.Api.Controllers;

/// <summary>Settings > Approver roles (December 2026). Admin only.</summary>
[Route("api/admin")]
[Authorize(Roles = "Admin")]
public class AdminApproverRolesController : ApiControllerBase
{
    private readonly ApproverRoleService _roles;

    public AdminApproverRolesController(ApproverRoleService roles)
    {
        _roles = roles;
    }

    [HttpGet("approver-roles")]
    public async Task<ActionResult<List<ApproverRoleDto>>> All(CancellationToken cancellationToken) =>
        await _roles.GetAllAsync(cancellationToken);

    [HttpPost("approver-roles")]
    public async Task<ActionResult<ApproverRoleDto>> Create([FromBody] ApproverRoleInput input, CancellationToken cancellationToken) =>
        await _roles.CreateAsync(input, cancellationToken);

    [HttpPut("approver-roles/{id:guid}")]
    public async Task<ActionResult<ApproverRoleDto>> Update(Guid id, [FromBody] ApproverRoleInput input, CancellationToken cancellationToken) =>
        await _roles.UpdateAsync(id, input, cancellationToken);

    [HttpDelete("approver-roles/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await _roles.DeleteAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpPost("approver-roles/{id:guid}/holders")]
    public async Task<ActionResult<ApproverRoleDto>> AddHolder(Guid id, [FromBody] ApproverRoleHolderInput input, CancellationToken cancellationToken) =>
        await _roles.AddHolderAsync(id, input, cancellationToken);

    [HttpDelete("approver-roles/{id:guid}/holders/{holderId:guid}")]
    public async Task<ActionResult<ApproverRoleDto>> RemoveHolder(Guid id, Guid holderId, CancellationToken cancellationToken) =>
        await _roles.RemoveHolderAsync(id, holderId, cancellationToken);

    [HttpPost("approver-roles/{id:guid}/groups")]
    public async Task<ActionResult<ApproverRoleDto>> AddGroup(Guid id, [FromBody] ApproverRoleGroupInput input, CancellationToken cancellationToken) =>
        await _roles.AddGroupAsync(id, input, cancellationToken);

    [HttpDelete("approver-roles/{id:guid}/groups/{groupMappingId:guid}")]
    public async Task<ActionResult<ApproverRoleDto>> RemoveGroup(Guid id, Guid groupMappingId, CancellationToken cancellationToken) =>
        await _roles.RemoveGroupAsync(id, groupMappingId, cancellationToken);
}
