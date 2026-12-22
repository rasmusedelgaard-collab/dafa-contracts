using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dafa.Contracts.Api.Controllers;

/// <summary>AI assistant (December 2026), phase 1: read-only questions on the register data.</summary>
[Route("api/assistant")]
public class AssistantController : ApiControllerBase
{
    private readonly AssistantService _assistant;

    public AssistantController(AssistantService assistant)
    {
        _assistant = assistant;
    }

    [HttpGet("status")]
    public async Task<ActionResult<AssistantStatusDto>> Status(CancellationToken cancellationToken) =>
        await _assistant.StatusAsync(cancellationToken);

    [HttpPost("ask")]
    public async Task<ActionResult<AssistantAnswerDto>> Ask([FromBody] AssistantAskInput input, CancellationToken cancellationToken) =>
        await _assistant.AskAsync(input, cancellationToken);
}

/// <summary>Settings > AI assistant. Admin only.</summary>
[Route("api/admin")]
[Authorize(Roles = "Admin")]
public class AdminAssistantController : ApiControllerBase
{
    private readonly AssistantService _assistant;

    public AdminAssistantController(AssistantService assistant)
    {
        _assistant = assistant;
    }

    [HttpGet("assistant-settings")]
    public async Task<ActionResult<AssistantSettingsDto>> Get(CancellationToken cancellationToken) =>
        await _assistant.GetSettingsAsync(cancellationToken);

    [HttpPut("assistant-settings")]
    public async Task<ActionResult<AssistantSettingsDto>> Put([FromBody] AssistantSettingsDto input, CancellationToken cancellationToken) =>
        await _assistant.UpdateSettingsAsync(input, cancellationToken);
}
