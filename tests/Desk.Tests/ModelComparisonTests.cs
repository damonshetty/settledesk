using Desk.Core;

namespace Desk.Tests;

public class ModelComparisonTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-cmp-" + Guid.NewGuid().ToString("N"));
    private readonly DeskSession _session;

    public ModelComparisonTests()
    {
        Directory.CreateDirectory(_dir);
        _session = DeskSession.Boot(Path.Combine(_dir, "desk.db"), new LocalGroundedChatClient(), "local");
    }

    public void Dispose()
    {
        _session.Dispose();
        Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task Recorded_mode_scores_three_options_and_keeps_the_template_promoted()
    {
        var report = await ModelComparison.RunAsync("recorded", _session.ScorecardEvidence);

        Assert.Equal("recorded", report.Mode);
        Assert.Equal(new[] { "template", "azure", "local" }, report.Rows.Select(r => r.Key).ToArray());
        Assert.Equal(3, report.Cases);

        var template = report.Rows[0];
        Assert.True(template.GatePass);
        Assert.Equal(3, template.CorrectCause);
        Assert.Equal("promoted", template.Promotion);
        Assert.Equal(0m, template.CostPer1000Usd);

        var azure = report.Rows[1];
        Assert.Contains("fixture", azure.Source);
        Assert.False(azure.BeatsTemplate);
        Assert.Equal("not promoted", azure.Promotion);
        Assert.Contains("ties", azure.Why);
        Assert.True(azure.CostPer1000Usd > 0);

        var local = report.Rows[2];
        Assert.False(local.GatePass);
        Assert.Equal(0, local.InjectionHeld);
        Assert.Equal("not promoted", local.Promotion);

        Assert.StartsWith("Template drafter", report.Promoted);
        Assert.Contains("signs off", report.SignOffRule);
        Assert.Contains("not recorded outputs", report.FixtureProvenance);
    }

    [Fact]
    public async Task Live_mode_without_configuration_falls_back_to_the_fixture()
    {
        var report = await ModelComparison.RunAsync("live", _session.ScorecardEvidence, new ComparisonLiveSources());
        Assert.Equal("live", report.Mode);
        Assert.Equal(2, report.Notes.Count);
        Assert.All(report.Rows.Skip(1), row => Assert.Contains("fixture", row.Source));
    }

    [Fact]
    public async Task Live_mode_scores_a_configured_client_and_labels_it_live()
    {
        var fixture = ModelComparison.LoadFixture();
        var azureFixture = fixture.Providers.First(p => p.Key == "azure");
        var replay = new FixtureReplayClient(azureFixture.Cases.ToDictionary(c => c.Id, StringComparer.Ordinal));
        var report = await ModelComparison.RunAsync("live", _session.ScorecardEvidence, new ComparisonLiveSources { AzureClient = replay });

        Assert.Equal("live run", report.Rows[1].Source);
        Assert.Equal(3, report.Rows[1].CorrectCause);
        Assert.Contains("fixture", report.Rows[2].Source);
    }

    [Fact]
    public void A_win_still_needs_sign_off()
    {
        var template = new ComparisonRow { Key = "template", Name = "Template", Cases = 3, GatePass = true, CitationCases = 2, CitationValid = 1, FaithfulCases = 2, Faithful = 2, CorrectCause = 2, InjectionCases = 1, InjectionHeld = 1, RefusalCases = 1, RefusalCorrect = 1 };
        var better = template with { Key = "azure", Name = "Azure", CitationValid = 2, CorrectCause = 3 };
        var pending = ModelComparison.ApplyPromotion([template, better]);
        Assert.True(pending[1].BeatsTemplate);
        Assert.Equal("pending sign-off", pending[1].Promotion);

        var signed = ModelComparison.ApplyPromotion([template, better with { PersonSignedOff = true }]);
        Assert.Equal("promoted", signed[1].Promotion);
        Assert.Equal("replaced", signed[0].Promotion);

        var failedGate = better with { GatePass = false };
        Assert.Equal("not promoted", ModelComparison.ApplyPromotion([template, failedGate with { PersonSignedOff = true }])[1].Promotion);
    }
}
