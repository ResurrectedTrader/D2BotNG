using D2BotNG.Services;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace D2BotNG.Tests.Services;

/// <summary>
/// CORS used to allow any origin for everything, so — with no password set — any web page open in
/// a browser could drive the gRPC API. gRPC is now refused to pages on other origins (except the
/// Vite dev server under --dev-ui), while the legacy D2Bot# API stays open to every origin for
/// browser tools such as Limedrop.
/// </summary>
public class CrossOriginTests
{
    private const string GrpcWeb = "application/grpc-web+proto";

    private static HttpRequest Request(
        string method = "POST",
        string? contentType = GrpcWeb,
        string? origin = null,
        string? secFetchSite = null,
        string host = "localhost:5000",
        string? preflightHeaders = null)
    {
        var request = new DefaultHttpContext().Request;
        request.Method = method;
        request.Host = new HostString(host);
        request.ContentType = contentType;
        if (origin != null) request.Headers.Origin = origin;
        if (secFetchSite != null) request.Headers["Sec-Fetch-Site"] = secFetchSite;
        if (preflightHeaders != null)
        {
            request.Headers["Access-Control-Request-Method"] = "POST";
            request.Headers["Access-Control-Request-Headers"] = preflightHeaders;
        }

        return request;
    }

    // --- The request itself ---------------------------------------------------------------

    [Theory]
    [InlineData("cross-site", "https://evil.example")]
    [InlineData("same-site", "http://localhost:8080")]
    [InlineData("cross-site", "http://localhost:4200")] // the dev origin, without --dev-ui
    public void GrpcFromAnotherOriginIsRefused(string site, string origin)
    {
        Assert.True(CrossOrigin.IsRefusedGrpcRequest(Request(origin: origin, secFetchSite: site), devUi: false));
    }

    [Fact]
    public void GrpcFromAnotherOriginIsRefusedOverPlainHttpToo()
    {
        Assert.True(CrossOrigin.IsRefusedGrpcRequest(Request(origin: "https://evil.example"), devUi: false));
        Assert.True(CrossOrigin.IsRefusedGrpcRequest(Request(origin: "null"), devUi: false));
    }

    [Fact]
    public void TheAppsOwnUiIsAllowedLocallyOnTheLanAndBehindAProxy()
    {
        Assert.False(CrossOrigin.IsRefusedGrpcRequest(
            Request(origin: "http://localhost:5000", secFetchSite: "same-origin"), devUi: false));
        Assert.False(CrossOrigin.IsRefusedGrpcRequest(
            Request(origin: "https://bots.example", secFetchSite: "same-origin", host: "bots.example"),
            devUi: false));
        // An HTTPS reverse proxy that rewrites Host to the upstream: the browser still says same-origin.
        Assert.False(CrossOrigin.IsRefusedGrpcRequest(
            Request(origin: "https://bots.example", secFetchSite: "same-origin", host: "127.0.0.1:5000"),
            devUi: false));
        // Plain HTTP over the LAN, where browsers send no Sec-Fetch-Site: same origin by Host.
        Assert.False(CrossOrigin.IsRefusedGrpcRequest(
            Request(origin: "http://192.168.1.20:5000", host: "192.168.1.20:5000"), devUi: false));
    }

    [Fact]
    public void NonBrowserClientsAreLeftToThePassword()
    {
        Assert.False(CrossOrigin.IsRefusedGrpcRequest(Request(contentType: "application/grpc"), devUi: false));
    }

    [Theory]
    [InlineData("http://localhost:4200", "same-site")]
    [InlineData("http://192.168.1.20:4200", "cross-site")]
    public void TheViteDevServerIsAllowedUnderDevUi(string origin, string site)
    {
        Assert.False(CrossOrigin.IsRefusedGrpcRequest(Request(origin: origin, secFetchSite: site), devUi: true));
        Assert.True(CrossOrigin.IsRefusedGrpcRequest(
            Request(origin: "https://evil.example", secFetchSite: "cross-site"), devUi: true));
    }

    [Fact]
    public void LegacyRequestsAreNotRefused()
    {
        Assert.False(CrossOrigin.IsRefusedGrpcRequest(
            Request(contentType: "text/plain", origin: "https://limedrop.org", secFetchSite: "cross-site"),
            devUi: false));
    }

    // --- CORS ------------------------------------------------------------------------------

    [Fact]
    public void LegacyRequestsAreOpenToEveryOrigin()
    {
        var policy = CrossOrigin.PolicyFor(Request(contentType: "text/plain", origin: "https://limedrop.org"), devUi: false);

        Assert.NotNull(policy);
        Assert.True(policy.AllowAnyOrigin);

        var preflight = CrossOrigin.PolicyFor(
            Request(method: "OPTIONS", contentType: null, preflightHeaders: "content-type"), devUi: false);
        Assert.True(preflight!.AllowAnyOrigin);
    }

    [Fact]
    public void GrpcHasNoCorsPolicyWithoutDevUi()
    {
        Assert.Null(CrossOrigin.PolicyFor(Request(origin: "https://evil.example"), devUi: false));
        Assert.Null(CrossOrigin.PolicyFor(
            Request(method: "OPTIONS", contentType: null, preflightHeaders: "content-type,x-grpc-web,x-user-agent"),
            devUi: false));
    }

    [Fact]
    public void GrpcIsOpenOnlyToTheViteDevServerUnderDevUi()
    {
        var policy = CrossOrigin.PolicyFor(Request(origin: "http://localhost:4200"), devUi: true);

        Assert.NotNull(policy);
        Assert.False(policy.AllowAnyOrigin);
        Assert.True(policy.IsOriginAllowed("http://localhost:4200"));
        Assert.True(policy.IsOriginAllowed("http://192.168.1.20:4200"));
        Assert.False(policy.IsOriginAllowed("https://evil.example"));
        Assert.Contains("Grpc-Status", policy.ExposedHeaders);
    }
}
