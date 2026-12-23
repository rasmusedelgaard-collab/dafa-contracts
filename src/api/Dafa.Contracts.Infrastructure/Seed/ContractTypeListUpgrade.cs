using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Infrastructure.Seed;

/// <summary>
/// Moves an existing database to the 15 document types of 23 December 2026, once. No document changes type:
/// - an old type with one clear successor is renamed in place, so documents, rules, templates and saved
///   views that point to it follow;
/// - an old type that was split, merged or has no successor stays on its documents but becomes inactive
///   (not offered for new documents), with its own rules untouched;
/// - a new type split from an old one starts with a copy of the old type's approval, retention, field and
///   reminder rules, and is added to the custom fields and templates that were limited to the old type.
/// Types an administrator added or renamed are left alone. Everything is saved in one go together with the
/// marker, so a failed run changes nothing and is tried again at the next start.
/// </summary>
public static class ContractTypeListUpgrade
{
    /// <summary>AppSettings key that records that the list was applied.</summary>
    public const string MarkerKey = "contractTypeList2026";

    /// <returns>True when the types of an existing database were changed in this run.</returns>
    public static async Task<bool> RunAsync(AppDbContext db, bool typesExisted, DateTime utcNow, CancellationToken cancellationToken = default)
    {
        if (await db.AppSettings.AnyAsync(s => s.Key == MarkerKey, cancellationToken))
        {
            return false;
        }
        db.AppSettings.Add(new AppSetting { Key = MarkerKey, Value = JsonDefaults.Write(utcNow), UpdatedAt = utcNow });
        if (typesExisted)
        {
            await ApplyAsync(db, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        return typesExisted;
    }

    private static async Task ApplyAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var types = await db.ContractTypes.ToListAsync(cancellationToken);
        // A seeded type is only recognised while it still has its seeded name.
        ContractType? Seeded(string name) => types.FirstOrDefault(t => t.Id == SeedIds.For("type:" + name) && t.Name == name);

        var replaced = LegacyContractTypes.All
            .Where(name => !SeedNames.ContractTypes.Contains(name) && !LegacyContractTypes.RenamedFrom.Values.Contains(name))
            .Select(Seeded).OfType<ContractType>().ToList();
        var current = new List<ContractType>();
        foreach (var name in SeedNames.ContractTypes)
        {
            var type = types.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            var old = LegacyContractTypes.RenamedFrom.TryGetValue(name, out var oldName) ? Seeded(oldName) : null;
            if (type is null && old is not null)
            {
                old.Name = name;
                type = old;
            }
            else if (old is not null)
            {
                // An administrator already made a type with the new name: that one is used, the old one retires.
                replaced.Add(old);
            }
            if (type is null)
            {
                type = new ContractType { Id = SeedIds.For("type:" + name), Name = name, Side = SeedNames.SideOf(name) };
                db.ContractTypes.Add(type);
                var source = LegacyContractTypes.SplitFrom.TryGetValue(name, out var splitName) ? Seeded(splitName) : null;
                if (source is not null)
                {
                    await CopySettingsAsync(db, source, type, cancellationToken);
                }
            }
            type.IsActive = true;
            current.Add(type);
        }
        foreach (var type in replaced)
        {
            type.IsActive = false;
        }

        // The agreed list first, then an administrator's own types, then the replaced ones.
        var order = 0;
        foreach (var type in current.Concat(types.Except(current).Except(replaced).OrderBy(t => t.SortOrder)).Concat(replaced.OrderBy(t => t.SortOrder)).ToList())
        {
            type.SortOrder = ++order;
        }
    }

    private static async Task CopySettingsAsync(AppDbContext db, ContractType from, ContractType to, CancellationToken cancellationToken)
    {
        foreach (var rule in await db.RetentionRules.AsNoTracking().Where(r => r.TypeId == from.Id).ToListAsync(cancellationToken))
        {
            rule.Id = Guid.NewGuid();
            rule.TypeId = to.Id;
            db.RetentionRules.Add(rule);
        }
        foreach (var rule in await db.FieldRules.AsNoTracking().Where(r => r.ContractTypeId == from.Id).ToListAsync(cancellationToken))
        {
            rule.Id = Guid.NewGuid();
            rule.ContractTypeId = to.Id;
            db.FieldRules.Add(rule);
        }
        foreach (var schedule in await db.ReminderSchedules.AsNoTracking().Where(r => r.ContractTypeId == from.Id).ToListAsync(cancellationToken))
        {
            schedule.Id = Guid.NewGuid();
            schedule.ContractTypeId = to.Id;
            db.ReminderSchedules.Add(schedule);
        }
        foreach (var rule in await db.ApprovalRules.AsNoTracking().Where(r => r.TypeId == from.Id).ToListAsync(cancellationToken))
        {
            rule.Id = Guid.NewGuid();
            rule.TypeId = to.Id;
            rule.Name = Shorten(rule.Name + " (" + to.Name + ")");
            // A rule limited to a category must follow the new type's category, or it would never match.
            if (rule.Side is not null) rule.Side = to.Side;
            db.ApprovalRules.Add(rule);
        }
        // Tracked and filtered in memory: a field or template changed for a first new type is seen by the second.
        foreach (var field in await db.CustomFieldDefinitions.ToListAsync(cancellationToken))
        {
            var ids = JsonDefaults.ReadList<Guid>(field.ContractTypeIdsJson);
            if (!ids.Contains(from.Id)) continue;
            field.ContractTypeIdsJson = JsonDefaults.Write(ids.Append(to.Id).ToList());
        }
        foreach (var template in await db.Templates.ToListAsync(cancellationToken))
        {
            var ids = JsonDefaults.ReadList<Guid>(template.ContractTypeIdsJson);
            if (ids.Count == 0 && template.TypeId is not null) ids.Add(template.TypeId.Value);
            if (!ids.Contains(from.Id)) continue;
            template.ContractTypeIdsJson = JsonDefaults.Write(ids.Append(to.Id).ToList());
        }
    }

    private static string Shorten(string name) => name.Length <= 200 ? name : name[..200];
}
