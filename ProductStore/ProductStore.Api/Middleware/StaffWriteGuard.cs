using ProductStore.Api.Services;

namespace ProductStore.Api.Middleware;

public static class StaffWriteGuard
{
    private static readonly string[] OpenWrites = ["/auth/login", "/checkout", "/hubs"];

    public static IApplicationBuilder UseStaffWriteGuard(this IApplicationBuilder app)
    {
        return app.Use(async (ctx, next) =>
        {
            var method = ctx.Request.Method;
            var isWrite = HttpMethods.IsPost(method) || HttpMethods.IsPut(method) ||
                          HttpMethods.IsDelete(method) || HttpMethods.IsPatch(method);
            var path = ctx.Request.Path;
            // Viewers can create orders and customers, but cannot change existing records.
            var viewerCreate = ctx.User.IsInRole("Viewer") && HttpMethods.IsPost(method) &&
                (string.Equals(path.Value?.TrimEnd('/'), "/commands", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(path.Value?.TrimEnd('/'), "/customers", StringComparison.OrdinalIgnoreCase));

            if (isWrite && !viewerCreate && !OpenWrites.Any(p => path.StartsWithSegments(p)))
            {
                if (ctx.User.Identity?.IsAuthenticated != true) { ctx.Response.StatusCode = 401; return; }
                if (!ctx.User.IsInRole("Owner")) { ctx.Response.StatusCode = 403; return; }
            }

            await next();

            // Tell open admin pages that something changed so their lists refresh themselves.
            if (isWrite && ctx.Response.StatusCode is >= 200 and < 300)
            {
                var first = (path.Value ?? "").Trim('/').Split('/')[0].ToLowerInvariant();
                string[] changed = first switch
                {
                    "checkout" => ["commands", "customers", "commissions"],
                    "commands" => ["commands", "commissions"],
                    "" or "auth" or "hubs" or "upload" => Array.Empty<string>(),
                    _ => [first]
                };
                if (changed.Length > 0)
                {
                    var notifier = ctx.RequestServices.GetRequiredService<AdminChangeNotifier>();
                    await notifier.NotifyAsync(changed, ctx.RequestAborted);
                }
            }
        });
    }
}
