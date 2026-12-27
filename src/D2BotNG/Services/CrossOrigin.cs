using Microsoft.AspNetCore.Cors.Infrastructure;

namespace D2BotNG.Services;

/// <summary>
/// Which web pages on another origin may use the server.
///
/// The gRPC(-Web) API drives the whole manager and, with no password set, asks for nothing — so
/// a page on any other site, open in any browser on this machine or the LAN, must not reach it.
/// Only the Vite dev server (port 4200) may, and only with <c>--dev-ui</c>: in development the UI
/// it serves calls the backend directly on its own port.
///
/// The legacy D2Bot# HTTP API stays open to every origin, as D2Bot# had it: browser tools such
/// as Limedrop are hosted elsewhere and call it cross-origin, with a plain-text POST that needs
/// no preflight but whose response they can only read with an Access-Control-Allow-Origin.
///
/// Two layers, because CORS alone cannot tell the two apart reliably: a preflight carries the
/// header NAMES a request will send but not the content type's value, so a gRPC-Web request can
/// be made to preflight like a legacy one. So CORS answers by what the request looks like, and
/// <see cref="IsRefusedGrpcRequest" /> refuses the gRPC request itself, on what the browser says
/// about where it came from — which a page cannot forge.
///
/// Not covered: DNS rebinding, where a hostile name is pointed at this machine and the page is
/// then genuinely same-origin with the server. Refusing it would need a Host allow-list, which
/// would break LAN and reverse-proxy access to the app's own UI; a password closes it.
/// </summary>
public static class CrossOrigin
{
    private const int ViteDevPort = 4200;

    private static readonly string[] GrpcResponseHeaders =
        ["Grpc-Status", "Grpc-Message", "Grpc-Encoding", "Grpc-Accept-Encoding"];

    // Headers only a gRPC-Web client sends; their names show up in a preflight.
    private static readonly string[] GrpcRequestHeaders =
        ["x-grpc-web", "x-user-agent", "grpc-timeout", "x-auth-password"];

    private static readonly CorsPolicy LegacyPolicy = new CorsPolicyBuilder()
        .AllowAnyOrigin()
        .AllowAnyMethod()
        .AllowAnyHeader()
        .Build();

    private static readonly CorsPolicy DevGrpcPolicy = new CorsPolicyBuilder()
        .SetIsOriginAllowed(IsDevOrigin)
        .AllowAnyMethod()
        .AllowAnyHeader()
        .WithExposedHeaders(GrpcResponseHeaders)
        .Build();

    /// <summary>A gRPC or gRPC-Web request, by its content type.</summary>
    internal static bool IsGrpc(HttpRequest request) =>
        request.ContentType?.TrimStart().StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>A page served by the Vite dev server.</summary>
    internal static bool IsDevOrigin(string? origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Port == ViteDevPort;

    /// <summary>
    /// The CORS policy for a request: none for gRPC (the Vite dev server's under --dev-ui), any
    /// origin for everything else — the legacy API, and the UI's own files.
    /// </summary>
    internal static CorsPolicy? PolicyFor(HttpRequest request, bool devUi)
    {
        var grpc = IsPreflight(request) ? PreflightsGrpc(request) : IsGrpc(request);
        if (!grpc) return LegacyPolicy;
        return devUi ? DevGrpcPolicy : null;
    }

    /// <summary>
    /// Whether a gRPC request must be refused because a browser sent it from a page on another
    /// origin. Requests that are not from a browser (no Origin, no Sec-Fetch-Site) are left to
    /// the password, as before.
    /// </summary>
    internal static bool IsRefusedGrpcRequest(HttpRequest request, bool devUi)
    {
        if (!IsGrpc(request)) return false;

        string? origin = request.Headers.Origin;
        if (devUi && IsDevOrigin(origin)) return false;

        // Set by the browser from the page's origin and the URL it fetched, so it is right behind
        // an HTTPS reverse proxy too, whatever the proxy does to Host.
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0) return site is not ("same-origin" or "none");

        // Browsers send Sec-Fetch-Site only over HTTPS and to localhost, so plain HTTP over the LAN
        // lands here: compare the page's origin with the host the request was sent to. A plain-HTTP
        // reverse proxy therefore has to pass the original Host on.
        if (string.IsNullOrEmpty(origin)) return false;
        return !Uri.TryCreate(origin, UriKind.Absolute, out var uri)
               || !string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPreflight(HttpRequest request) =>
        HttpMethods.IsOptions(request.Method) && request.Headers.ContainsKey("Access-Control-Request-Method");

    private static bool PreflightsGrpc(HttpRequest request)
    {
        var requested = request.Headers["Access-Control-Request-Headers"].ToString();
        return requested
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(h => GrpcRequestHeaders.Contains(h, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Hands <see cref="PolicyFor" /> to the CORS middleware.</summary>
    internal sealed class PolicyProvider(bool devUi) : ICorsPolicyProvider
    {
        public Task<CorsPolicy?> GetPolicyAsync(HttpContext context, string? policyName) =>
            Task.FromResult(PolicyFor(context.Request, devUi));
    }
}
