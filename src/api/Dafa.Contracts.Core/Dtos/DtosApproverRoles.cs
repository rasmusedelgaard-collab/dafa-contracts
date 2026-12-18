namespace Dafa.Contracts.Core.Dtos;

/// <summary>December 2026: an approver role in Settings > Approver roles, with who holds it and where nobody does.</summary>
public class ApproverRoleDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Group, Entity or Department.</summary>
    public string Scope { get; set; } = "Group";
    /// <summary>DepartmentHead, EntityManager, GroupCFO, GroupCEO or Legal for a built-in role; null for one an administrator added.</summary>
    public string? BuiltIn { get; set; }
    public Guid? FallbackRoleId { get; set; }
    public string? FallbackRoleName { get; set; }
    public bool IsActive { get; set; }
    public int Order { get; set; }
    /// <summary>Number of approval rules that name this role.</summary>
    public int RuleCount { get; set; }
    public List<ApproverRoleHolderDto> Holders { get; set; } = new();
    public List<ApproverRoleGroupDto> Groups { get; set; } = new();
    /// <summary>Where nobody who can approve holds the role: group-wide (scopeId null) or per active entity or department.</summary>
    public List<ApproverRoleGapDto> Gaps { get; set; } = new();
}

public class ApproverRoleHolderDto
{
    /// <summary>The holder row; null for a holder that comes from an older source (department head flag, entity management, group function).</summary>
    public Guid? Id { get; set; }
    public Guid? ScopeId { get; set; }
    public string? ScopeName { get; set; }
    public Guid UserId { get; set; }
    public string UserName { get; set; } = "";
    /// <summary>Manual, Entra, DepartmentHeadFlag, EntityManagement or GroupFunction. Only Manual rows can be removed here.</summary>
    public string Source { get; set; } = "Manual";
    /// <summary>False when the person is inactive or has neither the Approver nor the Admin role: they are skipped.</summary>
    public bool CanApprove { get; set; }
}

public class ApproverRoleGroupDto
{
    public Guid Id { get; set; }
    public Guid? ScopeId { get; set; }
    public string? ScopeName { get; set; }
    public string GroupId { get; set; } = "";
}

public class ApproverRoleGapDto
{
    public Guid? ScopeId { get; set; }
    public string? ScopeName { get; set; }
    /// <summary>"Group CFO (Name)" when the step escalates; null when nobody is found and submission stops.</summary>
    public string? EscalatesTo { get; set; }
}

public class ApproverRoleInput
{
    public string? Name { get; set; }
    /// <summary>Group, Entity or Department. Fixed for built-in roles.</summary>
    public string? Scope { get; set; }
    public Guid? FallbackRoleId { get; set; }
    public bool? IsActive { get; set; }
}

public class ApproverRoleHolderInput
{
    public Guid? UserId { get; set; }
    /// <summary>The legal entity or department; empty for a group-wide role.</summary>
    public Guid? ScopeId { get; set; }
}

public class ApproverRoleGroupInput
{
    /// <summary>Entra group object id (a GUID).</summary>
    public string? GroupId { get; set; }
    public Guid? ScopeId { get; set; }
}
