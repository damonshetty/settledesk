using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Trainers;

namespace Desk.Core;

public sealed class RiskExample
{
    public bool Label { get; set; }
    public float SsiMismatch { get; set; }
    public float QtyDiffPct { get; set; }
    public float PriceDiffPct { get; set; }
    public float CashCover { get; set; }
    public float SecurityCover { get; set; }
    public float Holiday { get; set; }
    public float ConfirmMissing { get; set; }
    public float AllocationMissing { get; set; }
    public float MinutesToCutoffScaled { get; set; }
}

public sealed class RiskPrediction
{
    [ColumnName("PredictedLabel")]
    public bool PredictedLabel { get; set; }

    public float Probability { get; set; }
    public float Score { get; set; }
}

public sealed class Confusion
{
    public int TrainRows { get; init; }
    public int TestRows { get; init; }
    public int TestPositives { get; init; }
    public int TestNegatives { get; init; }
    public int TruePositive { get; init; }
    public int FalsePositive { get; init; }
    public int TrueNegative { get; init; }
    public int FalseNegative { get; init; }
    public double Precision { get; init; }
    public double Recall { get; init; }
    public double F1 { get; init; }
    public double Threshold { get; init; }
}

public sealed class ScoreResult
{
    public required Dictionary<string, (double Risk, bool Predicted, string FeatureJson)> ByTrade { get; init; }
    public required Confusion Test { get; init; }
}

public static class FailRiskScorer
{
    public static ScoreResult Score(IReadOnlyList<FeatureBuilder.Vector> rows, ModelMeta model)
    {
        var train = rows.Where(r => r.Split == "train").Select(ToExample).ToList();
        var test = rows.Where(r => r.Split == "test").Select(ToExample).ToList();
        var ml = new MLContext(seed: model.Seed);
        var trainer = new LbfgsLogisticRegressionBinaryTrainer.Options
        {
            LabelColumnName = nameof(RiskExample.Label),
            FeatureColumnName = "Features",
            L2Regularization = 0.01f,
            MaximumNumberOfIterations = 200
        };
        var pipeline = ml.Transforms.Concatenate(
                "Features",
                nameof(RiskExample.SsiMismatch),
                nameof(RiskExample.QtyDiffPct),
                nameof(RiskExample.PriceDiffPct),
                nameof(RiskExample.CashCover),
                nameof(RiskExample.SecurityCover),
                nameof(RiskExample.Holiday),
                nameof(RiskExample.ConfirmMissing),
                nameof(RiskExample.AllocationMissing))
            .Append(ml.BinaryClassification.Trainers.LbfgsLogisticRegression(trainer));
        var trained = pipeline.Fit(ml.Data.LoadFromEnumerable(train));
        var engine = ml.Model.CreatePredictionEngine<RiskExample, RiskPrediction>(trained);
        var probabilities = new Dictionary<string, (double Risk, string FeatureJson)>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var prediction = engine.Predict(ToExample(row));
            probabilities[row.TradeId] = (Probability(prediction), FeatureJson(row));
        }

        var threshold = ChooseThreshold(rows.Where(row => row.Split == "train").ToList(), probabilities);
        var byTrade = new Dictionary<string, (double Risk, bool Predicted, string FeatureJson)>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var (risk, features) = probabilities[row.TradeId];
            byTrade[row.TradeId] = (risk, risk >= threshold, features);
        }

        var (tp, fp, tn, fn) = Counts(rows.Where(row => row.Split == "test"), byTrade);
        var precision = tp + fp == 0 ? 0 : (double)tp / (tp + fp);
        var recall = tp + fn == 0 ? 0 : (double)tp / (tp + fn);
        var f1 = precision + recall == 0 ? 0 : 2 * precision * recall / (precision + recall);
        return new ScoreResult
        {
            ByTrade = byTrade,
            Test = new Confusion
            {
                TrainRows = train.Count,
                TestRows = test.Count,
                TestPositives = test.Count(r => r.Label),
                TestNegatives = test.Count(r => !r.Label),
                TruePositive = tp,
                FalsePositive = fp,
                TrueNegative = tn,
                FalseNegative = fn,
                Precision = precision,
                Recall = recall,
                F1 = f1,
                Threshold = threshold
            }
        };
    }

    private static double ChooseThreshold(IReadOnlyList<FeatureBuilder.Vector> train, Dictionary<string, (double Risk, string FeatureJson)> probabilities)
    {
        var bestThreshold = 0.5;
        var bestF1 = -1d;
        var bestPrecision = -1d;
        for (var step = 1; step <= 19; step++)
        {
            var threshold = step / 20d;
            var (tp, fp, _, fn) = Counts(train, probabilities.ToDictionary(
                item => item.Key,
                item => (item.Value.Risk, item.Value.Risk >= threshold, item.Value.FeatureJson),
                StringComparer.Ordinal));
            var precision = tp + fp == 0 ? 0 : (double)tp / (tp + fp);
            var recall = tp + fn == 0 ? 0 : (double)tp / (tp + fn);
            var f1 = precision + recall == 0 ? 0 : 2 * precision * recall / (precision + recall);
            if (f1 > bestF1 + 1e-12 || (Math.Abs(f1 - bestF1) <= 1e-12 && precision > bestPrecision))
            {
                bestF1 = f1;
                bestPrecision = precision;
                bestThreshold = threshold;
            }
        }
        return bestThreshold;
    }

    private static (int Tp, int Fp, int Tn, int Fn) Counts(
        IEnumerable<FeatureBuilder.Vector> rows,
        Dictionary<string, (double Risk, bool Predicted, string FeatureJson)> byTrade)
    {
        var tp = 0;
        var fp = 0;
        var tn = 0;
        var fn = 0;
        foreach (var row in rows)
        {
            if (!byTrade.TryGetValue(row.TradeId, out var scored))
            {
                continue;
            }
            if (scored.Predicted && row.Label) tp++;
            else if (scored.Predicted && !row.Label) fp++;
            else if (!scored.Predicted && row.Label) fn++;
            else tn++;
        }
        return (tp, fp, tn, fn);
    }

    private static float Probability(RiskPrediction prediction)
    {
        if (!float.IsNaN(prediction.Probability) && prediction.Probability > 0)
        {
            return prediction.Probability;
        }
        var score = prediction.Score;
        var exp = Math.Exp(Math.Clamp(score, -30, 30));
        return (float)(exp / (1d + exp));
    }

    private static RiskExample ToExample(FeatureBuilder.Vector row) => new()
    {
        Label = row.Label,
        SsiMismatch = row.SsiMismatch,
        QtyDiffPct = row.QtyDiffPct,
        PriceDiffPct = row.PriceDiffPct,
        CashCover = row.CashCover,
        SecurityCover = row.SecurityCover,
        Holiday = row.Holiday,
        ConfirmMissing = row.ConfirmMissing,
        AllocationMissing = row.AllocationMissing,
        MinutesToCutoffScaled = row.MinutesToCutoffScaled
    };

    public static string FeatureJson(FeatureBuilder.Vector row) =>
        System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, double>
        {
            ["ssiMismatch"] = row.SsiMismatch,
            ["qtyScaled"] = row.QtyDiffPct,
            ["priceScaled"] = row.PriceDiffPct,
            ["cashShortfall"] = row.CashCover,
            ["securityShortfall"] = row.SecurityCover,
            ["holiday"] = row.Holiday,
            ["confirmMissing"] = row.ConfirmMissing,
            ["allocationMissing"] = row.AllocationMissing
        }, JsonOpts.Web);
}
