using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Api.Controllers;

[Route("api/contracts")]
public class ContractsController : ApiControllerBase
{
    private const long MaxDocumentBytes = FileTypeRules.MaxDocumentBytes;

    private readonly ContractQueryService _queries;
    private readonly ContractCommandService _commands;
    private readonly DocumentService _documents;
    private readonly ObligationService _obligations;
    private readonly LinkService _links;

    public ContractsController(
        ContractQueryService queries, ContractCommandService commands, DocumentService documents,
        ObligationService obligations, LinkService links)
    {
        _queries = queries;
        _commands = commands;
        _documents = documents;
        _obligations = obligations;
        _links = links;
    }

    /// <summary>Release 3: the shared ContractFilter (repeatable parameters, cf.&lt;key&gt;), sort and paging.</summary>
    [HttpGet("")]
    public async Task<ActionResult<PagedDto<ContractListItemDto>>> List(CancellationToken cancellationToken)
    {
        return await _queries.ListAsync(QueryFilter.From(Request), cancellationToken);
    }

    /// <summary>Same filter; optional repeatable columns (register column keys or cf.&lt;key&gt;).</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export(CancellationToken cancellationToken)
    {
        var bytes = await _queries.ExportCsvAsync(QueryFilter.From(Request), cancellationToken);
        return File(bytes, "text/csv; charset=utf-8", "dafa-contracts.csv");
    }

    /// <summary>peek=true reads the contract without recording it as recently opened.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ContractDetailDto>> Get(Guid id, [FromQuery] bool? peek, CancellationToken cancellationToken)
    {
        return await _queries.GetDetailAsync(id, peek != true, cancellationToken);
    }

    [HttpPost("")]
    public async Task<ActionResult<ContractDetailDto>> Create([FromBody] ContractInput input, CancellationToken cancellationToken)
    {
        var id = await _commands.CreateAsync(input, cancellationToken);
        var detail = await _queries.GetDetailAsync(id, false, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id }, detail);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ContractDetailDto>> Update(Guid id, [FromBody] ContractInput input, CancellationToken cancellationToken)
    {
        await _commands.UpdateAsync(id, input, cancellationToken);
        return await _queries.GetDetailAsync(id, false, cancellationToken);
    }

    [HttpPost("{id:guid}/submit")]
    public async Task<ActionResult<ContractDetailDto>> Submit(
        Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] SubmitInput? input, CancellationToken cancellationToken)
    {
        await _commands.SubmitAsync(id, input, cancellationToken);
        return await _queries.GetDetailAsync(id, false, cancellationToken);
    }

    [HttpPost("{id:guid}/sign")]
    public async Task<ActionResult<ContractDetailDto>> Sign(Guid id, [FromBody] SignInput input, CancellationToken cancellationToken)
    {
        await _commands.SignAsync(id, input, cancellationToken);
        return await _queries.GetDetailAsync(id, false, cancellationToken);
    }

    [HttpPost("{id:guid}/renewal-decision")]
    public async Task<ActionResult<ContractDetailDto>> RenewalDecision(Guid id, [FromBody] RenewalDecisionInput input, CancellationToken cancellationToken)
    {
        await _commands.DecideRenewalAsync(id, input, cancellationToken);
        return await _queries.GetDetailAsync(id, false, cancellationToken);
    }

    [HttpPost("{id:guid}/documents")]
    [RequestSizeLimit(30L * 1024 * 1024)]
    public async Task<ActionResult<ContractDetailDto>> UploadDocument(
        Guid id, IFormFile? file, [FromForm] string? kind, [FromForm] string? seriesId, [FromForm] string? number, [FromForm] string? title,
        [FromForm] string? status, [FromForm] string? validFrom, [FromForm] string? changeNote, [FromForm] string? amendsSeriesId,
        CancellationToken cancellationToken)
    {
        int? parsedNumber = null;
        if (!string.IsNullOrWhiteSpace(number))
        {
            if (!int.TryParse(number.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n))
            {
                throw new InputValidationException("number", "Enter a whole number.");
            }
            parsedNumber = n;
        }
        var input = new DocumentUploadInput
        {
            Kind = kind, SeriesId = seriesId, Number = parsedNumber, Title = title, Status = status,
            ValidFrom = validFrom, ChangeNote = changeNote, AmendsSeriesId = amendsSeriesId
        };
        if (file is null || file.Length == 0)
        {
            throw new InputValidationException("file", "Choose a file to upload.");
        }
        if (file.Length > MaxDocumentBytes)
        {
            throw new InputValidationException("file", "The file is larger than 25 MB.");
        }
        await using (var stream = file.OpenReadStream())
        {
            await _documents.UploadAsync(id, file.FileName, input, stream, cancellationToken);
        }
        return await _queries.GetDetailAsync(id, false, cancellationToken);
    }

    /// <summary>December 2026: the document set snapshots of the record, newest first.</summary>
    [HttpGet("{id:guid}/document-sets")]
    public async Task<ActionResult<List<DocumentSetDto>>> DocumentSets(Guid id, CancellationToken cancellationToken) =>
        await _documents.GetSetsAsync(id, cancellationToken);

    /// <summary>December 2026: the version of each document that applied on a date (yyyy-MM-dd).</summary>
    [HttpGet("{id:guid}/documents/valid")]
    public async Task<ActionResult<List<DocumentDto>>> ValidDocuments(Guid id, [FromQuery] string? asAt, CancellationToken cancellationToken)
    {
        if (!DateOnly.TryParseExact(asAt ?? "", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
        {
            throw new InputValidationException("asAt", "Enter a date.");
        }
        return await _documents.GetValidAsAtAsync(id, date, cancellationToken);
    }

    [HttpGet("{id:guid}/obligations")]
    public async Task<ActionResult<List<ObligationDto>>> Obligations(Guid id, CancellationToken cancellationToken)
    {
        return await _obligations.ListAsync(id, cancellationToken);
    }

    [HttpPost("{id:guid}/obligations")]
    public async Task<ActionResult<ObligationDto>> CreateObligation(Guid id, [FromBody] ObligationInput input, CancellationToken cancellationToken)
    {
        return await _obligations.CreateAsync(id, input, cancellationToken);
    }

    [HttpPost("{id:guid}/links")]
    public async Task<ActionResult<ContractDetailDto>> CreateLink(Guid id, [FromBody] LinkInput input, CancellationToken cancellationToken)
    {
        await _links.CreateAsync(id, input, cancellationToken);
        return await _queries.GetDetailAsync(id, false, cancellationToken);
    }
}

[Route("api")]
public class ContractPartsController : ApiControllerBase
{
    private readonly DocumentService _documents;
    private readonly ObligationService _obligations;
    private readonly LinkService _links;

    public ContractPartsController(DocumentService documents, ObligationService obligations, LinkService links)
    {
        _documents = documents;
        _obligations = obligations;
        _links = links;
    }

    [HttpGet("documents/{id:guid}/content")]
    public async Task<IActionResult> DocumentContent(Guid id, CancellationToken cancellationToken)
    {
        var content = await _documents.OpenAsync(id, cancellationToken);
        return File(content.Stream, content.ContentType, content.FileName);
    }

    [HttpPut("obligations/{id:guid}")]
    public async Task<ActionResult<ObligationDto>> UpdateObligation(Guid id, [FromBody] ObligationInput input, CancellationToken cancellationToken)
    {
        return await _obligations.UpdateAsync(id, input, cancellationToken);
    }

    [HttpDelete("obligations/{id:guid}")]
    public async Task<IActionResult> DeleteObligation(Guid id, CancellationToken cancellationToken)
    {
        await _obligations.DeleteAsync(id, cancellationToken);
        return NoContent();
    }

    /// <summary>December 2026: an optional body { note } is kept in the completion history.</summary>
    [HttpPost("obligations/{id:guid}/complete")]
    public async Task<ActionResult<ObligationDto>> CompleteObligation(Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] CompleteObligationInput? input, CancellationToken cancellationToken)
    {
        return await _obligations.CompleteAsync(id, input?.Note, cancellationToken);
    }

    [HttpGet("obligations/{id:guid}/history")]
    public async Task<ActionResult<List<ObligationCompletionDto>>> ObligationHistory(Guid id, CancellationToken cancellationToken)
    {
        return await _obligations.HistoryAsync(id, cancellationToken);
    }

    [HttpDelete("links/{id:guid}")]
    public async Task<IActionResult> DeleteLink(Guid id, CancellationToken cancellationToken)
    {
        await _links.DeleteAsync(id, cancellationToken);
        return NoContent();
    }
}

[Route("api")]
public class IntakeController : ApiControllerBase
{
    private readonly IntakeService _intake;
    private readonly Dafa.Contracts.Core.Abstractions.IAppDbContext _db;
    private readonly TemplateCatalogService _templates;

    private readonly UploadBatchService _batches;

    public IntakeController(IntakeService intake, Dafa.Contracts.Core.Abstractions.IAppDbContext db, TemplateCatalogService templates, UploadBatchService batches)
    {
        _intake = intake;
        _db = db;
        _templates = templates;
        _batches = batches;
    }

    // ----- December 2026: multi-document upload -----

    [HttpGet("intake/batches")]
    public Task<List<UploadBatchSummaryDto>> Batches(CancellationToken cancellationToken) => _batches.ListMineAsync(cancellationToken);

    [HttpPost("intake/batches")]
    public Task<UploadBatchDto> CreateBatch(CancellationToken cancellationToken) => _batches.CreateAsync(cancellationToken);

    [HttpGet("intake/batches/{id:guid}")]
    public Task<UploadBatchDto> Batch(Guid id, CancellationToken cancellationToken) => _batches.GetAsync(id, cancellationToken);

    [HttpPut("intake/batches/{id:guid}/state")]
    [RequestSizeLimit(UploadBatchService.MaxStateBytes + 64 * 1024)]
    public Task<UploadBatchSummaryDto> SaveBatchState(Guid id, [FromBody] UploadBatchStateInput input, CancellationToken cancellationToken) =>
        _batches.SaveStateAsync(id, input, cancellationToken);

    [HttpDelete("intake/batches/{id:guid}")]
    public async Task<IActionResult> DeleteBatch(Guid id, CancellationToken cancellationToken)
    {
        await _batches.DeleteAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpPost("intake/batches/{id:guid}/files")]
    [RequestSizeLimit(30L * 1024 * 1024)]
    public async Task<ActionResult<ExtractResultDto>> AddBatchFile(Guid id, IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
        {
            throw new InputValidationException("file", "Choose a PDF or Word document to upload.");
        }
        if (file.Length > IntakeService.MaxUploadBytes)
        {
            throw new InputValidationException("file", "The file is larger than 25 MB.");
        }
        var bytes = await ReadAllAsync(file, cancellationToken);
        return await _batches.AddFileAsync(id, file.FileName, bytes, cancellationToken);
    }

    [HttpDelete("intake/batches/{id:guid}/files/{uploadId:guid}")]
    public async Task<IActionResult> RemoveBatchFile(Guid id, Guid uploadId, CancellationToken cancellationToken)
    {
        await _batches.RemoveFileAsync(id, uploadId, cancellationToken);
        return NoContent();
    }

    [HttpPost("intake/extract")]
    [RequestSizeLimit(30L * 1024 * 1024)]
    public async Task<ActionResult<ExtractResultDto>> Extract(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
        {
            throw new InputValidationException("file", "Choose a PDF or Word document to upload.");
        }
        if (file.Length > IntakeService.MaxUploadBytes)
        {
            throw new InputValidationException("file", "The file is larger than 25 MB.");
        }
        var bytes = await ReadAllAsync(file, cancellationToken);
        // The AI suggestions toggle (release 3) is applied inside the service.
        var result = await _intake.ExtractAsync(file.FileName, bytes, cancellationToken);
        return result;
    }

    /// <summary>
    /// Release 4: active templates in active categories, by category order then name. Optional
    /// filters (empty = no filter): categoryId, typeId, language, q.
    /// </summary>
    [HttpGet("templates")]
    public async Task<ActionResult<List<TemplateDto>>> Templates(
        [FromQuery] Guid? categoryId, [FromQuery] Guid? typeId, [FromQuery] string? language, [FromQuery] string? q, CancellationToken cancellationToken)
    {
        var settings = await AppSettingsStore.LoadAsync(_db, cancellationToken);
        var templates = await _templates.ListAsync(categoryId, typeId, language, q, cancellationToken);
        return settings.Features.Templates ? templates : new List<TemplateDto>();
    }

    [HttpPost("intake/from-template")]
    public async Task<ActionResult<FromTemplateResultDto>> FromTemplate([FromBody] FromTemplateInput input, CancellationToken cancellationToken)
    {
        var settings = await AppSettingsStore.LoadAsync(_db, cancellationToken);
        if (!settings.Features.Templates)
        {
            throw new FeatureOffException("Templates are turned off in General settings.");
        }
        return await _intake.FromTemplateAsync(input, cancellationToken);
    }
}

[Route("api/approvals")]
public class ApprovalsController : ApiControllerBase
{
    private readonly ContractQueryService _queries;
    private readonly ApprovalService _approvals;

    public ApprovalsController(ContractQueryService queries, ApprovalService approvals)
    {
        _queries = queries;
        _approvals = approvals;
    }

    /// <summary>Release 4: ?entityId= (repeatable) is the entity scope (the contract's entity).</summary>
    [HttpGet("mine")]
    public async Task<ActionResult<List<MyApprovalDto>>> Mine(CancellationToken cancellationToken)
    {
        return await _queries.MyApprovalsAsync(EntityScope.From(Request), cancellationToken);
    }

    [HttpPost("steps/{stepId:guid}/decision")]
    public async Task<IActionResult> Decide(Guid stepId, [FromBody] StepDecisionInput input, CancellationToken cancellationToken)
    {
        if (input.Decision is null)
        {
            throw new InputValidationException("decision", "Choose Approve or Reject.");
        }
        await _approvals.DecideAsync(stepId, input.Decision.Value, input.Comment, cancellationToken);
        return NoContent();
    }

    [HttpPost("steps/{stepId:guid}/delegate")]
    public async Task<IActionResult> DelegateStep(Guid stepId, [FromBody] DelegateInput input, CancellationToken cancellationToken)
    {
        if (input.UserId is null)
        {
            throw new InputValidationException("userId", "Choose the user to delegate to.");
        }
        await _approvals.DelegateAsync(stepId, input.UserId.Value, cancellationToken);
        return NoContent();
    }

    [HttpGet("preview")]
    public async Task<ActionResult<ApprovalPreviewDto>> Preview(
        [FromQuery] Guid? entityId, [FromQuery] Guid? typeId, [FromQuery] Guid? departmentId,
        [FromQuery] decimal? value, [FromQuery] string? currency, CancellationToken cancellationToken)
    {
        return await _approvals.PreviewAsync(entityId, typeId, departmentId, value, currency, cancellationToken);
    }
}
