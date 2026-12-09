namespace Desk.Core;

public static class PromotionRule
{
    public static bool IsPromoted(ScorecardReport scorecard, IEnumerable<GovernanceRow> log, string provider, string promptId)
    {
        var row = scorecard.Providers.FirstOrDefault(item => item.Id == provider);
        if (row is not { Status: "ran", BeatsTemplate: true, GatePass: true })
        {
            return false;
        }
        if (!string.Equals(row.PromptId, promptId, StringComparison.Ordinal))
        {
            return false;
        }
        var decision = LatestDecision(log, provider, promptId);
        return decision?.Action == "promoted";
    }

    public static GovernanceRow? LatestDecision(IEnumerable<GovernanceRow> log, string provider, string promptId)
    {
        return log
            .Where(row => row.Action is "promoted" or "not_promoted" or "rejected")
            .Where(row => string.Equals(row.Provider, provider, StringComparison.Ordinal)
                || string.Equals(row.PromptVersion, promptId, StringComparison.Ordinal))
            .OrderByDescending(row => row.Id)
            .FirstOrDefault();
    }
}
