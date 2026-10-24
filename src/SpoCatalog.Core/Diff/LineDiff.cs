namespace SpoCatalog.Core.Diff;

public enum LineOp
{
    Same,
    Added,
    Deleted,
}

public readonly record struct DiffLine(LineOp Op, string Text);

/// <summary>
/// 行単位の差分 (最長共通部分列)。前後の共通部分を先に落とすので、
/// 記事の一部だけが変わった普通の場合は小さな表で済む。
/// </summary>
public static class LineDiff
{
    /// <summary>これを超える大きさの表は作らず、残りを「全部消して全部足した」とみなす。</summary>
    private const long MaxCells = 4_000_000;

    public static List<DiffLine> Compute(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var result = new List<DiffLine>();
        var head = 0;
        while (head < before.Count && head < after.Count && before[head] == after[head]) head++;
        var tailB = before.Count;
        var tailA = after.Count;
        while (tailB > head && tailA > head && before[tailB - 1] == after[tailA - 1])
        {
            tailB--;
            tailA--;
        }

        for (var i = 0; i < head; i++) result.Add(new DiffLine(LineOp.Same, before[i]));

        var n = tailB - head;
        var m = tailA - head;
        if ((long)n * m > MaxCells)
        {
            for (var i = head; i < tailB; i++) result.Add(new DiffLine(LineOp.Deleted, before[i]));
            for (var j = head; j < tailA; j++) result.Add(new DiffLine(LineOp.Added, after[j]));
        }
        else
        {
            // lcs[i, j] = before[head+i..] と after[head+j..] の最長共通部分列の長さ
            var lcs = new int[n + 1, m + 1];
            for (var i = n - 1; i >= 0; i--)
            {
                for (var j = m - 1; j >= 0; j--)
                {
                    lcs[i, j] = before[head + i] == after[head + j]
                        ? lcs[i + 1, j + 1] + 1
                        : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
                }
            }

            int x = 0, y = 0;
            while (x < n && y < m)
            {
                if (before[head + x] == after[head + y])
                {
                    result.Add(new DiffLine(LineOp.Same, before[head + x]));
                    x++;
                    y++;
                }
                else if (lcs[x + 1, y] >= lcs[x, y + 1])
                {
                    result.Add(new DiffLine(LineOp.Deleted, before[head + x++]));
                }
                else
                {
                    result.Add(new DiffLine(LineOp.Added, after[head + y++]));
                }
            }

            while (x < n) result.Add(new DiffLine(LineOp.Deleted, before[head + x++]));
            while (y < m) result.Add(new DiffLine(LineOp.Added, after[head + y++]));
        }

        for (var i = tailB; i < before.Count; i++) result.Add(new DiffLine(LineOp.Same, before[i]));
        return result;
    }

    public static List<DiffLine> Compute(string before, string after) =>
        Compute(Split(before), Split(after));

    public static string[] Split(string text) =>
        string.IsNullOrEmpty(text) ? [] : text.Replace("\r", "").Split('\n');

    /// <summary>「+3 行 / -1 行」の形の要約。</summary>
    public static string Summary(IReadOnlyList<DiffLine> lines)
    {
        var add = lines.Count(l => l.Op == LineOp.Added);
        var del = lines.Count(l => l.Op == LineOp.Deleted);
        return $"+{add} 行 / -{del} 行";
    }
}
