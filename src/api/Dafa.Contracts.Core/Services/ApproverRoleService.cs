using System.Text.RegularExpressions;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// Settings > Approver roles (December 2026). The roles approval rules can name, who holds each
/// (by hand or from a mapped Entra group, synced daily), the fallback role when nobody does, and
/// where a role has no holder. The API host restricts this to role Admin.
/// </summary>
public class ApproverRoleService
{
    private static readonly Regex GroupIdPattern = new("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.Compiled);

    private readonly IAppDbContext _db;
    private readonly AuditService _audit;

    public ApproverRoleService(IAppDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    /// <summary>Adds the built-in roles a database does not have yet (the initializer does the same at start-up).</summary>
    private async Task EnsureBuiltInsAsync(CancellationToken cancellationToken)
    {
        var existing = await _db.ApproverRoles.Select(r => r.Id).ToListAsync(cancellationToken);
        var names = await _db.ApproverRoles.Select(r => r.Name).ToListAsync(cancellationToken);
        var added = false;
        foreach (var role in BuiltInApproverRoles.Defaults().Where(r => !existing.Contains(r.Id)))
        {
            if (names.Contains(role.Name, StringComparer.OrdinalIgnoreCase)) role.Name += " (built-in)";
            _db.ApproverRoles.Add(role);
            added = true;
        }
        if (added) await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<ApproverRoleDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await EnsureBuiltInsAsync(cancellationToken);
        var directory = await ApproverDirectory.LoadAsync(_db, cancellationToken);
        var groups = await _db.ApproverRoleGroups.AsNoTracking().ToListAsync(cancellationToken);
        var holderRows = await _db.ApproverRoleHolders.AsNoTracking().ToListAsync(cancellationToken);
        var departments = await _db.Departments.AsNoTracking().Where(d => d.IsActive).OrderBy(d => d.SortOrder).ThenBy(d => d.Name).ToListAsync(cancellationToken);
        var entities = await _db.LegalEntities.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.SortOrder).ThenBy(e => e.Name).ToListAsync(cancellationToken);
        var allDepartments = await _db.Departments.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        var allEntities = await _db.LegalEntities.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.Name, cancellationToken);
        var ruleUse = RuleUsage(await _db.ApprovalRules.AsNoTracking().ToListAsync(cancellationToken));

        string? ScopeName(ApproverRole role, Guid? scopeId) => scopeId is null ? null
            : role.Scope == ApproverRoleScope.Department ? (allDepartments.TryGetValue(scopeId.Value, out var d) ? d : "Unknown department")
            : role.Scope == ApproverRoleScope.Entity ? (allEntities.TryGetValue(scopeId.Value, out var e) ? e : "Unknown entity")
            : null;

        var result = new List<ApproverRoleDto>();
        foreach (var role in directory.Roles.OrderBy(r => r.SortOrder).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            var dto = new ApproverRoleDto
            {
                Id = role.Id,
                Name = role.Name,
                Scope = role.Scope.ToString(),
                BuiltIn = role.BuiltIn?.ToString(),
                FallbackRoleId = role.FallbackRoleId,
                FallbackRoleName = directory.Role(role.FallbackRoleId)?.Name,
                IsActive = role.IsActive,
                Order = role.SortOrder,
                RuleCount = ruleUse.TryGetValue(role.Id, out var uses) ? uses : 0,
                Groups = groups.Where(g => g.RoleId == role.Id)
                    .Select(g => new ApproverRoleGroupDto { Id = g.Id, ScopeId = g.ScopeId, ScopeName = ScopeName(role, g.ScopeId), GroupId = g.GroupId })
                    .OrderBy(g => g.ScopeName, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            };
            var scopes = role.Scope switch
            {
                ApproverRoleScope.Department => departments.Select(d => (Guid?)d.Id).ToList(),
                ApproverRoleScope.Entity => entities.Select(e => (Guid?)e.Id).ToList(),
                _ => new List<Guid?> { null }
            };
            // Holders in inactive scopes still show (they may come back), but gaps only for active ones.
            foreach (var extra in holderRows.Where(h => h.RoleId == role.Id && h.ScopeId is not null && !scopes.Contains(h.ScopeId)).Select(h => h.ScopeId).Distinct())
            {
                scopes.Add(extra);
            }
            foreach (var scopeId in scopes)
            {
                foreach (var (user, source) in directory.HoldersOf(role, scopeId))
                {
                    dto.Holders.Add(new ApproverRoleHolderDto
                    {
                        Id = source is ApproverRoleSources.Manual or ApproverRoleSources.Entra
                            ? holderRows.FirstOrDefault(h => h.RoleId == role.Id && h.ScopeId == scopeId && h.UserId == user.Id)?.Id
                            : null,
                        ScopeId = scopeId,
                        ScopeName = ScopeName(role, scopeId),
                        UserId = user.Id,
                        UserName = user.Name,
                        Source = source,
                        CanApprove = user.IsActive && ApproverDirectory.CanApprove(user)
                    });
                }
                var activeScope = scopeId is null || departments.Any(d => d.Id == scopeId) || entities.Any(e => e.Id == scopeId);
                if (activeScope && directory.EligibleHolders(role, scopeId).Count == 0)
                {
                    var probe = role.Scope switch
                    {
                        ApproverRoleScope.Department => directory.ResolveFor(new ApproverDefinition { Kind = ApproverKind.Role, RoleId = role.Id }, null, scopeId, Array.Empty<Guid>()),
                        ApproverRoleScope.Entity => directory.ResolveFor(new ApproverDefinition { Kind = ApproverKind.Role, RoleId = role.Id }, scopeId, null, Array.Empty<Guid>()),
                        _ => directory.ResolveFor(new ApproverDefinition { Kind = ApproverKind.Role, RoleId = role.Id }, null, null, Array.Empty<Guid>())
                    };
                    dto.Gaps.Add(new ApproverRoleGapDto
                    {
                        ScopeId = scopeId,
                        ScopeName = ScopeName(role, scopeId),
                        EscalatesTo = probe.User is null ? null : EscalationTarget(probe.Label) + " (" + probe.User.Name + ")"
                    });
                }
            }
            result.Add(dto);
        }
        return result;
    }

    /// <summary>"Department head (not assigned, escalated to Group CFO)" gives "Group CFO".</summary>
    private static string EscalationTarget(string label)
    {
        const string marker = "escalated to ";
        var at = label.LastIndexOf(marker, StringComparison.Ordinal);
        return at < 0 ? label : label.Substring(at + marker.Length).TrimEnd(')');
    }

    /// <summary>How many rules name each role (built-in kinds count for their built-in role).</summary>
    private static Dictionary<Guid, int> RuleUsage(IEnumerable<ApprovalRule> rules)
    {
        var usage = new Dictionary<Guid, int>();
        foreach (var rule in rules)
        {
            var ids = ApprovalRuleMatcher.Stages(rule)
                .SelectMany(s => s.Approvers)
                .Select(a => a.Kind == ApproverKind.User ? null : a.RoleId ?? BuiltInApproverRoles.IdOf(a.Kind))
                .Where(id => id is not null)
                .Select(id => id!.Value)
                .Distinct();
            foreach (var id in ids)
            {
                usage[id] = usage.TryGetValue(id, out var n) ? n + 1 : 1;
            }
        }
        return usage;
    }

    private async Task<ApproverRole> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await EnsureBuiltInsAsync(cancellationToken);
        return await _db.ApproverRoles.FirstOrDefaultAsync(r => r.Id == id, cancellationToken)
            ?? throw new NotFoundException("Approver role not found.");
    }

    private async Task ValidateAsync(ApproverRole role, ApproverRoleInput input, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = (input.Name ?? "").Trim();
        if (name.Length == 0) ContractValidator.Add(errors, "name", "Name is required.");
        else if (name.Length > 100) ContractValidator.Add(errors, "name", "Use at most 100 characters.");
        else if (await _db.ApproverRoles.AnyAsync(r => r.Id != role.Id && r.Name.ToLower() == name.ToLower(), cancellationToken))
            ContractValidator.Add(errors, "name", "Another approver role has this name.");

        var scope = role.Scope;
        if (role.BuiltIn is null)
        {
            if (!Enum.TryParse<ApproverRoleScope>(input.Scope ?? "", true, out scope) || !Enum.IsDefined(scope))
            {
                ContractValidator.Add(errors, "scope", "Choose Group, Entity or Department.");
            }
            else if (!isNew && scope != role.Scope
                && await _db.ApproverRoleHolders.AnyAsync(h => h.RoleId == role.Id, cancellationToken))
            {
                ContractValidator.Add(errors, "scope", "Remove the holders before changing where the role is held.");
            }
        }
        else if (input.IsActive == false)
        {
            ContractValidator.Add(errors, "isActive", "Built-in roles cannot be deactivated.");
        }

        if (input.FallbackRoleId is not null)
        {
            var all = await _db.ApproverRoles.AsNoTracking().ToDictionaryAsync(r => r.Id, cancellationToken);
            if (input.FallbackRoleId == role.Id)
            {
                ContractValidator.Add(errors, "fallbackRoleId", "A role cannot fall back to itself.");
            }
            else if (!all.ContainsKey(input.FallbackRoleId.Value))
            {
                ContractValidator.Add(errors, "fallbackRoleId", "The fallback role does not exist.");
            }
            else
            {
                // No loops: follow the chain from the fallback and make sure it never comes back.
                var seen = new HashSet<Guid> { role.Id };
                Guid? next = input.FallbackRoleId;
                while (next is not null && all.TryGetValue(next.Value, out var step))
                {
                    if (!seen.Add(step.Id))
                    {
                        ContractValidator.Add(errors, "fallbackRoleId", "This fallback would make a loop (" + step.Name + " already falls back to this role).");
                        break;
                    }
                    next = step.FallbackRoleId;
                }
            }
        }
        if (errors.Count > 0) throw new InputValidationException(errors);

        role.Name = name;
        role.Scope = scope;
        role.FallbackRoleId = input.FallbackRoleId;
        role.IsActive = role.BuiltIn is not null || (input.IsActive ?? true);
    }

    public async Task<ApproverRoleDto> CreateAsync(ApproverRoleInput input, CancellationToken cancellationToken = default)
    {
        await EnsureBuiltInsAsync(cancellationToken);
        var maxOrder = await _db.ApproverRoles.Select(r => (int?)r.SortOrder).MaxAsync(cancellationToken) ?? 0;
        var role = new ApproverRole { Id = Guid.NewGuid(), SortOrder = maxOrder + 1 };
        await ValidateAsync(role, input, true, cancellationToken);
        _db.ApproverRoles.Add(role);
        _audit.Record("admin.approverRole.created", "Created approver role " + role.Name);
        await _db.SaveChangesAsync(cancellationToken);
        return await OneAsync(role.Id, cancellationToken);
    }

    public async Task<ApproverRoleDto> UpdateAsync(Guid id, ApproverRoleInput input, CancellationToken cancellationToken = default)
    {
        var role = await FindAsync(id, cancellationToken);
        await ValidateAsync(role, input, false, cancellationToken);
        _audit.Record("admin.approverRole.updated", "Updated approver role " + role.Name
            + (role.FallbackRoleId is null ? " (no fallback)" : ""));
        await _db.SaveChangesAsync(cancellationToken);
        return await OneAsync(role.Id, cancellationToken);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var role = await FindAsync(id, cancellationToken);
        if (role.BuiltIn is not null)
        {
            throw new ConflictException("Built-in approver roles cannot be deleted. Rename it or leave it unused.");
        }
        var rules = await _db.ApprovalRules.AsNoTracking().ToListAsync(cancellationToken);
        var usedBy = rules.Where(r => ApprovalRuleMatcher.Stages(r).SelectMany(s => s.Approvers).Any(a => a.RoleId == id)).Select(r => r.Name).ToList();
        if (usedBy.Count > 0)
        {
            throw new ConflictException("The role is used by the approval rule" + (usedBy.Count == 1 ? " " : "s ") + string.Join(", ", usedBy) + ". Change the rule first.");
        }
        var dependants = await _db.ApproverRoles.Where(r => r.FallbackRoleId == id).Select(r => r.Name).ToListAsync(cancellationToken);
        if (dependants.Count > 0)
        {
            throw new ConflictException("This role is the fallback of " + string.Join(", ", dependants) + ". Choose another fallback there first.");
        }
        _db.ApproverRoleHolders.RemoveRange(await _db.ApproverRoleHolders.Where(h => h.RoleId == id).ToListAsync(cancellationToken));
        _db.ApproverRoleGroups.RemoveRange(await _db.ApproverRoleGroups.Where(g => g.RoleId == id).ToListAsync(cancellationToken));
        _db.ApproverRoles.Remove(role);
        _audit.Record("admin.approverRole.deleted", "Deleted approver role " + role.Name);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<string?> CheckScopeAsync(ApproverRole role, Guid? scopeId, CancellationToken cancellationToken)
    {
        switch (role.Scope)
        {
            case ApproverRoleScope.Group:
                if (scopeId is not null) return "This role is held group-wide; leave the department or entity empty.";
                return null;
            case ApproverRoleScope.Department:
                if (scopeId is null || !await _db.Departments.AnyAsync(d => d.Id == scopeId, cancellationToken)) return "Choose the department.";
                return null;
            default:
                if (scopeId is null || !await _db.LegalEntities.AnyAsync(e => e.Id == scopeId, cancellationToken)) return "Choose the legal entity.";
                return null;
        }
    }

    public async Task<ApproverRoleDto> AddHolderAsync(Guid roleId, ApproverRoleHolderInput input, CancellationToken cancellationToken = default)
    {
        var role = await FindAsync(roleId, cancellationToken);
        var errors = new Dictionary<string, string[]>();
        var scopeError = await CheckScopeAsync(role, input.ScopeId, cancellationToken);
        if (scopeError is not null) ContractValidator.Add(errors, "scopeId", scopeError);
        var user = input.UserId is null ? null : await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == input.UserId, cancellationToken);
        if (user is null) ContractValidator.Add(errors, "userId", "Choose a person.");
        else if (!user.IsActive) ContractValidator.Add(errors, "userId", user.Name + " is inactive.");
        else if (!ApproverDirectory.CanApprove(user)) ContractValidator.Add(errors, "userId", user.Name + " needs the Approver role (Settings > Users) to approve.");
        if (errors.Count > 0) throw new InputValidationException(errors);

        var existing = await _db.ApproverRoleHolders.FirstOrDefaultAsync(h => h.RoleId == roleId && h.ScopeId == input.ScopeId && h.UserId == user!.Id, cancellationToken);
        if (existing is not null && existing.Source == ApproverRoleSources.Manual)
        {
            throw new ConflictException(user!.Name + " already holds this role here.", ProblemTypes.Duplicate);
        }
        if (existing is not null)
        {
            // Also kept by hand from now on: the sync no longer removes it.
            existing.Source = ApproverRoleSources.Manual;
        }
        else
        {
            _db.ApproverRoleHolders.Add(new ApproverRoleHolder { Id = Guid.NewGuid(), RoleId = roleId, ScopeId = input.ScopeId, UserId = user!.Id, Source = ApproverRoleSources.Manual });
        }
        var where = await ScopeTextAsync(role, input.ScopeId, cancellationToken);
        _audit.Record("admin.approverRole.holderAdded", user!.Name + " now holds the approver role " + role.Name + where);
        await _db.SaveChangesAsync(cancellationToken);
        return await OneAsync(roleId, cancellationToken);
    }

    public async Task<ApproverRoleDto> RemoveHolderAsync(Guid roleId, Guid holderId, CancellationToken cancellationToken = default)
    {
        var role = await FindAsync(roleId, cancellationToken);
        var holder = await _db.ApproverRoleHolders.FirstOrDefaultAsync(h => h.Id == holderId && h.RoleId == roleId, cancellationToken)
            ?? throw new NotFoundException("Holder not found.");
        if (holder.Source == ApproverRoleSources.Entra)
        {
            throw new ConflictException("This person holds the role through a mapped Entra group. Remove them from the group in Entra, or remove the group mapping.");
        }
        var name = (await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == holder.UserId, cancellationToken))?.Name ?? "Unknown user";
        var where = await ScopeTextAsync(role, holder.ScopeId, cancellationToken);
        _db.ApproverRoleHolders.Remove(holder);
        _audit.Record("admin.approverRole.holderRemoved", name + " no longer holds the approver role " + role.Name + where);
        await _db.SaveChangesAsync(cancellationToken);
        return await OneAsync(roleId, cancellationToken);
    }

    public async Task<ApproverRoleDto> AddGroupAsync(Guid roleId, ApproverRoleGroupInput input, CancellationToken cancellationToken = default)
    {
        var role = await FindAsync(roleId, cancellationToken);
        var errors = new Dictionary<string, string[]>();
        var scopeError = await CheckScopeAsync(role, input.ScopeId, cancellationToken);
        if (scopeError is not null) ContractValidator.Add(errors, "scopeId", scopeError);
        var groupId = (input.GroupId ?? "").Trim();
        if (!GroupIdPattern.IsMatch(groupId)) ContractValidator.Add(errors, "groupId", "The Entra group object id (a GUID).");
        if (errors.Count > 0) throw new InputValidationException(errors);
        groupId = groupId.ToLowerInvariant();
        if (await _db.ApproverRoleGroups.AnyAsync(g => g.RoleId == roleId && g.ScopeId == input.ScopeId && g.GroupId == groupId, cancellationToken))
        {
            throw new ConflictException("This group is already mapped here.", ProblemTypes.Duplicate);
        }
        _db.ApproverRoleGroups.Add(new ApproverRoleGroup { Id = Guid.NewGuid(), RoleId = roleId, ScopeId = input.ScopeId, GroupId = groupId });
        var where = await ScopeTextAsync(role, input.ScopeId, cancellationToken);
        _audit.Record("admin.approverRole.groupAdded", "Entra group " + groupId + " mapped to the approver role " + role.Name + where + "; members are synced daily");
        await _db.SaveChangesAsync(cancellationToken);
        return await OneAsync(roleId, cancellationToken);
    }

    public async Task<ApproverRoleDto> RemoveGroupAsync(Guid roleId, Guid mappingId, CancellationToken cancellationToken = default)
    {
        var role = await FindAsync(roleId, cancellationToken);
        var mapping = await _db.ApproverRoleGroups.FirstOrDefaultAsync(g => g.Id == mappingId && g.RoleId == roleId, cancellationToken)
            ?? throw new NotFoundException("Group mapping not found.");
        _db.ApproverRoleGroups.Remove(mapping);
        // With no group left for this role and scope, the synced holders go too.
        var scopeId = mapping.ScopeId;
        var others = await _db.ApproverRoleGroups.AnyAsync(g => g.RoleId == roleId && g.ScopeId == scopeId && g.Id != mappingId, cancellationToken);
        if (!others)
        {
            _db.ApproverRoleHolders.RemoveRange(await _db.ApproverRoleHolders
                .Where(h => h.RoleId == roleId && h.ScopeId == scopeId && h.Source == ApproverRoleSources.Entra)
                .ToListAsync(cancellationToken));
        }
        var where = await ScopeTextAsync(role, scopeId, cancellationToken);
        _audit.Record("admin.approverRole.groupRemoved", "Entra group " + mapping.GroupId + " no longer maps to the approver role " + role.Name + where);
        await _db.SaveChangesAsync(cancellationToken);
        return await OneAsync(roleId, cancellationToken);
    }

    private async Task<string> ScopeTextAsync(ApproverRole role, Guid? scopeId, CancellationToken cancellationToken)
    {
        if (scopeId is null) return "";
        var name = role.Scope == ApproverRoleScope.Department
            ? await _db.Departments.AsNoTracking().Where(d => d.Id == scopeId).Select(d => d.Name).FirstOrDefaultAsync(cancellationToken)
            : await _db.LegalEntities.AsNoTracking().Where(e => e.Id == scopeId).Select(e => e.Name).FirstOrDefaultAsync(cancellationToken);
        return " for " + (name ?? "an unknown " + (role.Scope == ApproverRoleScope.Department ? "department" : "entity"));
    }

    private async Task<ApproverRoleDto> OneAsync(Guid id, CancellationToken cancellationToken) =>
        (await GetAllAsync(cancellationToken)).First(r => r.Id == id);
}
