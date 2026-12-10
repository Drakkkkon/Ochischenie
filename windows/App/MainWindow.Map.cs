using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoeOchistka.Core;

namespace MoeOchistka;

public sealed partial class MainWindow
{
    private string? _mapPath;
    private List<MapNode>? _mapNodes;
    private string? _mapLoaded;
    private bool _mapLoading;
    private CancellationTokenSource? _mapCts;

    private static readonly string[] MapColors = { "#1F6FEB", "#0F9D8A", "#F59E0B", "#8B5CF6", "#E5484D", "#3B82F6", "#14B8A6", "#D97706" };

    public void OpenMap(string path)
    {
        _tab = 4;
        MapGo(path);
    }

    private void MapGo(string path)
    {
        _mapCts?.Cancel();
        _mapLoading = false;
        _mapPath = path;
        _mapNodes = null;
        _mapLoaded = null;
        _animateNext = true;
        Render();
        _scroll.ScrollToTop();
    }

    private void StartMapLoad()
    {
        _mapLoading = true;
        _mapCts?.Cancel();
        var cts = _mapCts = new CancellationTokenSource();
        var path = _mapPath!;
        Task.Run(() => DiskMap.Children(path, cts.Token)).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            if (cts.IsCancellationRequested) return;
            _mapLoading = false;
            _mapNodes = t.IsCompletedSuccessfully ? t.Result : new List<MapNode>();
            _mapLoaded = path;
            Render();
        }));
    }

    private void RenderMap()
    {
        _mapPath ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _content.Children.Add(Text("Карта диска", 28, Ink, true, new Thickness(0, 4, 0, 6)));
        _content.Children.Add(Text("Круг показывает долю каждой папки и файла в выбранном месте. Нажмите на сектор или строку, чтобы заглянуть внутрь папки или показать файл в проводнике. Ничего не удаляется.", 13, Muted, false, new Thickness(0, 0, 0, 12)));

        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        void Add(string t, Action a)
        {
            var b = MakeButton(t, Pill, BlueDark, 34, a);
            b.Margin = new Thickness(0, 0, 8, 8);
            ((TextBlock)b.Content).FontSize = 13;
            row.Children.Add(b);
        }

        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var root = d.Name;
            Add("Диск " + root.TrimEnd('\\'), () => MapGo(root));
        }

        Add("Моя папка", () => MapGo(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        var parentPath = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_mapPath));
        if (!string.IsNullOrEmpty(parentPath)) Add("‹ Вверх", () => MapGo(parentPath));
        var cur = _mapPath;
        Add("Открыть в проводнике", () => Reveal.Show(cur));
        _content.Children.Add(row);
        var pathText = Text(_mapPath, 13, BlueDark, true, new Thickness(0, 0, 0, 10));
        pathText.TextTrimming = TextTrimming.CharacterEllipsis;
        pathText.TextWrapping = TextWrapping.NoWrap;
        _content.Children.Add(pathText);

        if (_mapLoaded != _mapPath)
        {
            if (!_mapLoading) StartMapLoad();
            var sp = new StackPanel();
            sp.Children.Add(Text("Считаем размеры…", 17, Ink, true, new Thickness(0)));
            sp.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 8, Foreground = Blue, Background = Br("#DCE5F3"), BorderThickness = new Thickness(0), Margin = new Thickness(0, 12, 0, 0) });
            _content.Children.Add(Card(sp));
            return;
        }

        var nodes = _mapNodes ?? new List<MapNode>();
        if (nodes.Count == 0)
        {
            _content.Children.Add(Card(Text("Здесь пусто или нет доступа.", 15, Muted, false, new Thickness(0))));
            return;
        }

        long total = nodes.Sum(n => n.Size);
        var slices = Donut.Build(nodes, 10);
        _content.Children.Add(MapChart(slices, total));
        _content.Children.Add(Text("Подробно: что где лежит", 20, Ink, true, new Thickness(0, 6, 0, 8)));
        var colorOf = slices.Where(sl => sl.Node != null).ToDictionary(sl => sl.Node!.Path, sl => sl.ColorIndex);
        var gray = Br("#8A94A6");
        int shownRows = 0;
        foreach (var n in nodes.Take(60))
        {
            Brush sw = colorOf.TryGetValue(n.Path, out var ci) ? MapBrush(ci) : gray;
            _content.Children.Add(MapRow(n, total, sw, shownRows++));
        }

        if (nodes.Count > 60)
            _content.Children.Add(Text($"Ещё объектов: {nodes.Count - 60}, вместе {Format.Size(nodes.Skip(60).Sum(n => n.Size))}. Они входят в общий итог.", 13, Muted, false, new Thickness(0, 2, 0, 0)));
        _content.Children.Add(Text($"Всего в папке: {Format.Size(total)}", 13, Muted, false, new Thickness(0, 10, 0, 0)));
    }

    private static readonly string[] MapPalette =
    {
        "#1F6FEB", "#0F9D8A", "#F59E0B", "#8B5CF6", "#E5484D", "#3B82F6", "#14B8A6", "#D97706", "#EC4899", "#84CC16",
    };

    private static SolidColorBrush MapBrush(int index) => index < 0 ? Br("#8A94A6") : Br(MapPalette[index % MapPalette.Length]);

    private static Geometry DonutGeometry(double cx, double cy, double ro, double ri, double startDeg, double sweepDeg)
    {
        if (sweepDeg > 3)
        {
            startDeg += 0.4;
            sweepDeg -= 0.8;
        }

        double a0 = (startDeg - 90) * Math.PI / 180, a1 = (startDeg + sweepDeg - 90) * Math.PI / 180;
        Point P(double r, double a) => new(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
        bool large = sweepDeg > 180;
        var fig = new PathFigure { StartPoint = P(ro, a0), IsClosed = true };
        fig.Segments.Add(new ArcSegment(P(ro, a1), new Size(ro, ro), 0, large, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(P(ri, a1), true));
        fig.Segments.Add(new ArcSegment(P(ri, a0), new Size(ri, ri), 0, large, SweepDirection.Counterclockwise, true));
        var g = new PathGeometry();
        g.Figures.Add(fig);
        g.Freeze();
        return g;
    }

    private UIElement MapChart(List<Slice> slices, long total)
    {
        const double size = 300, c = 150, ro = 142, ri = 86;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var chart = new Grid { Width = size, Height = size, Margin = new Thickness(0, 0, 22, 0), VerticalAlignment = VerticalAlignment.Top };
        var canvas = new Canvas { Width = size, Height = size };
        chart.Children.Add(canvas);
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(_mapPath ?? "")) is { Length: > 0 } fn ? fn : _mapPath ?? "";
        var cName = new TextBlock { Text = folderName, FontSize = 14, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140, TextAlignment = TextAlignment.Center };
        var cSize = new TextBlock { Text = Format.Size(total), FontSize = 28, FontWeight = FontWeights.Bold, Foreground = Ink, HorizontalAlignment = HorizontalAlignment.Center };
        var cPct = new TextBlock { Text = "всего", FontSize = 13, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center };
        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
        center.Children.Add(cName);
        center.Children.Add(cSize);
        center.Children.Add(cPct);
        chart.Children.Add(center);

        void Hover(Slice? s)
        {
            if (s == null)
            {
                cName.Text = folderName;
                cSize.Text = Format.Size(total);
                cPct.Text = "всего";
            }
            else
            {
                cName.Text = s.IsOther ? $"Прочее ({s.Count})" : s.Name;
                cSize.Text = Format.Size(s.Size);
                cPct.Text = s.Percent < 1 ? "меньше 1%" : $"{Math.Round(s.Percent)}% папки";
            }
        }

        var legend = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var paths = new List<System.Windows.Shapes.Path>();
        for (int i = 0; i < slices.Count; i++)
        {
            var s = slices[i];
            var brush = MapBrush(s.ColorIndex);
            var path = new System.Windows.Shapes.Path
            {
                Data = DonutGeometry(c, c, ro, ri, s.StartDeg, s.SweepDeg),
                Fill = brush,
                Opacity = 0,
                RenderTransform = new ScaleTransform(1, 1, c, c),
                Cursor = s.IsOther || s.Node == null ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand,
                ToolTip = s.IsOther ? $"Мелкие объекты ({s.Count}): {Format.Size(s.Size)}" : s.Node!.Path + "\n" + Format.Size(s.Size),
            };
            System.Windows.Automation.AutomationProperties.SetName(path, $"{(s.IsOther ? "Прочее" : s.Name)}, {Format.Size(s.Size)}, {Math.Round(s.Percent)} процентов");
            var scale = (ScaleTransform)path.RenderTransform;
            var slice = s;
            path.MouseEnter += (_, _) =>
            {
                Hover(slice);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(1.045, TimeSpan.FromMilliseconds(120)));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(1.045, TimeSpan.FromMilliseconds(120)));
            };
            path.MouseLeave += (_, _) =>
            {
                Hover(null);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
            };
            if (s.Node != null)
            {
                var n = s.Node;
                path.MouseLeftButtonUp += (_, _) =>
                {
                    if (n.IsDir) MapGo(n.Path);
                    else Reveal.Show(n.Path);
                };
            }

            path.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(i * 40) });
            canvas.Children.Add(path);
            paths.Add(path);

            var row = new Grid { Margin = new Thickness(0, 3, 0, 3), Cursor = path.Cursor, Background = Brushes.Transparent };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = brush, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var nm = new TextBlock { Text = s.IsOther ? $"Прочее ({s.Count})" : s.Name, FontSize = 13, Foreground = Ink, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var sz = new TextBlock { Text = $"{Format.Size(s.Size)} · {(s.Percent < 1 ? "<1" : Math.Round(s.Percent).ToString())}%", FontSize = 13, Foreground = Muted, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(nm, 1);
            Grid.SetColumn(sz, 2);
            row.Children.Add(dot);
            row.Children.Add(nm);
            row.Children.Add(sz);
            row.MouseEnter += (_, _) => Hover(slice);
            row.MouseLeave += (_, _) => Hover(null);
            if (s.Node != null)
            {
                var n = s.Node;
                row.MouseLeftButtonUp += (_, _) =>
                {
                    if (n.IsDir) MapGo(n.Path);
                    else Reveal.Show(n.Path);
                };
            }

            legend.Children.Add(row);
        }

        Grid.SetColumn(chart, 0);
        Grid.SetColumn(legend, 1);
        grid.Children.Add(chart);
        grid.Children.Add(legend);
        return Card(grid, new Thickness(22));
    }

    private UIElement MapRow(MapNode n, long total, Brush swatch, int index)
    {
        double pct = total > 0 ? 100.0 * n.Size / total : 0;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new Border { Width = 6, Background = swatch, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 12, 0) });

        var col = new StackPanel();
        col.Children.Add(Text((n.IsDir ? "Папка · " : "Файл · ") + n.Name, 15, Ink, true, new Thickness(0)));
        var hint = FolderHints.Describe(n.Name, n.IsDir);
        if (hint != null) col.Children.Add(Text(hint, 12, Muted, false, new Thickness(0, 2, 0, 0)));
        var pathText = Text(n.Path, 12, Muted, false, new Thickness(0, 2, 0, 0));
        pathText.TextTrimming = TextTrimming.CharacterEllipsis;
        pathText.TextWrapping = TextWrapping.NoWrap;
        pathText.ToolTip = n.Path;
        col.Children.Add(pathText);
        col.Children.Add(new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, Value = pct, Foreground = swatch, Background = Br("#E7ECF4"), BorderThickness = new Thickness(0), Margin = new Thickness(0, 8, 0, 0) });
        Grid.SetColumn(col, 1);
        g.Children.Add(col);

        var right = new StackPanel { Margin = new Thickness(16, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock { Text = Format.Size(n.Size), FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Ink, HorizontalAlignment = HorizontalAlignment.Right });
        right.Children.Add(new TextBlock { Text = pct < 1 ? "меньше 1%" : $"{Math.Round(pct)}%", FontSize = 12, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 6) });
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (n.IsDir)
        {
            var inside = MakeButton("Внутрь", Pill, BlueDark, 30, () => MapGo(n.Path));
            ((TextBlock)inside.Content).FontSize = 12;
            inside.Margin = new Thickness(0, 0, 6, 0);
            btns.Children.Add(inside);
        }

        var open = MakeButton(n.IsDir ? "Открыть" : "Показать", Pill, BlueDark, 30, () => Reveal.Show(n.Path));
        ((TextBlock)open.Content).FontSize = 12;
        btns.Children.Add(open);
        right.Children.Add(btns);
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        var card = Card(g, new Thickness(14, 12, 16, 12));
        card.Margin = new Thickness(0, 0, 0, 8);
        if (index < 20) FadeIn(card, Math.Min(index, 14) * 25);
        return card;
    }
}
