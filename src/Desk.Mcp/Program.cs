using Desk.Core;
using Desk.Mcp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;

if (args.Contains("--stdio"))
{
    var host = Host.CreateApplicationBuilder(args);
    host.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    var path = ResolveDatabasePath(host.Configuration.GetConnectionString("Desk") ?? "Data Source=data/desk.db", host.Environment.ContentRootPath);
    host.Services.AddSingleton(_ => DeskDatabase.OpenReadOnly(path));
    host.Services.AddMcpServer()
        .WithStdioServerTransport()
        .WithTools<DeskTools>();
    await host.Build().RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
var databasePath = ResolveDatabasePath(builder.Configuration.GetConnectionString("Desk") ?? "Data Source=data/desk.db", builder.Environment.ContentRootPath);
builder.Services.AddSingleton(_ => DeskDatabase.OpenReadOnly(databasePath));
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<DeskTools>();

var app = builder.Build();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapMcp("/mcp");
app.Run();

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
