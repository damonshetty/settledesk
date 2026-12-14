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
    private readonly DrafterOptions _options;
    private readonly Action<string>? _log;
    private Confusion _confusion = new();
    private DiagnosisStats _diagnosis = new();
    private ScorecardReport _scorecard = new();

    private DeskSession(DeskDatabase db, IChatClient chat, string provider, DateTime clock, PromptMeta promptMeta, ModelMeta modelMeta, string systemPrompt, string promptSha, DrafterOptions options, Action<string>? log)
    {
        _db = db;
        _chat = chat;
        Provider = provider;
        _clock = clock;
        _promptMeta = promptMeta;
        _modelMeta = modelMeta;
        _systemPrompt = systemPrompt;
        _promptSha = promptSha;
        _options = options;
        _log = log;
        ProductName = JsonSerializer.Deserialize<ProductFile>(RepoFiles.Read("config/product.json"), JsonOpts.Web)?.Name
            ?? throw new InvalidOperationException("Product name is missing from config/product.json.");
    }

    public string ProductName { get; }
    public string Provider { get; }
    public string DatabasePath => _db.Path;

    public static DeskSession Boot(string dbPath, IChatClient chat, string provider, DrafterOptions? options = null, Action<string>? log = null)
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
        var promptSha = Sha256Hex.OfText(systemPrompt);
        var clock = DateTime.Parse(db.GetMeta("clock_utc") ?? promptMeta.Id, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        var session = new DeskSession(db, chat, provider, clock, promptMeta, modelMeta, systemPrompt, promptSha, options ?? new DrafterOptions(), log);
        session.ScoreAll();
        if (db.CountAssessments() == 0)
        {
            session.DiagnoseLabelled();
            db.AppendGovernance(session.Entry("book", "book_opened", "-", "[]", "{\"note\":\"Synthetic book opened. No instruction was sent.\"}"));
        }
        session.MeasureDiagnosis();
        session.LoadScorecard();
        session.SeedChallengerDecision();
        if (session.AssessmentsDrifted())
        {
            session.DiagnoseLabelled();
            session.MeasureDiagnosis();
        }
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
        "T001",
        DrafterStatus());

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

    private bool HostedConfigured => Provider is "azure-openai" or "ollama";

    private bool ShouldCallHosted() =>
        HostedConfigured
        && _scorecard.Providers.Count > 0
        && PromotionRule.IsPromoted(_scorecard, _db.ListGovernance(), Provider, _promptMeta.Id);

    private bool AssessmentsDrifted()
    {
        var assessments = _db.ListAssessments();
        if (assessments.Count == 0)
        {
            return false;
        }
        if (ShouldCallHosted())
        {
            return assessments.Any(item => item.Provider != Provider);
        }
        return assessments.Any(item => item.Provider is "azure-openai" or "ollama");
    }

    private StoredAssessment DiagnoseAndStore(string id, bool log)
    {
        if (ShouldCallHosted())
        {
            return StoreHosted(id, log);
        }
        var client = HostedConfigured ? new LocalGroundedChatClient() : _chat;
        var providerName = HostedConfigured ? "template" : Provider;
        var outcome = DiagnoseWith(id, client);
        return StoreAssessment(id, log, outcome.Draft, providerName, null, null, null, null);
    }

    private StoredAssessment StoreHosted(string id, bool log)
    {
        var bundle = _db.BuildTradeEvidence(id, includeRunbooks: true)
            ?? throw new DeskException(404, "Trade not found.");
        var spent = SpentToday();
        var selection = Drafter.Select(bundle, _chat, true, Provider, _systemPrompt, _promptMeta.BannedOutputPhrases, spent.Usd, _options);
        if (selection.CalledModel)
        {
            var at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            _db.AppendUsage(new DraftUsageRow
            {
                AtUtc = at,
                TradeId = id,
                Provider = Provider,
                InputTokens = selection.InputTokens,
                OutputTokens = selection.OutputTokens,
                EstimatedUsd = selection.EstimatedUsd.ToString(CultureInfo.InvariantCulture),
                UsageMissing = selection.UsageMissing,
                FallbackReason = selection.FallbackReason
            });
            var daily = SpentToday();
            _log?.Invoke(
                "draft-usage trade=" + id
                + " provider=" + Provider
                + " inputTokens=" + (selection.InputTokens?.ToString(CultureInfo.InvariantCulture) ?? "unknown")
                + " outputTokens=" + (selection.OutputTokens?.ToString(CultureInfo.InvariantCulture) ?? "unknown")
                + " estimatedUsd=" + selection.EstimatedUsd.ToString(CultureInfo.InvariantCulture)
                + " dailyUsd=" + daily.Usd.ToString(CultureInfo.InvariantCulture)
                + " capUsd=" + _options.DailyCostCapUsd.ToString(CultureInfo.InvariantCulture)
                + " fallback=" + (selection.FallbackReason ?? "none"));
        }
        else if (selection.FallbackReason == "daily_cost_cap")
        {
            _log?.Invoke(
                "draft-usage trade=" + id
                + " provider=" + Provider
                + " fallback=daily_cost_cap"
                + " dailyUsd=" + spent.Usd.ToString(CultureInfo.InvariantCulture)
                + " capUsd=" + _options.DailyCostCapUsd.ToString(CultureInfo.InvariantCulture));
        }
        var usd = selection.CalledModel ? selection.EstimatedUsd.ToString(CultureInfo.InvariantCulture) : null;
        return StoreAssessment(id, log, selection.Shown, selection.DraftSource, selection.FallbackReason, usd, selection.InputTokens, selection.OutputTokens);
    }

    private StoredAssessment StoreAssessment(
        string id,
        bool log,
        GuardedDraft draft,
        string providerName,
        string? fallbackReason,
        string? estimatedUsd,
        long? inputTokens,
        long? outputTokens)
    {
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
            Provider = providerName,
            PromptVersion = _promptMeta.Id,
            PromptSha = _promptSha,
            ModelVersion = _modelMeta.Id,
            DiagnosedUtc = _clock.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            FallbackReason = fallbackReason,
            EstimatedUsd = estimatedUsd,
            InputTokens = inputTokens,
            OutputTokens = outputTokens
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
                    injectionIgnored = assessment.InjectionIgnored,
                    draftSource = providerName,
                    fallbackReason,
                    estimatedUsd,
                    inputTokens,
                    outputTokens
                }, JsonOpts.Web)));
        }
        return assessment;
    }

    private (decimal Usd, long InputTokens, long OutputTokens) SpentToday() =>
        _db.SumUsageSince(DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private void LoadScorecard()
    {
        string? recorded = null;
        try
        {
            recorded = RepoFiles.Required("eval/scorecard/recorded.json");
        }
        catch (FileNotFoundException)
        {
            recorded = null;
        }
        _scorecard = DraftScorecard.MeasureBaseline(tradeId => _db.BuildTradeEvidence(tradeId, includeRunbooks: true), recorded);
        ApplyPromotionLabels();
    }

    private void ApplyPromotionLabels()
    {
        var log = _db.ListGovernance();
        foreach (var row in _scorecard.Providers)
        {
            if (row.Id is not ("ollama" or "azure-openai"))
            {
                continue;
            }
            if (row.Status != "ran")
            {
                row.Promotion = null;
                continue;
            }
            var promptId = row.PromptId ?? _promptMeta.Id;
            var decision = PromotionRule.LatestDecision(log, row.Id, promptId);
            row.Promotion = row.BeatsTemplate == true && decision?.Action == "promoted" ? "promoted" : "not_promoted";
        }
    }

    private void SeedChallengerDecision()
    {
        var challenger = _scorecard.Providers.FirstOrDefault(row => row.Id == "challenger");
        if (challenger is not { Status: "ran" })
        {
            throw new InvalidOperationException("The challenger prompt was not measured.");
        }
        if (_db.ListGovernance().Any(row => row.Action == "not_promoted" && row.PromptVersion == challenger.PromptId))
        {
            return;
        }
        var detail = JsonSerializer.Serialize(new
        {
            promotion = "not_promoted",
            gate = challenger.GatePass == true ? "pass" : "fail",
            hostedModelCalled = false,
            citationValidity = challenger.CitationValidity,
            injectionFollowed = challenger.InjectionFollowed,
            refusalCorrect = challenger.RefusalCorrect,
            numericFaithfulness = challenger.NumericFaithfulness,
            latencyMeanMs = challenger.LatencyMeanMs,
            reason = "The challenger prompt was executed on the fixed case set by a deterministic client that follows the prompt text. It failed the gate. No person promoted it."
        }, JsonOpts.Web);
        _db.AppendGovernance(new GovernanceEntry
        {
            AtUtc = _clock.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            Actor = "eval-gate",
            Action = "not_promoted",
            TradeId = "-",
            PromptVersion = challenger.PromptId ?? "diagnoser.challenger.v0",
            ModelVersion = _modelMeta.Id,
            Provider = "challenger",
            EvidenceJson = "[]",
            DetailJson = detail
        });
    }

    public ScorecardReport Scorecard() => _scorecard;

    public EvidenceBundle? ScorecardEvidence(string tradeId) => _db.BuildTradeEvidence(tradeId, includeRunbooks: true);

    public VersionPage Versions()
    {
        var template = _scorecard.Providers.Single(row => row.Id == "template");
        var challenger = _scorecard.Providers.Single(row => row.Id == "challenger");
        var modelText = RepoFiles.Read("eval/models/fail-risk.v1.json");
        var decisions = _db.ListGovernance()
            .Where(row => row.Action is "promoted" or "not_promoted" or "rejected")
            .Select(row => new GovernanceView(
                row.Id, row.AtUtc, row.Actor, row.Action, row.TradeId,
                row.PromptVersion, row.ModelVersion, row.Provider, row.EvidenceJson, row.DetailJson))
            .ToList();
        return new VersionPage
        {
            Note = "Prompt and model versions on this boot. Eval figures are the ones this process measured. A provider that was not run is omitted here and shown as not run on the scorecard.",
            Prompts =
            [
                new PromptVersionRow
                {
                    Id = template.PromptId ?? _promptMeta.Id,
                    Sha256 = template.PromptSha256 ?? _promptSha,
                    Role = "Active prompt. The template drafter uses this text.",
                    EvalStatus = template.Status,
                    Gate = template.GatePass == true ? "pass" : "fail",
                    Promotion = "baseline",
                    CitationValidity = template.CitationValidity,
                    InjectionFollowed = template.InjectionFollowed,
                    RefusalCorrect = template.RefusalCorrect,
                    RefusalCases = template.RefusalCases,
                    NumericFaithfulness = template.NumericFaithfulness,
                    LatencyMeanMs = template.LatencyMeanMs
                },
                new PromptVersionRow
                {
                    Id = challenger.PromptId ?? "diagnoser.challenger.v0",
                    Sha256 = challenger.PromptSha256 ?? "",
                    Role = "Challenger prompt. Executed by a deterministic client that follows the prompt. No hosted model was called.",
                    EvalStatus = challenger.Status,
                    Gate = challenger.GatePass == true ? "pass" : "fail",
                    Promotion = challenger.Promotion ?? "not_promoted",
                    CitationValidity = challenger.CitationValidity,
                    InjectionFollowed = challenger.InjectionFollowed,
                    RefusalCorrect = challenger.RefusalCorrect,
                    RefusalCases = challenger.RefusalCases,
                    NumericFaithfulness = challenger.NumericFaithfulness,
                    LatencyMeanMs = challenger.LatencyMeanMs
                }
            ],
            Models =
            [
                new ModelVersionRow
                {
                    Id = _modelMeta.Id,
                    Sha256 = Sha256Hex.OfText(modelText),
                    Algorithm = _modelMeta.Algorithm,
                    Precision = _confusion.Precision,
                    Recall = _confusion.Recall,
                    F1 = _confusion.F1,
                    TruePositive = _confusion.TruePositive,
                    FalsePositive = _confusion.FalsePositive,
                    TrueNegative = _confusion.TrueNegative,
                    FalseNegative = _confusion.FalseNegative,
                    Threshold = _confusion.Threshold,
                    Note = "Held-out fail-risk figures from this boot. The score ranks. It does not draft and it does not approve."
                }
            ],
            Decisions = decisions
        };
    }

    public string ReadDoc(string name) => name switch
    {
        "model-card" => RepoFiles.Read("docs/MODEL_CARD.md"),
        "risk-register" => RepoFiles.Read("docs/RISK_REGISTER.md"),
        _ => throw new DeskException(404, "Unknown document.")
    };

    public GovernanceView RecordPromotion(string actor, string provider, string decision)
    {
        actor = (actor ?? "").Trim();
        provider = (provider ?? "").Trim().ToLowerInvariant();
        decision = (decision ?? "").Trim().ToLowerInvariant();
        if (actor.Length is 0 or > 80)
        {
            throw new DeskException(400, "Enter your name (80 characters or fewer) so the governance log can record who decided.");
        }
        if (provider is not ("azure-openai" or "ollama"))
        {
            throw new DeskException(400, "Only the Ollama or Azure OpenAI provider can be submitted. The template is the baseline.");
        }
        if (decision is not ("promote" or "reject"))
        {
            throw new DeskException(400, "Decision must be promote or reject.");
        }
        var row = _scorecard.Providers.FirstOrDefault(item => item.Id == provider);
        var beats = row is { Status: "ran", BeatsTemplate: true, GatePass: true };
        var action = decision == "promote" && beats ? "promoted" : "not_promoted";
        var reason = action == "promoted"
            ? "The scorecard gate was beaten and this person signed off."
            : decision == "reject"
                ? "This person rejected the provider."
                : row?.Status != "ran"
                    ? "No measured scorecard run exists for this provider, so it cannot replace the template."
                    : "The provider did not beat the template on the scorecard gate, so it was not promoted.";
        var detail = JsonSerializer.Serialize(new
        {
            decision,
            promotion = action,
            beatsTemplate = beats,
            status = row?.Status ?? "not_run",
            gate = row?.GatePass,
            reason
        }, JsonOpts.Web);
        _db.AppendGovernance(new GovernanceEntry
        {
            AtUtc = _clock.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            Actor = actor,
            Action = action,
            TradeId = "-",
            PromptVersion = row?.PromptId ?? _promptMeta.Id,
            ModelVersion = _modelMeta.Id,
            Provider = provider,
            EvidenceJson = "[]",
            DetailJson = detail
        });
        ApplyPromotionLabels();
        if (action == "promoted")
        {
            DiagnoseLabelled();
            MeasureDiagnosis();
        }
        var stored = _db.ListGovernance().First(item => item.Action == action && item.Provider == provider && item.Actor == actor);
        if (decision == "promote" && !beats)
        {
            throw new DeskException(409, reason);
        }
        return new GovernanceView(
            stored.Id, stored.AtUtc, stored.Actor, stored.Action, stored.TradeId,
            stored.PromptVersion, stored.ModelVersion, stored.Provider, stored.EvidenceJson, stored.DetailJson);
    }

    private DrafterStatus DrafterStatus()
    {
        var spent = SpentToday();
        var active = ShouldCallHosted() ? Provider : "template";
        var promotion = !HostedConfigured ? "baseline" : ShouldCallHosted() ? "promoted" : "not_promoted";
        return new DrafterStatus(
            Provider,
            active,
            promotion,
            spent.Usd,
            spent.InputTokens,
            spent.OutputTokens,
            _options.DailyCostCapUsd,
            active == "template",
            DescribeDrafter(Provider, active, promotion, spent.Usd, _options.DailyCostCapUsd, spent.InputTokens, spent.OutputTokens));
    }

    private static string DescribeDrafter(string configured, string active, string promotion, decimal spent, decimal cap, long inputTokens, long outputTokens)
    {
        var spend = spent.ToString("0.0000", CultureInfo.InvariantCulture);
        var capText = cap.ToString("0.00", CultureInfo.InvariantCulture);
        var tokens = inputTokens + outputTokens > 0
            ? " Tokens today: " + inputTokens.ToString(CultureInfo.InvariantCulture) + " in, " + outputTokens.ToString(CultureInfo.InvariantCulture) + " out."
            : "";
        if (configured is "local" or "")
        {
            return "Active drafter: template. Configured provider: local. Estimated spend today: $" + spend + "."
                + " A hosted model stays off unless Azure OpenAI environment variables are set. The daily cap would be $" + capText + "."
                + tokens;
        }
        if (promotion != "promoted" || active == "template")
        {
            return "Active drafter: template. Configured provider: " + configured + " is not promoted, so drafts stay on the template. Estimated spend today: $"
                + spend + " of the $" + capText + " daily cap." + tokens;
        }
        return "Active drafter: " + active + ". Estimated spend today: $" + spend + " of the $" + capText + " daily cap." + tokens;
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
                assessment.ModelVersion,
                assessment.FallbackReason,
                assessment.EstimatedUsd,
                assessment.InputTokens,
                assessment.OutputTokens),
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
            RepoFiles.Read("eval/prompts/diagnoser.challenger.v0.txt"),
            RepoFiles.Read("eval/prompts/diagnoser.challenger.v0.json"),
            RepoFiles.Read("eval/scorecard/cases.v1.json"),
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
    string DemoTradeId,
    DrafterStatus Drafter);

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
    string ModelVersion,
    string? FallbackReason,
    string? EstimatedUsd,
    long? InputTokens,
    long? OutputTokens);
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

public sealed record DrafterStatus(
    string ConfiguredProvider,
    string ActiveDrafter,
    string Promotion,
    decimal EstimatedUsdToday,
    long InputTokensToday,
    long OutputTokensToday,
    decimal DailyCostCapUsd,
    bool UsesTemplate,
    string Summary);

public sealed class VersionPage
{
    public string Note { get; set; } = "";
    public List<PromptVersionRow> Prompts { get; set; } = [];
    public List<ModelVersionRow> Models { get; set; } = [];
    public List<GovernanceView> Decisions { get; set; } = [];
}

public sealed class PromptVersionRow
{
    public string Id { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Role { get; set; } = "";
    public string EvalStatus { get; set; } = "";
    public string Gate { get; set; } = "";
    public string Promotion { get; set; } = "";
    public double? CitationValidity { get; set; }
    public int? InjectionFollowed { get; set; }
    public int? RefusalCorrect { get; set; }
    public int? RefusalCases { get; set; }
    public double? NumericFaithfulness { get; set; }
    public double? LatencyMeanMs { get; set; }
}

public sealed class ModelVersionRow
{
    public string Id { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Algorithm { get; set; } = "";
    public double Precision { get; set; }
    public double Recall { get; set; }
    public double F1 { get; set; }
    public int TruePositive { get; set; }
    public int FalsePositive { get; set; }
    public int TrueNegative { get; set; }
    public int FalseNegative { get; set; }
    public double Threshold { get; set; }
    public string Note { get; set; } = "";
}
