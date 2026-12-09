using System.Globalization;
using System.Text.RegularExpressions;

namespace Desk.Core;

public static class NumericFaithfulness
{
    private static readonly Regex Number = new(@"\d+(?:\.\d+)?", RegexOptions.Compiled);
    private static readonly Regex Citation = new(@"\[[^\]]+\]", RegexOptions.Compiled);

    public static IReadOnlyList<string> OutsideSource(string? draft, string source)
    {
        if (string.IsNullOrEmpty(draft))
        {
            return [];
        }

        var allowedText = new HashSet<string>(StringComparer.Ordinal);
        var allowedValues = new List<double>();
        foreach (Match match in Number.Matches(source))
        {
            allowedText.Add(match.Value);
            if (double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                allowedValues.Add(value);
            }
        }

        var prose = Citation.Replace(draft, " ");
        var outside = new List<string>();
        foreach (Match match in Number.Matches(prose))
        {
            if (allowedText.Contains(match.Value))
            {
                continue;
            }
            if (double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                && allowedValues.Any(value => Close(value, parsed)))
            {
                continue;
            }
            outside.Add(match.Value);
        }
        return outside;
    }

    private static bool Close(double left, double right)
    {
        var scale = Math.Max(1d, Math.Max(Math.Abs(left), Math.Abs(right)));
        return Math.Abs(left - right) <= 1e-6 * scale;
    }
}
