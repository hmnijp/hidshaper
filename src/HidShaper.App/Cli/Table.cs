using System.Text;

namespace HidShaper.Cli;

internal static class Table
{
    public static void Print(TextWriter w, IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var widths = new int[headers.Count];
        foreach (var row in rows.Prepend(headers))
        {
            for (var i = 0; i < headers.Count; i++)
                widths[i] = Math.Max(widths[i], row[i].Length);
        }

        WriteRow(w, headers, widths);
        WriteRow(w, widths.Select(x => new string('-', x)).ToList(), widths);
        foreach (var row in rows)
            WriteRow(w, row, widths);
    }

    private static void WriteRow(TextWriter w, IReadOnlyList<string> cells, int[] widths)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < cells.Count; i++)
        {
            sb.Append(cells[i]);
            if (i < cells.Count - 1)
                sb.Append(' ', widths[i] - cells[i].Length + 2);
        }

        w.WriteLine(sb.ToString().TrimEnd());
    }

    /// <summary>Joins "key=value" pairs into lines of roughly <paramref name="width"/> characters.</summary>
    public static IEnumerable<string> Wrap(IEnumerable<string> parts, int width = 76, string indent = "  ")
    {
        var line = new StringBuilder();
        foreach (var part in parts)
        {
            if (line.Length > 0 && line.Length + 1 + part.Length > width)
            {
                yield return indent + line;
                line.Clear();
            }

            if (line.Length > 0)
                line.Append(' ');
            line.Append(part);
        }

        if (line.Length > 0)
            yield return indent + line;
    }
}
