using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;

namespace Dafa.Contracts.Tests;

/// <summary>Settings > Document types: move every document of a type to another type, then delete the type.</summary>
public class DocumentTypeMoveTests
{
    private static ContractTypeMoveInput To(Guid target, bool delete = false) => new() { TargetId = target, DeleteAfter = delete };

    private static void Seed(TestWorld world, Action<Dafa.Contracts.Infrastructure.Data.AppDbContext> change)
    {
        using var db = world.NewDb();
        change(db);
        db.SaveChanges();
    }

    private static string Ids(params Guid[] ids) => JsonDefaults.Write(ids.ToList());

    [Fact]
    public async Task Move_ChangesTheTypeOfEveryDocument_AndRecordsItOnEach()
    {
        using var world = new TestWorld();
        var draft = world.AddContract(c => { c.TypeId = world.TypeSupplier; c.Status = ContractStatus.Draft; });
        var active = world.AddContract(c => { c.TypeId = world.TypeSupplier; c.Status = ContractStatus.Active; });
        var expired = world.AddContract(c => { c.TypeId = world.TypeSupplier; c.Status = ContractStatus.Expired; });

        var result = await world.As(world.Admin).Admin.MoveContractTypeAsync(world.TypeSupplier, To(world.TypeNda));

        Assert.Equal(3, result.Moved);
        Assert.Equal(0, result.InApproval);
        Assert.False(result.Deleted);
        using var db = world.NewDb();
        Assert.All(db.Contracts.ToList(), c => Assert.Equal(world.TypeNda, c.TypeId));
        foreach (var id in new[] { draft.Id, active.Id, expired.Id })
        {
            var entry = db.AuditEvents.Single(e => e.ContractId == id && e.Action == "contract.type-moved");
            Assert.Contains("Supplier", entry.Text);
            Assert.Contains("NDA", entry.Text);
        }
        Assert.Contains(db.ContractTypes, t => t.Id == world.TypeSupplier);
    }

    [Fact]
    public async Task Move_LeavesDocumentsInApproval_AndThenKeepsTheType()
    {
        using var world = new TestWorld();
        var waiting = world.AddContract(c => { c.TypeId = world.TypeSupplier; c.Status = ContractStatus.InApproval; });
        world.AddContract(c => { c.TypeId = world.TypeSupplier; c.Status = ContractStatus.Active; });

        var result = await world.As(world.Admin).Admin.MoveContractTypeAsync(world.TypeSupplier, To(world.TypeNda, delete: true));

        Assert.Equal((1, 1, false), (result.Moved, result.InApproval, result.Deleted));
        using var db = world.NewDb();
        Assert.Equal(world.TypeSupplier, db.Contracts.Single(c => c.Id == waiting.Id).TypeId);
        Assert.Contains(db.ContractTypes, t => t.Id == world.TypeSupplier);
    }

    [Fact]
    public async Task MoveAndDelete_CarriesTemplatesFieldsAndViewsOver_AndRemovesTheTypesOwnRules()
    {
        using var world = new TestWorld();
        world.AddContract(c => { c.TypeId = world.TypeSupplier; c.Status = ContractStatus.Active; });
        var old = world.TypeSupplier;
        var generalRules = 0;
        Seed(world, db =>
        {
            generalRules = db.ApprovalRules.Count(r => r.TypeId != old);
            db.CustomFieldDefinitions.Add(new CustomFieldDefinition { Id = Guid.NewGuid(), Key = "onlyOld", Label = "Only old", ContractTypeIdsJson = Ids(old) });
            db.CustomFieldDefinitions.Add(new CustomFieldDefinition { Id = Guid.NewGuid(), Key = "both", Label = "Both", ContractTypeIdsJson = Ids(old, world.TypeNda) });
            db.CustomFieldDefinitions.Add(new CustomFieldDefinition { Id = Guid.NewGuid(), Key = "all", Label = "All" });
            db.Templates.Add(new ContractTemplate { Id = Guid.NewGuid(), Name = "Old single", TypeId = old });
            db.ApprovalRules.Add(new ApprovalRule { Id = Guid.NewGuid(), Name = "Old type rule", TypeId = old });
            db.RetentionRules.Add(new RetentionRule { Id = Guid.NewGuid(), TypeId = old, Years = 5 });
            db.StandardRules.Add(new StandardRule { Id = Guid.NewGuid(), Field = "noticePeriodDays", TypeId = old });
            db.StandardRules.Add(new StandardRule { Id = Guid.NewGuid(), Field = "noticePeriodDays" });
            db.FieldRules.Add(new ContractTypeFieldRule { Id = Guid.NewGuid(), ContractTypeId = old, Field = "endDate", Required = true });
            db.ReminderSchedules.Add(new ReminderSchedule { Id = Guid.NewGuid(), ContractTypeId = old });
            db.SavedViews.Add(new SavedView { Id = Guid.NewGuid(), OwnerId = world.Owner, Name = "Old", QueryJson = "{\"typeId\":[\"" + old + "\"]}" });
        });

        var result = await world.As(world.Admin).Admin.MoveContractTypeAsync(old, To(world.TypeNda, delete: true));

        Assert.True(result.Deleted);
        using var after = world.NewDb();
        Assert.DoesNotContain(after.ContractTypes, t => t.Id == old);
        List<Guid> Scope(string key) => JsonDefaults.ReadList<Guid>(after.CustomFieldDefinitions.Single(d => d.Key == key).ContractTypeIdsJson);
        Assert.Equal(new[] { world.TypeNda }, Scope("onlyOld"));
        Assert.Equal(new[] { world.TypeNda }, Scope("both"));
        Assert.Empty(Scope("all"));
        var template = after.Templates.Single(t => t.Name == "Old single");
        Assert.Equal(new[] { world.TypeNda }, Dafa.Contracts.Core.Services.TemplateCatalog.TypeIdsOf(template));
        Assert.Equal(world.TypeNda, template.TypeId);
        Assert.Equal(generalRules, after.ApprovalRules.Count());
        Assert.False(after.ApprovalRules.Any(r => r.TypeId == old));
        Assert.Null(after.StandardRules.Single().TypeId);
        Assert.False(after.RetentionRules.Any(r => r.TypeId == old));
        Assert.False(after.FieldRules.Any(r => r.ContractTypeId == old));
        Assert.False(after.ReminderSchedules.Any(r => r.ContractTypeId == old));
        Assert.Contains(world.TypeNda.ToString(), after.SavedViews.Single().QueryJson);
        Assert.DoesNotContain(old.ToString(), after.SavedViews.Single().QueryJson);
    }

    [Fact]
    public async Task Move_WithoutDelete_LetsFieldsAndTemplatesApplyToBothTypes()
    {
        using var world = new TestWorld();
        Seed(world, db => db.CustomFieldDefinitions.Add(new CustomFieldDefinition { Id = Guid.NewGuid(), Key = "onlyOld", Label = "Only old", ContractTypeIdsJson = Ids(world.TypeSupplier) }));
        await world.As(world.Admin).Admin.MoveContractTypeAsync(world.TypeSupplier, To(world.TypeNda));
        using var db = world.NewDb();
        Assert.Equal(new[] { world.TypeSupplier, world.TypeNda }, JsonDefaults.ReadList<Guid>(db.CustomFieldDefinitions.Single().ContractTypeIdsJson));
    }

    [Fact]
    public async Task Move_RefusesTheSameAnUnknownOrAnInactiveTarget()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin).Admin;
        await Assert.ThrowsAsync<InputValidationException>(() => admin.MoveContractTypeAsync(world.TypeSupplier, To(world.TypeSupplier)));
        await Assert.ThrowsAsync<InputValidationException>(() => admin.MoveContractTypeAsync(world.TypeSupplier, To(Guid.NewGuid())));
        await Assert.ThrowsAsync<InputValidationException>(() => admin.MoveContractTypeAsync(world.TypeSupplier, new ContractTypeMoveInput()));
        await Assert.ThrowsAsync<NotFoundException>(() => admin.MoveContractTypeAsync(Guid.NewGuid(), To(world.TypeNda)));
        Seed(world, db => db.ContractTypes.Single(t => t.Id == world.TypeNda).IsActive = false);
        await Assert.ThrowsAsync<InputValidationException>(() => admin.MoveContractTypeAsync(world.TypeSupplier, To(world.TypeNda)));
    }

    [Fact]
    public async Task Usage_ShowsWhatIsTiedToTheType_AndTheListShowsTheDocumentCount()
    {
        using var world = new TestWorld();
        world.AddContract(c => { c.TypeId = world.TypeSupplier; c.Status = ContractStatus.InApproval; });
        world.AddContract(c => { c.TypeId = world.TypeSupplier; c.Status = ContractStatus.Active; });
        Seed(world, db =>
        {
            db.CustomFieldDefinitions.Add(new CustomFieldDefinition { Id = Guid.NewGuid(), Key = "onlyOld", Label = "Only old", ContractTypeIdsJson = Ids(world.TypeSupplier) });
            db.Templates.Add(new ContractTemplate { Id = Guid.NewGuid(), Name = "Supply", TypeId = world.TypeSupplier });
            db.ApprovalRules.Add(new ApprovalRule { Id = Guid.NewGuid(), Name = "Old type rule", TypeId = world.TypeSupplier });
            db.RetentionRules.Add(new RetentionRule { Id = Guid.NewGuid(), TypeId = world.TypeSupplier, Years = 5 });
            db.StandardRules.Add(new StandardRule { Id = Guid.NewGuid(), Field = "noticePeriodDays", TypeId = world.TypeSupplier });
        });
        var admin = world.As(world.Admin).Admin;
        var usage = await admin.GetContractTypeUsageAsync(world.TypeSupplier);
        Assert.Equal((2, 1), (usage.Documents, usage.InApproval));
        Assert.Equal(new[] { "Only old" }, usage.CustomFields);
        Assert.Equal(new[] { "Supply" }, usage.Templates);
        Assert.Contains("Old type rule", usage.ApprovalRules);
        Assert.Equal(1, usage.StandardRules);
        Assert.True(usage.HasRetentionRule);
        Assert.False(usage.HasFieldRules);
        Assert.False(usage.HasReminderSchedule);
        var list = await admin.GetContractTypesAsync();
        Assert.Equal(2, list.Single(t => t.Id == world.TypeSupplier).DocumentCount);
        Assert.Equal(0, list.Single(t => t.Id == world.TypeNda).DocumentCount);
    }

    [Fact]
    public async Task Delete_NeverTurnsAFieldForOneTypeIntoAFieldForEveryType()
    {
        using var world = new TestWorld();
        Seed(world, db => db.CustomFieldDefinitions.Add(new CustomFieldDefinition { Id = Guid.NewGuid(), Key = "onlyOld", Label = "Only old", ContractTypeIdsJson = Ids(world.TypeSupplier) }));
        var error = await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Admin).Admin.DeleteContractTypeAsync(world.TypeSupplier));
        Assert.Contains("Only old", error.Message);
        using var db = world.NewDb();
        Assert.Contains(db.ContractTypes, t => t.Id == world.TypeSupplier);
    }

    [Fact]
    public async Task Delete_RemovesTheTypeFromSharedScopes_AndItsOwnRules()
    {
        using var world = new TestWorld();
        Seed(world, db =>
        {
            db.CustomFieldDefinitions.Add(new CustomFieldDefinition { Id = Guid.NewGuid(), Key = "both", Label = "Both", ContractTypeIdsJson = Ids(world.TypeSupplier, world.TypeNda) });
            db.FieldRules.Add(new ContractTypeFieldRule { Id = Guid.NewGuid(), ContractTypeId = world.TypeSupplier, Field = "endDate", Required = true });
        });
        await world.As(world.Admin).Admin.DeleteContractTypeAsync(world.TypeSupplier);
        using var db = world.NewDb();
        Assert.DoesNotContain(db.ContractTypes, t => t.Id == world.TypeSupplier);
        Assert.Equal(new[] { world.TypeNda }, JsonDefaults.ReadList<Guid>(db.CustomFieldDefinitions.Single().ContractTypeIdsJson));
        Assert.Empty(db.FieldRules);
    }
}
