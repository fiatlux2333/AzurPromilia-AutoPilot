using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.Home;

internal static class EggSelection
{
    internal enum Decision { Wait, Retry, Skip, Start }

    internal static int[] PassTargets(IReadOnlyDictionary<int, (int Free, int Scroll)> nests, bool fill, int open)
    {
        var targets = nests.Where(n => !fill || n.Value.Free > 0).Select(n => n.Key).ToArray();
        int current = Array.IndexOf(targets, open);
        if (current > 0) (targets[0], targets[current]) = (targets[current], targets[0]);
        return targets;
    }

    internal static int ResumeCell(EggPage saved, EggPage current, int next, int height)
    {
        if (current.Thumb.Height == 0 || saved.Thumb.Height == 0 || Math.Abs(current.Thumb.Height - saved.Thumb.Height) > 2)
            return -1;
        return next - 5 * current.RowsMoved(saved, height);
    }

    internal static Decision Choose(bool queued, bool selected, bool protectedEgg, bool confirmed,
        bool retryDue, bool expired)
    {
        if (queued || selected && protectedEgg) return Decision.Skip;
        if (selected && confirmed) return Decision.Start;
        if (expired) return Decision.Skip;
        return !selected && retryDue ? Decision.Retry : Decision.Wait;
    }

}
