using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>Settings > Document types: move every document of a type to another type, and delete a type safely.</summary>
public partial class AdminService
{
    public async Task<ContractTypeUsageDto> GetContractTypeUsageAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await FindTypeAsync(id, cancellationToken);
        return new ContractTypeUsageDto
        {
            Documents = await _db.Contracts.CountAsync(c => c.TypeId == id, cancellationToken),
            InApproval = await _db.Contracts.CountAsync(c => c.TypeId == id && c.Status == ContractStatus.InApproval, cancellationToken),
            CustomFields = (await FieldsOfAsync(id, cancellationToken)).Select(d => d.Label).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            Templates = (await TemplatesOfAsync(id, cancellationToken)).Select(t => t.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            ApprovalRules = (await _db.ApprovalRules.AsNoTracking().Where(r => r.TypeId == id).Select(r => r.Name).ToListAsync(cancellationToken))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            HasRetentionRule = await _db.RetentionRules.AnyAsync(r => r.TypeId == id, cancellationToken),
            StandardRules = await _db.StandardRules.CountAsync(r => r.TypeId == id, cancellationToken),
            HasFieldRules = await _db.FieldRules.AnyAsync(r => r.ContractTypeId == id, cancellationToken),
            HasReminderSchedule = await _db.ReminderSchedules.AnyAsync(r => r.ContractTypeId == id, cancellationToken)
        };
    }

    /// <summary>
    /// Every document of the type gets the target type, whatever its status, except documents in approval
    /// (they cannot change until the approval is finished). Running and finished approvals are not touched.
    /// Everything is saved in one go.
    /// </summary>
    public async Task<ContractTypeMoveResultDto> MoveContractTypeAsync(Guid id, ContractTypeMoveInput input, CancellationToken cancellationToken = default)
    {
        var source = await FindTypeAsync(id, cancellationToken);
        if (input?.TargetId is null) throw new InputValidationException("targetId", "Choose the type to move the documents to.");
        var targetId = input.TargetId.Value;
        if (targetId == id) throw new InputValidationException("targetId", "Choose another type than the one you move from.");
        var target = await _db.ContractTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == targetId, cancellationToken)
            ?? throw new InputValidationException("targetId", "Unknown document type.");
        if (!target.IsActive) throw new InputValidationException("targetId", target.Name + " is inactive. Choose an active document type.");

        var contracts = await _db.Contracts.Where(c => c.TypeId == id).ToListAsync(cancellationToken);
        var movable = contracts.Where(c => c.Status != ContractStatus.InApproval).ToList();
        var inApproval = contracts.Count - movable.Count;
        var now = _clock.UtcNow;
        foreach (var contract in movable)
        {
            contract.TypeId = targetId;
            contract.UpdatedAt = now;
            _audit.Record("contract.type-moved", "Document type changed from " + source.Name + " to " + target.Name + " (all documents of the type were moved)",
                contract.Id, ContractChanges.ToJson(new[] { new FieldChange("typeId", "Type", source.Name, target.Name) }));
        }
        await CarryOverAsync(id, targetId, cancellationToken);
        _audit.Record("admin.contractType.moved", "Moved " + movable.Count + " documents from " + source.Name + " to " + target.Name
            + (inApproval > 0 ? "; " + inApproval + " in approval stayed" : ""));

        var delete = input.DeleteAfter && inApproval == 0;
        if (delete)
        {
            await RepointViewsAsync(id, targetId, cancellationToken);
            await RemoveTypeAsync(source, cancellationToken);
        }
        await _db.SaveChangesAsync(cancellationToken);
        return new ContractTypeMoveResultDto { Moved = movable.Count, InApproval = inApproval, Deleted = delete };
    }

    public async Task DeleteContractTypeAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await FindTypeAsync(id, cancellationToken);
        if (await _db.Contracts.AnyAsync(c => c.TypeId == id, cancellationToken))
        {
            throw new ConflictException("The document type is used by documents. Move them to another type first, or deactivate the type.", ProblemTypesV3.InUse);
        }
        await RemoveTypeAsync(row, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<ContractType> FindTypeAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.ContractTypes.FirstOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw new NotFoundException("Document type not found.");

    /// <summary>Custom fields limited to the type (tracked). An empty scope means every type and is not included.</summary>
    private async Task<List<CustomFieldDefinition>> FieldsOfAsync(Guid id, CancellationToken cancellationToken) =>
        (await _db.CustomFieldDefinitions.ToListAsync(cancellationToken)).Where(d => CustomFieldService.ReadTypeIds(d).Contains(id)).ToList();

    private async Task<List<ContractTemplate>> TemplatesOfAsync(Guid id, CancellationToken cancellationToken) =>
        (await _db.Templates.ToListAsync(cancellationToken)).Where(t => TemplateCatalog.TypeIdsOf(t).Contains(id)).ToList();

    /// <summary>Templates and custom fields limited to the old type also apply to the new one, so the values on the moved documents stay visible.</summary>
    private async Task CarryOverAsync(Guid from, Guid to, CancellationToken cancellationToken)
    {
        foreach (var field in await FieldsOfAsync(from, cancellationToken))
        {
            field.ContractTypeIdsJson = JsonDefaults.Write(CustomFieldService.ReadTypeIds(field).Append(to).Distinct().ToList());
        }
        foreach (var template in await TemplatesOfAsync(from, cancellationToken))
        {
            template.ContractTypeIdsJson = JsonDefaults.Write(TemplateCatalog.TypeIdsOf(template).Append(to).Distinct().ToList());
        }
    }

    /// <summary>Saved views that filter on the old type filter on the new one instead.</summary>
    private async Task RepointViewsAsync(Guid from, Guid to, CancellationToken cancellationToken)
    {
        foreach (var view in await _db.SavedViews.ToListAsync(cancellationToken))
        {
            var query = view.QueryJson.Replace(from.ToString(), to.ToString(), StringComparison.OrdinalIgnoreCase);
            if (query != view.QueryJson) view.QueryJson = query;
        }
    }

    /// <summary>
    /// Removes the type, its own rules, and its id from shared scopes. A field or template for this type alone
    /// blocks the delete: without the id its scope would be empty, which means every type.
    /// </summary>
    private async Task RemoveTypeAsync(ContractType type, CancellationToken cancellationToken)
    {
        var id = type.Id;
        var fields = await FieldsOfAsync(id, cancellationToken);
        var templates = await TemplatesOfAsync(id, cancellationToken);
        var only = fields.Where(d => CustomFieldService.ReadTypeIds(d).All(t => t == id)).Select(d => d.Label)
            .Concat(templates.Where(t => TemplateCatalog.TypeIdsOf(t).All(x => x == id)).Select(t => t.Name)).ToList();
        if (only.Count > 0)
        {
            throw new ConflictException("These templates or custom fields are only for " + type.Name + ": " + string.Join(", ", only)
                + ". Use Move to hand them over to another type, or change them first.", ProblemTypesV3.InUse);
        }
        foreach (var field in fields)
        {
            field.ContractTypeIdsJson = JsonDefaults.Write(CustomFieldService.ReadTypeIds(field).Where(t => t != id).ToList());
        }
        foreach (var template in templates)
        {
            var rest = TemplateCatalog.TypeIdsOf(template).Where(t => t != id).ToList();
            template.ContractTypeIdsJson = JsonDefaults.Write(rest);
            if (template.TypeId == id) template.TypeId = rest[0];
        }
        _db.ApprovalRules.RemoveRange(await _db.ApprovalRules.Where(r => r.TypeId == id).ToListAsync(cancellationToken));
        _db.RetentionRules.RemoveRange(await _db.RetentionRules.Where(r => r.TypeId == id).ToListAsync(cancellationToken));
        _db.FieldRules.RemoveRange(await _db.FieldRules.Where(r => r.ContractTypeId == id).ToListAsync(cancellationToken));
        _db.ReminderSchedules.RemoveRange(await _db.ReminderSchedules.Where(r => r.ContractTypeId == id).ToListAsync(cancellationToken));
        // A DAFA standard rule for this type alone has nothing left to apply to (without the type it would cover every type).
        _db.StandardRules.RemoveRange(await _db.StandardRules.Where(r => r.TypeId == id).ToListAsync(cancellationToken));
        _db.ContractTypes.Remove(type);
        _audit.Record("admin.contractType.deleted", "Deleted document type " + type.Name);
    }
}
