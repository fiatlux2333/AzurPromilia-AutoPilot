using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed partial class KiboResources
{
    public DiscoverySnapshot Single(DiscoveryMeasurement find, Func<string, KiboMap> catalog) => Group([find], catalog);

    // Group only these batches. The full index would hand a repeated find to an earlier patrol.
    public DiscoverySnapshot PatrolFinds(RunJournal journal, IEnumerable<long> batches, Func<string, KiboMap> catalog) =>
        Group(batches.SelectMany(batch => journal.ReadDiscoveries(batch))
            .OrderByDescending(m => m.Quality).ThenBy(m => m.Item.Id).ToArray(), catalog);
}
