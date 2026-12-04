namespace Shifter.Domain.Entities;

/// <summary>The one way money is rounded to the kopeck, everywhere it is rounded at all.</summary>
// Half a kopeck goes up, away from zero, the way a payroll and an accountant
// round it. Math.Round on its own rounds a decimal half to even, so 752.625
// came out as 752.62 against a payslip's 752.63, and the screen that holds the
// two side by side reported a kopeck that was never missing. Hours, shares and
// percentages are not money and keep their own rounding.
public static class Kopecks
{
    public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    public static decimal? Round(decimal? amount) => amount is decimal value ? Round(value) : null;

    /// <summary>Parts of one figure in whole kopecks, adding up to the figure as it is rounded on its own.</summary>
    public static Dictionary<TKey, decimal> Apportion<TKey>(IReadOnlyDictionary<TKey, decimal> parts)
        where TKey : notnull
        => Apportion(Round(parts.Values.Sum()), parts);

    /// <summary>A whole-kopeck amount shared out in whole kopecks, each share as near its part as the others allow, the shares adding up to the amount exactly.</summary>
    // Largest remainder: every part is cut down to whole kopecks, and the
    // kopecks that leaves over go one each to the parts that lost the most to
    // the cut. Rounding each share on its own and handing the last what was
    // left gave four places 0.005 of 0.02 each as 0.01, 0.01, 0.01 and -0.01.
    // A negative amount is shared as the mirror image of its positive, so the
    // odd kopeck lands in the same place whichever the sign. An amount with a
    // tail is rounded first: shares in whole kopecks cannot add up to it.
    public static Dictionary<TKey, decimal> Apportion<TKey>(decimal amount, IReadOnlyDictionary<TKey, decimal> parts)
        where TKey : notnull
    {
        amount = Round(amount);

        if (amount < 0m)
        {
            return Apportion(-amount, parts.ToDictionary(pair => pair.Key, pair => -pair.Value))
                .ToDictionary(pair => pair.Key, pair => -pair.Value);
        }

        Dictionary<TKey, decimal> shares = parts.ToDictionary(
            pair => pair.Key,
            pair => Math.Floor(pair.Value * 100m) / 100m);

        if (shares.Count == 0) return shares;

        // Who lost the most to the cut first, ties in the parts' own order, so
        // the same figures always share out the same way.
        TKey[] order = [.. parts
            .Select((pair, index) => (pair.Key, Lost: pair.Value * 100m - Math.Floor(pair.Value * 100m), Index: index))
            .OrderByDescending(entry => entry.Lost)
            .ThenBy(entry => entry.Index)
            .Select(entry => entry.Key)];

        // Parts that add up to the amount give or take half a kopeck, which is
        // what every caller passes, leave at most one kopeck for each of them.
        // Going round again only keeps the total exact should one stray further.
        long left = (long)((amount - shares.Values.Sum()) * 100m);

        for (int index = 0; left != 0; index = (index + 1) % order.Length)
        {
            shares[order[index]] += left > 0 ? 0.01m : -0.01m;
            left -= Math.Sign(left);
        }

        return shares;
    }
}
