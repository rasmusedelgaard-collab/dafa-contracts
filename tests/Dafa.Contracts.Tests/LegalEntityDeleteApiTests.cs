using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Dafa.Contracts.Tests;

/// <summary>DELETE admin/entities/{id} over HTTP on the demo seed.</summary>
[Collection(ApiCollection.Name)]
public class LegalEntityDeleteApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public LegalEntityDeleteApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Delete_IsForAdminsOnly_AndOnlyForEntitiesWithoutDocuments()
    {
        var admin = await _factory.LoginAsync("mette");
        var created = await (await admin.PostAsJsonAsync("/api/admin/entities", new { name = "Typo ApS", country = "DK", currency = "DKK", isActive = true }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var url = "/api/admin/entities/" + created.GetProperty("id").GetGuid();

        var owner = await _factory.LoginAsync("jonas");
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync(url)).StatusCode);

        var used = (await admin.GetFromJsonAsync<JsonElement>("/api/admin/entities")).EnumerateArray()
            .First(e => e.GetProperty("contractCount").GetInt32() > 0);
        var refused = await admin.DeleteAsync("/api/admin/entities/" + used.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("used by documents", await refused.Content.ReadAsStringAsync());
    }
}
