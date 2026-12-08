using System.ComponentModel;
using System.Text.Json;
using Desk.Core;
using ModelContextProtocol.Server;

namespace Desk.Mcp;

[McpServerToolType]
public sealed class DeskTools
{
    private readonly DeskDatabase _database;

    public DeskTools(DeskDatabase database) => _database = database;

    [McpServerTool(Name = "get_trade", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Read one synthetic trade with its messages, SSI on file, depot position, and holiday flag. Does not return a ground-truth label and does not change anything.")]
    public string GetTrade([Description("Trade id, for example T001.")] string tradeId)
    {
        var bundle = _database.BuildTradeEvidence(tradeId, includeRunbooks: false);
        return bundle is null
            ? JsonSerializer.Serialize(new { error = "not_found", tradeId }, JsonOpts.Web)
            : JsonSerializer.Serialize(bundle, JsonOpts.Web);
    }

    [McpServerTool(Name = "get_ssi", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Read the standing settlement instruction on file for a fictional counterparty and currency.")]
    public string GetSsi(
        [Description("Counterparty id, for example CP-NORTH.")] string counterpartyId,
        [Description("Currency, for example GBP.")] string currency)
    {
        var ssi = _database.ReadSsi(counterpartyId, currency);
        return ssi is null
            ? JsonSerializer.Serialize(new { error = "not_found", counterpartyId, currency }, JsonOpts.Web)
            : JsonSerializer.Serialize(ssi, JsonOpts.Web);
    }

    [McpServerTool(Name = "get_runbook", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Read one teaching runbook by reason code. The text is fictional and is not a market procedure.")]
    public string GetRunbook([Description("Reason code, for example ssi_mismatch.")] string reasonCode)
    {
        var runbook = _database.ReadRunbook(reasonCode);
        return runbook is null
            ? JsonSerializer.Serialize(new { error = "not_found", reasonCode }, JsonOpts.Web)
            : JsonSerializer.Serialize(runbook, JsonOpts.Web);
    }
}
