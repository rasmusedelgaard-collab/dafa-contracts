namespace Dafa.Contracts.Core.Domain;

/// <summary>
/// Payment terms master data (December 2026): the list New contract and Edit details offer for
/// "Payment terms". Maintained by administrators in Settings, by hand, by file import or by a sync
/// source (for example from the ERP). The contract keeps the chosen name as text, so a renamed or
/// removed term never changes a stored contract.
/// </summary>
public class PaymentTerm
{
    public Guid Id { get; set; }
    /// <summary>Code in the source system (ERP), e.g. "N30"; matched first on import. Optional, unique when set.</summary>
    public string? Code { get; set; }
    /// <summary>The text shown and stored on contracts, e.g. "Net 30 days". Unique.</summary>
    public string Name { get; set; } = "";
    /// <summary>Days until payment, when the term has a fixed number.</summary>
    public int? Days { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    /// <summary>Manual, Import or Sync.</summary>
    public string Source { get; set; } = "Manual";
    public DateTime UpdatedAt { get; set; }
}
