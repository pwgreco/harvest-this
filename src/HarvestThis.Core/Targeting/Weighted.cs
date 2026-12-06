namespace HarvestThis.Core.Targeting;

internal static class Weighted
{
    public static T Pick<T>(Random random, IReadOnlyList<T> items, Func<T, double> weight)
    {
        if (items.Count == 0)
        {
            throw new ArgumentException("Nothing to pick from.", nameof(items));
        }

        var total = items.Sum(weight);
        if (!(total > 0) || !double.IsFinite(total))
        {
            return items[random.Next(items.Count)]; // no usable weights: uniform
        }

        var roll = random.NextDouble() * total;
        foreach (var item in items)
        {
            roll -= weight(item);
            if (roll < 0)
            {
                return item;
            }
        }

        return items[^1];
    }
}
