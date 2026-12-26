using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Dip.Api.Auth;

public static class RateLimitPolicies
{
    public const string Login = "login";
    /// <summary>Calls that cost money (LLM): per user.</summary>
    public const string Llm = "llm";
    /// <summary>Expensive operations (analysis, sync, uploads): per user.</summary>
    public const string Heavy = "heavy";
}

public static class PasswordPolicy
{
    public const int MinLength = 10;

    /// <summary>Returns a user-facing error message, or null when the password is acceptable.</summary>
    public static string? Validate(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
            return $"Parola en az {MinLength} karakter olmalı.";
        var classes = 0;
        if (password.Any(char.IsUpper)) classes++;
        if (password.Any(char.IsLower)) classes++;
        if (password.Any(char.IsDigit)) classes++;
        if (password.Any(c => !char.IsLetterOrDigit(c))) classes++;
        return classes < 3 ? "Parola büyük harf, küçük harf, rakam ve sembolden en az üçünü içermeli." : null;
    }
}

public static class SecurityExtensions
{
    public const string PlaceholderJwtKey = "CHANGE_ME_dev_only_key_min_32_characters_long!";

    /// <summary>
    /// Replaces the placeholder JWT signing key with a random one persisted to appsettings.Local.json
    /// (git-ignored), so a fresh checkout never runs with a publicly known key.
    /// </summary>
    public static void EnsureJwtKey(this WebApplicationBuilder builder)
    {
        var key = builder.Configuration["Jwt:Key"];
        if (!string.IsNullOrEmpty(key) && key != PlaceholderJwtKey) return;

        var path = Path.Combine(builder.Environment.ContentRootPath, "appsettings.Local.json");
        JsonObject root;
        try
        {
            root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject();
        }
        catch (JsonException)
        {
            root = new JsonObject();
        }

        var jwt = root["Jwt"] as JsonObject ?? new JsonObject();
        if (jwt["Key"] is not JsonValue existing || existing.GetValue<string>() == PlaceholderJwtKey)
        {
            jwt["Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
            root["Jwt"] = jwt;
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        builder.Configuration.AddJsonFile(path, optional: false, reloadOnChange: false);
    }

    public static IServiceCollection AddDipRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (ctx, ct) =>
            {
                ctx.HttpContext.Response.Headers.RetryAfter = "60";
                await ctx.HttpContext.Response.WriteAsJsonAsync(new { message = "Çok fazla istek. Lütfen biraz sonra tekrar deneyin." }, ct);
            };
            // Global flood protection: 600 requests / minute per user (or per IP when anonymous).
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(ctx),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            o.AddPolicy(RateLimitPolicies.Login, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            o.AddPolicy(RateLimitPolicies.Llm, ctx => RateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(ctx),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(10), QueueLimit = 0 }));
            o.AddPolicy(RateLimitPolicies.Heavy, ctx => RateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(ctx),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(10), QueueLimit = 0 }));
        });

    private static string PartitionKey(HttpContext ctx) =>
        ctx.User.FindFirst(ClaimNames.Subject)?.Value is { } sub ? "u:" + sub : "ip:" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown");

    /// <summary>
    /// Behind a reverse proxy (nginx in Docker) the client IP comes from X-Forwarded-For; only trusted proxy networks
    /// (ReverseProxy:KnownNetworks, e.g. "172.16.0.0/12") may set it, otherwise rate limits and audit logs see the proxy.
    /// </summary>
    public static IApplicationBuilder UseDipForwardedHeaders(this WebApplication app)
    {
        var networks = app.Configuration.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? Array.Empty<string>();
        if (networks.Length == 0) return app;
        var options = new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions
        {
            ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1
        };
        options.KnownProxies.Clear();
        options.KnownNetworks.Clear();
        foreach (var n in networks)
        {
            var parts = n.Split('/');
            if (parts.Length == 2 && System.Net.IPAddress.TryParse(parts[0], out var ip) && int.TryParse(parts[1], out var bits))
                options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(ip, bits));
        }
        return app.UseForwardedHeaders(options);
    }

    /// <summary>Unhandled exceptions return a generic message with a trace id; details stay in the server log.</summary>
    public static IApplicationBuilder UseDipExceptionHandler(this IApplicationBuilder app) =>
        app.UseExceptionHandler(errorApp => errorApp.Run(async ctx =>
        {
            var feature = ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();
            var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Dip.Errors");
            // Malformed / oversized client requests (e.g. body larger than the Kestrel limit) are the client's fault:
            // answer with their own status (400/413/...) instead of 500.
            if (feature?.Error is Microsoft.AspNetCore.Http.BadHttpRequestException bad)
            {
                logger.LogWarning("Rejected bad request {TraceId} on {Path}: {Status} {Reason}", ctx.TraceIdentifier, ctx.Request.Path, bad.StatusCode, bad.Message);
                ctx.Response.StatusCode = bad.StatusCode;
                var message = bad.StatusCode == StatusCodes.Status413PayloadTooLarge ? "İstek çok büyük." : "Geçersiz istek.";
                await ctx.Response.WriteAsJsonAsync(new { message, traceId = ctx.TraceIdentifier });
                return;
            }
            if (feature?.Error != null) logger.LogError(feature.Error, "Unhandled error {TraceId} on {Path}", ctx.TraceIdentifier, ctx.Request.Path);
            ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await ctx.Response.WriteAsJsonAsync(new { message = "Beklenmeyen bir hata oluştu.", traceId = ctx.TraceIdentifier });
        }));

    /// <summary>
    /// Maps malformed / oversized requests (Kestrel's BadHttpRequestException) to their own status before they reach the request
    /// log and the exception handler, so they are logged as a single 4xx line instead of a 500 with a stack trace.
    /// </summary>
    public static IApplicationBuilder UseBadRequestMapping(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            try
            {
                await next();
            }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException bad) when (!ctx.Response.HasStarted)
            {
                ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Dip.Errors")
                    .LogWarning("Rejected bad request {TraceId} on {Path}: {Status} {Reason}", ctx.TraceIdentifier, ctx.Request.Path, bad.StatusCode, bad.Message);
                ctx.Response.Clear();
                ctx.Response.StatusCode = bad.StatusCode;
                var message = bad.StatusCode == StatusCodes.Status413PayloadTooLarge ? "İstek çok büyük." : "Geçersiz istek.";
                await ctx.Response.WriteAsJsonAsync(new { message, traceId = ctx.TraceIdentifier });
            }
        });

    /// <summary>Conservative security headers for a JSON API.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            if (!ctx.Request.Path.StartsWithSegments("/swagger"))
                h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
            await next();
        });

    /// <summary>Blocks every API call except auth endpoints while the user still has to change the password.</summary>
    public static IApplicationBuilder UsePasswordChangeGate(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            if (ctx.User.Identity?.IsAuthenticated == true &&
                ctx.User.HasClaim(ClaimNames.MustChangePassword, "true") &&
                ctx.Request.Path.StartsWithSegments("/api") &&
                !ctx.Request.Path.StartsWithSegments("/api/auth"))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { message = "Devam etmeden önce parolanızı değiştirmeniz gerekiyor.", code = "PASSWORD_CHANGE_REQUIRED" });
                return;
            }
            await next();
        });
}
