using System.Text.Json.Serialization;

namespace Dafa.Contracts.Core.Dtos;

// Release 5 API shapes (docs/CONTRACT_V5.md; src/web/src/api/types.ts, section "Release 5").

// ---------- audit (section 5) ----------

public class AuditChangeDto
{
    public string Field { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>Null = was empty / did not exist.</summary>
    public string? From { get; set; }
    /// <summary>Null = cleared / removed.</summary>
    public string? To { get; set; }
    /// <summary>text, date, datetime, number, money, bool, ref or list.</summary>
    public string Type { get; set; } = "text";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Currency { get; set; }
}

/// <summary>Query string of GET admin/audit and admin/audit/export. Dates are yyyy-MM-dd (business time zone), inclusive.</summary>
public class AuditQuery
{
    public Guid? ContractId { get; set; }
    public Guid? UserId { get; set; }
    public List<string>? Action { get; set; }
    public List<string>? Area { get; set; }
    public string? Field { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public string? Q { get; set; }
    public bool? ChangesOnly { get; set; }
    public int? Page { get; set; }
    public int? PageSize { get; set; }
}

public class AuditActionFacetDto
{
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";
    public string Area { get; set; } = "";
}

public class AuditFieldFacetDto
{
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";
}

public class AuditUserFacetDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
}

public class AuditFacetsDto
{
    public List<AuditActionFacetDto> Actions { get; set; } = new();
    public List<AuditFieldFacetDto> Fields { get; set; } = new();
    public List<AuditUserFacetDto> Users { get; set; } = new();
}

// ---------- cover (section 2) ----------

public class CoverDto
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string UserName { get; set; } = "";
    public Guid DeputyId { get; set; }
    public string DeputyName { get; set; } = "";
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public string? Note { get; set; }
    /// <summary>Current, Upcoming or Past (by today's date in the business time zone).</summary>
    public string State { get; set; } = "Upcoming";
    /// <summary>The deputy is active and has role Approver or Admin now. False = approvals are not rerouted.</summary>
    public bool DeputyCanApprove { get; set; }
    public bool DeputyIsActive { get; set; }
    public Guid? CreatedById { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime? CreatedAt { get; set; }
    public bool CanEdit { get; set; }
}

public class CoverInput
{
    public Guid? UserId { get; set; }
    public Guid? DeputyId { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public string? Note { get; set; }
}

public class NamedRefDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
}

public class TeamCoverPersonDto
{
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
    public string Initials { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Title { get; set; }
    public List<Guid> DepartmentIds { get; set; } = new();
    public List<string> DepartmentNames { get; set; } = new();
    public string? EntityName { get; set; }
    public bool IsApprover { get; set; }
    public List<CoverDto> Covers { get; set; } = new();
}

public class TeamCoverDto
{
    public List<NamedRefDto> Departments { get; set; } = new();
    public List<NamedRefDto> Entities { get; set; } = new();
    public bool All { get; set; }
    public List<TeamCoverPersonDto> People { get; set; } = new();
}

// ---------- outbox (section 6) ----------

public class OutboxQuery
{
    public string? Q { get; set; }
    public string? Recipient { get; set; }
    public string? Event { get; set; }
    public string? Status { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public int? Page { get; set; }
    public int? PageSize { get; set; }
}

public class OutboxItemDto
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public Guid? RecipientId { get; set; }
    public string RecipientName { get; set; } = "";
    public string RecipientEmail { get; set; } = "";
    public string Subject { get; set; } = "";
    /// <summary>A notification event name, Digest or Other.</summary>
    public string Event { get; set; } = "Other";
    public string EventLabel { get; set; } = "";
    /// <summary>Queued, Sent, Failed or Stored.</summary>
    public string Status { get; set; } = "Stored";
    public string? Error { get; set; }
    public string Channel { get; set; } = "Email";
    public Guid? ContractId { get; set; }
    public string? ContractNo { get; set; }
    public Guid? ResentFromId { get; set; }
}

public class OutboxHeadersDto
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string? ReplyTo { get; set; }
    public string? MessageId { get; set; }
    public DateTime? SentAt { get; set; }
    public string Status { get; set; } = "Stored";
    public string? Error { get; set; }
}

public class OutboxDetailDto : OutboxItemDto
{
    public string Html { get; set; } = "";
    public string Text { get; set; } = "";
    public OutboxHeadersDto Headers { get; set; } = new();
    public int Attempts { get; set; }
}

// ---------- template fields (section 7) ----------

public class TemplateFieldDto
{
    public string Key { get; set; } = "";
    public string Placeholder { get; set; } = "";
    public List<string> Aliases { get; set; } = new();
    public string Label { get; set; } = "";
    public string Group { get; set; } = "";
    public string Type { get; set; } = "Text";
    public string Example { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Standard, Custom or Signature.</summary>
    public string Source { get; set; } = "Standard";
    public List<Guid> ContractTypeIds { get; set; } = new();
    public List<string> ContractTypeNames { get; set; } = new();
    public Guid? CustomFieldId { get; set; }
}

public class TemplateFieldGroupDto
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Description { get; set; } = "";
}

public class TemplateFieldCatalogDto
{
    public List<TemplateFieldGroupDto> Groups { get; set; } = new();
    public List<TemplateFieldDto> Fields { get; set; } = new();
    public DateTime GeneratedAt { get; set; }
}

// ---------- December 2026: payment terms master data ----------

public class PaymentTermDto
{
    public Guid Id { get; set; }
    public string? Code { get; set; }
    public string Name { get; set; } = "";
    public int? Days { get; set; }
    public bool IsActive { get; set; }
    public int Order { get; set; }
    /// <summary>Manual, Import or Sync.</summary>
    public string Source { get; set; } = "Manual";
    /// <summary>Contracts whose payment terms text equals the name (admin list only).</summary>
    public int UsageCount { get; set; }
}

public class PaymentTermInput
{
    public string? Code { get; set; }
    public string? Name { get; set; }
    public int? Days { get; set; }
    public bool? IsActive { get; set; }
    public int? Order { get; set; }
}

// ---------- December 2026: DAFA standard rules ----------

public class StandardRuleDto
{
    public Guid Id { get; set; }
    /// <summary>A built-in field key or "cf." + a custom field key.</summary>
    public string Field { get; set; } = "";
    public string FieldLabel { get; set; } = "";
    /// <summary>AtLeast, AtMost, Between, OneOf, Contains, YesNo or Stated.</summary>
    public string Operator { get; set; } = "";
    public double? MinValue { get; set; }
    public double? MaxValue { get; set; }
    public List<string> Values { get; set; } = new();
    public string? Side { get; set; }
    public Guid? TypeId { get; set; }
    public Guid? EntityId { get; set; }
    public Guid? DepartmentId { get; set; }
    /// <summary>High, Medium or Low.</summary>
    public string Severity { get; set; } = "";
    public bool ReasonRequired { get; set; }
    public string? Description { get; set; }
    public string? Guidance { get; set; }
    public bool IsActive { get; set; }
    /// <summary>The standard in words, as users see it.</summary>
    public string Standard { get; set; } = "";
}

public class StandardRuleInput
{
    public string? Field { get; set; }
    public string? Operator { get; set; }
    public double? MinValue { get; set; }
    public double? MaxValue { get; set; }
    public List<string>? Values { get; set; }
    public string? Side { get; set; }
    public Guid? TypeId { get; set; }
    public Guid? EntityId { get; set; }
    public Guid? DepartmentId { get; set; }
    public string? Severity { get; set; }
    public bool? ReasonRequired { get; set; }
    public string? Description { get; set; }
    public string? Guidance { get; set; }
    public bool? IsActive { get; set; }
}

/// <summary>Optional body of POST contracts/{id}/submit.</summary>
public class SubmitInput
{
    /// <summary>Why the document is outside the DAFA standard, by field.</summary>
    public Dictionary<string, string?>? DeviationReasons { get; set; }
}
