using System.Globalization;
using System.Text.RegularExpressions;

namespace VpnHood.AppUi.Common;

/// <summary>Reads how long a plan runs, which a store and the portal say as ISO 8601 does, as "P3M" and "P1Y".</summary>
public static partial class PlanPeriod
{
    private const int MonthsOfYear = 12;

    /// <summary>Finds the months that a plan runs, as 3 for "P3M" and 12 for "P1Y".</summary>
    /// <param name="period">The period, or <see langword="null"/>.</param>
    /// <returns>The months, or <see langword="null"/> for none and for a period that is not in whole months, as "P1W".</returns>
    public static int? FindMonths(string? period)
    {
        var match = PeriodRegex().Match(period ?? "");
        if (!match.Success)
            return null;

        var count = int.Parse(match.Groups["count"].Value, CultureInfo.InvariantCulture);
        return match.Groups["unit"].Value == "Y" ? count * MonthsOfYear : count;
    }

    [GeneratedRegex(@"^P(?<count>[1-9]\d{0,2})(?<unit>[MY])$")]
    private static partial Regex PeriodRegex();
}
