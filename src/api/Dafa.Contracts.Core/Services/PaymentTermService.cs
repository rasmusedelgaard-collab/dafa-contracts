using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// Payment terms master data (December 2026). Every user reads the active list (New contract, Edit
/// details); administrators maintain it in Settings. Bulk loads go through the generic import
/// pipeline (`ImportKind.PaymentTerms`), from a file or a sync source.
/// </summary>
public class PaymentTermService
{
    private readonly IAppDbContext _db;
    private readonly AuditService _audit;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public PaymentTermService(IAppDbContext db, AuditService audit, ICurrentUser currentUser, IClock clock)
    {
        _db = db;
        _audit = audit;
        _currentUser = currentUser;
        _clock = clock;
    }

    public static PaymentTermDto ToDto(PaymentTerm term, int usage = 0) => new()
    {
        Id = term.Id,
        Code = term.Code,
        Name = term.Name,
        Days = term.Days,
        IsActive = term.IsActive,
        Order = term.SortOrder,
        Source = term.Source,
        UsageCount = usage
    };

    private static IEnumerable<PaymentTerm> Ordered(IEnumerable<PaymentTerm> terms) =>
        terms.OrderBy(t => t.SortOrder).ThenBy(t => t.Days ?? int.MaxValue).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>GET payment-terms (any user): the active terms, in order.</summary>
    public async Task<List<PaymentTermDto>> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        await _currentUser.GetProfileAsync(cancellationToken);
        var terms = await _db.PaymentTerms.AsNoTracking().Where(t => t.IsActive).ToListAsync(cancellationToken);
        return Ordered(terms).Select(t => ToDto(t)).ToList();
    }

    /// <summary>GET admin/payment-terms: all terms with the number of contracts that use each name.</summary>
    public async Task<List<PaymentTermDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var terms = await _db.PaymentTerms.AsNoTracking().ToListAsync(cancellationToken);
        var used = (await _db.Contracts.AsNoTracking().Where(c => c.PaymentTerms != null).Select(c => c.PaymentTerms!).ToListAsync(cancellationToken))
            .GroupBy(n => n.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return Ordered(terms).Select(t => ToDto(t, used.TryGetValue(t.Name, out var n) ? n : 0)).ToList();
    }

    /// <summary>Shared checks for a term from Settings or an import row. Returns errors by field.</summary>
    public static Dictionary<string, string[]> Check(string? code, string? name, int? days)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100) ContractValidator.Add(errors, "name", "Name is required (at most 100 characters).");
        if (code is not null && code.Trim().Length > 40) ContractValidator.Add(errors, "code", "Code: at most 40 characters.");
        if (days is not null && (days < 0 || days > 3650)) ContractValidator.Add(errors, "days", "Days must be between 0 and 3650.");
        return errors;
    }

    private async Task ApplyAsync(PaymentTerm term, PaymentTermInput input, CancellationToken cancellationToken)
    {
        var code = string.IsNullOrWhiteSpace(input?.Code) ? null : input!.Code!.Trim();
        var name = (input?.Name ?? "").Trim();
        var errors = Check(code, name, input?.Days);
        if (errors.Count > 0)
        {
            throw new InputValidationException(errors);
        }
        var id = term.Id;
        var lower = name.ToLower();
        if (await _db.PaymentTerms.AnyAsync(t => t.Id != id && t.Name.ToLower() == lower, cancellationToken))
        {
            throw new ConflictException("A payment term with this name already exists.", ProblemTypes.Duplicate);
        }
        if (code is not null)
        {
            var lowerCode = code.ToLower();
            if (await _db.PaymentTerms.AnyAsync(t => t.Id != id && t.Code != null && t.Code.ToLower() == lowerCode, cancellationToken))
            {
                throw new ConflictException("Another payment term uses this code.", ProblemTypes.Duplicate);
            }
        }
        term.Code = code;
        term.Name = name;
        term.Days = input!.Days;
        term.IsActive = input.IsActive ?? true;
        if (input.Order is not null)
        {
            term.SortOrder = input.Order.Value;
        }
        term.UpdatedAt = _clock.UtcNow;
    }

    public async Task<PaymentTermDto> CreateAsync(PaymentTermInput input, CancellationToken cancellationToken = default)
    {
        var term = new PaymentTerm { Id = Guid.NewGuid(), Source = "Manual" };
        if (input?.Order is null)
        {
            var orders = await _db.PaymentTerms.Select(t => t.SortOrder).ToListAsync(cancellationToken);
            term.SortOrder = orders.Count == 0 ? 0 : orders.Max() + 1;
        }
        await ApplyAsync(term, input!, cancellationToken);
        _db.PaymentTerms.Add(term);
        _audit.Record("settings.payment-terms", "Created payment term " + term.Name);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(term);
    }

    public async Task<PaymentTermDto> UpdateAsync(Guid id, PaymentTermInput input, CancellationToken cancellationToken = default)
    {
        var term = await _db.PaymentTerms.FirstOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw new NotFoundException("Payment term not found.");
        await ApplyAsync(term, input, cancellationToken);
        _audit.Record("settings.payment-terms", "Updated payment term " + term.Name);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(term);
    }

    /// <summary>Contracts keep their text, so a term can always be deleted.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var term = await _db.PaymentTerms.FirstOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw new NotFoundException("Payment term not found.");
        _db.PaymentTerms.Remove(term);
        _audit.Record("settings.payment-terms", "Deleted payment term " + term.Name);
        await _db.SaveChangesAsync(cancellationToken);
    }
}
