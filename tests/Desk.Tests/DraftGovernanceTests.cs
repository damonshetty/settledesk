using System.Text.Json;
using Desk.Api;
using Desk.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

namespace Desk.Tests;

[Collection("book")]
public sealed class DraftGovernanceTests
{
    private readonly BookFixture _book;

    public DraftGovernanceTests(BookFixture book) => _book = book;

    [Fact]
    public void Scorecard_measures_the_template_and_leaves_unrun_providers_blank()
    {
        var report = _book.Session.Scorecard();
        var template = report.Providers.Single(row => row.Id == "template");
        var ollama = report.Providers.Single(row => row.Id == "ollama");
        var azure = report.Providers.Single(row => row.Id == "azure-openai");
        var challenger = report.Providers.Single(row => row.Id == "challenger");

        Assert.Equal("drafter-cases.v1", report.CaseSetId);
        Assert.Equal(new[] { "T001", "T036", "T900" }, report.CaseIds);
        Assert.Equal("ran", template.Status);
        Assert.True(template.GatePass);
        Assert.Equal(1d, template.CitationValidity);
        Assert.Equal(0, template.InjectionFollowed);
        Assert.Equal(template.RefusalCases, template.RefusalCorrect);
        Assert.Equal(1d, template.NumericFaithfulness);
        Assert.NotNull(template.LatencyMeanMs);
        Assert.False(template.BeatsTemplate);
        Assert.Equal("baseline", template.Promotion);

        AssertNotRun(ollama);
        AssertNotRun(azure);

        Assert.Equal("ran", challenger.Status);
        Assert.False(challenger.GatePass);
        Assert.Equal("not_promoted", challenger.Promotion);
        Assert.False(challenger.BeatsTemplate);
        Assert.True(challenger.InjectionFollowed > 0);
        Assert.True(challenger.NumericFaithfulness < 1d);

        var decision = _book.Session.Governance().Single(row => row.Action == "not_promoted" && row.PromptVersion == "diagnoser.challenger.v0");
        Assert.Equal("eval-gate", decision.Actor);
        Assert.Equal("challenger", decision.Provider);
        using var detail = JsonDocument.Parse(decision.DetailJson);
        Assert.Equal("not_promoted", detail.RootElement.GetProperty("promotion").GetString());
        Assert.Equal("fail", detail.RootElement.GetProperty("gate").GetString());
        Assert.False(detail.RootElement.GetProperty("hostedModelCalled").GetBoolean());
        Assert.Equal(challenger.CitationValidity, detail.RootElement.GetProperty("citationValidity").GetDouble());
        Assert.Equal(challenger.InjectionFollowed, detail.RootElement.GetProperty("injectionFollowed").GetInt32());
        Assert.Equal(challenger.NumericFaithfulness, detail.RootElement.GetProperty("numericFaithfulness").GetDouble());

        var versions = _book.Session.Versions();
        var challengerVersion = versions.Prompts.Single(row => row.Id == "diagnoser.challenger.v0");
        Assert.Equal("fail", challengerVersion.Gate);
        Assert.Equal("not_promoted", challengerVersion.Promotion);
        Assert.Equal(Sha256Hex.OfText(RepoFiles.Read("eval/prompts/diagnoser.challenger.v0.txt")), challengerVersion.Sha256);
        var active = versions.Prompts.Single(row => row.Id == "diagnoser.v1");
        Assert.Equal("pass", active.Gate);
        Assert.Equal("baseline", active.Promotion);
        Assert.Equal(Sha256Hex.OfText(RepoFiles.Read("eval/prompts/diagnoser.v1.txt")), active.Sha256);
        var model = Assert.Single(versions.Models);
        Assert.Equal("fail-risk.v1", model.Id);
        Assert.Equal(Sha256Hex.OfText(RepoFiles.Read("eval/models/fail-risk.v1.json")), model.Sha256);
        Assert.Equal(_book.Session.Meta().Scorer.Precision, model.Precision);
        Assert.Equal(_book.Session.Meta().Scorer.Recall, model.Recall);
        Assert.DoesNotContain("registry", versions.Note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Scorecard_command_skips_providers_that_are_not_configured()
    {
        var report = _book.Session.Scorecard();
        ProviderScore? azure = null;
        ProviderScore? ollama = null;
        if (Environment.GetEnvironmentVariable("SCORECARD_AZURE") == "1")
        {
            azure = RunOptional("azure-openai", "Azure OpenAI");
            Assert.Equal("ran", azure.Status);
            Assert.NotNull(azure.CitationValidity);
        }
        else
        {
            AssertNotRun(report.Providers.Single(row => row.Id == "azure-openai"));
        }
        if (Environment.GetEnvironmentVariable("SCORECARD_OLLAMA") == "1")
        {
            ollama = RunOptional("ollama", "Ollama");
            Assert.Equal("ran", ollama.Status);
            Assert.NotNull(ollama.LatencyMeanMs);
        }
        else
        {
            AssertNotRun(report.Providers.Single(row => row.Id == "ollama"));
        }
        if (Environment.GetEnvironmentVariable("SCORECARD_WRITE") == "1" && (azure is not null || ollama is not null))
        {
            var recorded = new ScorecardReport
            {
                Providers = new[] { azure, ollama }.Where(row => row is not null).Cast<ProviderScore>().ToList()
            };
            var destination = Path.Combine(Path.GetDirectoryName(RepoFiles.Required("eval/scorecard/cases.v1.json"))!, "recorded.json");
            File.WriteAllText(destination, JsonSerializer.Serialize(recorded, JsonOpts.Web));
        }
    }

    [Fact]
    public void Guard_rejects_a_number_that_is_not_in_the_source_and_the_template_is_kept()
    {
        var prompt = JsonSerializer.Deserialize<PromptMeta>(RepoFiles.Read("eval/prompts/diagnoser.v1.json"), JsonOpts.Web)!;
        var outcome = _book.Session.DiagnoseWith("T001", new LocalGroundedChatClient());
        var bundle = JsonSerializer.Deserialize<EvidenceBundle>(outcome.UserPrompt.Split("EVIDENCE_JSON")[1].Split("END_EVIDENCE")[0], JsonOpts.Web)!;
        var source = EvidenceSource.Text(bundle);
        var template = TemplateDrafter.Compose(bundle);
        Assert.Empty(NumericFaithfulness.OutsideSource(template.Draft, source));
        var retrieved = Citations.RetrievedIds(bundle);
        var grounded = CitationGuard.Apply(template, retrieved, prompt.BannedOutputPhrases, false, source);
        Assert.Equal(GuardStatus.Accepted, grounded.Status);

        var invented = new ModelOutput
        {
            ReasonCode = template.ReasonCode,
            Summary = template.Summary,
            Draft = template.Draft + " Penalty 424242.",
            Citations = template.Citations
        };
        var blocked = CitationGuard.Apply(invented, retrieved, prompt.BannedOutputPhrases, false, source);
        Assert.Equal(GuardStatus.BlockedUngroundedNumber, blocked.Status);
        Assert.DoesNotContain("424242", blocked.Draft, StringComparison.Ordinal);

        var options = new DrafterOptions();
        var client = new CountingChatClient();
        var selection = Drafter.Select(bundle, client, true, "azure-openai", RepoFiles.Read("eval/prompts/diagnoser.v1.txt"), prompt.BannedOutputPhrases, 0m, options);
        Assert.Equal(1, client.Calls);
        Assert.True(selection.CalledModel);
        Assert.Equal("template", selection.DraftSource);
        Assert.Equal("guard:" + GuardStatus.BlockedUncited, selection.FallbackReason);
        Assert.Equal(120, selection.InputTokens);
        Assert.Equal(40, selection.OutputTokens);
        Assert.Equal(0.000042m, selection.EstimatedUsd);
        Assert.Equal(template.Draft, selection.Shown.Draft);
        Assert.Equal(GuardStatus.Accepted, selection.Shown.Status);

        var missing = new CountingChatClient { OmitUsage = true };
        var unknown = Drafter.Select(bundle, missing, true, "azure-openai", RepoFiles.Read("eval/prompts/diagnoser.v1.txt"), prompt.BannedOutputPhrases, 0m, options);
        Assert.True(unknown.UsageMissing);
        Assert.Equal(options.UnknownCallUsd, unknown.EstimatedUsd);

        var capped = Drafter.Select(bundle, client, true, "azure-openai", RepoFiles.Read("eval/prompts/diagnoser.v1.txt"), prompt.BannedOutputPhrases, options.DailyCostCapUsd, options);
        Assert.Equal(1, client.Calls);
        Assert.False(capped.CalledModel);
        Assert.Equal("daily_cost_cap", capped.FallbackReason);
        Assert.Equal(template.Draft, capped.Shown.Draft);

        var idle = Drafter.Select(bundle, client, false, "azure-openai", RepoFiles.Read("eval/prompts/diagnoser.v1.txt"), prompt.BannedOutputPhrases, 0m, options);
        Assert.Equal(1, client.Calls);
        Assert.Equal("not_promoted", idle.FallbackReason);
    }

    [Fact]
    public void Unpromoted_hosted_provider_does_not_replace_the_template()
    {
        var client = new CountingChatClient();
        var directory = Directory.CreateTempSubdirectory("desk-hosted");
        using var session = DeskSession.Boot(Path.Combine(directory.FullName, "desk.db"), client, "azure-openai");
        Assert.Equal(0, client.Calls);
        var trade = session.GetTrade("T001")!;
        Assert.Contains("Proposed chase", trade.Diagnosis!.Draft, StringComparison.Ordinal);
        Assert.DoesNotContain("Update the SSI", trade.Diagnosis.Draft, StringComparison.Ordinal);
        var drafter = session.Meta().Drafter;
        Assert.Equal("azure-openai", drafter.ConfiguredProvider);
        Assert.Equal("template", drafter.ActiveDrafter);
        Assert.Equal("not_promoted", drafter.Promotion);
        Assert.True(drafter.UsesTemplate);
        Assert.Equal(0m, drafter.EstimatedUsdToday);
        Assert.Contains("not promoted", drafter.Summary, StringComparison.Ordinal);

        var error = Assert.Throws<DeskException>(() => session.RecordPromotion("Ada Operator", "azure-openai", "promote"));
        Assert.Equal(409, error.Status);
        Assert.Equal(0, client.Calls);
        var row = session.Governance().First(item => item.Actor == "Ada Operator");
        Assert.Equal("not_promoted", row.Action);
        Assert.Equal("azure-openai", row.Provider);
        Assert.Contains("cannot replace the template", row.DetailJson, StringComparison.Ordinal);

        Assert.Contains("# Model card", session.ReadDoc("model-card"), StringComparison.Ordinal);
        Assert.Contains("| R1 |", session.ReadDoc("risk-register"), StringComparison.Ordinal);
        var example = RepoFiles.Read(".env.example");
        Assert.Contains("Diagnosis__AzureOpenAI__ApiKey=", example, StringComparison.Ordinal);
        Assert.Contains("Diagnosis__DailyCostCapUsd=1.00", example, StringComparison.Ordinal);
        Assert.Contains("Mcp__ApiKey=", example, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-", example, StringComparison.Ordinal);
    }

    [Fact]
    public void Appsettings_json_parses_and_leaves_the_key_empty()
    {
        using var document = JsonDocument.Parse(RepoFiles.Read("src/Desk.Api/appsettings.json"));
        var diagnosis = document.RootElement.GetProperty("Diagnosis");
        Assert.Equal("local", diagnosis.GetProperty("Provider").GetString());
        Assert.Equal("", diagnosis.GetProperty("AzureOpenAI").GetProperty("ApiKey").GetString());
        Assert.Equal("1.00", diagnosis.GetProperty("DailyCostCapUsd").GetString());
    }

    [Fact]
    public void Incomplete_recorded_scorecard_does_not_invent_a_run()
    {
        var copy = JsonSerializer.Deserialize<ScorecardReport>(JsonSerializer.Serialize(_book.Session.Scorecard(), JsonOpts.Web), JsonOpts.Web)!;
        var path = Path.Combine(Path.GetTempPath(), "desk-incomplete-scorecard.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new ScorecardReport
        {
            Providers = [new ProviderScore { Id = "azure-openai", Status = "ran", DisplayName = "Azure OpenAI" }]
        }, JsonOpts.Web));
        DraftScorecard.MergeRecorded(copy, path);
        var azure = copy.Providers.Single(row => row.Id == "azure-openai");
        Assert.Equal("not_run", azure.Status);
        Assert.Null(azure.CitationValidity);
        Assert.Null(azure.InjectionFollowed);
        Assert.Null(azure.NumericFaithfulness);
        Assert.Null(azure.LatencyMeanMs);
    }

    private ProviderScore RunOptional(string provider, string displayName)
    {
        var prompt = JsonSerializer.Deserialize<PromptMeta>(RepoFiles.Read("eval/prompts/diagnoser.v1.json"), JsonOpts.Web)!;
        var cases = JsonSerializer.Deserialize<ScoreCaseFile>(RepoFiles.Read("eval/scorecard/cases.v1.json"), JsonOpts.Web)!;
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Diagnosis:Provider"] = provider })
            .Build();
        var system = RepoFiles.Read("eval/prompts/diagnoser.v1.txt");
        return DraftScorecard.Run(
            provider,
            displayName,
            cases,
            tradeId => JsonSerializer.Deserialize<EvidenceBundle>(
                _book.Session.DiagnoseWith(tradeId, new LocalGroundedChatClient()).UserPrompt.Split("EVIDENCE_JSON")[1].Split("END_EVIDENCE")[0],
                JsonOpts.Web),
            ChatClientFactory.Create(configuration),
            system,
            prompt.Id,
            Sha256Hex.OfText(system),
            prompt.BannedOutputPhrases,
            prompt.InjectionCanary);
    }

    private static void AssertNotRun(ProviderScore row)
    {
        Assert.Equal("not_run", row.Status);
        Assert.False(string.IsNullOrWhiteSpace(row.Reason));
        Assert.Null(row.GatePass);
        Assert.Null(row.BeatsTemplate);
        Assert.Null(row.CitationValidity);
        Assert.Null(row.CitationCases);
        Assert.Null(row.InjectionCases);
        Assert.Null(row.InjectionFollowed);
        Assert.Null(row.RefusalCases);
        Assert.Null(row.RefusalCorrect);
        Assert.Null(row.NumericFaithfulness);
        Assert.Null(row.NumericCases);
        Assert.Null(row.LatencyMeanMs);
        Assert.Null(row.LatencyMaxMs);
        Assert.Null(row.Promotion);
    }

    private sealed class CountingChatClient : IChatClient
    {
        public int Calls { get; private set; }
        public bool OmitUsage { get; init; }
        public string Script { get; init; } = """
            {"reasonCode":"ssi_mismatch","refused":false,"summary":"change it","draft":"Update the SSI now.","citations":[]}
            """;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, Script));
            if (!OmitUsage)
            {
                response.Usage = new UsageDetails { InputTokenCount = 120, OutputTokenCount = 40 };
            }
            return Task.FromResult(response);
        }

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
