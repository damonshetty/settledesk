using System.Globalization;

namespace Desk.Core;

public sealed class DrafterOptions
{
    public decimal InputUsdPerMillion { get; init; } = 0.15m;
    public decimal OutputUsdPerMillion { get; init; } = 0.60m;
    public decimal DailyCostCapUsd { get; init; } = 1.00m;
    public decimal UnknownCallUsd { get; init; } = 0.05m;

    public static DrafterOptions Parse(
        string? inputPerMillion,
        string? outputPerMillion,
        string? dailyCap,
        string? unknownCall)
    {
        return new DrafterOptions
        {
            InputUsdPerMillion = Read(inputPerMillion, 0.15m),
            OutputUsdPerMillion = Read(outputPerMillion, 0.60m),
            DailyCostCapUsd = Read(dailyCap, 1.00m),
            UnknownCallUsd = Read(unknownCall, 0.05m)
        };
    }

    private static decimal Read(string? text, decimal fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }
}

public static class DraftCost
{
    public static decimal Estimate(
        long? inputTokens,
        long? outputTokens,
        DrafterOptions options,
        out bool usageMissing)
    {
        if (inputTokens is null && outputTokens is null)
        {
            usageMissing = true;
            return options.UnknownCallUsd;
        }
        usageMissing = false;
        var input = (inputTokens ?? 0) / 1_000_000m * options.InputUsdPerMillion;
        var output = (outputTokens ?? 0) / 1_000_000m * options.OutputUsdPerMillion;
        return input + output;
    }

    public static bool CapReached(decimal spentUsd, decimal capUsd) => spentUsd >= capUsd;
}
