namespace TNagy.AIRuntime.Catalog;

/// <summary>The publishers and their models as they were on the date <see cref="AsOf"/>.</summary>
public sealed record ModelCatalog(DateOnly AsOf, IReadOnlyList<Publisher> Publishers)
{
    public int ModelCount => Publishers.Sum(publisher => publisher.Models.Count);

    /// <summary>The catalog reduced to the matching models. Publishers without a match are left out, and the order is kept.</summary>
    public ModelCatalog Filter(ModelFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var publishers = Publishers
            .Select(publisher => new Publisher(
                publisher.Name,
                publisher.Source,
                publisher.Models.Where(model => filter.Matches(publisher, model)).ToList()))
            .Where(publisher => publisher.Models.Count > 0)
            .ToList();

        return this with { Publishers = publishers };
    }
}
