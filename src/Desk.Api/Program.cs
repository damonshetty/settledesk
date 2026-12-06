using System.Text.Json;
using Desk.Api;
using Desk.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins("http://localhost:4200").AllowAnyHeader().AllowAnyMethod());
});
builder.Services.AddSingleton<IChatClient>(_ => ChatClientFactory.Create(builder.Configuration));
builder.Services.AddSingleton(sp =>
{
    var configured = builder.Configuration.GetConnectionString("Desk") ?? "Data Source=data/desk.db";
    var path = ResolveDatabasePath(configured, builder.Environment.ContentRootPath);
    var provider = builder.Configuration["Diagnosis:Provider"] ?? "local";
    return DeskSession.Boot(path, sp.GetRequiredService<IChatClient>(), provider);
});

var app = builder.Build();
app.Services.GetRequiredService<DeskSession>();
app.UseCors();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/api/product", (DeskSession session) => new { name = session.ProductName });
app.MapGet("/api/meta", (DeskSession session) => session.Meta());
app.MapGet("/api/queue", (DeskSession session) => session.Queue());
app.MapGet("/api/trades/{id}", (string id, DeskSession session) =>
{
    var trade = session.GetTrade(id);
    return trade is null ? Results.NotFound() : Results.Ok(trade);
});
app.MapPost("/api/trades/{id}/decisions", (string id, DecisionBody body, DeskSession session) =>
{
    try
    {
        return Results.Ok(session.Decide(id, body.Actor ?? "", body.Action ?? "", body.Draft, body.Note));
    }
    catch (DeskException ex)
    {
        return Results.Problem(ex.Message, statusCode: ex.Status);
    }
});
app.MapGet("/api/governance", (DeskSession session) => session.Governance());

app.Run();

static string ResolveDatabasePath(string connectionString, string contentRoot)
{
    var builder = new SqliteConnectionStringBuilder(connectionString);
    var source = builder.DataSource;
    if (!Path.IsPathRooted(source))
    {
        source = Path.GetFullPath(Path.Combine(contentRoot, source));
    }
    return source;
}

sealed record DecisionBody(string? Actor, string? Action, string? Draft, string? Note);
