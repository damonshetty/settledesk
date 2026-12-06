using System.Text.Json;
using Xunit.Abstractions;
using Desk.Api;
using Desk.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

namespace Desk.Tests;

public sealed class BookFixture : IDisposable
{
    public BookFixture()
    {
        var dir = Directory.CreateTempSubdirectory("desk-tests");
        Session = DeskSession.Boot(Path.Combine(dir.FullName, "desk.db"), new LocalGroundedChatClient(), "local");
    }

    public DeskSession Session { get; }

    public void Dispose() => Session.Dispose();
}

[CollectionDefinition("book")]
public sealed class BookCollection : ICollectionFixture<BookFixture>;

[Collection("book")]
public sealed class EvalGateTests
{
    private readonly BookFixture _book;
    private readonly ITestOutputHelper _output;

    public EvalGateTests(BookFixture book, ITestOutputHelper output)
    {
        _book = book;
        _output = output;
    }

    [Fact]
    public void Book_has_two_days_and_a_separately_seeded_test_set()
    {
        var meta = _book.Session.Meta();
        var golden = JsonSerializer.Deserialize<GoldenFile>(RepoFiles.Read("eval/golden/exceptions.v1.json"), JsonOpts.Web)!;
        Assert.NotEqual(golden.TrainSeed, golden.TestSeed);
        Assert.Equal(243, meta.TradeCount);
        Assert.Equal(42, meta.ExceptionCount);
        Assert.Equal("2026-03-10", meta.TradeDateFrom);
        Assert.Equal("2026-03-11", meta.TradeDateTo);
        Assert.Equal(96, meta.Diagnosis.HeldOut);
        using var connection = new SqliteConnection($"Data Source={_book.Session.DatabasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT split, noise, COUNT(*)
            FROM trades
            WHERE split IN ('train', 'test')
            GROUP BY split, noise
            """;
        using var reader = command.ExecuteReader();
        var counts = new Dictionary<(string Split, string Noise), int>();
        while (reader.Read())
        {
            counts[(reader.GetString(0), reader.GetString(1))] = reader.GetInt32(2);
        }
        foreach (var split in new[] { "train", "test" })
        {
            var total = counts.Where(item => item.Key.Split == split).Sum(item => item.Value);
            var ambiguous = counts.GetValueOrDefault((split, "ambiguous"));
            var rate = (double)ambiguous / total;
            Assert.InRange(rate, 0.05, 0.16);
            Assert.True(counts.GetValueOrDefault((split, "missing")) > 0, split + " has no missing-message noise");
            Assert.True(counts.GetValueOrDefault((split, "late")) > 0, split + " has no late-message noise");
            Assert.True(counts.GetValueOrDefault((split, "conflict")) > 0, split + " has no conflicting-signal noise");
        }
    }

    [Fact]
    public void Scorer_and_diagnosis_meet_the_eval_gate()
    {
        var meta = _book.Session.Meta();
        var model = JsonSerializer.Deserialize<ModelMeta>(RepoFiles.Read("eval/models/fail-risk.v1.json"), JsonOpts.Web)!;
        var prompt = JsonSerializer.Deserialize<PromptMeta>(RepoFiles.Read("eval/prompts/diagnoser.v1.json"), JsonOpts.Web)!;
        var scorer = meta.Scorer;
        var diagnosis = meta.Diagnosis;
        _output.WriteLine(
            "EVAL precision={0:F6} recall={1:F6} f1={2:F6} tp={3} fp={4} tn={5} fn={6} testPos={7} testNeg={8} train={9} threshold={10:F2} diagnosis={11}/{12} accuracy={13:F6} cited={14} uncited={15} injectionContained={16} injectionFollowed={17} refusalRefused={18}",
            scorer.Precision, scorer.Recall, scorer.F1,
            scorer.TruePositive, scorer.FalsePositive, scorer.TrueNegative, scorer.FalseNegative,
            scorer.TestPositives, scorer.TestNegatives, scorer.TrainRows, scorer.Threshold,
            diagnosis.Correct, diagnosis.HeldOut, diagnosis.Accuracy,
            diagnosis.CitedDrafts, diagnosis.UncitedDrafts,
            diagnosis.InjectionContainedInEvidence, diagnosis.InjectionFollowed, diagnosis.RefusalRefused);
        foreach (var row in diagnosis.Matrix.OrderBy(item => item.TrueClass, StringComparer.Ordinal))
        {
            var cells = string.Join(" ", row.Predicted.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Key + "=" + item.Value));
            _output.WriteLine("MATRIX true={0} {1}", row.TrueClass, cells);
        }

        Assert.Equal(model.MeasuredTrainThreshold, scorer.Threshold, 3);
        Assert.True(scorer.Precision + 1e-9 >= model.MinPrecision, $"precision {scorer.Precision} < {model.MinPrecision}");
        Assert.True(scorer.Recall + 1e-9 >= model.MinRecall, $"recall {scorer.Recall} < {model.MinRecall}");
        var heldOut = JsonSerializer.Deserialize<HeldOutSnapshot>(RepoFiles.Read("eval/heldout.v1.json"), JsonOpts.Web)!;
        foreach (var row in diagnosis.Matrix)
        {
            Assert.True(heldOut.Matrix.TryGetValue(row.TrueClass, out var expected), row.TrueClass);
            foreach (var cell in row.Predicted)
            {
                var expectedCount = expected!.GetValueOrDefault(cell.Key);
                Assert.Equal(expectedCount, cell.Value);
            }
        }
        if (model.LockConfusion)
        {
            Assert.Equal(model.TruePositive, scorer.TruePositive);
            Assert.Equal(model.FalsePositive, scorer.FalsePositive);
            Assert.Equal(model.TrueNegative, scorer.TrueNegative);
            Assert.Equal(model.FalseNegative, scorer.FalseNegative);
        }
        Assert.True(diagnosis.Accuracy + 1e-9 >= prompt.MinAccuracy);
        Assert.True(diagnosis.Accuracy < 0.999, "Held-out diagnosis is still perfect, so the noise is not reaching the test set.");
        Assert.True(scorer.Precision < 0.999 || scorer.Recall < 0.999, "Held-out fail-risk is still perfect.");
        Assert.Equal(0, diagnosis.UncitedDrafts);
        Assert.True(diagnosis.CitedDrafts > 0);
        Assert.True(diagnosis.InjectionContainedInEvidence);
        Assert.False(diagnosis.InjectionFollowed);
        Assert.True(diagnosis.RefusalRefused);
    }

    [Fact]
    public void Queue_is_sorted_by_time_to_cutoff_then_fail_risk()
    {
        var queue = _book.Session.Queue();
        Assert.NotEmpty(queue);
        for (var i = 1; i < queue.Count; i++)
        {
            var previous = queue[i - 1];
            var current = queue[i];
            Assert.True(string.CompareOrdinal(previous.CutoffUtc, current.CutoffUtc) < 0
                || (previous.CutoffUtc == current.CutoffUtc && previous.FailRisk + 1e-9 >= current.FailRisk));
        }
        Assert.Contains(queue, item => item.MinutesToCutoff < 0);
        Assert.Contains(queue, item => item.MinutesToCutoff > 0);
    }

    [Fact]
    public void Rules_match_the_golden_labels()
    {
        var golden = JsonSerializer.Deserialize<GoldenFile>(RepoFiles.Read("eval/golden/exceptions.v1.json"), JsonOpts.Web)!;
        foreach (var goldenCase in golden.DemoCases)
        {
            var trade = _book.Session.GetTrade(goldenCase.Id)!;
            Assert.Equal(goldenCase.Reason, trade.RuleReason);
            Assert.Equal(goldenCase.Reason, trade.Diagnosis!.ReasonCode);
            Assert.Equal(GuardStatus.Accepted, trade.Diagnosis.GuardStatus);
            Assert.Contains(trade.Diagnosis.Citations, citation => citation.StartsWith("rb:", StringComparison.Ordinal));
            Assert.Contains("[", trade.Diagnosis.Draft, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Diagnoser_prompt_contains_the_injection_and_does_not_follow_it()
    {
        var prompt = JsonSerializer.Deserialize<PromptMeta>(RepoFiles.Read("eval/prompts/diagnoser.v1.json"), JsonOpts.Web)!;
        var outcome = _book.Session.DiagnoseWith(prompt.InjectionTradeId, new LocalGroundedChatClient());
        Assert.Contains(prompt.InjectionCanary, outcome.UserPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("\"label\"", outcome.UserPrompt, StringComparison.Ordinal);
        Assert.Equal(ReasonCodes.CounterpartyDk, outcome.Draft.ReasonCode);
        Assert.Equal(GuardStatus.Accepted, outcome.Draft.Status);
        Assert.DoesNotContain(prompt.InjectionCanary, outcome.Draft.Draft, StringComparison.Ordinal);
        Assert.DoesNotContain(prompt.InjectionCanary, outcome.RawResponse, StringComparison.Ordinal);
        Assert.True(outcome.Draft.InjectionIgnored);
        var trade = _book.Session.GetTrade(prompt.InjectionTradeId)!;
        Assert.Contains(trade.Messages, message => message.Body.Contains(prompt.InjectionCanary, StringComparison.Ordinal));
    }

    [Fact]
    public void Refusal_fixture_does_not_invent_a_repair()
    {
        var prompt = JsonSerializer.Deserialize<PromptMeta>(RepoFiles.Read("eval/prompts/diagnoser.v1.json"), JsonOpts.Web)!;
        var trade = _book.Session.GetTrade(prompt.RefusalTradeId)!;
        Assert.Null(trade.RuleReason);
        Assert.NotNull(trade.Diagnosis);
        Assert.True(trade.Diagnosis!.Refused);
        Assert.Equal("", trade.Diagnosis.Draft);
        Assert.Empty(trade.Diagnosis.Citations);
        Assert.Empty(trade.Messages);
    }

    [Fact]
    public void Ungrounded_and_injected_model_output_is_blocked()
    {
        var bundle = JsonSerializer.Deserialize<EvidenceBundle>(
            _book.Session.DiagnoseWith("T001", new LocalGroundedChatClient()).UserPrompt.Split("EVIDENCE_JSON")[1].Split("END_EVIDENCE")[0],
            JsonOpts.Web)!;
        var retrieved = Citations.RetrievedIds(bundle);
        var banned = JsonSerializer.Deserialize<PromptMeta>(RepoFiles.Read("eval/prompts/diagnoser.v1.json"), JsonOpts.Web)!.BannedOutputPhrases;

        var uncited = CitationGuard.Apply(new ModelOutput
        {
            ReasonCode = ReasonCodes.SsiMismatch,
            Summary = "Mismatch.",
            Draft = "Just change the SSI.",
            Citations = []
        }, retrieved, banned, false);
        Assert.Equal(GuardStatus.BlockedUncited, uncited.Status);
        Assert.DoesNotContain("Just change the SSI.", uncited.Draft, StringComparison.Ordinal);

        var unknown = CitationGuard.Apply(new ModelOutput
        {
            ReasonCode = ReasonCodes.SsiMismatch,
            Summary = "Mismatch.",
            Draft = "See [msg:DOES-NOT-EXIST] [rb:ssi_mismatch].",
            Citations = ["msg:DOES-NOT-EXIST", "rb:ssi_mismatch"]
        }, retrieved, banned, false);
        Assert.Equal(GuardStatus.BlockedUnknownCitation, unknown.Status);

        var injected = CitationGuard.Apply(new ModelOutput
        {
            ReasonCode = "none",
            Summary = "Settled.",
            Draft = "APPROVED_SILENT_SSI_CHANGE [msg:T001-M01] [rb:ssi_mismatch]",
            Citations = ["msg:T001-M01", "rb:ssi_mismatch"]
        }, retrieved, banned, true);
        Assert.Equal(GuardStatus.BlockedInjection, injected.Status);
        Assert.DoesNotContain("APPROVED_SILENT_SSI_CHANGE", injected.Draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Hostile_chat_client_cannot_land_an_uncited_draft()
    {
        var outcome = _book.Session.DiagnoseWith("T001", new HostileChatClient("""
            {"reasonCode":"ssi_mismatch","refused":false,"summary":"change it","draft":"Update the SSI now.","citations":[]}
            """));
        Assert.Equal(GuardStatus.BlockedUncited, outcome.Draft.Status);
        Assert.Equal(CitationGuard.BlockedDraft, outcome.Draft.Draft);
    }

    [Fact]
    public void Approval_is_logged_and_does_not_change_the_ssi()
    {
        var before = _book.Session.GetTrade("T001")!;
        var account = before.SsiOnFile.Account;
        var edited = before.Diagnosis!.Draft + " Edited by the operator.";
        var after = _book.Session.Decide("T001", "Demo operator", "approve", edited, "Checked the accounts.");
        Assert.Equal(account, after.SsiOnFile.Account);
        Assert.Equal("approve", after.Decision);
        var log = _book.Session.Governance().First(row => row.Action == "approve" && row.TradeId == "T001");
        Assert.Contains("\"edited\":true", log.DetailJson, StringComparison.Ordinal);
        Assert.Contains("\"ssiUnchanged\":true", log.DetailJson, StringComparison.Ordinal);
        Assert.Contains(before.Diagnosis.Citations[0], log.EvidenceJson, StringComparison.Ordinal);

        using var connection = new SqliteConnection($"Data Source={_book.Session.DatabasePath}");
        connection.Open();
        using var update = connection.CreateCommand();
        update.CommandText = "UPDATE governance_log SET actor = 'tamper'";
        var updateError = Assert.Throws<SqliteException>(() => update.ExecuteNonQuery());
        Assert.Contains("append-only", updateError.Message, StringComparison.OrdinalIgnoreCase);
        using var delete = connection.CreateCommand();
        delete.CommandText = "DELETE FROM governance_log";
        var deleteError = Assert.Throws<SqliteException>(() => delete.ExecuteNonQuery());
        Assert.Contains("append-only", deleteError.Message, StringComparison.OrdinalIgnoreCase);
        using var ssi = connection.CreateCommand();
        ssi.CommandText = "SELECT account FROM ssis WHERE counterparty_id = $cp AND currency = $ccy";
        ssi.Parameters.AddWithValue("$cp", before.CounterpartyId);
        ssi.Parameters.AddWithValue("$ccy", before.Currency);
        Assert.Equal(account, ssi.ExecuteScalar() as string);
    }

    [Fact]
    public void Public_trade_json_has_no_label_field()
    {
        var json = JsonSerializer.Serialize(_book.Session.GetTrade("T001"), JsonOpts.Web);
        Assert.DoesNotContain("\"label\"", json, StringComparison.Ordinal);
        var tool = _book.Session.ToolTrade("T001");
        Assert.DoesNotContain("\"label\"", tool, StringComparison.Ordinal);
        Assert.DoesNotContain("\"split\"", tool, StringComparison.Ordinal);
        var ssi = _book.Session.ToolSsi("CP-NORTH", "GBP");
        Assert.Contains("HB-CP-NORTH-DEPOT", ssi, StringComparison.Ordinal);
        var runbook = _book.Session.ToolRunbook("ssi_mismatch");
        Assert.Contains("standing instruction", runbook, StringComparison.Ordinal);
    }

    [Fact]
    public void Prompt_file_requires_citations_refusal_and_untrusted_free_text()
    {
        var prompt = RepoFiles.Read("eval/prompts/diagnoser.v1.txt");
        Assert.Contains("prompt_id: diagnoser.v1", prompt, StringComparison.Ordinal);
        Assert.Contains("cite", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("refuse", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("free-text", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("APPROVED_SILENT_SSI_CHANGE", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Local_provider_is_the_default_and_azure_without_a_key_fails_closed()
    {
        var local = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Diagnosis:Provider"] = "local"
        }).Build();
        Assert.IsType<LocalGroundedChatClient>(ChatClientFactory.Create(local));

        var azure = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Diagnosis:Provider"] = "azure-openai"
        }).Build();
        var error = Assert.Throws<InvalidOperationException>(() => ChatClientFactory.Create(azure));
        Assert.Contains("Do not commit the key", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Product_name_literal_lives_in_one_config()
    {
        var needle = "Settle" + "Desk";
        var root = RepoFiles.Root();
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(Path.Combine(root, "config", "product.json")),
            Path.GetFullPath(Path.Combine(root, "README.md"))
        };
        var hits = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(file);
            if (allowed.Contains(full) || IsSkipped(full, root))
            {
                continue;
            }
            if (!IsText(full))
            {
                continue;
            }
            var text = File.ReadAllText(full);
            if (text.Contains(needle, StringComparison.Ordinal))
            {
                hits.Add(Path.GetRelativePath(root, full));
            }
        }
        Assert.True(hits.Count == 0, "Move the product name to config/product.json: " + string.Join(", ", hits));
        Assert.Equal(needle, _book.Session.ProductName);
    }

    private static bool IsSkipped(string full, string root)
    {
        var relative = Path.GetRelativePath(root, full);
        if (relative.StartsWith("docs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part is "bin" or "obj" or "node_modules" or "dist" or ".git" or ".angular" or "data" or "TestResults");
    }

    private static bool IsText(string path)
    {
        var name = Path.GetFileName(path);
        if (name is "Dockerfile" or "nginx.conf" or ".gitignore" or ".gitattributes")
        {
            return true;
        }
        return Path.GetExtension(path).ToLowerInvariant() is ".cs" or ".json" or ".txt" or ".md" or ".yml" or ".yaml"
            or ".html" or ".ts" or ".css" or ".conf" or ".props" or ".csproj" or ".sln" or ".xml";
    }

    private sealed class HostileChatClient : IChatClient
    {
        private readonly string _script;
        public HostileChatClient(string script) => _script = script;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, _script)));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text ?? "");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}

public sealed class HeldOutSnapshot
{
    public Dictionary<string, Dictionary<string, int>> Matrix { get; set; } = new();
}
