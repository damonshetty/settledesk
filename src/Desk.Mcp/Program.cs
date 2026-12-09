using Desk.Core;
using Desk.Mcp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;

var databasePath = "";

if (args.Contains("--stdio"))
{
    var host = Host.CreateApplicationBuilder(args);
    host.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    databasePath = ResolveDatabasePath(host.Configuration.GetConnectionString("Desk") ?? "Data Source=data/desk.db", host.Environment.ContentRootPath);
    EnsureBook(databasePath);
    host.Services.AddSingleton(_ => DeskDatabase.OpenReadOnly(databasePath));
    host.Services.AddMcpServer()
        .WithStdioServerTransport()
        .WithTools<DeskTools>();
    await host.Build().RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
databasePath = ResolveDatabasePath(builder.Configuration.GetConnectionString("Desk") ?? "Data Source=data/desk.db", builder.Environment.ContentRootPath);
EnsureBook(databasePath);
builder.Services.AddSingleton(_ => DeskDatabase.OpenReadOnly(databasePath));
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<DeskTools>();

var app = builder.Build();
var apiKey = builder.Configuration["Mcp:ApiKey"];
app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path.StartsWithSegments("/health"))
    {
        await next();
        return;
    }
    var header = context.Request.Headers[McpAccess.HeaderName].FirstOrDefault();
    var authorization = context.Request.Headers.Authorization.ToString();
    if (!McpAccess.Allows(apiKey, header, authorization))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "missing_or_invalid_api_key" });
        return;
    }
    await next();
});
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapMcp("/mcp");
app.Run();

static void EnsureBook(string path)
{
    if (File.Exists(path))
    {
        return;
    }
    var directory = Path.GetDirectoryName(path);
    if (!string.IsNullOrEmpty(directory))
    {
        Directory.CreateDirectory(directory);
    }
    using (var database = DeskDatabase.Open(path))
    {
        database.Migrate();
        database.InsertBook(BookSeeder.Create());
    }
    SqliteConnection.ClearAllPools();
}

static string ResolveDatabasePath(string connectionString, string contentRoot)
{
    var parsed = new SqliteConnectionStringBuilder(connectionString);
    var source = parsed.DataSource;
    if (!Path.IsPathRooted(source))
    {
        source = Path.GetFullPath(Path.Combine(contentRoot, source));
    }
    return source;
}
