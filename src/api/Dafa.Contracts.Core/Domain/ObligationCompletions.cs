namespace Dafa.Contracts.Core.Domain;

/// <summary>
/// December 2026 (schema step 10): one row each time a task or obligation is marked done, so a
/// recurring obligation keeps proof of every period it was met, not only its next due date.
/// </summary>
public class ObligationCompletion
{
    public Guid Id { get; set; }
    public Guid ObligationId { get; set; }
    /// <summary>Copied from the obligation, so history can be found and removed by contract.</summary>
    public Guid ContractId { get; set; }
    /// <summary>The due date that this completion met (null when the item had none).</summary>
    public DateOnly? DueDate { get; set; }
    public DateTime CompletedAt { get; set; }
    public Guid CompletedById { get; set; }
    /// <summary>Optional note, at most 1000 characters.</summary>
    public string? Note { get; set; }
}
