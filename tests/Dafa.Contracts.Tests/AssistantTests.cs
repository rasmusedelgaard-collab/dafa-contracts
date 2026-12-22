using System.Text.Json;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Dafa.Contracts.Infrastructure.Providers;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Tests;

/// <summary>AI assistant, phase 1 (December 2026): access, limits, settings, audit, routing and the Azure payload.</summary>
public class AssistantTests
{
    /// <summary>A model that asks for the given functions once, then answers with a fixed text (or the digests).</summary>
    private sealed class ScriptedModel : IAssistantModel
    {
        private readonly List<AssistantToolCall> _calls;
        private readonly string? _answer;

        public ScriptedModel(string? answer, params (string Name, object Args)[] calls)
        {
            _answer = answer;
            _calls = calls.Select((c, i) => new AssistantToolCall { Id = "call-" + i, Name = c.Name, ArgumentsJson = JsonSerializer.Serialize(c.Args) }).ToList();
        }

        public List<AssistantModelRequest> Requests { get; } = new();
        public string Name => "Scripted";

        public Task<AssistantModelReply> CompleteAsync(AssistantModelRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var hasResults = request.Messages.Any(m => m.Role == "tool");
            if (!hasResults && _calls.Count > 0)
            {
                return Task.FromResult(new AssistantModelReply { ToolCalls = _calls.ToList() });
            }
            var text = _answer ?? string.Join("\n", request.Messages.Where(m => m.Role == "tool").Select(m => m.Digest));
            return Task.FromResult(new AssistantModelReply { Text = text });
        }
    }

    private static AssistantAskInput Ask(string question) => new()
    {
        Messages = new List<AssistantChatMessageDto> { new() { Role = "user", Content = question } }
    };

    private static List<string> ToolContractNos(ScriptedModel model) =>
        model.Requests[^1].Messages.Where(m => m.Role == "tool")
            .SelectMany(m => JsonDocument.Parse(m.Content).RootElement.TryGetProperty("contracts", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(c => c.GetProperty("contractNo").GetString()!).ToList()
                : new List<string>())
            .ToList();

    [Fact]
    public async Task EveryRole_GetsExactlyTheContractsTheRegisterShowsThem()
    {
        using var world = new TestWorld();
        world.AddContract();                                                     // Entity A / Purchasing, Owner
        world.AddContract(c => { c.EntityId = world.EntityB; c.DepartmentId = world.It; c.OwnerId = world.Admin; });
        world.AddContract(c => { c.DepartmentId = world.It; c.OwnerId = world.Admin; });  // Entity A / IT
        world.AddContract(c => { c.EntityId = world.EntityB; c.ResponsibleId = world.Outsider; c.OwnerId = world.Admin; c.DepartmentId = world.It; });

        foreach (var user in new[] { world.Admin, world.Owner, world.PurchasingMember, world.ItHead, world.EntityAManager, world.Outsider })
        {
            var model = new ScriptedModel(null, (AssistantTools.FindContracts, new { includeEnded = true, limit = 50 }));
            world.AssistantModel = model;
            var actor = world.As(user);

            await actor.Assistant.AskAsync(Ask("All contracts"));

            var register = await actor.Queries.ListAsync(new ContractFilter { PageSize = 200 });
            Assert.Equal(register.Items.Select(i => i.ContractNo).OrderBy(n => n), ToolContractNos(model).OrderBy(n => n));
        }
    }

    [Fact]
    public async Task AContractTheUserCannotOpen_IsNeverReturned_OrCited()
    {
        using var world = new TestWorld();
        var hidden = world.AddContract(c => { c.EntityId = world.EntityB; c.DepartmentId = world.It; c.OwnerId = world.Admin; });
        world.AssistantModel = new ScriptedModel("See " + hidden.ContractNo, (AssistantTools.GetContract, new { contractNo = hidden.ContractNo }));

        var answer = await world.As(world.Outsider).Assistant.AskAsync(Ask("Show " + hidden.ContractNo));

        Assert.Empty(answer.Citations);
        var admin = await world.As(world.Admin).Assistant.AskAsync(Ask("Show " + hidden.ContractNo));
        Assert.Equal(hidden.Id, Assert.Single(admin.Citations).ContractId);
    }

    [Fact]
    public async Task TestModeRules_AnswerANoticeQuestion_WithCitations_AndAudit()
    {
        using var world = new TestWorld();
        var soon = world.AddContract(c => c.CounterpartyName = "Nordic Steel");      // notice in 60 days
        world.AddContract(c => c.EndDate = world.Clock.Today.AddDays(400));         // notice in 310 days

        var answer = await world.As(world.Owner).Assistant.AskAsync(Ask("Which contracts have a notice deadline in the next 90 days?"));

        Assert.Equal(RuleBasedAssistantModel.ProviderName, answer.Provider);
        Assert.Contains(soon.ContractNo, answer.Answer);
        Assert.Equal(soon.Id, Assert.Single(answer.Citations).ContractId);
        using var db = world.NewDb();
        var audit = Assert.Single(db.AuditEvents.AsNoTracking().Where(e => e.Action == AssistantService.AskedAction));
        Assert.Equal(world.Owner, audit.UserId);
        Assert.Contains("notice deadline", audit.Text);
        Assert.Contains(soon.ContractNo, audit.DataJson);
    }

    [Fact]
    public async Task OverdueObligations_AreListed_OnlyForPeopleWhoCanOpenTheContract()
    {
        using var world = new TestWorld();
        var contract = world.AddContract();
        using (var db = world.NewDb())
        {
            db.Obligations.Add(new Obligation { Id = Guid.NewGuid(), ContractId = contract.Id, Description = "Send insurance certificate", DueDate = world.Clock.Today.AddDays(-3), ResponsibleId = world.Owner });
            db.Obligations.Add(new Obligation { Id = Guid.NewGuid(), ContractId = contract.Id, Description = "Annual price review", DueDate = world.Clock.Today.AddDays(30), ResponsibleId = world.Owner });
            db.SaveChanges();
        }

        var owner = await world.As(world.Owner).Assistant.AskAsync(Ask("Which obligations are overdue?"));
        Assert.Contains("Send insurance certificate", owner.Answer);
        Assert.DoesNotContain("Annual price review", owner.Answer);

        var outsider = await world.As(world.Outsider).Assistant.AskAsync(Ask("Which obligations are overdue?"));
        Assert.DoesNotContain("insurance", outsider.Answer);
        Assert.Empty(outsider.Citations);
    }

    [Fact]
    public async Task GetContract_ListsOnlyTheVersionInForce()
    {
        using var world = new TestWorld();
        var contract = world.AddContract();
        var series = Guid.NewGuid();
        using (var db = world.NewDb())
        {
            db.Documents.Add(new ContractDocument { Id = Guid.NewGuid(), ContractId = contract.Id, Name = "SLA v1.pdf", Kind = DocumentKind.Appendix, SeriesId = series, Number = 3, Title = "SLA", Version = 1, IsCurrent = false, StoreKey = "a", UploadedAt = world.Clock.UtcNow });
            db.Documents.Add(new ContractDocument { Id = Guid.NewGuid(), ContractId = contract.Id, Name = "SLA v2.pdf", Kind = DocumentKind.Appendix, SeriesId = series, Number = 3, Title = "SLA", Version = 2, IsCurrent = true, StoreKey = "b", UploadedAt = world.Clock.UtcNow });
            db.SaveChanges();
        }
        var model = new ScriptedModel(null, (AssistantTools.GetContract, new { contractNo = contract.ContractNo }));
        world.AssistantModel = model;

        await world.As(world.Owner).Assistant.AskAsync(Ask("Show " + contract.ContractNo));

        var json = JsonDocument.Parse(model.Requests[^1].Messages.Single(m => m.Role == "tool").Content).RootElement;
        var document = Assert.Single(json.GetProperty("documents").EnumerateArray());
        Assert.Equal("SLA v2.pdf", document.GetProperty("name").GetString());
        Assert.Equal(3, document.GetProperty("number").GetInt32());
    }

    [Fact]
    public async Task Totals_GroupByLegalEntity_InDkk()
    {
        using var world = new TestWorld();
        world.AddContract();
        world.AddContract(c => { c.AnnualValue = 100_000m; });
        world.AddContract(c => { c.EntityId = world.EntityB; c.AnnualValue = 50_000m; });
        world.AssistantModel = new ScriptedModel(null, (AssistantTools.PortfolioTotals, new { groupBy = "legalEntity" }));
        var model = (ScriptedModel)world.AssistantModel;

        await world.As(world.Admin).Assistant.AskAsync(Ask("Spend by entity"));

        var json = JsonDocument.Parse(model.Requests[^1].Messages.Single(m => m.Role == "tool").Content).RootElement;
        Assert.Equal(650_000m, json.GetProperty("annualValueDkk").GetDecimal());
        var first = json.GetProperty("groups")[0];
        Assert.Equal("Entity A", first.GetProperty("name").GetString());
        Assert.Equal(600_000m, first.GetProperty("annualValueDkk").GetDecimal());
    }

    [Fact]
    public async Task DailyLimit_StopsTheNextQuestion_WithA429()
    {
        using var world = new TestWorld();
        await world.As(world.Admin).Assistant.UpdateSettingsAsync(new AssistantSettingsDto { Enabled = true, DailyQuestionLimit = 2, Roles = AppSettingsStore.Roles.ToList() });
        var owner = world.As(world.Owner);

        var first = await owner.Assistant.AskAsync(Ask("What is waiting for approval?"));
        Assert.Equal(1, first.RemainingToday);
        await owner.Assistant.AskAsync(Ask("What is waiting for approval?"));
        var error = await Assert.ThrowsAsync<AppException>(() => owner.Assistant.AskAsync(Ask("What is waiting for approval?")));
        Assert.Equal(429, error.StatusCode);
        Assert.Equal(0, (await owner.Assistant.StatusAsync()).RemainingToday);

        world.Clock.AdvanceDays(1);
        Assert.Equal(2, (await world.As(world.Owner).Assistant.StatusAsync()).RemainingToday);
    }

    [Fact]
    public async Task TurnedOff_OrNotForTheRole_IsRefused()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        await admin.Assistant.UpdateSettingsAsync(new AssistantSettingsDto { Enabled = false, DailyQuestionLimit = 0, Roles = new() { "Reader" } });
        await Assert.ThrowsAsync<FeatureOffException>(() => world.As(world.Owner).Assistant.AskAsync(Ask("Hello")));

        var saved = await admin.Assistant.UpdateSettingsAsync(new AssistantSettingsDto { Enabled = true, DailyQuestionLimit = 0, Roles = new() { "approver", "Nonsense" } });
        Assert.Equal(new[] { "Approver" }, saved.Roles);
        // Outsider is a Reader only.
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.Outsider).Assistant.AskAsync(Ask("Hello")));
        var status = await world.As(world.Outsider).Assistant.StatusAsync();
        Assert.True(status.Enabled);
        Assert.False(status.Allowed);
        Assert.Null(status.RemainingToday);

        using var db = world.NewDb();
        Assert.Equal(2, db.AuditEvents.Count(e => e.Action == "settings.assistant"));
    }

    [Fact]
    public async Task AnEmptyOrTooLongQuestion_IsRejected()
    {
        using var world = new TestWorld();
        var owner = world.As(world.Owner);
        await Assert.ThrowsAsync<InputValidationException>(() => owner.Assistant.AskAsync(new AssistantAskInput()));
        await Assert.ThrowsAsync<InputValidationException>(() => owner.Assistant.AskAsync(Ask(new string('x', AssistantService.MaxQuestionLength + 1))));
    }

    [Fact]
    public async Task AFailingModel_GivesA502_AndNoAudit()
    {
        using var world = new TestWorld();
        world.AssistantModel = new FailingModel();
        await Assert.ThrowsAsync<ExternalCallException>(() => world.As(world.Owner).Assistant.AskAsync(Ask("Hello")));
        using var db = world.NewDb();
        Assert.False(db.AuditEvents.Any(e => e.Action == AssistantService.AskedAction));
    }

    private sealed class FailingModel : IAssistantModel
    {
        public string Name => "Failing";
        public Task<AssistantModelReply> CompleteAsync(AssistantModelRequest request, CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("boom");
    }

    [Theory]
    [InlineData("Which contracts have a notice deadline in the next 60 days?", AssistantTools.FindContracts, "noticeWithinDays", "60")]
    [InlineData("Hvilke aftaler kan vi opsige inden for 3 måneder?", AssistantTools.FindContracts, "noticeWithinDays", "90")]
    [InlineData("Which obligations are overdue?", AssistantTools.ListObligations, "status", "overdue")]
    [InlineData("Hvad venter på min godkendelse?", AssistantTools.ListApprovals, "scope", "mine")]
    [InlineData("What is our annual spend by department?", AssistantTools.PortfolioTotals, "groupBy", "department")]
    [InlineData("Show c-2026-0012", AssistantTools.GetContract, "contractNo", "C-2026-0012")]
    [InlineData("Contracts with Nordic Steel", AssistantTools.FindContracts, "counterparty", "Nordic Steel")]
    public void Rules_RouteQuestions(string question, string function, string argument, string value)
    {
        var call = RuleBasedAssistantModel.Route(question, new DateOnly(2026, 3, 2));
        Assert.NotNull(call);
        Assert.Equal(function, call!.Name);
        var args = JsonDocument.Parse(call.ArgumentsJson).RootElement;
        Assert.Equal(value, args.GetProperty(argument).ToString());
    }

    [Fact]
    public void Rules_GiveHelp_ForAnUnknownQuestion()
    {
        Assert.Null(RuleBasedAssistantModel.Route("What is the weather like?", new DateOnly(2026, 3, 2)));
    }

    [Fact]
    public void Cite_PrefersTheContractsTheAnswerNames_InOrder()
    {
        var a = new AssistantCitationDto { ContractId = Guid.NewGuid(), ContractNo = "C-2026-0001" };
        var b = new AssistantCitationDto { ContractId = Guid.NewGuid(), ContractNo = "C-2026-0002" };
        var c = new AssistantCitationDto { ContractId = Guid.NewGuid(), ContractNo = "C-2026-0003" };
        Assert.Equal(new[] { c, a }, AssistantService.Cite("First C-2026-0003, then C-2026-0001.", new[] { a, b, c, a }));
        Assert.Equal(new[] { a, b, c }, AssistantService.Cite("Nothing named.", new[] { a, b, c, a }));
    }

    [Fact]
    public void AzurePayload_CarriesToolsCallsAndResults_AndTheReplyParses()
    {
        var request = new AssistantModelRequest
        {
            SystemPrompt = "System",
            Tools = AssistantTools.Specs(),
            Messages =
            {
                new AssistantModelMessage { Role = "user", Content = "Q" },
                new AssistantModelMessage { Role = "assistant", ToolCalls = { new AssistantToolCall { Id = "x1", Name = "find_contracts", ArgumentsJson = "{}" } } },
                new AssistantModelMessage { Role = "tool", ToolCallId = "x1", Content = "{\"total\":0}" }
            }
        };
        var payload = AzureOpenAiAssistantModel.BuildPayload(request);
        var messages = payload["messages"]!.AsArray();
        Assert.Equal(4, messages.Count);
        Assert.Equal("x1", messages[2]!["tool_calls"]![0]!["id"]!.GetValue<string>());
        Assert.Equal("x1", messages[3]!["tool_call_id"]!.GetValue<string>());
        Assert.Equal(7, payload["tools"]!.AsArray().Count);

        using var reply = JsonDocument.Parse(
            "{\"choices\":[{\"message\":{\"content\":null,\"tool_calls\":[{\"id\":\"c9\",\"type\":\"function\",\"function\":{\"name\":\"list_approvals\",\"arguments\":\"{\\\"scope\\\":\\\"mine\\\"}\"}}]}}]}");
        var parsed = AzureOpenAiAssistantModel.ParseReply(reply.RootElement);
        Assert.Null(parsed.Text);
        var call = Assert.Single(parsed.ToolCalls);
        Assert.Equal("list_approvals", call.Name);
        Assert.Equal("{\"scope\":\"mine\"}", call.ArgumentsJson);
    }

    // ---------- phase 2: the text of the documents ----------

    private static Guid AddText(TestWorld world, Guid contractId, string name, string text, DocumentKind kind = DocumentKind.Main, bool current = true, Guid? series = null, int version = 1, int? number = null, string status = "Indexed")
    {
        var id = Guid.NewGuid();
        using var db = world.NewDb();
        db.Documents.Add(new ContractDocument { Id = id, ContractId = contractId, Name = name, Kind = kind, SeriesId = series ?? Guid.NewGuid(), Version = version, Number = number, IsCurrent = current, StoreKey = id.ToString(), UploadedAt = world.Clock.UtcNow });
        var normalized = DocumentTextIndexer.Normalize(text);
        db.DocumentTexts.Add(new DocumentText { DocumentId = id, ContractId = contractId, Text = normalized, NormalizedText = normalized.ToLowerInvariant(), Status = status, ExtractedAt = world.Clock.UtcNow });
        db.SaveChanges();
        return id;
    }

    [Fact]
    public async Task TextSearch_QuotesTheVersionInForce_OnlyFromContractsTheUserCanOpen()
    {
        using var world = new TestWorld();
        var mine = world.AddContract(c => c.CounterpartyName = "Nordic Steel");
        var hidden = world.AddContract(c => { c.EntityId = world.EntityB; c.DepartmentId = world.It; c.OwnerId = world.Admin; });
        var series = Guid.NewGuid();
        AddText(world, mine.Id, "SLA v1.pdf", "Appendix 3 SLA. The supplier's liability is capped at DKK 1,000,000.", DocumentKind.Appendix, current: false, series: series, number: 3);
        AddText(world, mine.Id, "SLA v2.pdf", "Appendix 3 SLA. The supplier's liability is capped at 12 months' fees.", DocumentKind.Appendix, current: true, series: series, version: 2, number: 3);
        AddText(world, hidden.Id, "Secret.pdf", "Hidden liability of DKK 99,000,000.");
        AddText(world, mine.Id, "Scan.pdf", "", status: "Empty");

        var answer = await world.As(world.Owner).Assistant.AskAsync(Ask("Which contracts have a liability clause?"));

        Assert.Contains("12 months' fees", answer.Answer);
        Assert.DoesNotContain("1,000,000", answer.Answer);
        Assert.DoesNotContain("99,000,000", answer.Answer);
        Assert.Contains("Appendix 03", answer.Answer);
        Assert.Contains("1 document has no readable text", answer.Answer);
        Assert.Equal(mine.Id, Assert.Single(answer.Citations).ContractId);

        var outsider = await world.As(world.Outsider).Assistant.AskAsync(Ask("Which contracts have a liability clause?"));
        Assert.DoesNotContain("liability is capped", outsider.Answer);
        Assert.Empty(outsider.Citations);
    }

    [Fact]
    public async Task ReadText_PutsTheMainDocumentFirst_AndStaysWithinTheBudget()
    {
        using var world = new TestWorld();
        var contract = world.AddContract();
        AddText(world, contract.Id, "SLA.pdf", "Appendix text " + new string('a', 40_000), DocumentKind.Appendix, number: 1);
        AddText(world, contract.Id, "Agreement.pdf", "Main agreement text.");
        var model = new ScriptedModel(null, (AssistantTools.ReadContractText, new { contractNo = contract.ContractNo }));
        world.AssistantModel = model;

        await world.As(world.Owner).Assistant.AskAsync(Ask("Summarise " + contract.ContractNo));

        var json = JsonDocument.Parse(model.Requests[^1].Messages.Single(m => m.Role == "tool").Content).RootElement;
        var documents = json.GetProperty("documents").EnumerateArray().ToList();
        Assert.StartsWith("Main document", documents[0].GetProperty("document").GetString());
        Assert.True(documents[1].GetProperty("cut").GetBoolean());
        Assert.True(documents.Sum(d => d.GetProperty("text").GetString()!.Length) <= AssistantTools.MaxReadCharacters);
    }

    [Theory]
    [InlineData("Which contracts have a liability clause?", AssistantTools.SearchContractText, "words", "liability")]
    [InlineData("Hvad står der om konventionalbod i C-2026-0003?", AssistantTools.SearchContractText, "contractNo", "C-2026-0003")]
    [InlineData("Summarise C-2026-0003", AssistantTools.ReadContractText, "contractNo", "C-2026-0003")]
    public void Rules_RouteTextQuestions(string question, string function, string argument, string value)
    {
        var call = RuleBasedAssistantModel.Route(question, new DateOnly(2026, 3, 2));
        Assert.NotNull(call);
        Assert.Equal(function, call!.Name);
        Assert.Equal(value, JsonDocument.Parse(call.ArgumentsJson).RootElement.GetProperty(argument).GetString());
    }

    [Fact]
    public void Windows_PreferThePlaceWhereMostWordsMeet()
    {
        var text = "Liability is mentioned here. " + new string('x', 2000) + " The liability cap and the indemnity are both here.";
        var windows = AssistantTools.Windows(text, text.ToLowerInvariant(), new[] { "liability", "indemnity" }, 1);
        Assert.Contains("indemnity", Assert.Single(windows));
    }
}
