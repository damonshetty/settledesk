using Microsoft.Extensions.AI;

namespace Desk.Core;

public sealed record DraftSelection(
    GuardedDraft Shown,
    string DraftSource,
    string? FallbackReason,
    long? InputTokens,
    long? OutputTokens,
    decimal EstimatedUsd,
    bool UsageMissing,
    bool CalledModel);

public static class Drafter
{
    public static DraftSelection Select(
        EvidenceBundle bundle,
        IChatClient hosted,
        bool callHosted,
        string hostedProvider,
        string systemPrompt,
        IReadOnlyList<string> banned,
        decimal spentTodayUsd,
        DrafterOptions options)
    {
        var template = GuardTemplate(bundle, banned);
        if (!callHosted)
        {
            return new DraftSelection(template, "template", "not_promoted", null, null, 0m, false, false);
        }
        if (DraftCost.CapReached(spentTodayUsd, options.DailyCostCapUsd))
        {
            return new DraftSelection(template, "template", "daily_cost_cap", null, null, 0m, false, false);
        }

        var outcome = DiagnosisPipeline.Run(bundle, hosted, systemPrompt, banned);
        var estimated = DraftCost.Estimate(outcome.InputTokens, outcome.OutputTokens, options, out var usageMissing);
        var kept = outcome.Draft.Status is GuardStatus.Accepted or GuardStatus.Refused;
        if (!kept)
        {
            return new DraftSelection(
                template,
                "template",
                "guard:" + outcome.Draft.Status,
                outcome.InputTokens,
                outcome.OutputTokens,
                estimated,
                usageMissing,
                true);
        }
        return new DraftSelection(
            outcome.Draft,
            hostedProvider,
            null,
            outcome.InputTokens,
            outcome.OutputTokens,
            estimated,
            usageMissing,
            true);
    }

    public static GuardedDraft GuardTemplate(EvidenceBundle bundle, IReadOnlyList<string> banned)
    {
        var output = TemplateDrafter.Compose(bundle);
        return CitationGuard.Apply(
            output,
            Citations.RetrievedIds(bundle),
            banned,
            EvidenceFacts.BundleLooksInjected(bundle),
            EvidenceSource.Text(bundle));
    }
}

public static class EvidenceSource
{
    public static string Text(EvidenceBundle bundle) => System.Text.Json.JsonSerializer.Serialize(bundle, JsonOpts.Web);
}
