using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// December 2026: the "Tasks and obligations" page. One list across every document the caller can
/// see (the same row access as the Documents table), with quick views, search, bulk "mark done" and
/// bulk change of responsible person (administrators and document owners only).
/// </summary>
public class ObligationOverviewService
{
    public const int MaxBulk = 200;

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IContractAccessService _access;
    private readonly IClock _clock;
    private readonly AuditService _audit;
    private readonly ObligationService _obligations;

    public ObligationOverviewService(IAppDbContext db, ICurrentUser currentUser, IContractAccessService access, IClock clock, AuditService audit, ObligationService obligations)
    {
        _db = db;
        _currentUser = currentUser;
        _access = access;
        _clock = clock;
        _audit = audit;
        _obligations = obligations;
    }

    private sealed record Row(Obligation Obligation, Contract Contract);

    private async Task<List<Row>> LoadVisibleAsync(IReadOnlyCollection<Guid>? entityIds, CancellationToken cancellationToken)
    {
        var contracts = await _access.FilterAsync(_db.Contracts.AsNoTracking(), cancellationToken);
        if (entityIds is not null && entityIds.Count > 0)
        {
            var ids = entityIds.Distinct().ToList();
            contracts = contracts.Where(c => ids.Contains(c.EntityId));
        }
        var rows = await (from o in _db.Obligations.AsNoTracking()
                          join c in contracts on o.ContractId equals c.Id
                          select new { o, c }).ToListAsync(cancellationToken);
        return rows.Select(r => new Row(r.o, r.c)).ToList();
    }

    public static ObligationCountsDto Count(IEnumerable<Obligation> obligations, DateOnly today)
    {
        var counts = new ObligationCountsDto();
        foreach (var o in obligations)
        {
            if (o.Status == ObligationStatus.Done)
            {
                counts.Done++;
                continue;
            }
            counts.Open++;
            if (o.DueDate is null) counts.NoDueDate++;
            else if (o.DueDate.Value < today) counts.Overdue++;
            else if (o.DueDate.Value <= today.AddDays(30)) counts.Due30++;
        }
        return counts;
    }

    public async Task<ObligationListDto> ListAsync(ObligationQuery query, IReadOnlyCollection<Guid>? entityIds, CancellationToken cancellationToken = default)
    {
        var profile = await _currentUser.GetProfileAsync(cancellationToken);
        var today = _clock.Today;
        var rows = await LoadVisibleAsync(entityIds, cancellationToken);

        var scope = (query.Scope ?? "mine").Trim().ToLowerInvariant();
        rows = scope switch
        {
            "mine" => rows.Where(r => r.Obligation.ResponsibleId == profile.UserId).ToList(),
            "department" => rows.Where(r => r.Obligation.ResponsibleId == profile.UserId || profile.DepartmentIds.Contains(r.Contract.DepartmentId)).ToList(),
            "all" => rows,
            _ => throw new InputValidationException("scope", "Scope must be mine, department or all.")
        };
        if (query.ResponsibleId is not null)
        {
            rows = rows.Where(r => r.Obligation.ResponsibleId == query.ResponsibleId.Value).ToList();
        }
        var text = query.Q?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            rows = rows.Where(r =>
                r.Obligation.Description.Contains(text, StringComparison.OrdinalIgnoreCase)
                || r.Contract.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
                || r.Contract.CounterpartyName.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var counts = Count(rows.Select(r => r.Obligation), today);
        var status = (query.Status ?? "open").Trim().ToLowerInvariant();
        Func<Obligation, bool> keep = status switch
        {
            "open" => o => o.Status == ObligationStatus.Open,
            "overdue" => o => o.Status == ObligationStatus.Open && o.DueDate is not null && o.DueDate.Value < today,
            "due30" => o => o.Status == ObligationStatus.Open && o.DueDate is not null && o.DueDate.Value >= today && o.DueDate.Value <= today.AddDays(30),
            "nodue" => o => o.Status == ObligationStatus.Open && o.DueDate is null,
            "done" => o => o.Status == ObligationStatus.Done,
            "all" => _ => true,
            _ => throw new InputValidationException("status", "Status must be open, overdue, due30, nodue, done or all.")
        };
        var filtered = rows.Where(r => keep(r.Obligation));
        // Open first by due date (no date last); done items newest completion first.
        var ordered = filtered
            .OrderBy(r => r.Obligation.Status == ObligationStatus.Done ? 1 : 0)
            .ThenBy(r => r.Obligation.Status == ObligationStatus.Done ? 0 : r.Obligation.DueDate?.DayNumber ?? int.MaxValue)
            .ThenByDescending(r => r.Obligation.LastCompletedAt ?? DateTime.MinValue)
            .ThenBy(r => r.Obligation.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var pageSize = Math.Clamp(query.PageSize ?? 50, 1, 500);
        var page = Math.Max(1, query.Page ?? 1);
        var pageRows = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        var reference = await ReferenceData.LoadAsync(_db, cancellationToken);
        var pageIds = pageRows.Select(r => r.Obligation.Id).ToList();
        var latest = (await _db.ObligationCompletions.AsNoTracking().Where(h => pageIds.Contains(h.ObligationId)).ToListAsync(cancellationToken))
            .GroupBy(h => h.ObligationId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.CompletedAt).First());

        return new ObligationListDto
        {
            Total = ordered.Count,
            Page = page,
            PageSize = pageSize,
            Counts = counts,
            Items = pageRows.Select(r =>
            {
                var o = r.Obligation;
                latest.TryGetValue(o.Id, out var last);
                return new ObligationListItemDto
                {
                    Id = o.Id,
                    Description = o.Description,
                    DueDate = o.DueDate,
                    FrequencyMonths = o.FrequencyMonths,
                    ResponsibleId = o.ResponsibleId,
                    ResponsibleName = reference.UserName(o.ResponsibleId),
                    Status = o.Status.ToString(),
                    Overdue = o.Status == ObligationStatus.Open && o.DueDate is not null && o.DueDate.Value < today,
                    ContractId = r.Contract.Id,
                    ContractTitle = r.Contract.Title,
                    CounterpartyName = r.Contract.CounterpartyName,
                    EntityName = reference.Entity(r.Contract.EntityId),
                    DepartmentName = reference.Department(r.Contract.DepartmentId),
                    LastCompletedAt = last?.CompletedAt ?? o.LastCompletedAt,
                    LastCompletedByName = last is null ? null : reference.UserName(last.CompletedById),
                    LastNote = last?.Note,
                    CanManage = CanManage(profile, r.Contract, o),
                    CanReassign = CanReassign(profile, r.Contract)
                };
            }).ToList()
        };
    }

    public static bool CanManage(AccessProfile profile, Contract contract, Obligation obligation) =>
        profile.IsAdmin || ContractAccessRules.IsOnContract(profile, contract) || obligation.ResponsibleId == profile.UserId;

    /// <summary>Rasmus, 22 Dec 2026: only administrators and the document owner change the responsible person in bulk.</summary>
    public static bool CanReassign(AccessProfile profile, Contract contract) =>
        profile.IsAdmin || contract.OwnerId == profile.UserId;

    private static List<Guid> CheckIds(List<Guid>? ids)
    {
        var list = (ids ?? new List<Guid>()).Distinct().ToList();
        if (list.Count == 0)
        {
            throw new InputValidationException("ids", "Choose at least one task or obligation.");
        }
        if (list.Count > MaxBulk)
        {
            throw new InputValidationException("ids", "Choose at most " + MaxBulk + " at a time.");
        }
        return list;
    }

    private async Task<List<(Obligation Obligation, Contract Contract)>> LoadTrackedAsync(List<Guid> ids, CancellationToken cancellationToken)
    {
        var obligations = await _db.Obligations.Where(o => ids.Contains(o.Id)).ToListAsync(cancellationToken);
        if (obligations.Count != ids.Count)
        {
            throw new NotFoundException("One or more tasks or obligations were not found.");
        }
        var result = new List<(Obligation, Contract)>();
        foreach (var o in obligations)
        {
            result.Add((o, await _access.GetReadableAsync(o.ContractId, false, cancellationToken)));
        }
        return result;
    }

    /// <summary>All or nothing: every item is checked before any is changed.</summary>
    public async Task<BulkObligationResultDto> CompleteManyAsync(BulkCompleteObligationsInput input, CancellationToken cancellationToken = default)
    {
        var ids = CheckIds(input.Ids);
        var note = ObligationService.CleanNote(input.Note);
        var rows = await LoadTrackedAsync(ids, cancellationToken);
        foreach (var (o, c) in rows)
        {
            await _obligations.RequireManagePublicAsync(c.Id, o, cancellationToken);
            if (o.Status == ObligationStatus.Done)
            {
                throw new ConflictException("\"" + o.Description + "\" is already done.");
            }
        }
        foreach (var (o, c) in rows)
        {
            await _obligations.CompleteTrackedAsync(o, c, note, cancellationToken);
        }
        await _db.SaveChangesAsync(cancellationToken);
        return new BulkObligationResultDto { Updated = rows.Count };
    }

    /// <summary>All or nothing. The new person must be able to see each document.</summary>
    public async Task<BulkObligationResultDto> ReassignManyAsync(BulkReassignObligationsInput input, CancellationToken cancellationToken = default)
    {
        var ids = CheckIds(input.Ids);
        if (input.ResponsibleId is null)
        {
            throw new InputValidationException("responsibleId", "Choose the new responsible person.");
        }
        var profile = await _currentUser.GetProfileAsync(cancellationToken);
        var rows = await LoadTrackedAsync(ids, cancellationToken);
        foreach (var (o, c) in rows)
        {
            if (!CanReassign(profile, c))
            {
                throw new ForbiddenException("Only an administrator or the document owner can change the responsible person in bulk. \"" + c.Title + "\" has another owner.");
            }
            await _obligations.ValidateResponsibleAsync(input.ResponsibleId.Value, c, cancellationToken);
        }
        var reference = await ReferenceData.LoadAsync(_db, cancellationToken);
        var name = reference.UserName(input.ResponsibleId);
        var changed = 0;
        foreach (var (o, c) in rows)
        {
            if (o.ResponsibleId == input.ResponsibleId.Value)
            {
                continue;
            }
            o.ResponsibleId = input.ResponsibleId.Value;
            _audit.Record("obligation.updated", "Changed responsible person for task or obligation: " + o.Description + " (now " + name + ")", c.Id);
            changed++;
        }
        await _db.SaveChangesAsync(cancellationToken);
        return new BulkObligationResultDto { Updated = changed };
    }
}
