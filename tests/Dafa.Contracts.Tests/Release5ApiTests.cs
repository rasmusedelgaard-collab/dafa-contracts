using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Tests;

/// <summary>Release 5 over HTTP on the demo seed: routes, roles, status codes and problem types of CONTRACT_V5.</summary>
[Collection(ApiCollection.Name)]
public class Release5ApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public Release5ApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static StringContent Json(object body) =>
        new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString();

    [Fact]
    public async Task TheOutbox_WithTheHtmlOfEveryMail_IsForAdministratorsOnly_AndTheHtmlTravelsAsJson()
    {
        var messageId = Guid.NewGuid();
        await _factory.WithDbAsync(async db =>
        {
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = messageId, CreatedAt = DateTime.UtcNow, RecipientId = SeedIds.User("thomas"), RecipientEmail = "thomas@example.test",
                Kind = "Mention", Subject = "Hello <script>alert(1)</script>", Body = "A body with <b>markup</b>"
            });
            await db.SaveChangesAsync();
        });

        var admin = await _factory.LoginAsync("mette");
        var list = await admin.GetAsync("/api/admin/outbox/messages?q=Hello&pageSize=5");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var page = await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(page.GetProperty("total").GetInt32() >= 1);
        Assert.Equal("Email", page.GetProperty("items")[0].GetProperty("channel").GetString());
        // The list carries no bodies.
        Assert.False(page.GetProperty("items")[0].TryGetProperty("html", out _));

        var detail = await admin.GetAsync("/api/admin/outbox/messages/" + messageId);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal("application/json", detail.Content.Headers.ContentType!.MediaType);
        var message = await detail.Content.ReadFromJsonAsync<JsonElement>();
        var html = message.GetProperty("html").GetString()!;
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.Contains("A body with <b>markup</b>", message.GetProperty("text").GetString());
        Assert.Equal("Stored", message.GetProperty("headers").GetProperty("status").GetString());

        // Everyone else: no list, no message, no resend; and nobody without a session.
        foreach (var key in new[] { "thomas", "jonas", "lars" })
        {
            var user = await _factory.LoginAsync(key);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/admin/outbox/messages")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/admin/outbox/messages/" + messageId)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync("/api/admin/outbox/messages/" + messageId + "/resend", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/admin/audit")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/admin/audit/export")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/admin/audit/facets")).StatusCode);
        }
        var anonymous = _factory.CreateApiClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/outbox/messages/" + messageId)).StatusCode);

        var resent = await admin.PostAsync("/api/admin/outbox/messages/" + messageId + "/resend", null);
        Assert.Equal(HttpStatusCode.Created, resent.StatusCode);
        var copy = await resent.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(messageId, copy.GetProperty("resentFromId").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/admin/outbox/messages/" + Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/outbox/messages?status=Lost")).StatusCode);
    }

    [Fact]
    public async Task TheAuditLog_Filters_Facets_AndExportsCsv()
    {
        var admin = await _factory.LoginAsync("mette");
        // Something to find: rename a tag-free setting through the API.
        var settings = await admin.GetFromJsonAsync<JsonElement>("/api/admin/reminder-settings");
        var escalation = settings.GetProperty("escalationDays").GetInt32();
        var put = await admin.PutAsync("/api/admin/reminder-settings", Json(new { noticeDays = new[] { 120, 60, 30 }, escalationDays = escalation + 1, obligationDays = 14 }));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var page = await admin.GetFromJsonAsync<JsonElement>("/api/admin/audit?action=admin.reminderSettings.updated&changesOnly=true&pageSize=1");
        Assert.Equal(1, page.GetProperty("pageSize").GetInt32());
        var item = page.GetProperty("items")[0];
        Assert.Equal("Settings", item.GetProperty("area").GetString());
        Assert.Equal("Reminder settings changed", item.GetProperty("actionLabel").GetString());
        var change = item.GetProperty("changes").EnumerateArray().Single(c => c.GetProperty("field").GetString() == "escalationDays");
        Assert.Equal(escalation.ToString(), change.GetProperty("from").GetString());
        Assert.Equal((escalation + 1).ToString(), change.GetProperty("to").GetString());
        Assert.Equal("number", change.GetProperty("type").GetString());

        var byField = await admin.GetFromJsonAsync<JsonElement>("/api/admin/audit?field=escalationDays&area=Settings&area=Users");
        Assert.True(byField.GetProperty("total").GetInt32() >= 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/audit?from=01-12-2026")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/audit?userId=not-an-id")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/audit?area=Nonsense")).StatusCode);

        var facets = await admin.GetFromJsonAsync<JsonElement>("/api/admin/audit/facets");
        Assert.Contains(facets.GetProperty("actions").EnumerateArray(), a => a.GetProperty("value").GetString() == "admin.reminderSettings.updated");
        Assert.Contains(facets.GetProperty("fields").EnumerateArray(), f => f.GetProperty("value").GetString() == "escalationDays");

        var export = await admin.GetAsync("/api/admin/audit/export?action=admin.reminderSettings.updated");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Equal("text/csv", export.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("audit-log-", export.Content.Headers.ContentDisposition!.FileNameStar ?? export.Content.Headers.ContentDisposition.FileName!.Trim('"'));
        var csv = Encoding.UTF8.GetString(await export.Content.ReadAsByteArrayAsync());
        Assert.Contains("\"When\";\"User\";\"Area\";\"Action\"", csv);
        Assert.Contains("\"Escalation (days before the deadline)\";\"" + escalation + "\";\"" + (escalation + 1) + "\"", csv);
    }

    [Fact]
    public async Task DevLogin_AnswersWithTheSameMe_AsGetMe_IncludingTheCoverFields()
    {
        // The app uses the answer of dev/login as "me" after a user switch, so the two must not differ.
        foreach (var key in new[] { "mette", "thomas", "nina" })
        {
            var client = _factory.CreateApiClient();
            var login = await client.PostAsJsonAsync("/api/dev/login", new { userId = SeedIds.User(key) });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            var fromLogin = await login.Content.ReadFromJsonAsync<JsonElement>();
            var me = await client.GetFromJsonAsync<JsonElement>("/api/me");
            Assert.Equal(JsonValueKind.Array, fromLogin.GetProperty("headOfDepartmentIds").ValueKind);
            Assert.True(fromLogin.GetProperty("canManageTeamCover").ValueKind is JsonValueKind.True or JsonValueKind.False);
            var names = me.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
            Assert.Equal(names, fromLogin.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList());
            foreach (var name in names)
            {
                Assert.True(me.GetProperty(name).GetRawText() == fromLogin.GetProperty(name).GetRawText(), key + ": dev/login and me differ on " + name);
            }
        }
    }

    [Fact]
    public async Task TheLegacyHolidayCoverList_CanBeRead_ButNoLongerReplaced()
    {
        // PUT admin/holiday-cover replaced every cover without the checks of api/cover; the route is gone.
        var admin = await _factory.LoginAsync("mette");
        var before = (await admin.GetFromJsonAsync<JsonElement>("/api/admin/holiday-cover")).GetRawText();
        var put = await admin.PutAsync("/api/admin/holiday-cover", Json(new[]
        {
            // The same person as deputy and nothing else: the self-service route refuses this.
            new Dictionary<string, object?> { ["userId"] = SeedIds.User("thomas"), ["deputyId"] = SeedIds.User("thomas"), ["from"] = "2030-01-01", ["to"] = "2030-01-02" }
        }));
        Assert.True(put.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, "PUT answered " + (int)put.StatusCode);
        var emptied = await admin.PutAsync("/api/admin/holiday-cover", Json(Array.Empty<object>()));
        Assert.True(emptied.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, "PUT answered " + (int)emptied.StatusCode);
        Assert.Equal(before, (await admin.GetFromJsonAsync<JsonElement>("/api/admin/holiday-cover")).GetRawText());
    }

    [Fact]
    public async Task Cover_SelfService_OverHttp()
    {
        var thomas = await _factory.LoginAsync("thomas");
        var start = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(200);
        var firstDay = start.ToString("yyyy-MM-dd");
        var lastDay = start.AddDays(7).ToString("yyyy-MM-dd");
        var body = new Dictionary<string, object?>
        {
            ["userId"] = SeedIds.User("thomas"), ["deputyId"] = SeedIds.User("jonas"), ["from"] = firstDay, ["to"] = lastDay, ["note"] = "Holiday"
        };

        var created = await thomas.PostAsync("/api/cover", Json(body));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var cover = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = cover.GetProperty("id").GetGuid();
        Assert.Equal("Upcoming", cover.GetProperty("state").GetString());
        Assert.True(cover.GetProperty("deputyCanApprove").GetBoolean());
        Assert.True(cover.GetProperty("canEdit").GetBoolean());
        Assert.Equal(firstDay, cover.GetProperty("from").GetString());

        // The same period again: 409 cover-overlap with the existing id.
        var overlap = await thomas.PostAsync("/api/cover", Json(body));
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        var problem = await overlap.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("urn:dafa:problem:cover-overlap", problem.GetProperty("type").GetString());
        Assert.Equal(id, problem.GetProperty("existingId").GetGuid());

        // For someone else: refused. A colleague cannot change or cancel Thomas's cover either.
        var forNina = await thomas.PostAsync("/api/cover", Json(new Dictionary<string, object?> { ["userId"] = SeedIds.User("nina"), ["deputyId"] = SeedIds.User("jonas"), ["from"] = firstDay, ["to"] = lastDay }));
        Assert.Equal(HttpStatusCode.Forbidden, forNina.StatusCode);
        Assert.Equal("urn:dafa:problem:not-permitted", await ProblemTypeAsync(forNina));
        var nina = await _factory.LoginAsync("nina");
        Assert.Equal(HttpStatusCode.NotFound, (await nina.DeleteAsync("/api/cover/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nina.GetAsync("/api/cover/team")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nina.GetAsync("/api/cover?scope=all")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await nina.GetAsync("/api/cover?scope=everything")).StatusCode);

        var mine = await thomas.GetFromJsonAsync<JsonElement>("/api/cover");
        Assert.Contains(mine.EnumerateArray(), c => c.GetProperty("id").GetGuid() == id);
        // The deputy sees it under "mine" as well.
        var jonas = await _factory.LoginAsync("jonas");
        Assert.Contains((await jonas.GetFromJsonAsync<JsonElement>("/api/cover?scope=mine")).EnumerateArray(), c => c.GetProperty("id").GetGuid() == id);

        // An administrator sees all and may cancel it.
        var admin = await _factory.LoginAsync("mette");
        Assert.Contains((await admin.GetFromJsonAsync<JsonElement>("/api/cover?scope=all")).EnumerateArray(), c => c.GetProperty("id").GetGuid() == id);
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/cover/team")).GetProperty("all").GetBoolean());
        var me = await admin.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.True(me.GetProperty("canManageTeamCover").GetBoolean());
        Assert.Equal(JsonValueKind.Array, me.GetProperty("headOfDepartmentIds").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/cover/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await thomas.DeleteAsync("/api/cover/" + id)).StatusCode);
    }

    [Fact]
    public async Task TemplateFields_AreOpenToEveryUser_AndDeletingIsForDraftsOnly()
    {
        var reader = await _factory.LoginAsync("thomas");
        var catalog = await reader.GetFromJsonAsync<JsonElement>("/api/template-fields");
        var title = catalog.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("key").GetString() == "contract.title");
        Assert.Equal("{{contract.title}}", title.GetProperty("placeholder").GetString());
        Assert.Contains(title.GetProperty("aliases").EnumerateArray(), a => a.GetString() == "title");
        Assert.True(catalog.GetProperty("groups").GetArrayLength() >= 8);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateApiClient().GetAsync("/api/template-fields")).StatusCode);

        // A contract that is not a draft cannot be deleted, not even by an administrator.
        Guid activeId = Guid.Empty;
        await _factory.WithDbAsync(async db =>
        {
            activeId = await db.Contracts.AsNoTracking().Where(c => c.Status == ContractStatus.Active).Select(c => c.Id).FirstAsync();
        });
        var admin = await _factory.LoginAsync("mette");
        var refused = await admin.DeleteAsync("/api/contracts/" + activeId);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:dafa:problem:not-draft", await ProblemTypeAsync(refused));
        var detail = await admin.GetFromJsonAsync<JsonElement>("/api/contracts/" + activeId + "?peek=true");
        Assert.False(detail.GetProperty("canDelete").GetBoolean());
        Assert.Equal(JsonValueKind.Array, detail.GetProperty("activity").ValueKind);
        // Someone who cannot see the contract gets no hint about its state.
        var nina = await _factory.LoginAsync("nina");
        Assert.Equal(HttpStatusCode.Forbidden, (await nina.DeleteAsync("/api/contracts/" + activeId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync("/api/contracts/" + Guid.NewGuid())).StatusCode);

        // Home and the register know the new view and task kind.
        var home = await reader.GetFromJsonAsync<JsonElement>("/api/home");
        Assert.True(home.TryGetProperty("draftsToFinish", out _));
        var drafts = await reader.GetAsync("/api/contracts?view=myDrafts");
        Assert.Equal(HttpStatusCode.OK, drafts.StatusCode);

        // The notification preview returns the HTML e-mail; preferences never offer Teams.
        var preview = await admin.PostAsync("/api/admin/notification-settings/preview", Json(new Dictionary<string, object?> { ["event"] = "Mention", ["subject"] = "Hi <i>{{recipient.name}}</i>", ["body"] = "Text {{comment}}" }));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var rendered = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("&lt;i&gt;", rendered.GetProperty("html").GetString());
        Assert.False(string.IsNullOrWhiteSpace(rendered.GetProperty("text").GetString()));
        var preferences = await reader.GetFromJsonAsync<JsonElement>("/api/me/preferences");
        Assert.All(preferences.GetProperty("events").EnumerateArray().ToList(), e =>
        {
            Assert.False(e.GetProperty("teams").GetBoolean());
            Assert.True(e.TryGetProperty("emailAllowed", out _));
        });
        var notificationSettings = await admin.GetFromJsonAsync<JsonElement>("/api/admin/notification-settings");
        Assert.All(notificationSettings.GetProperty("events").EnumerateArray().ToList(), e =>
            Assert.DoesNotContain(e.GetProperty("channels").EnumerateArray(), c => c.GetString() == "Teams"));
    }
}
