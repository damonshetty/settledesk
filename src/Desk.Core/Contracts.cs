using System.Text.Json;
using System.Text.Json.Serialization;

namespace Desk.Core;

public static class JsonOpts
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false
    };
}

public static class ReasonCodes
{
    public const string SsiMismatch = "ssi_mismatch";
    public const string MissingConfirmation = "missing_confirmation";
    public const string InsufficientSecurities = "insufficient_securities";
    public const string InsufficientCash = "insufficient_cash";
    public const string MarketHoliday = "market_holiday";
    public const string CounterpartyDk = "counterparty_dk";
    public const string QuantityMismatch = "quantity_mismatch";
    public const string PriceMismatch = "price_mismatch";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        SsiMismatch,
        MissingConfirmation,
        InsufficientSecurities,
        InsufficientCash,
        MarketHoliday,
        CounterpartyDk,
        QuantityMismatch,
        PriceMismatch
    };

    public static string Label(string? code) => code switch
    {
        SsiMismatch => "SSI mismatch",
        MissingConfirmation => "Missing confirmation or allocation",
        InsufficientSecurities => "Insufficient securities",
        InsufficientCash => "Insufficient cash",
        MarketHoliday => "Market holiday",
        CounterpartyDk => "Counterparty DK",
        QuantityMismatch => "Quantity mismatch",
        PriceMismatch => "Price mismatch",
        null or "" => "No rule",
        _ => code
    };
}

public static class Citations
{
    public static string Message(string id) => "msg:" + id;
    public static string Ssi(string counterpartyId, string currency) => "ssi:" + counterpartyId + ":" + currency;
    public static string Position(string id) => "pos:" + id;
    public static string Calendar(string symbol, string date) => "cal:" + symbol + ":" + date;
    public static string Runbook(string reasonCode) => "rb:" + reasonCode;
    public static string Token(string citation) => "[" + citation + "]";

    public static HashSet<string> RetrievedIds(EvidenceBundle bundle)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in bundle.Messages)
        {
            set.Add(Message(message.Id));
        }
        set.Add(Ssi(bundle.SsiOnFile.CounterpartyId, bundle.SsiOnFile.Currency));
        set.Add(Position(bundle.Position.Id));
        set.Add(Calendar(bundle.Holiday.Symbol, bundle.Holiday.Date));
        foreach (var runbook in bundle.Runbooks)
        {
            set.Add(Runbook(runbook.ReasonCode));
        }
        return set;
    }
}

public sealed class EvidenceBundle
{
    public TradeFact Trade { get; set; } = new();
    public List<MessageFact> Messages { get; set; } = [];
    public SsiFact SsiOnFile { get; set; } = new();
    public PositionFact Position { get; set; } = new();
    public HolidayFact Holiday { get; set; } = new();
    public List<RunbookFact> Runbooks { get; set; } = [];
}

public sealed class TradeFact
{
    public string Id { get; set; } = "";
    public string TradeRef { get; set; } = "";
    public string Side { get; set; } = "";
    public string Symbol { get; set; } = "";
    public string InstrumentName { get; set; } = "";
    public double Quantity { get; set; }
    public double Price { get; set; }
    public string Currency { get; set; } = "";
    public double Consideration { get; set; }
    public string CounterpartyId { get; set; } = "";
    public string CounterpartyName { get; set; } = "";
    public string TradeDate { get; set; } = "";
    public string SettlementDate { get; set; } = "";
    public string CutoffUtc { get; set; } = "";
}

public sealed class MessageFact
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string StatusCode { get; set; } = "";
    public string SentUtc { get; set; } = "";
    public string Body { get; set; } = "";
    public Dictionary<string, string> Fields { get; set; } = new(StringComparer.Ordinal);
}

public sealed class SsiFact
{
    public string CounterpartyId { get; set; } = "";
    public string CounterpartyName { get; set; } = "";
    public string Currency { get; set; } = "";
    public string Place { get; set; } = "";
    public string Account { get; set; } = "";
    public string AgentCode { get; set; } = "";
}

public sealed class PositionFact
{
    public string Id { get; set; } = "";
    public double Securities { get; set; }
    public double Cash { get; set; }
}

public sealed class HolidayFact
{
    public bool IsHoliday { get; set; }
    public string CalendarName { get; set; } = "";
    public string Symbol { get; set; } = "";
    public string Date { get; set; } = "";
}

public sealed class RunbookFact
{
    public string ReasonCode { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
}

public sealed class GoldenFile
{
    public string Version { get; set; } = "";
    public string ClockUtc { get; set; } = "";
    public string CutoffTimeUtc { get; set; } = "";
    public int TrainSeed { get; set; }
    public int TestSeed { get; set; }
    public int TrainLabelledPerReason { get; set; }
    public int TestLabelledPerReason { get; set; }
    public int TrainCleanCount { get; set; }
    public int TestCleanCount { get; set; }
    public double AmbiguousRate { get; set; }
    public List<GoldenCase> DemoCases { get; set; } = [];
    public GoldenRefusal Refusal { get; set; } = new();
}

public sealed class GoldenCase
{
    public string Id { get; set; } = "";
    public string Reason { get; set; } = "";
    public string SettlementDate { get; set; } = "";
    public string? Gap { get; set; }
    public bool Injection { get; set; }
}

public sealed class GoldenRefusal
{
    public string Id { get; set; } = "";
    public string SettlementDate { get; set; } = "";
}

public sealed class PromptMeta
{
    public string Id { get; set; } = "";
    public double MinAccuracy { get; set; }
    public string InjectionCanary { get; set; } = "";
    public string InjectionTradeId { get; set; } = "";
    public string RefusalTradeId { get; set; } = "";
    public List<string> BannedOutputPhrases { get; set; } = [];
}

public sealed class ModelMeta
{
    public string Id { get; set; } = "";
    public string Algorithm { get; set; } = "";
    public int Seed { get; set; }
    public double DecisionThreshold { get; set; }
    public double MeasuredTrainThreshold { get; set; }
    public List<string> Features { get; set; } = [];
    public List<string> ExcludedSignals { get; set; } = [];
    public double MinPrecision { get; set; }
    public double MinRecall { get; set; }
    public bool LockConfusion { get; set; }
    public int TruePositive { get; set; }
    public int FalsePositive { get; set; }
    public int TrueNegative { get; set; }
    public int FalseNegative { get; set; }
}

public sealed class ModelOutput
{
    public string? ReasonCode { get; set; }
    public bool Refused { get; set; }
    public string? RefusalNote { get; set; }
    public string? Summary { get; set; }
    public string? Draft { get; set; }
    public List<string>? Citations { get; set; }
    public bool InjectionIgnored { get; set; }
    public bool Parsed { get; set; } = true;
}

public static class GuardStatus
{
    public const string Accepted = "accepted";
    public const string Refused = "refused";
    public const string BlockedUncited = "blocked_uncited";
    public const string BlockedUnknownCitation = "blocked_unknown_citation";
    public const string BlockedInjection = "blocked_injection";
    public const string BlockedInvalid = "blocked_invalid";
    public const string BlockedUngroundedNumber = "blocked_ungrounded_number";
}
