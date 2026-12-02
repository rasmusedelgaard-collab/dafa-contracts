using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>Release 5: when a contract is a draft that may still be deleted (CONTRACT_V5 section 4).</summary>
public static class DraftRules
{
    /// <summary>409: the contract is not a draft any more, or it has been approved or signed.</summary>
    public const string NotDraft = "urn:dafa:problem:not-draft";

    public const string NotDraftMessage = "Only drafts can be deleted.";

    /// <summary>
    /// Null when the contract may be deleted as a draft; otherwise the sentence for the user.
    /// A draft counts as "never approved or signed" when it has no signed date, no approved
    /// approval and no e-signature request that was sent and not cancelled, declined or expired.
    /// A draft that came back from a rejected approval may be deleted.
    /// </summary>
    public static async Task<string?> DeleteBlockerAsync(IAppDbContext db, Contract contract, CancellationToken cancellationToken = default)
    {
        if (contract.Status != ContractStatus.Draft || contract.SignedDate is not null)
        {
            return NotDraftMessage;
        }
        var id = contract.Id;
        if (await db.ApprovalInstances.AsNoTracking().AnyAsync(i => i.ContractId == id && i.Status != ApprovalStatus.Rejected, cancellationToken))
        {
            return NotDraftMessage;
        }
        if (await db.SignatureRequests.AsNoTracking().AnyAsync(
            r => r.ContractId == id
                && (r.Status == SignatureRequestStatus.Sent || r.Status == SignatureRequestStatus.PartiallySigned || r.Status == SignatureRequestStatus.Completed),
            cancellationToken))
        {
            return NotDraftMessage;
        }
        return null;
    }
}
