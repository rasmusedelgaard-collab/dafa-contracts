namespace Dafa.Contracts.Core.Domain;

/// <summary>What a standard rule asks of the value of its field.</summary>
public enum StandardOperator { AtLeast, AtMost, Between, OneOf, Contains, YesNo, Stated }

/// <summary>
/// One DAFA standard rule (December 2026, schema step 12), maintained by administrators in Settings >
/// DAFA standard: which values of a field are acceptable, for which documents. A value outside the
/// standard is a flag, never a block. When several rules cover the same field of a document, the most
/// specific one applies (see <c>StandardCheck.Pick</c>).
/// </summary>
public class StandardRule
{
    public Guid Id { get; set; }
    /// <summary>A key of <c>StandardFields</c>, or "cf." + the key of a custom field.</summary>
    public string Field { get; set; } = "";
    public StandardOperator Operator { get; set; }
    public double? MinValue { get; set; }
    public double? MaxValue { get; set; }
    /// <summary>JSON array: the accepted options (OneOf), the words looked for (Contains), or "yes" / "no" (YesNo).</summary>
    public string? ValuesJson { get; set; }
    public ContractSide? Side { get; set; }
    public Guid? TypeId { get; set; }
    public Guid? EntityId { get; set; }
    public Guid? DepartmentId { get; set; }
    public DeviationSeverity Severity { get; set; } = DeviationSeverity.Medium;
    /// <summary>A document outside this standard cannot be submitted without a reason.</summary>
    public bool ReasonRequired { get; set; } = true;
    /// <summary>The standard in words, e.g. "Danish law". Null = written from the limit.</summary>
    public string? Description { get; set; }
    /// <summary>Shown with the flag, e.g. a fallback position.</summary>
    public string? Guidance { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime UpdatedAt { get; set; }
}
