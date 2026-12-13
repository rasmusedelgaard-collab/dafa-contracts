using Dafa.Contracts.Api.Hosting;
using Dafa.Contracts.Core.Services;
using Microsoft.AspNetCore.Http;

namespace Dafa.Contracts.Tests;

// Code review 2026-12-13: item 3 (browser security headers) and item 4 (SQL sync query guard).

public class SqlQueryGuardTests
{
    [Theory]
    [InlineData("SELECT Id, Name FROM dbo.Customers")]
    [InlineData("  select * from Vendors;")]
    [InlineData("WITH x AS (SELECT 1 AS n) SELECT n FROM x")]
    [InlineData("SELECT [Update], [Delete], \"Exec\" FROM t")]
    [InlineData("SELECT 'drop; insert' AS note FROM t -- exec here\n")]
    [InlineData("SELECT /* commit; */ Description, Executive, Updated_At FROM t")]
    [InlineData("SELECT Name FROM t WHERE Name = 'O''Brien; DROP'")]
    public void ReadOnlyQueries_AreAllowed(string sql)
    {
        Assert.Null(SqlQueryGuard.Problem(sql));
        Assert.True(SyncService.IsSelect(sql));
    }

    [Theory]
    [InlineData("")]
    [InlineData("DELETE FROM t")]
    [InlineData("EXEC sp_who")]
    [InlineData("SELECT 1; DROP TABLE t")]
    [InlineData("SELECT 1 DROP TABLE t")]
    [InlineData("SELECT 1; COMMIT")]
    [InlineData("SELECT 1 COMMIT INSERT INTO t VALUES (1)")]
    [InlineData("SELECT * INTO #copy FROM t")]
    [InlineData("SELECT * FROM OPENROWSET('SQLNCLI', 'x', 'SELECT 1')")]
    [InlineData("SELECT 1 EXECUTE ('x')")]
    [InlineData("SELECT xp_cmdshell")]
    [InlineData("WITH x AS (SELECT 1 AS n) UPDATE t SET a = 1")]
    [InlineData("SELECTED")]
    public void QueriesThatCouldWrite_AreRejected(string sql)
    {
        Assert.NotNull(SqlQueryGuard.Problem(sql));
        Assert.False(SyncService.IsSelect(sql));
    }
}

public class SecurityHeadersTests
{
    [Fact]
    public void Apply_AddsFrameReferrerAndReportOnlyPolicies_AndHstsOnlyWhenHttpsIsRequired()
    {
        var plain = new HeaderDictionary();
        SecurityHeaders.Apply(plain, httpsRequired: false);
        Assert.Equal("frame-ancestors 'none'", plain["Content-Security-Policy"].ToString());
        Assert.Equal("DENY", plain["X-Frame-Options"].ToString());
        Assert.Equal("strict-origin-when-cross-origin", plain["Referrer-Policy"].ToString());
        Assert.Contains("default-src 'self'", plain["Content-Security-Policy-Report-Only"].ToString());
        Assert.False(plain.ContainsKey("Strict-Transport-Security"));

        var secure = new HeaderDictionary();
        SecurityHeaders.Apply(secure, httpsRequired: true);
        Assert.Equal(SecurityHeaders.HstsValue, secure["Strict-Transport-Security"].ToString());
    }

    [Fact]
    public void Apply_KeepsAPolicyThatAnActionSetItself()
    {
        var headers = new HeaderDictionary { ["Content-Security-Policy"] = "default-src 'none'" };
        SecurityHeaders.Apply(headers, httpsRequired: false);
        Assert.Equal("default-src 'none'", headers["Content-Security-Policy"].ToString());
    }
}

[Collection(ApiCollection.Name)]
public class SecurityHeadersApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public SecurityHeadersApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("/api/dev/config")]
    [InlineData("/api/contracts")]
    [InlineData("/api/no-such-route")]
    public async Task EveryAnswer_CarriesTheFramePolicy(string path)
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync(path);
        Assert.Equal("frame-ancestors 'none'", string.Join("", response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("DENY", string.Join("", response.Headers.GetValues("X-Frame-Options")));
        Assert.True(response.Headers.Contains("Content-Security-Policy-Report-Only"));
    }
}
