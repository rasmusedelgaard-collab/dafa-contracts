using System.Net;
using System.Text;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Dafa.Contracts.Infrastructure.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dafa.Contracts.Tests;

/// <summary>December 2026: approver roles in Settings, their holders, Entra groups and fallback escalation.</summary>
public class ApproverRoleTests
{
    private static List<ApprovalStep> Steps(TestWorld world, Guid contractId)
    {
        using var db = world.NewDb();
        return db.ApprovalSteps.AsNoTracking().Where(s => s.ContractId == contractId).OrderBy(s => s.StageOrder).ToList();
    }

    private static async Task<ApprovalRuleDto> RuleNaming(TestWorld world, Guid roleId) =>
        await world.As(world.Admin).Admin.CreateApprovalRuleAsync(new ApprovalRuleDto
        {
            Name = "Rule " + roleId,
            Stages = new List<RuleStageDto> { new() { Order = 1, Approvers = new List<RuleApproverDto> { new() { RoleId = roleId } } } }
        });

    private static async Task<ApproverRoleDto> NewRole(TestWorld world, string name, string scope, Guid? fallback) =>
        await world.As(world.Admin).ApproverRoles.CreateAsync(new ApproverRoleInput { Name = name, Scope = scope, FallbackRoleId = fallback });

    [Fact]
    public async Task BuiltInRoles_AreListed_WithTheirFallbacks_AndGaps()
    {
        using var world = new TestWorld();
        var roles = await world.As(world.Admin).ApproverRoles.GetAllAsync();

        Assert.Equal(new[] { "Department head", "Entity manager", "Group CFO", "Group CEO", "Legal" }, roles.Select(r => r.Name));
        var head = roles.Single(r => r.Id == BuiltInApproverRoles.DepartmentHead);
        Assert.Equal("Department", head.Scope);
        Assert.Equal("Group CFO", head.FallbackRoleName);
        // Both departments have a head (older head flag); they show as holders, read-only.
        Assert.Empty(head.Gaps);
        Assert.All(head.Holders, h => Assert.Equal("DepartmentHeadFlag", h.Source));
        Assert.All(head.Holders, h => Assert.Null(h.Id));

        // Entity B has no manager: it escalates to the Group CFO.
        var manager = roles.Single(r => r.Id == BuiltInApproverRoles.EntityManager);
        var gap = Assert.Single(manager.Gaps);
        Assert.Equal("Entity B", gap.ScopeName);
        Assert.Equal("Group CFO (Cfo User)", gap.EscalatesTo);
    }

    [Fact]
    public async Task ACustomRole_HeldByHand_ApprovesTheDocument()
    {
        using var world = new TestWorld();
        var role = await NewRole(world, "Head of Procurement", "Group", BuiltInApproverRoles.GroupCFO);
        await world.As(world.Admin).ApproverRoles.AddHolderAsync(role.Id, new ApproverRoleHolderInput { UserId = world.Deputy });
        var rule = await RuleNaming(world, role.Id);
        Assert.Equal(role.Id, rule.Stages[0].Approvers[0].RoleId);
        Assert.Equal(ApproverKind.Role, rule.Stages[0].Approvers[0].Role);

        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);
        await world.As(world.Owner).Commands.SubmitAsync(contract.Id);

        var step = Assert.Single(Steps(world, contract.Id));
        Assert.Equal(world.Deputy, step.ApproverId);
        Assert.Equal("Head of Procurement", step.RoleLabel);
    }

    [Fact]
    public async Task ARoleNobodyHolds_EscalatesToItsFallback_AndSaysSo()
    {
        using var world = new TestWorld();
        var role = await NewRole(world, "Country CFO", "Entity", BuiltInApproverRoles.GroupCFO);
        await RuleNaming(world, role.Id);
        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);

        var preview = await world.As(world.Owner).Approvals.PreviewAsync(contract.EntityId, contract.TypeId, contract.DepartmentId, 500_000m, "DKK");
        Assert.Equal("Country CFO (not assigned, escalated to Group CFO) \u00B7 Cfo User", Assert.Single(preview.Stages[0].Approvers));

        await world.As(world.Owner).Commands.SubmitAsync(contract.Id);
        var step = Assert.Single(Steps(world, contract.Id));
        Assert.Equal(world.Cfo, step.ApproverId);
        Assert.Equal("Country CFO (not assigned, escalated to Group CFO)", step.RoleLabel);
    }

    [Fact]
    public async Task ARoleNobodyHolds_WithoutAFallback_StopsTheSubmission_InsteadOfGoingToAnAdministrator()
    {
        using var world = new TestWorld();
        var role = await NewRole(world, "Treasury", "Group", null);
        await RuleNaming(world, role.Id);
        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);

        var error = await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Owner).Commands.SubmitAsync(contract.Id));
        Assert.Contains("Settings > Approver roles", error.Message);
        Assert.Empty(Steps(world, contract.Id));
        using var db = world.NewDb();
        Assert.Equal(ContractStatus.Draft, db.Contracts.AsNoTracking().Single(c => c.Id == contract.Id).Status);
    }

    [Fact]
    public async Task ADepartmentRole_IsHeldPerDepartment()
    {
        using var world = new TestWorld();
        var role = await NewRole(world, "Budget owner", "Department", BuiltInApproverRoles.GroupCFO);
        await world.As(world.Admin).ApproverRoles.AddHolderAsync(role.Id, new ApproverRoleHolderInput { UserId = world.Deputy, ScopeId = world.Purchasing });
        await RuleNaming(world, role.Id);

        var purchasing = world.AddContract(c => c.Status = ContractStatus.Draft);
        var it = world.AddContract(c => { c.Status = ContractStatus.Draft; c.DepartmentId = world.It; });
        await world.As(world.Owner).Commands.SubmitAsync(purchasing.Id);
        await world.As(world.Owner).Commands.SubmitAsync(it.Id);

        Assert.Equal(world.Deputy, Assert.Single(Steps(world, purchasing.Id)).ApproverId);
        Assert.Equal(world.Cfo, Assert.Single(Steps(world, it.Id)).ApproverId);

        var listed = (await world.As(world.Admin).ApproverRoles.GetAllAsync()).Single(r => r.Id == role.Id);
        Assert.Equal("Purchasing", Assert.Single(listed.Holders).ScopeName);
        Assert.Equal("IT", Assert.Single(listed.Gaps).ScopeName);
    }

    [Fact]
    public async Task ManualDepartmentHead_ComesBeforeTheOlderHeadFlag_AndCountsForTeamCover()
    {
        using var world = new TestWorld();
        world.AddRule("head", null, null, null, 0, new[] { ApproverKind.DepartmentHead });
        await world.As(world.Admin).ApproverRoles.AddHolderAsync(BuiltInApproverRoles.DepartmentHead,
            new ApproverRoleHolderInput { UserId = world.Deputy, ScopeId = world.Purchasing });

        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);
        await world.As(world.Owner).Commands.SubmitAsync(contract.Id);
        Assert.Equal(world.Deputy, Assert.Single(Steps(world, contract.Id)).ApproverId);

        using var db = world.NewDb();
        var profile = await AccessProfileLoader.LoadAsync(db, world.Deputy);
        Assert.Contains(world.Purchasing, profile!.HeadOfDepartmentIds);
    }

    [Fact]
    public async Task AHolder_MustBeAbleToApprove_AndIsSkippedOnceTheyCannot()
    {
        using var world = new TestWorld();
        var roles = world.As(world.Admin).ApproverRoles;
        var error = await Assert.ThrowsAsync<InputValidationException>(() => roles.AddHolderAsync(BuiltInApproverRoles.Legal, new ApproverRoleHolderInput { UserId = world.Outsider }));
        Assert.Contains("userId", error.Errors.Keys);

        // A holder who later loses the Approver role is skipped: Legal falls back to the next holder.
        await roles.AddHolderAsync(BuiltInApproverRoles.Legal, new ApproverRoleHolderInput { UserId = world.Deputy });
        using (var db = world.NewDb())
        {
            db.Users.Single(u => u.Id == world.Deputy).Roles = AppRole.Reader;
            db.SaveChanges();
        }
        world.AddRule("legal", null, null, null, 0, new[] { ApproverKind.Legal });
        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);
        await world.As(world.Owner).Commands.SubmitAsync(contract.Id);
        Assert.Equal(world.Legal, Assert.Single(Steps(world, contract.Id)).ApproverId);

        var legal = (await roles.GetAllAsync()).Single(r => r.Id == BuiltInApproverRoles.Legal);
        Assert.False(legal.Holders.Single(h => h.UserId == world.Deputy).CanApprove);
    }

    [Fact]
    public async Task Fallbacks_CannotLoop_BuiltInsCannotBeDeleted_AndUsedRolesAreKept()
    {
        using var world = new TestWorld();
        var roles = world.As(world.Admin).ApproverRoles;

        // CEO -> Department head -> CFO -> CEO would loop.
        var loop = await Assert.ThrowsAsync<InputValidationException>(() => roles.UpdateAsync(BuiltInApproverRoles.GroupCEO,
            new ApproverRoleInput { Name = "Group CEO", FallbackRoleId = BuiltInApproverRoles.DepartmentHead }));
        Assert.Contains("fallbackRoleId", loop.Errors.Keys);

        await Assert.ThrowsAsync<ConflictException>(() => roles.DeleteAsync(BuiltInApproverRoles.Legal));

        var role = await NewRole(world, "Head of Procurement", "Group", null);
        await RuleNaming(world, role.Id);
        await Assert.ThrowsAsync<ConflictException>(() => roles.DeleteAsync(role.Id));

        // Renaming a built-in role renames the label on new steps.
        await roles.UpdateAsync(BuiltInApproverRoles.GroupCFO, new ApproverRoleInput { Name = "CFO", FallbackRoleId = BuiltInApproverRoles.GroupCEO });
        world.AddRule("cfo", null, null, null, 10, new[] { ApproverKind.GroupCFO });
        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);
        await world.As(world.Owner).Commands.SubmitAsync(contract.Id);
        Assert.Equal("CFO", Assert.Single(Steps(world, contract.Id)).RoleLabel);
    }

    [Fact]
    public async Task EntraGroup_Members_AreSynced_AsHolders_AndManualHoldersAreKept()
    {
        using var world = new TestWorld();
        var roles = world.As(world.Admin).ApproverRoles;
        const string group = "11111111-2222-3333-4444-555555555555";
        await roles.AddGroupAsync(BuiltInApproverRoles.Legal, new ApproverRoleGroupInput { GroupId = group });
        await roles.AddHolderAsync(BuiltInApproverRoles.Legal, new ApproverRoleHolderInput { UserId = world.Cfo });
        using (var db = world.NewDb())
        {
            db.Users.Single(u => u.Id == world.Deputy).ExternalId = "entra-deputy";
            db.Users.Single(u => u.Id == world.Cfo).ExternalId = "entra-cfo";
            db.SaveChanges();
        }

        var members = new List<string> { "entra-deputy" };
        var handler = new ScriptedHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            var json = url.Contains("/groups/" + group)
                ? "{\"value\":[" + string.Join(",", members.Select(m => "{\"id\":\"" + m + "\"}")) + "]}"
                : "{\"value\":[]}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        });

        async Task SyncAsync()
        {
            using var db = world.NewDb();
            var service = new GraphDirectoryService(db, new SingleClientFactory(new HttpClient(handler)), new FixedTokenProvider(), NullLogger<GraphDirectoryService>.Instance);
            await service.SyncAsync();
        }

        await SyncAsync();
        var legal = (await roles.GetAllAsync()).Single(r => r.Id == BuiltInApproverRoles.Legal);
        Assert.Equal("Entra", legal.Holders.Single(h => h.UserId == world.Deputy).Source);
        Assert.Equal("Manual", legal.Holders.Single(h => h.UserId == world.Cfo).Source);
        var synced = legal.Holders.Single(h => h.UserId == world.Deputy);
        await Assert.ThrowsAsync<ConflictException>(() => roles.RemoveHolderAsync(BuiltInApproverRoles.Legal, synced.Id!.Value));

        // Removed from the group in Entra: the synced holder goes, the manual one stays.
        members.Clear();
        await SyncAsync();
        legal = (await roles.GetAllAsync()).Single(r => r.Id == BuiltInApproverRoles.Legal);
        Assert.DoesNotContain(legal.Holders, h => h.UserId == world.Deputy);
        Assert.Contains(legal.Holders, h => h.UserId == world.Cfo && h.Source == "Manual");
    }

    [Fact]
    public async Task ABadGroupId_OrAScopeThatDoesNotFit_IsRejected()
    {
        using var world = new TestWorld();
        var roles = world.As(world.Admin).ApproverRoles;
        var bad = await Assert.ThrowsAsync<InputValidationException>(() => roles.AddGroupAsync(BuiltInApproverRoles.Legal, new ApproverRoleGroupInput { GroupId = "finance-approvers" }));
        Assert.Contains("groupId", bad.Errors.Keys);
        var scoped = await Assert.ThrowsAsync<InputValidationException>(() => roles.AddHolderAsync(BuiltInApproverRoles.DepartmentHead, new ApproverRoleHolderInput { UserId = world.Deputy }));
        Assert.Contains("scopeId", scoped.Errors.Keys);
    }

    private sealed class SingleClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;
        public SingleClientFactory(HttpClient client) => _client = client;
        public HttpClient CreateClient(string name) => _client;
    }
}
