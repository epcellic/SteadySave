namespace CtrlSSaveAssistant;

internal sealed class CatalogPanel : Panel
{
    internal CatalogPanel() { DoubleBuffered = true; BackColor = Theme.Canvas; }
}

internal sealed class CatalogSection
{
    internal readonly CategoryHeader Header;
    internal readonly CatalogPanel Body = new();
    internal readonly CatalogItem[] Items;
    internal readonly List<ProductCard> Cards = [];
    internal readonly Rectangle[] Slots;
    internal int FullHeight { get; private set; }
    internal double Fraction { get; private set; }
    internal bool Moving => Fraction != (Header.Expanded ? 1 : 0);
    private long _start;
    private double _from;

    internal CatalogSection(string name, CatalogItem[] items, bool expanded)
    {
        Items = items;
        Header = new CategoryHeader(name, items.Count(item => item.Available), items.Length, expanded);
        Body.Visible = expanded;
        Slots = new Rectangle[items.Length];
        Fraction = expanded ? 1 : 0;
    }

    internal void Toggle()
    {
        long now = Environment.TickCount64;
        Advance(now);
        _from = Fraction;
        _start = now;
        Header.SetExpanded(!Header.Expanded);
        Advance(now);
    }

    internal void Advance(long now)
    {
        if (!Moving) return;
        double target = Header.Expanded ? 1 : 0;
        double t = (now - _start) / 160d;
        Fraction = t >= 1 || !Theme.Motion ? target : _from + (target - _from) * Theme.Ease(t);
    }

    internal void Measure(int width, int dpi, HashSet<string> folded)
    {
        int gap = Theme.Px(9, dpi);
        int columns = Math.Clamp((width + gap) / (Theme.Px(182, dpi) + gap), 1, 5);
        int room = Math.Max(columns, width - (columns - 1) * gap);
        int y = 0;
        for (int start = 0; start < Items.Length; start += columns)
        {
            int rowHeight = 0;
            for (int col = 0; col < columns && start + col < Items.Length; col++)
            {
                int index = start + col;
                int height = Theme.Px(folded.Contains(Items[index].Key) ? 65 : 162, dpi);
                int left = room * col / columns;
                Slots[index] = new Rectangle(left + gap * col, y, Math.Max(1, room * (col + 1) / columns - left), height);
                if (index < Cards.Count) Cards[index].Bounds = Slots[index];
                rowHeight = Math.Max(rowHeight, height);
            }
            y += rowHeight + gap;
        }
        FullHeight = y;
    }
}
