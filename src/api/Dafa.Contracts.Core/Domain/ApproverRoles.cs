namespace Dafa.Contracts.Core.Domain;

/// <summary>
/// December 2026: an approver role that approval rules can name, e.g. "Department head" or
/// "Group CFO". Administrators maintain the list in Settings > Approver roles. Who holds a role is
/// set by hand (<see cref="ApproverRoleHolder"/>) or synced daily from Entra groups
/// (<see cref="ApproverRoleGroup"/>). A role that resolves to nobody escalates to its fallback role.
/// </summary>
public class ApproverRole
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public ApproverRoleScope Scope { get; set; } = ApproverRoleScope.Group;
    /// <summary>The fixed role this row stands for (DepartmentHead, EntityManager, GroupCFO, GroupCEO, Legal). Null for a role an administrator added.</summary>
    public ApproverKind? BuiltIn { get; set; }
    /// <summary>Who approves when nobody holds this role for the document's scope. Null = nobody (submission is stopped).</summary>
    public Guid? FallbackRoleId { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}

/// <summary>One person holding an approver role, group-wide (ScopeId null) or for one legal entity or department.</summary>
public class ApproverRoleHolder
{
    public Guid Id { get; set; }
    public Guid RoleId { get; set; }
    /// <summary>The legal entity or department id; null for a group-wide role.</summary>
    public Guid? ScopeId { get; set; }
    public Guid UserId { get; set; }
    /// <summary>Manual (set in Settings) or Entra (written by the directory sync from a mapped group).</summary>
    public string Source { get; set; } = ApproverRoleSources.Manual;
}

/// <summary>An Entra group whose members hold an approver role (group-wide or for one entity or department). Synced daily.</summary>
public class ApproverRoleGroup
{
    public Guid Id { get; set; }
    public Guid RoleId { get; set; }
    public Guid? ScopeId { get; set; }
    /// <summary>Entra group object id.</summary>
    public string GroupId { get; set; } = "";
}

public static class ApproverRoleSources
{
    public const string Manual = "Manual";
    public const string Entra = "Entra";
}

/// <summary>The five roles every installation has. Their ids are fixed so rules, tests and seeds can refer to them.</summary>
public static class BuiltInApproverRoles
{
    public static readonly Guid DepartmentHead = new("a5970e00-0000-4000-8000-000000000001");
    public static readonly Guid EntityManager = new("a5970e00-0000-4000-8000-000000000002");
    public static readonly Guid GroupCFO = new("a5970e00-0000-4000-8000-000000000003");
    public static readonly Guid GroupCEO = new("a5970e00-0000-4000-8000-000000000004");
    public static readonly Guid Legal = new("a5970e00-0000-4000-8000-000000000005");

    /// <summary>The default rows. Department head, Entity manager and Legal escalate to the Group CFO; the Group CFO to the Group CEO.</summary>
    public static IReadOnlyList<ApproverRole> Defaults() => new List<ApproverRole>
    {
        new() { Id = DepartmentHead, Name = "Department head", Scope = ApproverRoleScope.Department, BuiltIn = ApproverKind.DepartmentHead, FallbackRoleId = GroupCFO, SortOrder = 1 },
        new() { Id = EntityManager, Name = "Entity manager", Scope = ApproverRoleScope.Entity, BuiltIn = ApproverKind.EntityManager, FallbackRoleId = GroupCFO, SortOrder = 2 },
        new() { Id = GroupCFO, Name = "Group CFO", Scope = ApproverRoleScope.Group, BuiltIn = ApproverKind.GroupCFO, FallbackRoleId = GroupCEO, SortOrder = 3 },
        new() { Id = GroupCEO, Name = "Group CEO", Scope = ApproverRoleScope.Group, BuiltIn = ApproverKind.GroupCEO, FallbackRoleId = null, SortOrder = 4 },
        new() { Id = Legal, Name = "Legal", Scope = ApproverRoleScope.Group, BuiltIn = ApproverKind.Legal, FallbackRoleId = GroupCFO, SortOrder = 5 }
    };

    public static Guid? IdOf(ApproverKind kind) => kind switch
    {
        ApproverKind.DepartmentHead => DepartmentHead,
        ApproverKind.EntityManager => EntityManager,
        ApproverKind.GroupCFO => GroupCFO,
        ApproverKind.GroupCEO => GroupCEO,
        ApproverKind.Legal => Legal,
        _ => null
    };
}
