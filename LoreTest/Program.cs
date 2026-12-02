using LoreTest.Components;
using LoreTest.Components.Account;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using LoreTest.Data;
using LoreTest.Utilities;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// Optionally load secrets from Azure Key Vault when Azure:KeyVaultUri is configured
builder.Configuration.AddOptionalAzureKeyVault();

// Suppress Server response header to prevent server banner disclosure
builder.WebHost.ConfigureKestrel(serverOptions =>
{
    serverOptions.AddServerHeader = false;
});

// Configure Sentry
builder.WebHost.UseSentry(options =>
{
    var dsn = builder.Configuration["Sentry:Dsn"];
    options.Dsn = dsn;
    options.InitializeSdk = !string.IsNullOrEmpty(dsn);
    options.TracesSampleRate = 1.0;
    options.Debug = builder.Environment.IsDevelopment();
});

// JWT Configuration
var jwtSettings = builder.Configuration.GetSection("Jwt");
var secret = jwtSettings.GetValue<string>("Secret") ?? "SuperSecretKeyThatIsAtLeast32CharactersLong!";
var key = Encoding.ASCII.GetBytes(secret);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddControllers(); // Add support for API controllers

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("api-policy", httpContext =>
    {
        var ipAddress = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault() 
                        ?? httpContext.Connection.RemoteIpAddress?.ToString() 
                        ?? "anonymous";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ipAddress,
            factory: partition => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    });
});

builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.AddSingleton<IStringLocalizerFactory, DynamicLocalizerFactory>();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

var authBuilder = builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    });

authBuilder.AddIdentityCookies();
authBuilder.AddOptionalEntraId(builder.Configuration);
authBuilder.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.RequireHttpsMetadata = false;
        options.SaveToken = true;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(key),
            ValidateIssuer = true,
            ValidIssuer = jwtSettings.GetValue<string>("Issuer") ?? "LoreTestAPI",
            ValidateAudience = true,
            ValidAudience = jwtSettings.GetValue<string>("Audience") ?? "LoreTestAPIUsers",
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero
        };
    });

builder.Services.AddLoreTestDatabase(builder.Configuration);
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        
        // Lockout Settings
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<AdditionalUserClaimsPrincipalFactory>();

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();
builder.Services.AddScoped<LoreTest.Utilities.UserActivityService>();
builder.Services.AddScoped<LoreTest.Utilities.CalendarService>();
builder.Services.AddScoped<ITranslationService, MockTranslationService>();
builder.Services.AddHttpClient<LoreTest.Utilities.JiraIntegrationService>();
builder.Services.AddHttpClient<LoreTest.Utilities.AzureDevOpsIntegrationService>();
builder.Services.AddScoped<LoreTest.Utilities.IssueTrackerServiceFactory>();

// Persist Data Protection keys in ApplicationDbContext so cookies/antiforgery survive container restarts
builder.Services.AddDataProtection()
    .SetApplicationName("LoreTest");
builder.Services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(sp =>
    new ConfigureOptions<KeyManagementOptions>(options =>
    {
        options.XmlRepository = new LoreTest.Utilities.DbContextXmlRepository(
            sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>());
    }));

// Configure File Storage provider (Local disk for Standalone, AzureBlob for Azure)
var storageProvider = builder.Configuration["Storage:Provider"] ?? "Local";
if (storageProvider.Equals("AzureBlob", StringComparison.OrdinalIgnoreCase))
{
    var blobConnStr = builder.Configuration["Storage:AzureBlob:ConnectionString"];
    var blobContainer = builder.Configuration["Storage:AzureBlob:ContainerName"] ?? "bug-attachments";
    if (string.IsNullOrWhiteSpace(blobConnStr))
    {
        throw new InvalidOperationException("Storage:AzureBlob:ConnectionString must be configured when Storage:Provider is set to AzureBlob.");
    }
    builder.Services.AddHttpClient("AzureBlobStorage");
    builder.Services.AddSingleton<LoreTest.Utilities.IFileStorageService>(sp =>
        new LoreTest.Utilities.AzureBlobStorageService(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("AzureBlobStorage"),
            blobConnStr,
            blobContainer));
}
else
{
    builder.Services.AddSingleton<LoreTest.Utilities.IFileStorageService>(sp =>
    {
        var env = sp.GetRequiredService<IWebHostEnvironment>();
        var configuredRoot = builder.Configuration["Storage:Local:RootPath"];
        var rootPath = !string.IsNullOrWhiteSpace(configuredRoot)
            ? configuredRoot
            : Path.Combine(env.WebRootPath, "uploads");
        return new LoreTest.Utilities.LocalFileStorageService(rootPath, env.WebRootPath);
    });
}

// Configure Forwarded Headers when running behind cloud ingress / reverse proxy (Azure Container Apps, App Service, AWS ALB)
var behindReverseProxy = builder.Configuration.GetValue<bool>("Hosting:BehindReverseProxy");
if (behindReverseProxy)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

var app = builder.Build();

if (behindReverseProxy)
{
    app.UseForwardedHeaders();
}

// Add HTTP Security Headers middleware
app.Use(async (context, next) =>
{
    context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
    context.Response.Headers.TryAdd("X-Frame-Options", "DENY");
    context.Response.Headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
    context.Response.Headers.TryAdd("Permissions-Policy", "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()");
    context.Response.Headers.TryAdd("X-Permitted-Cross-Domain-Policies", "none");

    await next();
});

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[DIAGNOSTIC EXCEPTION]: {ex.GetType().FullName}: {ex.Message}");
        Console.WriteLine(ex.StackTrace);
        throw;
    }
});

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
if (!builder.Configuration.GetValue<bool>("Hosting:DisableHttpsRedirection"))
{
    app.UseHttpsRedirection();
}

var supportedCultures = new[] { "en", "fr", "de", "es" };
var localizationOptions = new RequestLocalizationOptions()
    .SetDefaultCulture(supportedCultures[0])
    .AddSupportedCultures(supportedCultures)
    .AddSupportedUICultures(supportedCultures);

app.UseRequestLocalization(localizationOptions);

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.UseWhen(context => !context.Request.Path.StartsWithSegments("/api"), appBuilder =>
{
    appBuilder.UseAntiforgery();
});

app.MapStaticAssets();
app.MapRazorComponents<global::LoreTest.Components.App>()
    .AddInteractiveServerRenderMode();

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();

app.MapControllers().DisableAntiforgery();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous();

app.MapPost("/Culture/SetCulture", ([FromForm] string culture, [FromForm] string returnUrl, HttpContext httpContext) =>
{
    if (culture != null)
    {
        httpContext.Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
            new CookieOptions
            {
                Expires = DateTimeOffset.UtcNow.AddYears(1),
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax
            }
        );
    }

    return Results.LocalRedirect(returnUrl ?? "/");
});

// Apply migrations and seed data on startup with retries to wait for the database
for (int i = 0; i < 10; i++)
{
    try
    {
        using (var scope = app.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            dbContext.Database.Migrate();
            await LoreTest.Utilities.LocalizationSeeder.SeedAsync(app.Services);
        }
        Console.WriteLine("Database migrations and seeding applied successfully.");
        break;
    }
    catch (Exception ex)
    {
        if (i == 9)
        {
            Console.WriteLine("Could not connect to the database after 10 attempts.");
            throw;
        }
        Console.WriteLine($"Database not ready yet... retrying ({i + 1}/10). Error: {ex.Message}");
        Thread.Sleep(5000); // Wait 5 seconds
    }
}

app.Run();
