namespace Dafa.Contracts.Core.Dtos;

// Manage > Data control (December 2026), administrators only.

/// <summary>A field that an active rule covers, for at least some documents.</summary>
public class DataControlFieldDto
{
    /// <summary>A key of <c>StandardFields</c>, or "cf." + the key of a custom field.</summary>
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>"days", "months" or "months of fees" for the built-in number fields; otherwise empty.</summary>
    public string Unit { get; set; } = "";
}

/// <summary>One registered value compared with the rule as it is now.</summary>
public class DataControlCheckDto
{
    public string Field { get; set; } = "";
    /// <summary>Outside, Within, NotStated or Check (a value that cannot be compared).</summary>
    public string Result { get; set; } = "";
    /// <summary>High, Medium or Low; None when the value is within the standard.</summary>
    public string Severity { get; set; } = "";
    public string Value { get; set; } = "";
    public string Standard { get; set; } = "";
    /// <summary>The reason given at submission, while the value is still the same.</summary>
    public string? Reason { get; set; }
    /// <summary>The value as a number, and the limits of the rule. Null when they are not numbers.</summary>
    public double? Number { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    /// <summary>The result kept at submission, only when it is not the same as today's.</summary>
    public DataControlThenDto? AtSubmission { get; set; }
}

public class DataControlThenDto
{
    public string Result { get; set; } = "";
    public string Value { get; set; } = "";
    public string Standard { get; set; } = "";
}

/// <summary>The latest follow-up asked for on this page: a task on the document.</summary>
public class DataControlFollowUpDto
{
    public Guid Id { get; set; }
    public string ResponsibleName { get; set; } = "";
    public DateOnly? DueDate { get; set; }
    public bool Done { get; set; }
    public bool Overdue { get; set; }
    public DateTime? DoneAt { get; set; }
    /// <summary>What the person wrote when marking it done.</summary>
    public string? Note { get; set; }
}

public class DataControlItemDto
{
    public Guid Id { get; set; }
    public string ContractNo { get; set; } = "";
    public string Title { get; set; } = "";
    public string Counterparty { get; set; } = "";
    public Guid TypeId { get; set; }
    public string TypeName { get; set; } = "";
    /// <summary>Buy, Sell or Neutral.</summary>
    public string Side { get; set; } = "";
    public Guid EntityId { get; set; }
    public string EntityName { get; set; } = "";
    public Guid DepartmentId { get; set; }
    public string DepartmentName { get; set; } = "";
    public Guid OwnerId { get; set; }
    public string OwnerName { get; set; } = "";
    public string Status { get; set; } = "";
    /// <summary>The register's own missing data (owner, notice period, ...).</summary>
    public List<string> MissingData { get; set; } = new();
    /// <summary>Most serious first. Empty when no rule covers the document.</summary>
    public List<DataControlCheckDto> Checks { get; set; } = new();
    public DataControlFollowUpDto? FollowUp { get; set; }
}

/// <summary>Every document, so the page can count and filter without asking again.</summary>
public class DataControlDto
{
    public List<DataControlFieldDto> Fields { get; set; } = new();
    public List<DataControlItemDto> Items { get; set; } = new();
}

public class DataControlExportInput
{
    /// <summary>The documents to export, in this order. Null = every document.</summary>
    public List<Guid>? Ids { get; set; }
}

public class DataControlFollowUpInput
{
    public DateOnly? DueDate { get; set; }
    public string? Message { get; set; }
}
