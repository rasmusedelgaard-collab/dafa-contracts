namespace Dafa.Contracts.Core.Dtos;

/// <summary>December 2026: query for the cross-document "Tasks and obligations" page.</summary>
public class ObligationQuery
{
    /// <summary>mine (default) | department | all (everything the caller can see).</summary>
    public string? Scope { get; set; }
    /// <summary>open (default) | overdue | due30 | nodue | done | all.</summary>
    public string? Status { get; set; }
    /// <summary>Free text over description, document title and counterparty.</summary>
    public string? Q { get; set; }
    public Guid? ResponsibleId { get; set; }
    public int? Page { get; set; }
    public int? PageSize { get; set; }
}

public class ObligationCountsDto
{
    public int Open { get; set; }
    public int Overdue { get; set; }
    public int Due30 { get; set; }
    public int NoDueDate { get; set; }
    public int Done { get; set; }
}

public class ObligationListItemDto
{
    public Guid Id { get; set; }
    public string Description { get; set; } = "";
    public DateOnly? DueDate { get; set; }
    public int? FrequencyMonths { get; set; }
    public Guid ResponsibleId { get; set; }
    public string ResponsibleName { get; set; } = "";
    /// <summary>Open or Done.</summary>
    public string Status { get; set; } = "";
    public bool Overdue { get; set; }
    public Guid ContractId { get; set; }
    public string ContractTitle { get; set; } = "";
    public string CounterpartyName { get; set; } = "";
    public string EntityName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public DateTime? LastCompletedAt { get; set; }
    public string? LastCompletedByName { get; set; }
    public string? LastNote { get; set; }
    /// <summary>The caller may mark it done or edit it.</summary>
    public bool CanManage { get; set; }
    /// <summary>The caller may change its responsible person in bulk (administrator or document owner).</summary>
    public bool CanReassign { get; set; }
}

public class ObligationListDto : PagedDto<ObligationListItemDto>
{
    /// <summary>Counts for the quick views, within the chosen scope and search (status ignored).</summary>
    public ObligationCountsDto Counts { get; set; } = new();
}

public class ObligationCompletionDto
{
    public Guid Id { get; set; }
    public DateOnly? DueDate { get; set; }
    public DateTime CompletedAt { get; set; }
    public string CompletedByName { get; set; } = "";
    public string? Note { get; set; }
}

public class CompleteObligationInput
{
    public string? Note { get; set; }
}

public class BulkCompleteObligationsInput
{
    public List<Guid>? Ids { get; set; }
    public string? Note { get; set; }
}

public class BulkReassignObligationsInput
{
    public List<Guid>? Ids { get; set; }
    public Guid? ResponsibleId { get; set; }
}

public class BulkObligationResultDto
{
    public int Updated { get; set; }
}
