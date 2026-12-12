namespace PersonalDashboard.Api.WorkBrief;

public static class WorkConnectionEndpoints
{
    public static RouteGroupBuilder MapWorkConnections(this RouteGroupBuilder api)
    {
        var connections = api.MapGroup("/work-brief/connections");
        connections.MapGet("", (WorkConnections service, CancellationToken ct) => service.StatusAsync(ct));
        connections.MapPost("/{source}/start", async (string source, WorkConnections service, HttpContext ctx, CancellationToken ct) =>
        {
            if (!WorkConnections.Sources.Contains(source)) return Results.NotFound();
            if (service.PublicOrigin == null) return Results.Json(new { error = "Configure the dashboard's public URL in the server environment." }, statusCode:503);
            if (!SameOrigin(ctx, service.PublicOrigin)) return Results.Json(new { error = "Open Connect on this dashboard to sign in." }, statusCode:403);
            try
            {
                var start = await service.BeginAsync(source, ct);
                var (name, options) = FlowCookie(source, service.PublicOrigin);
                ctx.Response.Cookies.Append(name, start.BrowserNonce, options);
                return Results.Ok(new { url = start.Url });
            }
            catch (WorkConnectionException e) { return Results.Json(new { error = e.Message }, statusCode:e.StatusCode); }
        });
        connections.MapGet("/{source}/callback", async (string source, WorkConnections service, HttpContext ctx, CancellationToken ct) =>
        {
            var query = ctx.Request.Query;
            var state = query["state"].ToString();
            var grantSource = WorkConnections.CallbackSource(source, state);
            if (grantSource == null) return Results.NotFound();
            var (name, options) = FlowCookie(grantSource, service.PublicOrigin);
            string result;
            try
            {
                result = await service.CompleteAsync(grantSource, state, ctx.Request.Cookies[name],
                    query["code"].ToString(), query.ContainsKey("error"), ct);
            }
            catch (WorkConnectionException) { result = "retry"; }
            // A stale or forged callback must not remove the cookie for a newer attempt.
            if (result != "retry") ctx.Response.Cookies.Delete(name, options);
            var anchor = grantSource == WorkConnections.PersonalGmail ? "personal-gmail" : "work-brief";
            return Results.Redirect($"/settings/connect?work_source={grantSource}&work_result={result}#{anchor}");
        });
        connections.MapDelete("/{source}", async (string source, WorkConnections service, HttpContext ctx, CancellationToken ct) =>
        {
            if (!WorkConnections.Sources.Contains(source)) return Results.NotFound();
            if (!SameOrigin(ctx, service.PublicOrigin)) return Results.Json(new { error = "Open Connect on this dashboard to disconnect." }, statusCode:403);
            await service.RemoveAsync(source, ct);
            var (name, options) = FlowCookie(source, service.PublicOrigin);
            ctx.Response.Cookies.Delete(name, options);
            return Results.NoContent();
        });
        return api;
    }

    private static bool SameOrigin(HttpContext ctx, string? origin) =>
        origin != null && string.Equals(ctx.Request.Headers.Origin.ToString(), origin, StringComparison.OrdinalIgnoreCase);

    private static (string Name, CookieOptions Options) FlowCookie(string source, string? origin)
    {
        var secure = origin?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true;
        var name = (secure ? "__Host-" : "") + "pd-work-flow-" + source;
        return (name, new CookieOptions {
            HttpOnly = true, Secure = secure, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromMinutes(10)
        });
    }
}
