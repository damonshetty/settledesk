using System.Reflection;
using Desk.Core;
using Desk.Mcp;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Server;

namespace Desk.Tests;

public sealed class McpReadOnlyTests
{
    [Fact]
    public void Tools_are_read_only_and_a_write_is_rejected()
    {
        var names = typeof(DeskTools)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "get_runbook", "get_ssi", "get_trade" }, names);
        foreach (var method in typeof(DeskTools).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
        {
            var attribute = method.GetCustomAttribute<McpServerToolAttribute>();
            Assert.NotNull(attribute);
            Assert.True(attribute!.ReadOnly);
            Assert.False(attribute.Destructive);
        }

        var source = RepoFiles.Read("src/Desk.Mcp/DeskTools.cs");
        Assert.DoesNotContain("INSERT", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UPDATE", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE", source, StringComparison.OrdinalIgnoreCase);

        var directory = Directory.CreateTempSubdirectory("desk-mcp");
        var path = Path.Combine(directory.FullName, "desk.db");
        using (var writing = DeskDatabase.Open(path))
        {
            writing.Migrate();
            writing.InsertBook(BookSeeder.Create());
        }
        SqliteConnection.ClearAllPools();
        using var reading = DeskDatabase.OpenReadOnly(path);
        Assert.True(reading.ReadOnly);
        var tools = new DeskTools(reading);
        var trade = tools.GetTrade("T001");
        Assert.Contains("T001", trade, StringComparison.Ordinal);
        Assert.DoesNotContain("\"label\"", trade, StringComparison.Ordinal);
        var ssi = tools.GetSsi("CP-NORTH", "GBP");
        Assert.Contains("HB-CP-NORTH-DEPOT", ssi, StringComparison.Ordinal);

        var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly };
        using var connection = new SqliteConnection(builder.ConnectionString);
        connection.Open();
        using var update = connection.CreateCommand();
        update.CommandText = "UPDATE ssis SET account = 'MUTATED' WHERE counterparty_id = 'CP-NORTH'";
        var error = Assert.Throws<SqliteException>(() => update.ExecuteNonQuery());
        Assert.Contains("readonly", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HB-CP-NORTH-DEPOT", tools.GetSsi("CP-NORTH", "GBP"), StringComparison.Ordinal);
    }

    [Fact]
    public void Api_key_is_optional_and_rejects_a_wrong_key_when_set()
    {
        Assert.True(McpAccess.Allows(null, null, null));
        Assert.True(McpAccess.Allows("", "anything", null));
        Assert.False(McpAccess.Allows("local-demo-key", null, null));
        Assert.False(McpAccess.Allows("local-demo-key", "other", "Bearer other"));
        Assert.True(McpAccess.Allows("local-demo-key", "local-demo-key", null));
        Assert.True(McpAccess.Allows("local-demo-key", null, "Bearer local-demo-key"));
        Assert.False(McpAccess.Allows("local-demo-key", null, "Bearer local-demo-key "));
    }
}
