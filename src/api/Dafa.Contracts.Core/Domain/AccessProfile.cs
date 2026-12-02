namespace Dafa.Contracts.Core.Domain;

/// <summary>Everything the access model needs to know about the signed-in user.</summary>
public sealed class AccessProfile
{
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Initials { get; set; } = "";
    public AppRole Roles { get; set; } = AppRole.Reader;
    public bool IsGroupManagement { get; set; }
    public HashSet<Guid> DepartmentIds { get; set; } = new();
    public HashSet<Guid> ManagedEntityIds { get; set; } = new();
    /// <summary>Release 4: the user's home legal entity (display only; not part of the access model).</summary>
    public Guid? HomeEntityId { get; set; }
    /// <summary>Release 4: may send contracts for e-signature. Administrators do not get this implicitly.</summary>
    public bool CanSendForSignature { get; set; }
    /// <summary>Release 4: legal entities the signing permission is limited to; empty = every entity.</summary>
    public HashSet<Guid> SignatureEntityIds { get; set; } = new();
    /// <summary>Release 5: departments the user is head of (UserDepartment.IsHead): they may set cover for the members.</summary>
    public HashSet<Guid> HeadOfDepartmentIds { get; set; } = new();

    public bool IsAdmin => (Roles & AppRole.Admin) == AppRole.Admin;
    public bool HasRole(AppRole role) => (Roles & role) == role;
}

/// <summary>
/// The access model from the build brief, section 3, as pure functions. The database query
/// filter in ContractAccessService must stay equivalent to <see cref="CanRead"/>.
/// </summary>
public static class ContractAccessRules
{
    public static bool SeesAll(AccessProfile profile) => profile.IsAdmin || profile.IsGroupManagement;

    public static bool IsOnContract(AccessProfile profile, Contract contract) =>
        contract.OwnerId == profile.UserId
        || contract.DelegateId == profile.UserId
        || contract.ResponsibleId == profile.UserId;

    /// <summary>
    /// Release 5, rule 6: the creator of a draft sees (and may edit) it while it is a Draft, even
    /// without another rule. The rule ends when the contract leaves Draft.
    /// </summary>
    public static bool IsDraftCreator(AccessProfile profile, Contract contract) =>
        contract.Status == ContractStatus.Draft && contract.CreatedById == profile.UserId && contract.CreatedById != Guid.Empty;

    public static bool CanRead(AccessProfile profile, Contract contract, bool isCurrentApprover = false)
    {
        if (IsDraftCreator(profile, contract)) return true;                        // 6. creator of a draft
        return CanReadLasting(profile, contract, isCurrentApprover);
    }

    /// <summary>
    /// The rules that keep applying after a draft is submitted (1 to 5 and the open approval step).
    /// Used when a contract is created: the creator must still see it once it is no longer a draft.
    /// </summary>
    public static bool CanReadLasting(AccessProfile profile, Contract contract, bool isCurrentApprover = false)
    {
        if (profile.IsAdmin) return true;                                          // 5. admin
        if (profile.IsGroupManagement) return true;                                // 3. group management
        if (profile.DepartmentIds.Contains(contract.DepartmentId)) return true;    // 1. department member
        if (profile.ManagedEntityIds.Contains(contract.EntityId)) return true;     // 2. entity management
        if (IsOnContract(profile, contract)) return true;                          // 4. owner/delegate/responsible
        return isCurrentApprover;                                                  // open approval step
    }

    public static bool CanCreate(AccessProfile profile) =>
        profile.IsAdmin || profile.HasRole(AppRole.ContractOwner);

    /// <summary>Admin, or role ContractOwner AND owner/delegate/responsible. Seeing a contract does not grant edit.</summary>
    public static bool CanEdit(AccessProfile profile, Contract contract)
    {
        if (profile.IsAdmin) return true;
        return profile.HasRole(AppRole.ContractOwner) && (IsOnContract(profile, contract) || IsDraftCreator(profile, contract));
    }

    /// <summary>
    /// Release 5: a draft may be deleted by its creator, its owner and an administrator. Whether the
    /// contract is still a deletable draft (status, never approved or signed) is checked by the service.
    /// </summary>
    public static bool CanDeleteDraft(AccessProfile profile, Contract contract) =>
        profile.IsAdmin || contract.OwnerId == profile.UserId
        || (contract.CreatedById == profile.UserId && contract.CreatedById != Guid.Empty);

    /// <summary>
    /// People on the contract or an admin, on an active contract. An open-ended contract
    /// (no end date) only accepts the decision GiveNotice.
    /// </summary>
    public static bool CanDecideRenewal(AccessProfile profile, Contract contract)
    {
        if (contract.Status != ContractStatus.Active)
        {
            return false;
        }
        return profile.IsAdmin || IsOnContract(profile, contract);
    }

    /// <summary>
    /// Release 3: analytics and the overview are for every signed-in user; the figures cover only
    /// the contracts the user can see. Kept for callers that still ask.
    /// </summary>
    public static bool CanSeeOverview(AccessProfile profile) => true;

    /// <summary>
    /// Every rule of the access model that gives this user read access to the contract
    /// (empty = no access). Rule names: Admin, GroupManagement, Department, EntityManagement, Owner,
    /// Delegate, Responsible, CurrentApprover, DraftCreator.
    /// </summary>
    public static List<string> GrantingRules(AccessProfile profile, Contract contract, bool isCurrentApprover)
    {
        var rules = new List<string>();
        if (profile.IsAdmin) rules.Add("Admin");
        if (profile.IsGroupManagement) rules.Add("GroupManagement");
        if (profile.DepartmentIds.Contains(contract.DepartmentId)) rules.Add("Department");
        if (profile.ManagedEntityIds.Contains(contract.EntityId)) rules.Add("EntityManagement");
        if (contract.OwnerId == profile.UserId) rules.Add("Owner");
        if (contract.DelegateId == profile.UserId) rules.Add("Delegate");
        if (contract.ResponsibleId == profile.UserId) rules.Add("Responsible");
        if (isCurrentApprover) rules.Add("CurrentApprover");
        if (IsDraftCreator(profile, contract)) rules.Add("DraftCreator");
        return rules;
    }
}
