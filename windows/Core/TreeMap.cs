namespace MoeOchistka.Core;

public readonly record struct RectD(double X, double Y, double W, double H);

/// <summary>Раскладка «квадратной» карты: площадь блока пропорциональна размеру.</summary>
public static class TreeMap
{
    private static double Worst(List<double> row, double sum, double side)
    {
        double max = row.Max(), min = row.Min();
        double s2 = sum * sum, w2 = side * side;
        return Math.Max(w2 * max / s2, s2 / (w2 * min));
    }

    /// <summary>Возвращает прямоугольники в том же порядке, что sizes. Нулевые и отрицательные размеры получают пустой прямоугольник.</summary>
    public static RectD[] Layout(IReadOnlyList<double> sizes, RectD bounds)
    {
        var res = new RectD[sizes.Count];
        var order = Enumerable.Range(0, sizes.Count).Where(i => sizes[i] > 0).OrderByDescending(i => sizes[i]).ToList();
        if (order.Count == 0 || bounds.W <= 0 || bounds.H <= 0) return res;
        double total = order.Sum(i => sizes[i]);
        double scale = bounds.W * bounds.H / total;
        var rect = bounds;
        int p = 0;
        while (p < order.Count)
        {
            double side = Math.Min(rect.W, rect.H);
            var rowIdx = new List<int> { order[p] };
            var rowAreas = new List<double> { sizes[order[p]] * scale };
            double sum = rowAreas[0];
            double worst = Worst(rowAreas, sum, side);
            int q = p + 1;
            while (q < order.Count)
            {
                double a = sizes[order[q]] * scale;
                rowAreas.Add(a);
                double w2 = Worst(rowAreas, sum + a, side);
                if (w2 <= worst)
                {
                    rowIdx.Add(order[q]);
                    sum += a;
                    worst = w2;
                    q++;
                }
                else
                {
                    rowAreas.RemoveAt(rowAreas.Count - 1);
                    break;
                }
            }

            if (rect.W >= rect.H)
            {
                double colW = sum / rect.H;
                double y = rect.Y;
                for (int k = 0; k < rowIdx.Count; k++)
                {
                    double h = rowAreas[k] / colW;
                    res[rowIdx[k]] = new RectD(rect.X, y, colW, h);
                    y += h;
                }

                rect = new RectD(rect.X + colW, rect.Y, Math.Max(0, rect.W - colW), rect.H);
            }
            else
            {
                double rowH = sum / rect.W;
                double x = rect.X;
                for (int k = 0; k < rowIdx.Count; k++)
                {
                    double w = rowAreas[k] / rowH;
                    res[rowIdx[k]] = new RectD(x, rect.Y, w, rowH);
                    x += w;
                }

                rect = new RectD(rect.X, rect.Y + rowH, rect.W, Math.Max(0, rect.H - rowH));
            }

            p = q;
        }

        return res;
    }
}
