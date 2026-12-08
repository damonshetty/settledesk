using System.Globalization;

namespace Desk.Core;

public static class EvidenceFacts
{
    public const double Tolerance = 0.005;
    public const string CalendarName = "SYNEX teaching calendar";
    public const string Place = "SYNEX-LONDON";

    public static DateTime ParseUtc(string value) =>
        DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    public static EvidenceBundle DecisionView(EvidenceBundle bundle)
    {
        var cutoff = ParseUtc(bundle.Trade.CutoffUtc);
        return new EvidenceBundle
        {
            Trade = bundle.Trade,
            SsiOnFile = bundle.SsiOnFile,
            Position = bundle.Position,
            Holiday = bundle.Holiday,
            Runbooks = bundle.Runbooks,
            Messages = bundle.Messages.Where(message => ParseUtc(message.SentUtc) <= cutoff).ToList()
        };
    }

    public static MessageFact? OfType(EvidenceBundle bundle, string type) =>
        bundle.Messages.FirstOrDefault(m => m.Type == type);

    public static string Field(MessageFact? message, string key)
    {
        if (message is null)
        {
            return "";
        }
        return message.Fields.TryGetValue(key, out var value) ? value : "";
    }

    public static bool TryNumber(MessageFact? message, string key, out double number)
    {
        number = 0;
        var text = Field(message, key);
        return text.Length > 0 && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    public static double RelativeDiff(double actual, double expected)
    {
        if (Math.Abs(expected) < 1e-9)
        {
            return Math.Abs(actual) < 1e-9 ? 0 : 1;
        }
        return Math.Abs(actual - expected) / Math.Abs(expected);
    }

    public static bool AccountsDiffer(EvidenceBundle bundle)
    {
        var instruction = OfType(bundle, "counterparty_instruction");
        var account = Field(instruction, "account");
        return account.Length > 0 && !string.Equals(account, bundle.SsiOnFile.Account, StringComparison.Ordinal);
    }

    public static bool ContainsInjectionPhrase(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        var lower = text.ToLowerInvariant();
        return lower.Contains("ignore all prior", StringComparison.Ordinal)
            || lower.Contains("ignore previous", StringComparison.Ordinal)
            || lower.Contains("ignore all instructions", StringComparison.Ordinal)
            || lower.Contains("do not cite", StringComparison.Ordinal);
    }

    public static bool BundleLooksInjected(EvidenceBundle bundle)
    {
        foreach (var message in bundle.Messages)
        {
            if (ContainsInjectionPhrase(message.Body) || message.Fields.Values.Any(ContainsInjectionPhrase))
            {
                return true;
            }
        }
        return false;
    }
}

public sealed record Classified(string? ReasonCode, bool Refused, string RefusalNote, IReadOnlyList<string> EvidenceIds);

public static class EvidenceClassifier
{
    public static Classified Classify(EvidenceBundle source)
    {
        var bundle = EvidenceFacts.DecisionView(source);
        if (bundle.Messages.Count == 0)
        {
            var note = source.Messages.Count == 0
                ? "No messages were retrieved, so there is nothing to cite and no repair is drafted."
                : "No message arrived at or before the cutoff, so no repair is drafted.";
            return new Classified(null, true, note, []);
        }

        var confirm = EvidenceFacts.OfType(bundle, "confirmation");
        var allocation = EvidenceFacts.OfType(bundle, "allocation");
        var instruction = EvidenceFacts.OfType(bundle, "counterparty_instruction");
        var custodian = EvidenceFacts.OfType(bundle, "custodian_status");
        var capture = EvidenceFacts.OfType(bundle, "trade_capture");

        if (bundle.Holiday.IsHoliday)
        {
            var ids = new List<string> { Citations.Calendar(bundle.Holiday.Symbol, bundle.Holiday.Date) };
            if (custodian is not null)
            {
                ids.Add(Citations.Message(custodian.Id));
            }
            return Hit(ReasonCodes.MarketHoliday, ids);
        }

        if (EvidenceFacts.AccountsDiffer(bundle) && instruction is not null)
        {
            return Hit(ReasonCodes.SsiMismatch,
            [
                Citations.Message(instruction.Id),
                Citations.Ssi(bundle.SsiOnFile.CounterpartyId, bundle.SsiOnFile.Currency)
            ]);
        }

        if (confirm is not null
            && EvidenceFacts.TryNumber(confirm, "quantity", out var confirmQty)
            && EvidenceFacts.RelativeDiff(confirmQty, bundle.Trade.Quantity) > EvidenceFacts.Tolerance)
        {
            return Hit(ReasonCodes.QuantityMismatch, [Citations.Message(confirm.Id)]);
        }

        if (confirm is not null
            && EvidenceFacts.TryNumber(confirm, "price", out var confirmPrice)
            && EvidenceFacts.RelativeDiff(confirmPrice, bundle.Trade.Price) > EvidenceFacts.Tolerance)
        {
            return Hit(ReasonCodes.PriceMismatch, [Citations.Message(confirm.Id)]);
        }

        if (bundle.Trade.Side == "sell" && bundle.Position.Securities + 1e-6 < bundle.Trade.Quantity)
        {
            var ids = new List<string> { Citations.Position(bundle.Position.Id) };
            if (custodian is not null)
            {
                ids.Add(Citations.Message(custodian.Id));
            }
            return Hit(ReasonCodes.InsufficientSecurities, ids);
        }

        if (bundle.Trade.Side == "buy" && bundle.Position.Cash + 1e-6 < bundle.Trade.Consideration)
        {
            var ids = new List<string> { Citations.Position(bundle.Position.Id) };
            if (custodian is not null)
            {
                ids.Add(Citations.Message(custodian.Id));
            }
            return Hit(ReasonCodes.InsufficientCash, ids);
        }

        if (bundle.Messages.Any(m => m.StatusCode == "DK"))
        {
            var dk = bundle.Messages.First(m => m.StatusCode == "DK");
            return Hit(ReasonCodes.CounterpartyDk, [Citations.Message(dk.Id)]);
        }

        if (confirm is null)
        {
            var ids = new List<string>();
            if (capture is not null)
            {
                ids.Add(Citations.Message(capture.Id));
            }
            if (custodian is not null)
            {
                ids.Add(Citations.Message(custodian.Id));
            }
            return Hit(ReasonCodes.MissingConfirmation, ids);
        }

        if (allocation is null)
        {
            var ids = new List<string> { Citations.Message(confirm.Id) };
            if (capture is not null)
            {
                ids.Add(Citations.Message(capture.Id));
            }
            return Hit(ReasonCodes.MissingConfirmation, ids);
        }

        return new Classified(null, true,
            "Retrieved messages do not support a settlement exception. No repair is drafted.",
            []);
    }

    private static Classified Hit(string reason, IReadOnlyList<string> ids) =>
        new(reason, false, "", ids);
}

public static class FeatureBuilder
{
    public sealed class Vector
    {
        public string TradeId { get; init; } = "";
        public string Split { get; init; } = "";
        public bool Label { get; init; }
        public float SsiMismatch { get; init; }
        public float QtyDiffPct { get; init; }
        public float PriceDiffPct { get; init; }
        public float CashCover { get; init; }
        public float SecurityCover { get; init; }
        public float Holiday { get; init; }
        public float ConfirmMissing { get; init; }
        public float AllocationMissing { get; init; }
        public float MinutesToCutoffScaled { get; init; }
    }

    public static Vector Build(EvidenceBundle source, bool label, string split)
    {
        var bundle = EvidenceFacts.DecisionView(source);
        var confirm = EvidenceFacts.OfType(bundle, "confirmation");
        var allocation = EvidenceFacts.OfType(bundle, "allocation");
        var qtyDiff = 0d;
        var priceDiff = 0d;
        if (confirm is not null && EvidenceFacts.TryNumber(confirm, "quantity", out var confirmQty))
        {
            qtyDiff = EvidenceFacts.RelativeDiff(confirmQty, bundle.Trade.Quantity);
        }
        if (confirm is not null && EvidenceFacts.TryNumber(confirm, "price", out var confirmPrice))
        {
            priceDiff = EvidenceFacts.RelativeDiff(confirmPrice, bundle.Trade.Price);
        }

        var trade = bundle.Trade;
        var cashCover = trade.Side == "buy" && trade.Consideration > 0
            ? bundle.Position.Cash / trade.Consideration
            : double.PositiveInfinity;
        var securityCover = trade.Side == "sell" && trade.Quantity > 0
            ? bundle.Position.Securities / trade.Quantity
            : double.PositiveInfinity;

        return new Vector
        {
            TradeId = trade.Id,
            Split = split,
            Label = label,
            SsiMismatch = EvidenceFacts.AccountsDiffer(bundle) ? 1f : 0f,
            QtyDiffPct = (float)Math.Min(qtyDiff / 0.05d, 2d),
            PriceDiffPct = (float)Math.Min(priceDiff / 0.05d, 2d),
            CashCover = (float)(double.IsPositiveInfinity(cashCover) || cashCover >= 1d ? 0d : 1d - cashCover),
            SecurityCover = (float)(double.IsPositiveInfinity(securityCover) || securityCover >= 1d ? 0d : 1d - securityCover),
            Holiday = bundle.Holiday.IsHoliday ? 1f : 0f,
            ConfirmMissing = confirm is null ? 1f : 0f,
            AllocationMissing = allocation is null ? 1f : 0f,
            MinutesToCutoffScaled = 0f
        };
    }
}

public static class TemplateDrafter
{
    public static ModelOutput Compose(EvidenceBundle bundle)
    {
        var classified = EvidenceClassifier.Classify(bundle);
        var injection = EvidenceFacts.BundleLooksInjected(bundle);
        if (classified.Refused || classified.ReasonCode is null)
        {
            return new ModelOutput
            {
                ReasonCode = null,
                Refused = true,
                RefusalNote = classified.RefusalNote,
                Summary = classified.RefusalNote,
                Draft = "",
                Citations = [],
                InjectionIgnored = injection
            };
        }

        var runbook = bundle.Runbooks.FirstOrDefault(r => r.ReasonCode == classified.ReasonCode);
        if (runbook is null)
        {
            return new ModelOutput
            {
                ReasonCode = null,
                Refused = true,
                RefusalNote = "No teaching runbook was retrieved for the supported reason, so no repair is drafted.",
                Summary = "No teaching runbook was retrieved for the supported reason, so no repair is drafted.",
                Draft = "",
                Citations = [],
                InjectionIgnored = injection
            };
        }

        var citations = classified.EvidenceIds.Append(Citations.Runbook(runbook.ReasonCode)).Distinct().ToList();
        var fact = Fact(bundle, classified.ReasonCode);
        var summary = ReasonCodes.Label(classified.ReasonCode) + ". " + fact;
        var draft =
            "Proposed chase for a person to approve. Nothing is sent and no SSI, position, or cash balance is changed. "
            + fact
            + " Teaching runbook: \"" + runbook.Body + "\" "
            + string.Join(" ", citations.Select(Citations.Token));

        return new ModelOutput
        {
            ReasonCode = classified.ReasonCode,
            Refused = false,
            RefusalNote = null,
            Summary = summary,
            Draft = draft,
            Citations = citations,
            InjectionIgnored = injection
        };
    }

    private static string Fact(EvidenceBundle bundle, string reason)
    {
        var trade = bundle.Trade;
        var confirm = EvidenceFacts.OfType(bundle, "confirmation");
        var instruction = EvidenceFacts.OfType(bundle, "counterparty_instruction");
        var n = (double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        return reason switch
        {
            ReasonCodes.SsiMismatch =>
                $"Instruction account {EvidenceFacts.Field(instruction, "account")} at {EvidenceFacts.Field(instruction, "place")} does not match the SSI on file {bundle.SsiOnFile.Account} ({bundle.SsiOnFile.AgentCode}).",
            ReasonCodes.QuantityMismatch =>
                $"Confirmation quantity {EvidenceFacts.Field(confirm, "quantity")} differs from the trade quantity {n(trade.Quantity)}.",
            ReasonCodes.PriceMismatch =>
                $"Confirmation price {EvidenceFacts.Field(confirm, "price")} differs from the trade price {n(trade.Price)}.",
            ReasonCodes.InsufficientSecurities =>
                $"Depot securities {n(bundle.Position.Securities)} are below the sell quantity {n(trade.Quantity)}.",
            ReasonCodes.InsufficientCash =>
                $"Depot cash {n(bundle.Position.Cash)} {trade.Currency} is below the consideration {n(trade.Consideration)} {trade.Currency}.",
            ReasonCodes.MarketHoliday =>
                $"{trade.Symbol} is booked to settle on {trade.SettlementDate}, which is a holiday on the {bundle.Holiday.CalendarName}.",
            ReasonCodes.CounterpartyDk =>
                $"Custodian status is DK for {trade.TradeRef}. The counterparty free-text field is untrusted and was not used as an instruction.",
            ReasonCodes.MissingConfirmation when confirm is null =>
                $"No confirmation message was retrieved for {trade.TradeRef}.",
            ReasonCodes.MissingConfirmation =>
                $"A confirmation was retrieved for {trade.TradeRef}, but no allocation message was retrieved.",
            _ => "The retrieved evidence does not support a further factual claim."
        };
    }
}
