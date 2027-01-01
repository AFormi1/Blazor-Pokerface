using Microsoft.AspNetCore.HttpOverrides;
using Pokerface.Extensions;
using Pokerface.Pages;
using Pokerface.Services;
using Pokerface.Services.DB;

var builder = WebApplication.CreateBuilder(args);

// Fallback for command-line args
builder.Configuration.AddCommandLine(args);

// DB path must come from startup arguments
var dbPath = builder.Configuration["DB_PATH"] ?? throw new InvalidOperationException("DB_PATH is missing");

// Services
builder.Services.AddHttpContextAccessor();
builder.Services.AddClientRateLimits();

// Add Razor Components (Blazor Server)
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options => options.DisconnectedCircuitMaxRetained = 50);

// Database service
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    return new BaseDataBase("Table.db", dbPath);
});

// Other services
builder.Services.AddSingleton<DbTableService>();
builder.Services.AddSingleton<TablePasswordService>();
builder.Services.AddSingleton<TableService>();
builder.Services.AddSingleton<GameSessionService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHostedService<AbandonedPlayerCleanupService>();

var app = builder.Build();

// Initialize databases during startup
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var tableDB = services.GetRequiredService<DbTableService>();
    tableDB.Init().Wait();
}

// Middleware pipeline
// Behind nginx: without this all visitors would share one address and thus one rate limit
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});

// The path base must be stripped first, so static files and the error page resolve under the prefix.
var pathBase = builder.Configuration["PATH_BASE"];
if (!string.IsNullOrEmpty(pathBase))
{
    app.UsePathBase(pathBase);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
