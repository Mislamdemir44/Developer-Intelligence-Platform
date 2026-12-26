using System.Text;
using System.Text.Json.Serialization;
using Dip.Api.Auth;
using Dip.Api.Data;
using Dip.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Small request bodies by default; uploads opt in to larger limits per endpoint ([RequestSizeLimit]).
builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
    k.AddServerHeader = false;
});

builder.Host.UseSerilog((ctx, lc) => lc.ReadFrom.Configuration(ctx.Configuration).Enrich.FromLogContext().WriteTo.Console()
    .WriteTo.File(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "logs", "api-.log"), rollingInterval: RollingInterval.Day, shared: true));

// --- persistence ------------------------------------------------------------------------------------
builder.Services.AddDbContext<DipDbContext>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

// --- auth (JWT + RBAC) -------------------------------------------------------------------------------
builder.EnsureJwtKey();
var jwtSection = builder.Configuration.GetSection("Jwt");
builder.Services.Configure<JwtOptions>(jwtSection);
var jwt = jwtSection.Get<JwtOptions>() ?? new JwtOptions();
if (Encoding.UTF8.GetByteCount(jwt.Key) < 32)
    throw new InvalidOperationException("Jwt:Key must be at least 32 bytes long.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = jwt.Issuer,
        ValidateAudience = true,
        ValidAudience = jwt.Audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromMinutes(1),
        RoleClaimType = ClaimNames.Role,
        NameClaimType = ClaimNames.Email
    };
    // Revocation: the token's security stamp must still match the user's current stamp.
    o.Events = new JwtBearerEvents
    {
        OnTokenValidated = async ctx =>
        {
            var stamps = ctx.HttpContext.RequestServices.GetRequiredService<SecurityStampCache>();
            var sub = ctx.Principal?.FindFirst(ClaimNames.Subject)?.Value;
            var stamp = ctx.Principal?.FindFirst(ClaimNames.SecurityStamp)?.Value;
            if (!int.TryParse(sub, out var userId) || !await stamps.IsValidAsync(userId, stamp))
                ctx.Fail("Token revoked");
        }
    };
});
builder.Services.AddAuthorization(o =>
{
    o.AddPolicy(Policies.Admin, p => p.RequireRole(Roles.Admin));
    o.AddPolicy(Policies.Manager, p => p.RequireRole(Roles.Admin, Roles.Manager));
});
builder.Services.AddSingleton<JwtService>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddSingleton<SecurityStampCache>();
builder.Services.AddDipRateLimiting();
builder.Services.Configure<RepositorySourceOptions>(builder.Configuration.GetSection("Repositories"));

// --- application services -----------------------------------------------------------------------------
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<AuthorAnonymizer>();
builder.Services.AddHttpClient<AnalysisServiceClient>(c =>
{
    c.BaseAddress = new Uri(builder.Configuration["AnalysisService:BaseUrl"] ?? "http://localhost:8000");
    c.Timeout = TimeSpan.FromMinutes(30);
    c.MaxResponseContentBufferSize = 512L * 1024 * 1024; // a hostile repository cannot exhaust the API's memory
});
builder.Services.AddSingleton<AnalysisQueue>();
builder.Services.AddScoped<AnalysisPipeline>();
builder.Services.AddHostedService<AnalysisWorker>();
builder.Services.AddHostedService<RepositoryScheduler>();
builder.Services.AddScoped<CoachService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddHttpClient<GitHubClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpClient<AnthropicClient>(c => c.Timeout = TimeSpan.FromSeconds(180));
builder.Services.AddHttpClient<WakaTimeClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<IntegrationSyncTrigger>();
builder.Services.AddScoped<IntegrationSyncService>();
builder.Services.AddHostedService<IntegrationSyncWorker>();
builder.Services.AddSingleton<CodeReviewQueue>();
builder.Services.AddScoped<CodeReviewService>();
builder.Services.AddHostedService<CodeReviewWorker>();
builder.Services.AddScoped<MailSender>();
builder.Services.AddScoped<DigestService>();
builder.Services.AddHostedService<DigestWorker>();
// Keys that encrypt repository access tokens; persisted so tokens survive restarts (mount this folder in Docker).
var keysDir = builder.Configuration["DataProtection:KeysPath"] ?? Path.Combine(builder.Environment.ContentRootPath, "keys");
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("DeveloperIntelligencePlatform")
    .PersistKeysToFileSystem(new DirectoryInfo(keysDir));
if (OperatingSystem.IsWindows()) dataProtection.ProtectKeysWithDpapi(); // keys encrypted at rest with the Windows account
builder.Services.AddSingleton<RepoSecretProtector>();

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Developer Intelligence Platform API",
        Version = "v1",
        Description = "Geliştirici yetkinliğini koddan, kanıta dayalı ölçen platformun REST API'si. " +
                      "Önce **POST /api/auth/login** ile token alın, sonra sağ üstteki **Authorize** düğmesine yapıştırın. " +
                      "Her uç noktanın açıklamasında gereken yetki yazar; çalışan rolü yalnızca kendi raporuna erişir."
    });
    c.OperationFilter<SwaggerDocs>();
    c.DocumentFilter<SwaggerDocs>();
    var scheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
    };
    c.AddSecurityDefinition("Bearer", scheme);
    c.AddSecurityRequirement(new OpenApiSecurityRequirement { [scheme] = Array.Empty<string>() });
});

var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? Array.Empty<string>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins)
    .WithHeaders("Authorization", "Content-Type")
    .WithMethods("GET", "POST", "PUT", "DELETE")));

var app = builder.Build();

// --- database bootstrap -----------------------------------------------------------------------------
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DipDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await DatabaseBootstrap.MigrateAsync(db, app.Environment, logger);
            break;
        }
        catch (Exception ex) when (attempt < 10 && ex is Npgsql.NpgsqlException or System.Net.Sockets.SocketException or TimeoutException)
        {
            logger.LogWarning("Database not ready ({Message}); retrying in 3s", ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }
    await Seed.RunAsync(db, app.Configuration, logger, forcePasswordChange: !app.Environment.IsDevelopment());
}

app.UseDipForwardedHeaders();
app.UseDipExceptionHandler();
app.UseSerilogRequestLogging();
app.UseBadRequestMapping();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHsts();
}
app.UseSecurityHeaders();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UsePasswordChangeGate();
app.UseRateLimiter();
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous().WithTags("Health");

app.Run();

public partial class Program { }
