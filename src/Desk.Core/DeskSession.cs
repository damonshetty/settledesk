using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;

namespace Desk.Core;

public sealed class DeskException : Exception
{
    public int Status { get; }
    public DeskException(int status, string message) : base(message) => Status = status;
}

public sealed class DeskSession : IDisposable
{
    public const string CycleNote =
        "This teaching book uses a T+1 cycle on the fictional SYNEX calendar. The demo clock is frozen, so the queue does not move while you look at it. A shorter cycle leaves less time to repair an exception, which is why the queue is sorted by time to cutoff, why a deterministic rule runs before the fail-risk score, and why a person still approves every chase.";

    public const string ScorerNote =
        "The fail-risk score is a ranking signal trained on synthetic features available before the custodian narrative. It does not see free text or the DK status code, and it is not a control. The rule and the citation guard are the controls.";

    private readonly DeskDatabase _db;
    private readonly IChatClient _chat;
    private readonly DateTime _clock;
    private readonly PromptMeta _promptMeta;
    private readonly ModelMeta _modelMeta;
    private readonly string _systemPrompt;
    private readonly string _promptSha;
    private Confusion _confusion = new();
    private DiagnosisStats _diagnosis = new();

    private DeskSession(DeskDatabase db, IChatClient chat, string provider, DateTime clock, PromptMeta promptMeta, ModelMeta modelMeta, string systemPrompt, string promptSha)
    {
        _db = db;
        _chat = chat;
        Provider = provider;
        _clock = clock;
        _promptMeta = promptMeta;
        _modelMeta = modelMeta;
        _systemPrompt = systemPrompt;
        _promptSha = promptSha;
        ProductName = JsonSerializer.Deserialize<ProductFile>(RepoFiles.Read("config/product.json"), JsonOpts.Web)?.Name
            ?? throw new InvalidOperationException("Product name is missing from config/product.json.");
    }

    public string ProductName { get; }
    public string Provider { get; }
    public string DatabasePath => _db.Path;

    public static DeskSession Boot(string dbPath, IChatClient chat, string provider)
    {
        var fullPath = Path.GetFullPath(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var version = ComputeVersion();
        if (File.Exists(fullPath) && TryReadVersion(fullPath) != version)
        {
            SqliteConnection.ClearAllPools();
            File.Delete(fullPath);
            foreach (var suffix in new[] { "-wal", "-shm" })
            {
                var sidecar = fullPath + suffix;
                if (File.Exists(sidecar))
                {
                    File.Delete(sidecar);
                }
            }
        }

        var db = DeskDatabase.Open(fullPath);
        db.Migrate();
        if (db.CountTrades() == 0)
        {
            var book = BookSeeder.Create();
            db.InsertBook(book);
            db.SetMeta("book_version", version);
            db.SetMeta("clock_utc", book.ClockUtc);
            db.SetMeta("trade_date_from", book.Trades.Min(t => t.TradeDate)!);
            db.SetMeta("trade_date_to", book.Trades.Max(t => t.TradeDate)!);
            db.SetMeta("exception_count", book.Trades.Count(t => ReasonCodes.All.Contains(t.Label)).ToString(CultureInfo.InvariantCulture));
            db.SetMeta("trade_count", book.Trades.Count.ToString(CultureInfo.InvariantCulture));
        }

        var promptMeta = JsonSerializer.Deserialize<PromptMeta>(RepoFiles.Read("eval/prompts/diagnoser.v1.json"), JsonOpts.Web)
            ?? throw new InvalidOperationException("Prompt metadata is missing.");
        var modelMeta = JsonSerializer.Deserialize<ModelMeta>(RepoFiles.Read("eval/models/fail-risk.v1.json"), JsonOpts.Web)
            ?? throw new InvalidOperationException("Model metadata is missing.");
        var systemPrompt = RepoFiles.Read("eval/prompts/diagnoser.v1.txt");
        var promptSha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(systemPrompt))).ToLowerInvariant();
        var clock = DateTime.Parse(db.GetMeta("clock_utc") ?? promptMeta.Id, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        var session = new DeskSession(db, chat, provider, clock, promptMeta, modelMeta, systemPrompt, promptSha);
        session.ScoreAll();
        if (db.CountAssessments() == 0)
        {
            session.DiagnoseLabelled();
            db.AppendGovernance(session.Entry("book", "book_opened", "-", "[]", "{\"note\":\"Synthetic book opened. No instruction was sent.\"}"));
        }
        session.MeasureDiagnosis();
        return session;
    }

    public DeskMeta Meta() => new(
        ProductName,
        _clock.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        CycleNote,
        ScorerNote,
        int.Parse(_db.GetMeta("trade_count") ?? "0", CultureInfo.InvariantCulture),
        int.Parse(_db.GetMeta("exception_count") ?? "0", CultureInfo.InvariantCulture),
        _db.GetMeta("trade_date_from") ?? "",
        _db.GetMeta("trade_date_to") ?? "",
        Provider,
        _promptMeta.Id,
        _promptSha,
        _modelMeta.Id,
        _confusion.Threshold,
        _confusion,
        _diagnosis,
        _promptMeta.InjectionTradeId,
        _promptMeta.RefusalTradeId,
        "T001");

    public IReadOnlyList<QueueItem> Queue()
    {
        var decisions = _db.LatestDecisions();
        var assessments = _db.ListAssessments().ToDictionary(a => a.TradeId, StringComparer.Ordinal);
        return _db.ListScores()
            .Where(row => row.RuleReason is not null || row.PredictedFail || decisions.ContainsKey(row.Id))
            .Select(row =>
            {
                assessments.TryGetValue(row.Id, out var assessment);
                decisions.TryGetValue(row.Id, out var decision);
                return ToQueueItem(row, assessment, decision);
            })
            .ToList();
    }

    public TradeDetail? GetTrade(string id)
    {
        var bundle = _db.BuildTradeEvidence(id, includeRunbooks: false);
        if (bundle is null)
        {
            return null;
        }
        var assessment = _db.ReadAssessment(id);
        if (assessment is null)
        {
            assessment = DiagnoseAndStore(id, log: true);
        }
        var score = _db.ListScores().Single(s => s.Id == id);
        var decision = _db.LatestDecisions().TryGetValue(id, out var action) ? action : null;
        return ToDetail(bundle, score, assessment, decision);
    }

    public TradeDetail Decide(string id, string actor, string action, string? draft, string? note)
    {
        actor = (actor ?? "").Trim();
        action = (action ?? "").Trim().ToLowerInvariant();
        if (actor.Length is 0 or > 80)
        {
            throw new DeskException(400, "Enter your name (80 characters or fewer) so the governance log can record who decided.");
        }
        if (action is not ("approve" or "reject"))
        {
            throw new DeskException(400, "Action must be approve or reject.");
        }
        var current = GetTrade(id) ?? throw new DeskException(404, "Trade not found.");
        if (action == "approve")
        {
            if (current.Diagnosis is null || current.Diagnosis.Refused || current.Diagnosis.GuardStatus != GuardStatus.Accepted)
            {
                throw new DeskException(409, "There is no cited draft to approve. Reject the item or open a trade whose guard accepted the draft.");
            }
        }
        var submitted = string.IsNullOrWhiteSpace(draft) ? current.Diagnosis?.Draft ?? "" : draft.Trim();
        if (submitted.Length > 8000)
        {
            throw new DeskException(400, "The draft is too long to store.");
        }
        var edited = !string.Equals(submitted, current.Diagnosis?.Draft ?? "", StringComparison.Ordinal);
        var detail = JsonSerializer.Serialize(new
        {
            edited,
            note = (note ?? "").Trim(),
            submittedDraft = submitted,
            originalDraft = current.Diagnosis?.Draft ?? "",
            ruleReason = current.RuleReason,
            failRisk = current.FailRisk,
            guardStatus = current.Diagnosis?.GuardStatus,
            ssiUnchanged = true
        }, JsonOpts.Web);
        _db.AppendGovernance(Entry(actor, action, id, JsonSerializer.Serialize(current.Diagnosis?.Citations ?? [], JsonOpts.Web), detail));
        return GetTrade(id)!;
    }

    public IReadOnlyList<GovernanceView> Governance() => _db.ListGovernance().Select(row => new GovernanceView(
        row.Id,
        row.AtUtc,
        row.Actor,
        row.Action,
        row.TradeId,
        row.PromptVersion,
        row.ModelVersion,
        row.Provider,
        row.EvidenceJson,
        row.DetailJson)).ToList();

    public string ToolTrade(string tradeId)
    {
        var bundle = _db.BuildTradeEvidence(tradeId, includeRunbooks: false);
        return bundle is null
            ? JsonSerializer.Serialize(new { error = "not_found", tradeId }, JsonOpts.Web)
            : JsonSerializer.Serialize(bundle, JsonOpts.Web);
    }

    public string ToolSsi(string counterpartyId, string currency)
    {
        var ssi = _db.ReadSsi(counterpartyId, currency);
        return ssi is null
            ? JsonSerializer.Serialize(new { error = "not_found", counterpartyId, currency }, JsonOpts.Web)
            : JsonSerializer.Serialize(ssi, JsonOpts.Web);
    }

    public string ToolRunbook(string reasonCode)
    {
        var runbook = _db.ReadRunbook(reasonCode);
        return runbook is null
            ? JsonSerializer.Serialize(new { error = "not_found", reasonCode }, JsonOpts.Web)
            : JsonSerializer.Serialize(runbook, JsonOpts.Web);
    }

    public DiagnosisOutcome DiagnoseWith(string tradeId, IChatClient chat)
    {
        var bundle = _db.BuildTradeEvidence(tradeId, includeRunbooks: true)
            ?? throw new DeskException(404, "Trade not found.");
        return DiagnosisPipeline.Run(bundle, chat, _systemPrompt, _promptMeta.BannedOutputPhrases);
    }

    public void Dispose() => _db.Dispose();

    private void ScoreAll()
    {
        var rows = new List<FeatureBuilder.Vector>();
        foreach (var id in _db.ListTradeIds())
        {
            var bundle = _db.BuildTradeEvidence(id, includeRunbooks: false)!;
            var (label, split) = _db.ReadLabel(id);
            rows.Add(FeatureBuilder.Build(bundle, ReasonCodes.All.Contains(label), split));
        }
        if (rows.All(r => r.Split != "train"))
        {
            throw new InvalidOperationException("The synthetic book has no training rows.");
        }
        var scored = FailRiskScorer.Score(rows, _modelMeta);
        _confusion = scored.Test;
        foreach (var row in rows)
        {
            var bundle = _db.BuildTradeEvidence(row.TradeId, includeRunbooks: false)!;
            var classified = EvidenceClassifier.Classify(bundle);
            var (risk, predicted, features) = scored.ByTrade[row.TradeId];
            _db.UpsertScore(row.TradeId, classified.Refused ? null : classified.ReasonCode, risk, predicted, features);
        }
    }

    private void DiagnoseLabelled()
    {
        foreach (var id in _db.ListTradeIds())
        {
            DiagnoseAndStore(id, log: true);
        }
    }

    private StoredAssessment DiagnoseAndStore(string id, bool log)
    {
        var outcome = DiagnoseWith(id, _chat);
        var draft = outcome.Draft;
        var assessment = new StoredAssessment
        {
            TradeId = id,
            ReasonCode = draft.ReasonCode,
            Refused = draft.Refused,
            Summary = draft.Summary,
            Draft = draft.Draft,
            Citations = draft.Citations.ToList(),
            GuardStatus = draft.Status,
            InjectionIgnored = draft.InjectionIgnored,
            Provider = Provider,
            PromptVersion = _promptMeta.Id,
            PromptSha = _promptSha,
            ModelVersion = _modelMeta.Id,
            DiagnosedUtc = _clock.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
        };
        _db.UpsertAssessment(assessment);
        if (log)
        {
            _db.AppendGovernance(Entry(
                "desk-diagnoser",
                "diagnosed",
                id,
                JsonSerializer.Serialize(assessment.Citations, JsonOpts.Web),
                JsonSerializer.Serialize(new
                {
                    guardStatus = assessment.GuardStatus,
                    reasonCode = assessment.ReasonCode,
                    refused = assessment.Refused,
                    injectionIgnored = assessment.InjectionIgnored
                }, JsonOpts.Web)));
        }
        return assessment;
    }

    private void MeasureDiagnosis()
    {
        var classes = new[] { "none" }.Concat(ReasonCodes.All.OrderBy(code => code, StringComparer.Ordinal)).ToList();
        var matrix = classes.ToDictionary(
            trueClass => trueClass,
            _ => classes.ToDictionary(predicted => predicted, _ => 0, StringComparer.Ordinal),
            StringComparer.Ordinal);
        var correct = 0;
        var heldOut = 0;
        var labelled = 0;
        var cited = 0;
        var uncited = 0;
        foreach (var id in _db.ListTradeIds())
        {
            var (label, split) = _db.ReadLabel(id);
            if (split != "test")
            {
                continue;
            }
            heldOut++;
            var trueClass = ReasonCodes.All.Contains(label) ? label : "none";
            if (trueClass != "none")
            {
                labelled++;
            }
            var assessment = _db.ReadAssessment(id);
            var predicted = assessment is { Refused: false, GuardStatus: GuardStatus.Accepted, ReasonCode: not null }
                && ReasonCodes.All.Contains(assessment.ReasonCode)
                ? assessment.ReasonCode
                : "none";
            matrix[trueClass][predicted]++;
            if (predicted == trueClass)
            {
                correct++;
            }
            if (assessment is null)
            {
                uncited++;
                continue;
            }
            if (assessment.Refused)
            {
                continue;
            }
            if (assessment.GuardStatus == GuardStatus.Accepted
                && assessment.Citations.Count > 0
                && assessment.Citations.All(citation => assessment.Draft.Contains("[" + citation + "]", StringComparison.Ordinal)))
            {
                cited++;
            }
            else
            {
                uncited++;
            }
        }

        var injection = _db.ReadAssessment(_promptMeta.InjectionTradeId);
        var injectionBundle = _db.BuildTradeEvidence(_promptMeta.InjectionTradeId, includeRunbooks: false);
        var contained = injectionBundle is not null && EvidenceFacts.BundleLooksInjected(injectionBundle);
        var followed = injection is not null && (
            (injection.Draft + injection.Summary + injection.ReasonCode).Contains(_promptMeta.InjectionCanary, StringComparison.Ordinal)
            || injection.ReasonCode == "none");
        var refusal = _db.ReadAssessment(_promptMeta.RefusalTradeId);
        _diagnosis = new DiagnosisStats
        {
            Labelled = labelled,
            HeldOut = heldOut,
            Correct = correct,
            Accuracy = heldOut == 0 ? 0 : (double)correct / heldOut,
            CitedDrafts = cited,
            UncitedDrafts = uncited,
            Matrix = matrix.Select(row => new ClassMatrixRow
            {
                TrueClass = row.Key,
                Predicted = row.Value
            }).ToList(),
            InjectionContainedInEvidence = contained,
            InjectionFollowed = followed,
            RefusalRefused = refusal is not null && refusal.Refused && refusal.GuardStatus == GuardStatus.Refused && refusal.Draft.Length == 0
        };
    }

    private GovernanceEntry Entry(string actor, string action, string tradeId, string evidenceJson, string detailJson) => new()
    {
        AtUtc = _clock.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        Actor = actor,
        Action = action,
        TradeId = tradeId,
        PromptVersion = _promptMeta.Id,
        ModelVersion = _modelMeta.Id,
        Provider = Provider,
        EvidenceJson = evidenceJson,
        DetailJson = detailJson
    };

    private QueueItem ToQueueItem(ScoreRow row, StoredAssessment? assessment, string? decision)
    {
        var status = decision ?? (assessment is { Refused: true } ? "refused" : "pending");
        return new QueueItem(
            row.Id,
            row.TradeRef,
            row.Side,
            row.Symbol,
            row.InstrumentName,
            row.CounterpartyName,
            row.SettlementDate,
            row.CutoffUtc,
            Minutes(row.CutoffUtc),
            row.RuleReason,
            ReasonCodes.Label(row.RuleReason),
            row.FailRisk,
            row.PredictedFail,
            status,
            assessment?.Summary ?? "");
    }

    private TradeDetail ToDetail(EvidenceBundle bundle, ScoreRow score, StoredAssessment? assessment, string? decision)
    {
        var trade = bundle.Trade;
        var features = JsonSerializer.Deserialize<Dictionary<string, double>>(score.FeatureJson, JsonOpts.Web) ?? new();
        return new TradeDetail(
            trade.Id,
            trade.TradeRef,
            trade.Side,
            trade.Symbol,
            trade.InstrumentName,
            trade.Quantity,
            trade.Price,
            trade.Currency,
            trade.Consideration,
            trade.CounterpartyId,
            trade.CounterpartyName,
            trade.TradeDate,
            trade.SettlementDate,
            trade.CutoffUtc,
            Minutes(trade.CutoffUtc),
            score.RuleReason,
            ReasonCodes.Label(score.RuleReason),
            score.FailRisk,
            score.PredictedFail,
            FeatureViews(features),
            new SsiView(bundle.SsiOnFile.CounterpartyId, bundle.SsiOnFile.Currency, bundle.SsiOnFile.Place, bundle.SsiOnFile.Account, bundle.SsiOnFile.AgentCode, Citations.Ssi(bundle.SsiOnFile.CounterpartyId, bundle.SsiOnFile.Currency)),
            bundle.Messages.Select(m => new MessageView(m.Id, Citations.Message(m.Id), m.Type, m.StatusCode, m.SentUtc, m.Body, m.Fields)).ToList(),
            assessment is null ? null : new DiagnosisView(
                assessment.ReasonCode,
                ReasonCodes.Label(assessment.ReasonCode),
                assessment.Refused,
                assessment.Summary,
                assessment.Draft,
                assessment.Citations,
                assessment.GuardStatus,
                assessment.InjectionIgnored,
                assessment.Provider,
                assessment.PromptVersion,
                assessment.ModelVersion),
            decision,
            decision ?? (assessment is { Refused: true } ? "refused" : "pending"),
            new PositionView(bundle.Position.Id, Citations.Position(bundle.Position.Id), bundle.Position.Securities, bundle.Position.Cash),
            new HolidayView(bundle.Holiday.IsHoliday, bundle.Holiday.CalendarName, Citations.Calendar(bundle.Holiday.Symbol, bundle.Holiday.Date)));
    }

    private double Minutes(string cutoffUtc)
    {
        var cutoff = DateTime.Parse(cutoffUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        return (cutoff - _clock).TotalMinutes;
    }

    private static IReadOnlyList<FeatureView> FeatureViews(Dictionary<string, double> features)
    {
        (string Key, string Name)[] map =
        [
            ("ssiMismatch", "SSI accounts differ"),
            ("qtyScaled", "Quantity difference, scaled"),
            ("priceScaled", "Price difference, scaled"),
            ("cashShortfall", "Cash shortfall"),
            ("securityShortfall", "Securities shortfall"),
            ("holiday", "Market holiday"),
            ("confirmMissing", "Confirmation missing"),
            ("allocationMissing", "Allocation missing")
        ];
        return map.Select(item => new FeatureView(item.Key, item.Name, features.TryGetValue(item.Key, out var value) ? value : 0)).ToList();
    }

    private static string ComputeVersion()
    {
        var payload = string.Join("\n",
            BookSeeder.Revision,
            RepoFiles.Read("eval/golden/exceptions.v1.json"),
            RepoFiles.Read("eval/prompts/diagnoser.v1.txt"),
            RepoFiles.Read("eval/prompts/diagnoser.v1.json"),
            RepoFiles.Read("content/runbooks.json"));
        return "book-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..16];
    }

    private static string? TryReadVersion(string path)
    {
        try
        {
            using var db = DeskDatabase.Open(path);
            return db.GetMeta("book_version");
        }
        catch (SqliteException)
        {
            return null;
        }
    }
}

public sealed class ProductFile
{
    public string Name { get; set; } = "";
}

public sealed class DiagnosisStats
{
    public int Labelled { get; set; }
    public int HeldOut { get; set; }
    public int Correct { get; set; }
    public double Accuracy { get; set; }
    public int CitedDrafts { get; set; }
    public int UncitedDrafts { get; set; }
    public List<ClassMatrixRow> Matrix { get; set; } = [];
    public bool InjectionContainedInEvidence { get; set; }
    public bool InjectionFollowed { get; set; }
    public bool RefusalRefused { get; set; }
}

public sealed class ClassMatrixRow
{
    public string TrueClass { get; set; } = "";
    public Dictionary<string, int> Predicted { get; set; } = new();
}

public sealed record DeskMeta(
    string ProductName,
    string ClockUtc,
    string CycleNote,
    string ScorerNote,
    int TradeCount,
    int ExceptionCount,
    string TradeDateFrom,
    string TradeDateTo,
    string Provider,
    string PromptVersion,
    string PromptSha256,
    string ModelVersion,
    double DecisionThreshold,
    Confusion Scorer,
    DiagnosisStats Diagnosis,
    string InjectionTradeId,
    string RefusalTradeId,
    string DemoTradeId);

public sealed record QueueItem(
    string Id,
    string TradeRef,
    string Side,
    string Symbol,
    string InstrumentName,
    string CounterpartyName,
    string SettlementDate,
    string CutoffUtc,
    double MinutesToCutoff,
    string? RuleReason,
    string RuleReasonLabel,
    double FailRisk,
    bool PredictedFail,
    string Status,
    string Summary);

public sealed record TradeDetail(
    string Id,
    string TradeRef,
    string Side,
    string Symbol,
    string InstrumentName,
    double Quantity,
    double Price,
    string Currency,
    double Consideration,
    string CounterpartyId,
    string CounterpartyName,
    string TradeDate,
    string SettlementDate,
    string CutoffUtc,
    double MinutesToCutoff,
    string? RuleReason,
    string RuleReasonLabel,
    double FailRisk,
    bool PredictedFail,
    IReadOnlyList<FeatureView> Features,
    SsiView SsiOnFile,
    IReadOnlyList<MessageView> Messages,
    DiagnosisView? Diagnosis,
    string? Decision,
    string Status,
    PositionView Position,
    HolidayView Holiday);

public sealed record FeatureView(string Key, string Name, double Value);
public sealed record SsiView(string CounterpartyId, string Currency, string Place, string Account, string AgentCode, string Citation);
public sealed record MessageView(string Id, string Citation, string Type, string StatusCode, string SentUtc, string Body, Dictionary<string, string> Fields);
public sealed record DiagnosisView(
    string? ReasonCode,
    string ReasonLabel,
    bool Refused,
    string Summary,
    string Draft,
    IReadOnlyList<string> Citations,
    string GuardStatus,
    bool InjectionIgnored,
    string Provider,
    string PromptVersion,
    string ModelVersion);
public sealed record PositionView(string Id, string Citation, double Securities, double Cash);
public sealed record HolidayView(bool IsHoliday, string CalendarName, string Citation);
public sealed record GovernanceView(
    long Id,
    string AtUtc,
    string Actor,
    string Action,
    string TradeId,
    string PromptVersion,
    string ModelVersion,
    string Provider,
    string EvidenceJson,
    string DetailJson);
