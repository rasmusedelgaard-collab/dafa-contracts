using System.Globalization;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>Who may set whose holiday cover (CONTRACT_V5 section 2), as pure functions.</summary>
public static class CoverRules
{
    /// <summary>409: the person already has cover in that period.</summary>
    public const string Overlap = "urn:dafa:problem:cover-overlap";

    public const string NotPermittedMessage = "You can only set cover for yourself or for people in your own department.";

    public const int MaxDays = 366;
    public const int MaxNoteLength = 200;

    /// <summary>
    /// 1. yourself; 2. a department head for every member of that department; 3. an entity manager
    /// for every user whose home legal entity they manage; 4. an administrator for everyone.
    /// Group management alone gives no right.
    /// </summary>
    public static bool CanManage(AccessProfile caller, Guid userId, IEnumerable<Guid> userDepartmentIds, Guid? userHomeEntityId)
    {
        if (caller.UserId == userId) return true;
        if (caller.IsAdmin) return true;
        if (userDepartmentIds.Any(d => caller.HeadOfDepartmentIds.Contains(d))) return true;
        return userHomeEntityId is not null && caller.ManagedEntityIds.Contains(userHomeEntityId.Value);
    }

    /// <summary>Whether the caller holds a function (head, entity manager, administrator) that covers other people.</summary>
    public static bool ManagesOthers(AccessProfile caller) =>
        caller.IsAdmin || caller.HeadOfDepartmentIds.Count > 0 || caller.ManagedEntityIds.Count > 0;

    public static string StateOf(HolidayCover cover, DateOnly today)
    {
        if (cover.ToDate < today) return "Past";
        return cover.FromDate <= today ? "Current" : "Upcoming";
    }
}

/// <summary>
/// Release 5: self-service holiday cover. A user sets cover for themselves; a department head for
/// the members of their department; an entity manager for people whose home legal entity they
/// manage; an administrator for everyone. Every change is audited (cover.created, cover.updated,
/// cover.deleted; the field changes are attached when the unit of work is saved).
/// Rerouting itself is ApprovalService's: it follows the cover that is active today, at most one
/// hop, never to the contract's owner or submitter, and only to a deputy who may approve.
/// </summary>
public class CoverService
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly AuditService _audit;

    public CoverService(IAppDbContext db, ICurrentUser currentUser, IClock clock, AuditService audit)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _audit = audit;
    }

    /// <summary>Users, memberships and names, loaded once per request (the tables are small).</summary>
    private sealed class CoverDirectory
    {
        public Dictionary<Guid, AppUser> Users { get; set; } = new();
        public ILookup<Guid, Guid> DepartmentsOf { get; set; } = Array.Empty<UserDepartment>().ToLookup(d => d.UserId, d => d.DepartmentId);
        public Dictionary<Guid, string> DepartmentNames { get; set; } = new();
        public Dictionary<Guid, string> EntityNames { get; set; } = new();

        public bool CanManage(AccessProfile caller, Guid userId)
        {
            Users.TryGetValue(userId, out var user);
            return CoverRules.CanManage(caller, userId, DepartmentsOf[userId], user?.HomeEntityId);
        }

        public string Name(Guid? userId) => userId is not null && Users.TryGetValue(userId.Value, out var user) ? user.Name : "";
    }

    private async Task<CoverDirectory> LoadDirectoryAsync(CancellationToken cancellationToken)
    {
        var users = await _db.Users.AsNoTracking().ToListAsync(cancellationToken);
        var memberships = await _db.UserDepartments.AsNoTracking().ToListAsync(cancellationToken);
        var departments = await _db.Departments.AsNoTracking().Select(d => new { d.Id, d.Name }).ToListAsync(cancellationToken);
        var entities = await _db.LegalEntities.AsNoTracking().Select(e => new { e.Id, e.Name }).ToListAsync(cancellationToken);
        return new CoverDirectory
        {
            Users = users.ToDictionary(u => u.Id, u => u),
            DepartmentsOf = memberships.ToLookup(m => m.UserId, m => m.DepartmentId),
            DepartmentNames = departments.ToDictionary(d => d.Id, d => d.Name),
            EntityNames = entities.ToDictionary(e => e.Id, e => e.Name)
        };
    }

    private CoverDto ToDto(HolidayCover cover, CoverDirectory directory, AccessProfile caller)
    {
        directory.Users.TryGetValue(cover.DeputyId, out var deputy);
        var deputyActive = deputy is not null && deputy.IsActive;
        var createdBy = directory.Name(cover.CreatedById);
        return new CoverDto
        {
            Id = cover.Id,
            UserId = cover.UserId,
            UserName = directory.Name(cover.UserId),
            DeputyId = cover.DeputyId,
            DeputyName = directory.Name(cover.DeputyId),
            From = cover.FromDate,
            To = cover.ToDate,
            Note = string.IsNullOrWhiteSpace(cover.Note) ? null : cover.Note,
            State = CoverRules.StateOf(cover, _clock.Today),
            DeputyIsActive = deputyActive,
            DeputyCanApprove = deputyActive && ApproverDirectory.CanApprove(deputy!),
            CreatedById = cover.CreatedById,
            CreatedByName = createdBy.Length == 0 ? null : createdBy,
            CreatedAt = cover.CreatedAt,
            CanEdit = directory.CanManage(caller, cover.UserId)
        };
    }

    /// <summary>
    /// GET cover. mine (default): covers where the caller is away or is the deputy. team: covers of
    /// everyone the caller may manage, their own included. all: administrators only.
    /// Past covers only with includePast. Sorted by start date, then the person's name.
    /// </summary>
    public async Task<List<CoverDto>> ListAsync(string? scope, bool includePast, CancellationToken cancellationToken = default)
    {
        var caller = await _currentUser.GetProfileAsync(cancellationToken);
        var normalized = string.IsNullOrWhiteSpace(scope) ? "mine" : scope.Trim().ToLowerInvariant();
        if (normalized != "mine" && normalized != "team" && normalized != "all")
        {
            throw new InputValidationException("scope", "Use mine, team or all.");
        }
        if (normalized == "all" && !caller.IsAdmin)
        {
            throw new NotPermittedException("Only an administrator can see every cover.");
        }
        var directory = await LoadDirectoryAsync(cancellationToken);
        var today = _clock.Today;
        var covers = await _db.HolidayCovers.AsNoTracking().ToListAsync(cancellationToken);
        IEnumerable<HolidayCover> selected = covers;
        if (normalized == "mine")
        {
            selected = covers.Where(c => c.UserId == caller.UserId || c.DeputyId == caller.UserId);
        }
        else if (normalized == "team")
        {
            selected = covers.Where(c => directory.CanManage(caller, c.UserId));
        }
        if (!includePast)
        {
            selected = selected.Where(c => c.ToDate >= today);
        }
        return selected
            .Select(c => ToDto(c, directory, caller))
            .OrderBy(c => c.From)
            .ThenBy(c => c.UserName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>GET cover/team: the active people the caller may set cover for (not the caller), with their current and upcoming covers.</summary>
    public async Task<TeamCoverDto> TeamAsync(CancellationToken cancellationToken = default)
    {
        var caller = await _currentUser.GetProfileAsync(cancellationToken);
        if (!CoverRules.ManagesOthers(caller))
        {
            throw new NotPermittedException(CoverRules.NotPermittedMessage);
        }
        var directory = await LoadDirectoryAsync(cancellationToken);
        var today = _clock.Today;
        var covers = (await _db.HolidayCovers.AsNoTracking().ToListAsync(cancellationToken)).Where(c => c.ToDate >= today).ToList();
        var result = new TeamCoverDto { All = caller.IsAdmin };
        if (!caller.IsAdmin)
        {
            result.Departments = caller.HeadOfDepartmentIds
                .Where(directory.DepartmentNames.ContainsKey)
                .Select(id => new NamedRefDto { Id = id, Name = directory.DepartmentNames[id] })
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            result.Entities = caller.ManagedEntityIds
                .Where(directory.EntityNames.ContainsKey)
                .Select(id => new NamedRefDto { Id = id, Name = directory.EntityNames[id] })
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        foreach (var user in directory.Users.Values.Where(u => u.IsActive && u.Id != caller.UserId).OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!directory.CanManage(caller, user.Id))
            {
                continue;
            }
            var departmentIds = directory.DepartmentsOf[user.Id].Distinct().ToList();
            result.People.Add(new TeamCoverPersonDto
            {
                UserId = user.Id,
                Name = user.Name,
                Initials = user.Initials,
                Email = user.Email,
                Title = string.IsNullOrWhiteSpace(user.JobTitle) ? null : user.JobTitle,
                DepartmentIds = departmentIds,
                DepartmentNames = departmentIds.Where(directory.DepartmentNames.ContainsKey).Select(id => directory.DepartmentNames[id]).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
                EntityName = user.HomeEntityId is not null && directory.EntityNames.TryGetValue(user.HomeEntityId.Value, out var entityName) ? entityName : null,
                IsApprover = ApproverDirectory.CanApprove(user),
                Covers = covers.Where(c => c.UserId == user.Id).OrderBy(c => c.FromDate).Select(c => ToDto(c, directory, caller)).ToList()
            });
        }
        return result;
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Validates the input against the rules of section 2. <paramref name="existing"/> is the cover
    /// being changed (excluded from the overlap test), or null on create.
    /// </summary>
    private async Task ValidateAsync(CoverInput input, HolidayCover? existing, CoverDirectory directory, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (input is null)
        {
            throw new InputValidationException("userId", "Send the cover.");
        }
        AppUser? user = null;
        if (input.UserId is null || !directory.Users.TryGetValue(input.UserId.Value, out user) || !user.IsActive)
        {
            ContractValidator.Add(errors, "userId", "Choose an active user");
        }
        if (existing is not null && input.UserId is not null && input.UserId.Value != existing.UserId)
        {
            ContractValidator.Add(errors, "userId", "The person who is away cannot be changed. Cancel this cover and create a new one.");
        }
        if (input.DeputyId is null || !directory.Users.TryGetValue(input.DeputyId.Value, out var deputy) || !deputy.IsActive)
        {
            ContractValidator.Add(errors, "deputyId", "The deputy must be an active user");
        }
        else if (input.UserId is not null && input.DeputyId.Value == input.UserId.Value)
        {
            ContractValidator.Add(errors, "deputyId", "A person cannot cover for themselves");
        }
        if (input.From is null)
        {
            ContractValidator.Add(errors, "from", "Enter the first day of the absence");
        }
        if (input.To is null)
        {
            ContractValidator.Add(errors, "to", "Enter the last day of the absence");
        }
        if (input.From is not null && input.To is not null)
        {
            var from = input.From.Value;
            var to = input.To.Value;
            if (to < from)
            {
                ContractValidator.Add(errors, "to", "The end date must be on or after the start date");
            }
            else if (to.DayNumber - from.DayNumber + 1 > CoverRules.MaxDays)
            {
                ContractValidator.Add(errors, "to", "A cover can be at most " + CoverRules.MaxDays + " days");
            }
            var endChanged = existing is null || existing.ToDate != to;
            if (endChanged && to < _clock.Today)
            {
                ContractValidator.Add(errors, "to", "The period has already ended");
            }
        }
        if ((input.Note ?? "").Trim().Length > CoverRules.MaxNoteLength)
        {
            ContractValidator.Add(errors, "note", "The note can be at most " + CoverRules.MaxNoteLength + " characters");
        }
        if (errors.Count > 0)
        {
            throw new InputValidationException(errors);
        }

        var userId = input.UserId!.Value;
        var deputyId = input.DeputyId!.Value;
        var first = input.From!.Value;
        var last = input.To!.Value;
        var existingId = existing?.Id;
        var all = await _db.HolidayCovers.AsNoTracking().ToListAsync(cancellationToken);
        var others = all.Where(c => existingId is null || c.Id != existingId.Value).ToList();

        // No second cover for the same person in an overlapping period (inclusive on both ends).
        var overlap = others.Where(c => c.UserId == userId && c.FromDate <= last && first <= c.ToDate).OrderBy(c => c.FromDate).FirstOrDefault();
        if (overlap is not null)
        {
            throw new ConflictException(
                user!.Name + " already has cover from " + Iso(overlap.FromDate) + " to " + Iso(overlap.ToDate) + ".",
                CoverRules.Overlap,
                new Dictionary<string, object?> { ["existingId"] = overlap.Id });
        }

        // No cycle: following the deputies who are away themselves in this period must not lead
        // back to the person (A covered by B while B is covered by A, directly or through others).
        var current = deputyId;
        var visited = new HashSet<Guid> { userId };
        for (var hop = 0; hop < 20; hop++)
        {
            if (!visited.Add(current))
            {
                break;
            }
            var next = others
                .Where(c => c.UserId == current && c.FromDate <= last && first <= c.ToDate)
                .OrderBy(c => c.FromDate)
                .FirstOrDefault();
            if (next is null)
            {
                break;
            }
            if (next.DeputyId == userId)
            {
                throw new InputValidationException("deputyId",
                    directory.Name(current) + " is away in that period with " + directory.Name(userId)
                    + " as deputy (directly or through others). Choose a deputy who does not lead back to " + directory.Name(userId));
            }
            current = next.DeputyId;
        }
    }

    public async Task<CoverDto> CreateAsync(CoverInput input, CancellationToken cancellationToken = default)
    {
        var caller = await _currentUser.GetProfileAsync(cancellationToken);
        var directory = await LoadDirectoryAsync(cancellationToken);
        // The right is checked before the details, so a user learns nothing about people outside their reach.
        if (input?.UserId is not null && directory.Users.ContainsKey(input.UserId.Value) && !directory.CanManage(caller, input.UserId.Value))
        {
            throw new NotPermittedException(CoverRules.NotPermittedMessage);
        }
        await ValidateAsync(input!, null, directory, cancellationToken);
        var now = _clock.UtcNow;
        var cover = new HolidayCover
        {
            Id = Guid.NewGuid(),
            UserId = input!.UserId!.Value,
            DeputyId = input.DeputyId!.Value,
            FromDate = input.From!.Value,
            ToDate = input.To!.Value,
            Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim(),
            CreatedById = caller.UserId,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.HolidayCovers.Add(cover);
        _audit.Record("cover.created", Describe("Cover created", cover, directory));
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(cover, directory, caller);
    }

    public async Task<CoverDto> UpdateAsync(Guid id, CoverInput input, CancellationToken cancellationToken = default)
    {
        var caller = await _currentUser.GetProfileAsync(cancellationToken);
        var directory = await LoadDirectoryAsync(cancellationToken);
        var cover = await _db.HolidayCovers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        // A cover the caller may not manage and is not part of is reported as missing.
        if (cover is null || (!directory.CanManage(caller, cover.UserId) && cover.DeputyId != caller.UserId))
        {
            throw new NotFoundException("Cover not found.");
        }
        if (!directory.CanManage(caller, cover.UserId)
            || (input?.UserId is not null && directory.Users.ContainsKey(input.UserId.Value) && !directory.CanManage(caller, input.UserId.Value)))
        {
            throw new NotPermittedException(CoverRules.NotPermittedMessage);
        }
        await ValidateAsync(input!, cover, directory, cancellationToken);
        cover.DeputyId = input!.DeputyId!.Value;
        cover.FromDate = input.From!.Value;
        cover.ToDate = input.To!.Value;
        cover.Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        cover.UpdatedAt = _clock.UtcNow;
        _audit.Record("cover.updated", Describe("Cover changed", cover, directory));
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(cover, directory, caller);
    }

    /// <summary>"Cancel cover". Past covers can be deleted too.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var caller = await _currentUser.GetProfileAsync(cancellationToken);
        var directory = await LoadDirectoryAsync(cancellationToken);
        var cover = await _db.HolidayCovers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (cover is null || (!directory.CanManage(caller, cover.UserId) && cover.DeputyId != caller.UserId))
        {
            throw new NotFoundException("Cover not found.");
        }
        if (!directory.CanManage(caller, cover.UserId))
        {
            throw new NotPermittedException(CoverRules.NotPermittedMessage);
        }
        _db.HolidayCovers.Remove(cover);
        _audit.Record("cover.deleted", Describe("Cover cancelled", cover, directory));
        await _db.SaveChangesAsync(cancellationToken);
    }

    private static string Describe(string what, HolidayCover cover, CoverDirectory directory) =>
        what + ": " + directory.Name(cover.UserId) + " is covered by " + directory.Name(cover.DeputyId)
        + " from " + Iso(cover.FromDate) + " to " + Iso(cover.ToDate);
}
