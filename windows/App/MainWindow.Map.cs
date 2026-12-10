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
        _content.Children.Add(Text("Площадь блока пропорциональна размеру. Нажмите на папку, чтобы заглянуть внутрь, на файл — показать его в проводнике. Ничего не удаляется.", 13, Muted, false, new Thickness(0, 0, 0, 12)));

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

        double w = Math.Max(320, (_scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : ActualWidth - 260) - 56);
        const double h = 440;
        var shown = nodes.Take(45).ToList();
        long rest = nodes.Skip(45).Sum(n => n.Size);
        var sizes = shown.Select(n => (double)n.Size).ToList();
        if (rest > 0) sizes.Add(rest);
        var rects = TreeMap.Layout(sizes, new RectD(0, 0, w, h));
        var canvas = new Canvas { Width = w, Height = h, Background = Brushes.Transparent };
        long total = nodes.Sum(n => n.Size);
        for (int i = 0; i < sizes.Count; i++)
        {
            var r = rects[i];
            if (r.W < 2 || r.H < 2) continue;
            bool other = i >= shown.Count;
            var node = other ? null : shown[i];
            var color = other ? Color.FromRgb(0x8A, 0x94, 0xA6) : (Color)ColorConverter.ConvertFromString(MapColors[i % MapColors.Length]);
            var label = new StackPanel { Margin = new Thickness(6, 4, 6, 4), IsHitTestVisible = false };
            if (r.W > 70 && r.H > 34)
            {
                label.Children.Add(new TextBlock { Text = other ? "Прочее" : node!.Name, Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                label.Children.Add(new TextBlock { Text = Format.Size((long)sizes[i]), Foreground = Brushes.White, FontSize = 11, Opacity = 0.9 });
            }

            var b = new Border
            {
                Width = Math.Max(1, r.W - 2),
                Height = Math.Max(1, r.H - 2),
                Background = new SolidColorBrush(color),
                CornerRadius = new CornerRadius(6),
                Child = label,
                Cursor = other ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand,
                ToolTip = other ? "Мелкие объекты: " + Format.Size(rest) : node!.Path + "\n" + Format.Size(node.Size) + $" ({(total > 0 ? Math.Round(100.0 * node.Size / total) : 0)}% этой папки)",
                Opacity = 0,
            };
            Canvas.SetLeft(b, r.X + 1);
            Canvas.SetTop(b, r.Y + 1);
            if (node != null)
            {
                var n = node;
                b.MouseLeftButtonUp += (_, _) =>
                {
                    if (n.IsDir) MapGo(n.Path);
                    else Reveal.Show(n.Path);
                };
            }

            b.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(Math.Min(i, 30) * 12) });
            canvas.Children.Add(b);
        }

        _content.Children.Add(canvas);
        _content.Children.Add(Text($"Всего в папке: {Format.Size(total)}", 13, Muted, false, new Thickness(0, 10, 0, 0)));
    }
}
