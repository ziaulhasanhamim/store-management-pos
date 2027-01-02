using POSApp.Endpoints;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using POSApp.Components;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Security;
using POSApp.Services;

var builder = WebApplication.CreateBuilder(args);

var appSettingsProvider = new AppSettingsConfigurationProvider();
((IConfigurationBuilder)builder.Configuration).Add(new AppSettingsConfigurationSource(appSettingsProvider));
builder.Services.AddSingleton(appSettingsProvider);

// Resolve the final host configuration when the context is created. Test hosts
// and deployment providers can supply configuration after CreateBuilder returns.
builder.Services.AddDbContextPool<AppDbContext>((services, options) =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    var rawConnectionString = configuration["DB_URL"] ?? configuration["DATABASE_URL"]
        ?? configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("Set DB_URL, DATABASE_URL or ConnectionStrings:DefaultConnection to your PostgreSQL connection string.");
    options.UseNpgsql(Program.NormalizePostgresConnectionString(rawConnectionString));
});

builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

builder.Services.AddAuthentication(o =>
    {
        o.DefaultScheme = IdentityConstants.ApplicationScheme;
        o.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();
builder.Services.ConfigureApplicationCookie(o =>
    {
        o.LoginPath = "/account/login";
        o.AccessDeniedPath = "/account/access-denied";
        o.ExpireTimeSpan = TimeSpan.FromDays(365);
        o.SlidingExpiration = true;
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Events.OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                ctx.Response.StatusCode = 401;
            }
            else
            {
                ctx.Response.Redirect(ctx.RedirectUri);
            }
            return Task.CompletedTask;
        };
        o.Events.OnRedirectToAccessDenied = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                ctx.Response.StatusCode = 403;
            }
            else
            {
                ctx.Response.Redirect(ctx.RedirectUri);
            }
            return Task.CompletedTask;
        };
    });

builder.Services.AddIdentityCore<User>(o =>
    {
        // Accounts sign in with usernames; an email address is optional.
        o.User.RequireUniqueEmail = false;
        o.Password.RequiredLength = 8;
        o.Password.RequireDigit = true;
        o.Password.RequireUppercase = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole<int>>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddHttpContextAccessor();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});

builder.Services.AddPosAuthorization();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddPosIdentityValidation();
builder.Services.AddScoped<UserAdministration>();
builder.Services.AddSingleton<PasswordChangeTracker>();
builder.Services.AddSingleton<MobileAuthCodeStore>();
builder.Services.AddInventoryUi();
builder.Services.AddHostedService<ImportWorker>();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});
app.UseResponseCompression();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseHttpsRedirection();
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/api"),
    branch => branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
var passwordChangeTracker = app.Services.GetRequiredService<PasswordChangeTracker>();
app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method)
        && context.User.Identity?.IsAuthenticated == true
        && !context.Request.Path.StartsWithSegments("/account")
        && !context.Request.Path.StartsWithSegments("/api")
        && !context.Request.Path.StartsWithSegments("/_blazor")
        && !context.Request.Path.StartsWithSegments("/_framework")
        && !context.Request.Path.Value!.Contains('.'))
    {
        var userIdStr = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (int.TryParse(userIdStr, out var uid))
        {
            var db = context.RequestServices.GetRequiredService<AppDbContext>();
            var mustChange = await passwordChangeTracker.MustChangePasswordAsync(uid, db, context.RequestAborted);

            if (mustChange)
            {
                var pathAndQuery = context.Request.Path + context.Request.QueryString;
                var returnUrl = Uri.EscapeDataString(pathAndQuery);
                context.Response.Redirect($"/account/change-password?returnUrl={returnUrl}");
                return;
            }
        }
    }
    await next(context);
});
app.Use(async (context, next) =>
{
    var previousZone = BusinessTime.AmbientZone;
    try
    {
        BusinessTime.AmbientZone = BusinessTime.ResolveUserTimeZone(context, app.Configuration).Zone;
        await next(context);
    }
    finally
    {
        BusinessTime.AmbientZone = previousZone;
    }
});

app.UseMiddleware<ReportLocationDefaults>();

app.MapHealthChecks("/health");
app.MapGet("/account/mobile-login", AuthEndpoints.MobileLoginAsync).RequireAuthorization();
app.MapGroup("/api/inventory").MapInventoryEndpoints();
app.MapGroup("/api/sales").MapSalesEndpoints();
app.MapGroup("/api/finance").MapFinanceEndpoints();
app.MapGroup("/api/finance/clearing").MapPaymentClearingEndpoints();
app.MapGroup("/api/delivery/clearing").MapDeliveryClearingEndpoints();
app.MapGroup("/api/entries").MapMoneyEntryEndpoints();
app.MapGroup("/api/imports").MapImportEndpoints();
app.MapGroup("/api/drafts").MapDraftEndpoints();
app.MapGroup("/api/reports").MapReportEndpoints();
app.MapGroup("/api/auth").MapAuthEndpoints();
app.MapGroup("/api/dashboard").MapDashboardEndpoints();
app.MapGroup("/api/catalog").MapCatalogEndpoints();
app.MapGroup("/api/customers").MapCustomerEndpoints();
app.MapGroup("/api/suppliers").MapSupplierDirectoryEndpoints();
app.MapGroup("/api/admin").MapAdminEndpoints();
// Public CSS, JavaScript and Auto's WebAssembly downloads don't need cookie validation.
app.MapStaticAssets().ShortCircuit();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(POSApp.Client._Imports).Assembly);

if (app.Configuration.GetValue("AutoMigrate", false) ||
    string.Equals(Environment.GetEnvironmentVariable("AUTO_MIGRATE"), "true", StringComparison.OrdinalIgnoreCase))
{
    await using var migrationScope = app.Services.CreateAsyncScope();
    var dbContext = migrationScope.ServiceProvider.GetRequiredService<AppDbContext>();
    await dbContext.Database.MigrateAsync();
}

await appSettingsProvider.LoadFromDatabaseAsync(app.Services);

await AdminSeeder.SeedAsync(app.Services, app.Configuration);
// Historical corrections require an explicit maintenance run and a verified backup.
if (app.Configuration.GetValue("Maintenance:RepairMovementTimestamps", false))
{
    await MovementTimestampRepair.RepairAsync(app.Services, app.Configuration);
}

if (app.Environment.IsDevelopment())
{
    await DevelopmentDataSeeder.SeedAsync(app.Services, app.Environment, app.Configuration);
}

app.Run();

public partial class Program
{
    public static string NormalizePostgresConnectionString(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return connectionString;
        if (connectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            connectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(connectionString);
            var userInfo = uri.UserInfo.Split(':', 2);
            var username = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : "";
            var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "";
            var database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
            var port = uri.Port > 0 ? uri.Port : 5432;

            var npgsqlBuilder = new Npgsql.NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = port,
                Database = database,
                Username = username,
                Password = password,
                SslMode = Npgsql.SslMode.Require,
                MaxPoolSize = 8,
                MinPoolSize = 0,
                ConnectionIdleLifetime = 15
            };

            if (!string.IsNullOrEmpty(uri.Query))
            {
                var queryParams = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
                foreach (var param in queryParams)
                {
                    var parts = param.Split('=', 2);
                    var key = Uri.UnescapeDataString(parts[0]).Trim();
                    var val = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]).Trim() : "";
                    try
                    {
                        npgsqlBuilder[key] = val;
                    }
                    catch
                    {
                        // Ignore unrecognized query parameters
                    }
                }
            }

            return npgsqlBuilder.ConnectionString;
        }
        return connectionString;
    }
}
