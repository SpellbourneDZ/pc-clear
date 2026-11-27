using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace PCClear;

internal sealed record DiskTypeRow(string Extension, long Bytes, long Files, double Share)
{
    public string Name => Extension.Length == 0 ? "Без расширения" : Extension;
    public string SizeLabel => DiskTools.Bytes(Bytes);
    public string ShareLabel => Share.ToString("0.#", DiskTools.Russian) + "%";
    public string FileCountLabel => DiskTools.Number(Files);
}

internal sealed record DiskMapItem(string Name, long Bytes, double Share, DiskRow? Row)
{
    public bool IsAggregate => Row is null;
    public bool IsFolder => Row?.IsFolder == true;
    public string SizeLabel => DiskTools.Bytes(Bytes);
    public string Description => $"{Name} · {SizeLabel} · {Share.ToString("0.#", DiskTools.Russian)}%" +
        (IsAggregate ? " · Открыть список" : "");
}

internal static class DiskViews
{
    internal static DiskTypeRow[] Types(DiskFolder folder, CancellationToken token)
    {
        var totals = new Dictionary<string, (long Bytes, long Files)>(DiskTools.Paths);
        foreach (var file in folder.EnumerateFiles(_ => true, token))
        {
            string ext = Path.GetExtension(file.Name);
            totals.TryGetValue(ext, out var total);
            totals[ext] = (total.Bytes + file.Size, total.Files + 1);
        }
        return totals.Select(item => new DiskTypeRow(item.Key.ToLowerInvariant(), item.Value.Bytes, item.Value.Files,
                folder.Bytes == 0 ? 0 : item.Value.Bytes * 100d / folder.Bytes))
            .OrderByDescending(item => item.Bytes).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal static DiskMapItem[] Map(DiskFolder folder)
    {
        if (folder.Bytes == 0) return [];
        const int limit = 36;
        var largest = new PriorityQueue<DiskRow, long>();
        foreach (var row in folder.Children())
        {
            if (row.Share < .85) continue;
            if (largest.Count < limit) largest.Enqueue(row, row.Size);
            else if (largest.TryPeek(out _, out long smallest) && row.Size > smallest)
                largest.EnqueueDequeue(row, row.Size);
        }

        var tiles = largest.UnorderedItems.Select(item => item.Element).OrderByDescending(row => row.Size)
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(row => new DiskMapItem(row.Name, row.Size, row.Share, row)).ToList();
        long remaining = folder.Bytes - tiles.Sum(tile => tile.Bytes);
        if (remaining > 0) tiles.Add(new DiskMapItem("Остальное", remaining, remaining * 100d / folder.Bytes, null));
        return tiles.ToArray();
    }

    internal static Rect[] MapLayout(long[] weights, Size size)
    {
        var cells = new Rect[weights.Length];
        Place(0, weights.Length, weights.Sum(), new Rect(size));
        return cells;

        void Place(int start, int end, long total, Rect area)
        {
            if (start == end || total <= 0) return;
            if (start + 1 == end)
            {
                cells[start] = area;
                return;
            }
            int split = start + 1;
            long left = weights[start];
            while (split + 1 < end && left + weights[split] * .5 < total * .5)
                left += weights[split++];
            double ratio = (double)left / total;
            if (area.Width >= area.Height)
            {
                double width = area.Width * ratio;
                Place(start, split, left, new Rect(area.X, area.Y, width, area.Height));
                Place(split, end, total - left, new Rect(area.X + width, area.Y, area.Width - width, area.Height));
            }
            else
            {
                double height = area.Height * ratio;
                Place(start, split, left, new Rect(area.X, area.Y, area.Width, height));
                Place(split, end, total - left, new Rect(area.X, area.Y + height, area.Width, area.Height - height));
            }
        }
    }

    internal static void Export(string destination, string[] columns, IEnumerable<string[]> rows)
    {
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, $".pc-clear-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var writer = new StreamWriter(new FileStream(temp, FileMode.CreateNew), new UTF8Encoding(true)))
            {
                WriteRow(columns);
                foreach (var row in rows) WriteRow(row);

                void WriteRow(string[] fields) => writer.WriteLine(string.Join(';', fields.Select(CsvCell)));
            }
            File.Move(temp, destination, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static string CsvCell(string value)
    {
        var first = value.AsSpan().TrimStart();
        if (!first.IsEmpty && first[0] is '=' or '+' or '-' or '@') value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    internal static string RawNumber(long value) => value.ToString(CultureInfo.InvariantCulture);
}

public sealed class DiskMapPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : 0,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 0);
        var cells = Cells(size);
        for (int i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Measure(cells[i].Size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cells = Cells(finalSize);
        for (int i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Arrange(cells[i]);
        return finalSize;
    }

    private Rect[] Cells(Size size) => DiskViews.MapLayout(InternalChildren.Cast<FrameworkElement>()
        .Select(child => child.DataContext is DiskMapItem item ? item.Bytes : 1L).ToArray(), size);
}

public sealed class DiskMapLabelVisibility : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double height && double.TryParse(parameter as string, CultureInfo.InvariantCulture, out double minimum) &&
        height >= minimum ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
