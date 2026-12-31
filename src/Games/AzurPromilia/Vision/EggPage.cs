using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public readonly record struct EggPage(PixelRect Thumb, int FirstY, int Rows, bool Bottom)
{
    public bool Matches(PixelRect thumb, int firstY) => Math.Abs(Thumb.Y - thumb.Y) <= 2 &&
        Math.Abs(Thumb.Height - thumb.Height) <= 2 && Math.Abs(FirstY - firstY) <= 5;

    // Thumb travel measures content displacement. Include the offset of the first complete row.
    public int RowsMoved(EggPage previous, int gridHeight)
    {
        double moved = 5.0 * ((Thumb.Y - previous.Thumb.Y) / (double)Thumb.Height +
            (FirstY - previous.FirstY) / (double)gridHeight);
        return (int)Math.Round(moved);
    }

    public int Overlap(EggPage previous, int gridHeight) =>
        Math.Clamp(previous.Rows - RowsMoved(previous, gridHeight), 0, previous.Rows);
}
