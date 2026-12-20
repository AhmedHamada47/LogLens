using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using LogLens.Data;
#if WINDOWS
using LogLens.Desktop;
#endif
using LogLens.Services;

const int DefaultPort = 5189;

// --- Single instance check ---
var mutexName = "LogLens_SingleInstance";
using var mutex = new Mutex(true, mutexName, out bool isNewInstance);
if (!isNewInstance)
{
    OpenBrowser($"http://127.0.0.1:{DefaultPort}");
    return;
}

// --- SQLite in AppData ---
var appDataDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "LogLens");
Directory.CreateDirectory(appDataDir);
var dbPath = Path.Combine(appDataDir, "loglens.db");

// Content root = install folder, so wwwroot is found no matter which folder the app is launched from
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.Services.AddControllersWithViews(options =>
{
    options.MaxModelBindingCollectionSize = int.MaxValue;
});

// --- Bind to localhost only ---
builder.WebHost.ConfigureKestrel(options =>
{
    options.Listen(IPAddress.Loopback, DefaultPort);
    options.Limits.MaxRequestBodySize = 500L * 1024 * 1024;
    options.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(5);
    options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(5);
});

builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 500L * 1024 * 1024;
    options.ValueLengthLimit = 50 * 1024 * 1024;
    options.ValueCountLimit = 5000;
});

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));

builder.Services.AddSingleton<LogParserService>();
builder.Services.AddScoped<LogTypeService>();
builder.Services.AddMemoryCache();

builder.Services.AddResponseCompression();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();

    var conn = db.Database.GetDbConnection();
    conn.Open();
    using var cmd = conn.CreateCommand();

    cmd.CommandText = "CREATE TABLE IF NOT EXISTS SchemaVersion (Version INTEGER NOT NULL)";
    cmd.ExecuteNonQuery();

    cmd.CommandText = "SELECT COALESCE(MAX(Version), 0) FROM SchemaVersion";
    var schemaVersion = Convert.ToInt32(cmd.ExecuteScalar());

    if (schemaVersion < 1)
    {
        cmd.CommandText = @"
            CREATE INDEX IF NOT EXISTS IX_LogEntries_SessionId_Timestamp ON LogEntries(SessionId, Timestamp);
            CREATE INDEX IF NOT EXISTS IX_LogEntries_SessionId_Level ON LogEntries(SessionId, Level);
        ";
        cmd.ExecuteNonQuery();

        cmd.CommandText = "PRAGMA table_info(LogEntries)";
        bool hasCorrelationId = false;
        using (var rdr = cmd.ExecuteReader())
        {
            while (rdr.Read())
                if (rdr.GetString(1) == "CorrelationId") hasCorrelationId = true;
        }
        if (!hasCorrelationId)
        {
            cmd.CommandText = "ALTER TABLE LogEntries ADD COLUMN CorrelationId TEXT";
            cmd.ExecuteNonQuery();
        }

        cmd.CommandText = @"
            CREATE INDEX IF NOT EXISTS IX_LogEntries_SessionId_CorrelationId ON LogEntries(SessionId, CorrelationId);
        ";
        cmd.ExecuteNonQuery();

        cmd.CommandText = "INSERT INTO SchemaVersion (Version) VALUES (1)";
        cmd.ExecuteNonQuery();
    }

    if (schemaVersion < 2)
    {
        // Older versions stored an empty "[CorrelationId:]" as ":", which linked unrelated entries
        cmd.CommandText = "UPDATE LogEntries SET CorrelationId = NULL WHERE TRIM(CorrelationId, ' :') = ''";
        cmd.ExecuteNonQuery();

        cmd.CommandText = "INSERT INTO SchemaVersion (Version) VALUES (2)";
        cmd.ExecuteNonQuery();
    }

    if (schemaVersion < 3)
    {
        cmd.CommandText = "PRAGMA table_info(LogSessions)";
        bool hasDetectedFormat = false;
        using (var rdr = cmd.ExecuteReader())
        {
            while (rdr.Read())
                if (rdr.GetString(1) == "DetectedFormat") hasDetectedFormat = true;
        }
        if (!hasDetectedFormat)
        {
            cmd.CommandText = "ALTER TABLE LogSessions ADD COLUMN DetectedFormat TEXT";
            cmd.ExecuteNonQuery();
        }

        cmd.CommandText = "INSERT INTO SchemaVersion (Version) VALUES (3)";
        cmd.ExecuteNonQuery();
    }

    if (schemaVersion < 4)
    {
        // Saved log types; same columns EnsureCreated makes for a new database
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS LogTypes (
                Id INTEGER NOT NULL CONSTRAINT PK_LogTypes PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                Enabled INTEGER NOT NULL,
                DefinitionJson TEXT NOT NULL,
                SampleText TEXT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            )";
        cmd.ExecuteNonQuery();

        cmd.CommandText = "INSERT INTO SchemaVersion (Version) VALUES (4)";
        cmd.ExecuteNonQuery();
    }

    conn.Close();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}

app.UseResponseCompression();

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src https://fonts.gstatic.com; script-src 'self' 'unsafe-inline'; img-src 'self' data:;";
    await next();
});

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=604800";
    }
});
app.UseRouting();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// --- Auto-open browser after server starts ---
app.Lifetime.ApplicationStarted.Register(() =>
{
    OpenBrowser($"http://127.0.0.1:{DefaultPort}");
});

#if WINDOWS
// --- Tray icon (the app has no console window) ---
TrayIcon.Start(app.Lifetime, $"http://127.0.0.1:{DefaultPort}", OpenBrowser);
#endif

try
{
    app.Run();
}
catch (Exception ex)
{
#if WINDOWS
    TrayIcon.ShowError($"LogLens could not start.{Environment.NewLine}{Environment.NewLine}{ex.Message}");
#else
    Console.Error.WriteLine($"LogLens could not start: {ex.Message}");
#endif
}

// --- Helper ---
static void OpenBrowser(string url)
{
    try
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
    catch
    {
    }
}
