namespace FoxyNotes.UI.Controls;

internal static class ResponsiveOverflowLayout
{
    public static int ComputeVisibleCount(
        IReadOnlyList<(double Width, bool IsSeparator)> items,
        double availableWidth,
        double itemSpacing,
        double overflowButtonReservedWidth)
    {
        if (items.Count == 0 || availableWidth <= 0)
        {
            return 0;
        }

        double totalWidth = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                totalWidth += itemSpacing;
            }

            totalWidth += items[i].Width;
        }

        if (totalWidth <= availableWidth)
        {
            return items.Count;
        }

        double budget = Math.Max(0, availableWidth - overflowButtonReservedWidth);
        double usedWidth = 0;
        int visibleCount = 0;

        for (int i = 0; i < items.Count; i++)
        {
            double nextWidth = (i > 0 ? itemSpacing : 0) + items[i].Width;
            if (usedWidth + nextWidth > budget)
            {
                break;
            }

            usedWidth += nextWidth;
            visibleCount = i + 1;
        }

        while (visibleCount > 0 && items[visibleCount - 1].IsSeparator)
        {
            visibleCount--;
        }

        return visibleCount;
    }
}
