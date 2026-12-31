namespace Apap.Games.AzurPromilia;

internal static class MillView
{
    // Empty positions must form a suffix. No idle labels alone cannot distinguish full from unreadable.
    public static int FreeSlots(bool first, bool second, bool third, bool fourth) =>
        (first, second, third, fourth) switch
        {
            (false, false, false, false) => 0,
            (false, false, false, true) => 1,
            (false, false, true, true) => 2,
            (false, true, true, true) => 3,
            (true, true, true, true) => 4,
            _ => -1
        };

    public static int[] RecipesBySlot(IEnumerable<(int Slot, int Recipe)> labels)
    {
        var slots = Enumerable.Repeat(-1, 7).ToArray();
        foreach (var (slot, recipe) in labels)
        {
            if (slot is < 0 or >= 7 || recipe is < 0 or >= 7 || slots[slot] == recipe) continue;
            if (slots[slot] >= 0 || slots.Contains(recipe)) return Enumerable.Repeat(-1, 7).ToArray();
            slots[slot] = recipe;
        }
        return slots;
    }
}
