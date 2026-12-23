using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;

namespace Dafa.Contracts.Tests;

/// <summary>Settings > Legal entities: an entity without documents can be deleted, with everything that points at it.</summary>
public class LegalEntityDeleteTests
{
    private static Guid AddEntity(TestWorld world, Action<Dafa.Contracts.Infrastructure.Data.AppDbContext, Guid>? also = null)
    {
        var id = Guid.NewGuid();
        using var db = world.NewDb();
        db.LegalEntities.Add(new LegalEntity { Id = id, Name = "Typo ApS", SortOrder = 99 });
        also?.Invoke(db, id);
        db.SaveChanges();
        return id;
    }

    [Fact]
    public async Task Delete_RemovesAnEntityWithoutDocuments_AndRecordsIt()
    {
        using var world = new TestWorld();
        var id = AddEntity(world);

        await world.As(world.Admin).AdminDirectory.DeleteEntityAsync(id);

        using var db = world.NewDb();
        Assert.DoesNotContain(db.LegalEntities, e => e.Id == id);
        Assert.Contains(db.LegalEntities, e => e.Id == world.EntityA);
        Assert.Contains(db.AuditEvents, e => e.Action == "settings.entities.deleted" && e.Text == "Deleted legal entity Typo ApS");
    }

    [Theory]
    [InlineData(ContractStatus.Draft)]
    [InlineData(ContractStatus.Expired)]
    public async Task Delete_IsRefused_WhenAnyDocumentUsesTheEntity(ContractStatus status)
    {
        using var world = new TestWorld();
        world.AddContract(c => { c.EntityId = world.EntityA; c.Status = status; });

        await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Admin).AdminDirectory.DeleteEntityAsync(world.EntityA));

        using var db = world.NewDb();
        Assert.Contains(db.LegalEntities, e => e.Id == world.EntityA);
    }

    [Fact]
    public async Task Delete_OfAnUnknownEntity_IsNotFound()
    {
        using var world = new TestWorld();
        await Assert.ThrowsAsync<NotFoundException>(() => world.As(world.Admin).AdminDirectory.DeleteEntityAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Delete_RemovesTheEntitysOwnRulesHoldersAndManagers_AndKeepsTheOthers()
    {
        using var world = new TestWorld();
        var id = AddEntity(world, (db, entity) =>
        {
            foreach (var scope in new[] { entity, world.EntityB })
            {
                db.ApprovalRules.Add(new ApprovalRule { Id = Guid.NewGuid(), Name = "Rule", EntityId = scope });
                db.StandardRules.Add(new StandardRule { Id = Guid.NewGuid(), Field = "noticePeriodDays", EntityId = scope });
                db.ApproverRoleHolders.Add(new ApproverRoleHolder { Id = Guid.NewGuid(), RoleId = BuiltInApproverRoles.EntityManager, ScopeId = scope, UserId = world.Owner });
                db.ApproverRoleGroups.Add(new ApproverRoleGroup { Id = Guid.NewGuid(), RoleId = BuiltInApproverRoles.EntityManager, ScopeId = scope, GroupId = Guid.NewGuid().ToString() });
                db.UserEntityManagements.Add(new UserEntityManagement { UserId = world.Owner, EntityId = scope });
            }
        });

        await world.As(world.Admin).AdminDirectory.DeleteEntityAsync(id);

        using var after = world.NewDb();
        Assert.DoesNotContain(after.ApprovalRules, r => r.EntityId == id);
        Assert.DoesNotContain(after.StandardRules, r => r.EntityId == id);
        Assert.DoesNotContain(after.ApproverRoleHolders, h => h.ScopeId == id);
        Assert.DoesNotContain(after.ApproverRoleGroups, g => g.ScopeId == id);
        Assert.DoesNotContain(after.UserEntityManagements, m => m.EntityId == id);
        Assert.Contains(after.ApprovalRules, r => r.EntityId == world.EntityB);
        Assert.Contains(after.StandardRules, r => r.EntityId == world.EntityB);
        Assert.Contains(after.ApproverRoleHolders, h => h.ScopeId == world.EntityB);
        Assert.Contains(after.ApproverRoleGroups, g => g.ScopeId == world.EntityB);
        Assert.Contains(after.UserEntityManagements, m => m.EntityId == world.EntityB && m.UserId == world.Owner);
    }

    [Fact]
    public async Task Delete_NeverWidensASigningRight_ThatWasLimitedToTheEntity()
    {
        using var world = new TestWorld();
        var id = AddEntity(world, (db, entity) =>
        {
            var only = db.Users.Single(u => u.Id == world.Owner);
            only.CanSendForSignature = true;
            only.SignatureEntityIdsJson = JsonDefaults.Write(new List<Guid> { entity });
            var both = db.Users.Single(u => u.Id == world.Admin);
            both.CanSendForSignature = true;
            both.SignatureEntityIdsJson = JsonDefaults.Write(new List<Guid> { entity, world.EntityB });
        });

        await world.As(world.Admin).AdminDirectory.DeleteEntityAsync(id);

        using var after = world.NewDb();
        // An empty limit means every entity, so the right itself goes.
        var single = after.Users.Single(u => u.Id == world.Owner);
        Assert.False(single.CanSendForSignature);
        Assert.Empty(JsonDefaults.ReadList<Guid>(single.SignatureEntityIdsJson));
        var rest = after.Users.Single(u => u.Id == world.Admin);
        Assert.True(rest.CanSendForSignature);
        Assert.Equal(new[] { world.EntityB }, JsonDefaults.ReadList<Guid>(rest.SignatureEntityIdsJson));
    }

    [Fact]
    public async Task Delete_ClearsHomeAndDefaultEntity_AndTheAuthorisedSignatories()
    {
        using var world = new TestWorld();
        var id = AddEntity(world, (db, entity) =>
        {
            db.Users.Single(u => u.Id == world.Owner).HomeEntityId = entity;
            db.UserPreferences.Add(new UserPreference { UserId = world.Owner, DefaultEntityId = entity });
            db.AppSettings.Add(new AppSetting
            {
                Key = ESignSettingsStore.Key,
                Value = JsonDefaults.Write(new ESignSettingsDto
                {
                    DefaultMessage = "Please sign",
                    AuthorisedSignatories = new List<AuthorisedSignatoriesDto>
                    {
                        new() { EntityId = entity, UserIds = new List<Guid> { world.Owner } },
                        new() { EntityId = world.EntityB, UserIds = new List<Guid> { world.Owner } }
                    }
                })
            });
        });

        await world.As(world.Admin).AdminDirectory.DeleteEntityAsync(id);

        using var after = world.NewDb();
        Assert.Null(after.Users.Single(u => u.Id == world.Owner).HomeEntityId);
        Assert.Null(after.UserPreferences.Single(p => p.UserId == world.Owner).DefaultEntityId);
        var settings = await ESignSettingsStore.LoadAsync(after);
        Assert.Equal(new[] { world.EntityB }, settings.AuthorisedSignatories.Select(a => a.EntityId));
        Assert.Equal("Please sign", settings.DefaultMessage);
    }
}
