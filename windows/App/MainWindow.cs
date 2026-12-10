using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Interop;
using MoeOchistka.Core;

namespace MoeOchistka;

public sealed partial class MainWindow : Window
{
    private static readonly SolidColorBrush Bg = Br("#F3F6FB"), Ink = Br("#14213D"), Muted = Br("#5B6678"),
        Blue = Br("#1F6FEB"), BlueDark = Br("#1257C4"), Line = Br("#EDF1F7"), Pill = Br("#DDE9FD"), White = Br("#FFFFFF");

    private static SolidColorBrush Br(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private const string ButtonTemplate =
        "<ControlTemplate TargetType=\"Button\" xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
        "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Border x:Name=\"b\" Background=\"{TemplateBinding Background}\" " +
        "CornerRadius=\"{TemplateBinding Tag}\" Padding=\"{TemplateBinding Padding}\"><ContentPresenter " +
        "HorizontalAlignment=\"{TemplateBinding HorizontalContentAlignment}\" VerticalAlignment=\"Center\"/></Border>" +
        "<ControlTemplate.Triggers><Trigger Property=\"IsMouseOver\" Value=\"True\"><Setter TargetName=\"b\" Property=\"Opacity\" Value=\"0.88\"/></Trigger>" +
        "<Trigger Property=\"IsKeyboardFocused\" Value=\"True\"><Setter TargetName=\"b\" Property=\"Opacity\" Value=\"0.88\"/></Trigger>" +
        "<Trigger Property=\"IsEnabled\" Value=\"False\"><Setter TargetName=\"b\" Property=\"Opacity\" Value=\"0.4\"/></Trigger></ControlTemplate.Triggers></ControlTemplate>";

    private readonly ControlTemplate _btnTemplate = (ControlTemplate)XamlReader.Parse(ButtonTemplate);
    private readonly (List<Root> Allowed, List<string> Forbidden) _policy = Policy.Defaults();

    private List<Group> _groups = new();
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expanded = new();
    private int _tab;
    private bool _scanning, _scanned, _downloading, _ringShown;
    private Updater.Info? _update;
    private TextBlock? _progressText;

    private readonly StackPanel _content = new() { Margin = new Thickness(28, 8, 28, 20) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Border _bar = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(28, 10, 28, 14) };
    private readonly Button _barBtn;
    private readonly List<(Button Btn, TextBlock Label)> _nav = new();

    public MainWindow(string? mapStart = null)
    {
        Title = "Моя очистка";
        Width = 1020;
        Height = 720;
        MinWidth = 760;
        MinHeight = 560;
        Background = Bg;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _barBtn = MakeButton("", Blue, White, 52, () => ConfirmDelete());
        _bar.Child = _barBtn;
        _scroll.Content = _content;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var nav = new Border { Background = White, Padding = new Thickness(12, 20, 12, 12) };
        var navStack = new StackPanel();
        navStack.Children.Add(Text("Моя очистка", 20, Ink, true, new Thickness(12, 4, 12, 22)));
        var names = new[] { "Обзор", "Мусор", "Дубликаты", "Большие файлы", "Карта диска", "Программы", "Облако", "Инструменты" };
        for (int i = 0; i < names.Length; i++)
        {
            int idx = i;
            var label = Text(names[i], 15, Ink, false, new Thickness(0));
            var btn = new Button
            {
                Content = label,
                Template = _btnTemplate,
                Tag = new CornerRadius(10),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 4),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            btn.Click += (_, _) =>
            {
                _tab = idx;
                _animateNext = true;
                Render();
                _scroll.ScrollToTop();
            };
            System.Windows.Automation.AutomationProperties.SetName(btn, names[i]);
            navStack.Children.Add(btn);
            _nav.Add((btn, label));
        }

        nav.Child = navStack;
        Grid.SetColumn(nav, 0);
        root.Children.Add(nav);

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_scroll, 0);
        Grid.SetRow(_bar, 1);
        right.Children.Add(_scroll);
        right.Children.Add(_bar);
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;

        Closing += (_, e) =>
        {
            if (App.ShouldHideOnClose)
            {
                e.Cancel = true;
                Hide();
            }
        };
        if (mapStart != null)
        {
            _tab = 4;
            _mapPath = mapStart;
        }

        SizeChanged += (_, e) =>
        {
            if (_tab == 4 && _mapNodes != null && Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 30) Render();
        };
        SourceInitialized += (_, _) => ApplyChrome();
        Loaded += (_, _) =>
        {
            Render();
            StartScan();
            _ = CheckUpdateAsync(false);
        };
    }

    // ---------- оформление окна Windows 11 ----------

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void ApplyChrome()
    {
        try
        {
            var h = new WindowInteropHelper(this).Handle;
            int cap = 0x00FBF6F3; // цвет #F3F6FB в формате BGR
            int txt = 0x003D2114; // #14213D
            DwmSetWindowAttribute(h, 35, ref cap, 4); // цвет заголовка
            DwmSetWindowAttribute(h, 34, ref cap, 4); // цвет рамки
            DwmSetWindowAttribute(h, 36, ref txt, 4); // цвет текста заголовка
        }
        catch (Exception)
        {
            // на Windows 10 эти параметры не действуют, окно остаётся обычным
        }
    }

    // ---------- помощники интерфейса ----------

    private static TextBlock Text(string t, double size, Brush color, bool bold, Thickness margin) => new()
    {
        Text = t,
        FontSize = size,
        Foreground = color,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Margin = margin,
        TextWrapping = TextWrapping.Wrap,
    };

    private Button MakeButton(string text, Brush bg, Brush fg, double height, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = text, Foreground = fg, FontSize = 15, FontWeight = FontWeights.SemiBold },
            Template = _btnTemplate,
            Tag = new CornerRadius(height / 2),
            Background = bg,
            Height = height,
            Padding = new Thickness(20, 0, 20, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static void SetButtonText(Button b, string text) => ((TextBlock)b.Content).Text = text;

    private static Border Card(UIElement child, Thickness? pad = null) => new()
    {
        Background = White,
        CornerRadius = new CornerRadius(16),
        Padding = pad ?? new Thickness(18),
        Margin = new Thickness(0, 0, 0, 14),
        Child = child,
    };

    // ---------- сканирование и обновление ----------

    private CancellationTokenSource? _cts;

    private void StartScan()
    {
        if (_scanning) return;
        _scanning = true;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Render();
        var progress = new Progress<int>(n =>
        {
            if (_progressText != null) _progressText.Text = $"Просмотрено файлов: {n}";
        });
        Task.Run(() => Scanner.Scan(progress, ct)).ContinueWith(t =>
        {
            Dispatcher.Invoke(() =>
            {
                _scanning = false;
                if (t.IsCompletedSuccessfully)
                {
                    _groups = t.Result;
                    _selected.Clear();
                    foreach (var g in _groups.Where(g => g.Safe))
                        foreach (var i in g.Items) _selected.Add(i.Path);
                    _scanned = true;
                }
                else if (!t.IsCanceled)
                {
                    MessageBox.Show(this, "Не удалось выполнить сканирование.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                Render();
            });
        });
    }

    private static Version CurrentVersion => Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);

    private async Task CheckUpdateAsync(bool manual)
    {
        try
        {
            var info = await Updater.CheckAsync(CurrentVersion);
            _update = info;
            if (manual)
                MessageBox.Show(this, info != null ? $"Доступна версия {info.Version.ToString(3)}." : "Установлена последняя версия.", Title);
        }
        catch (Exception)
        {
            if (manual) MessageBox.Show(this, "Не удалось проверить обновления.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        Render();
    }

    private async Task DownloadUpdateAsync()
    {
        var info = _update;
        if (info == null || _downloading) return;
        _downloading = true;
        Render();
        try
        {
            var progress = new Progress<int>(p =>
            {
                if (_progressText != null) _progressText.Text = $"Загрузка: {p}%";
            });
            var path = await Updater.DownloadAsync(info, progress);
            var ok = MessageBox.Show(this, "Обновление скачано и проверено. Программа перезапустится. Установить сейчас?", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ok == MessageBoxResult.Yes)
            {
                Updater.Apply(path);
                Application.Current.Shutdown();
                return;
            }
        }
        catch (SecurityException2 e)
        {
            MessageBox.Show(this, "Обновление отклонено: " + e.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception)
        {
            MessageBox.Show(this, "Не удалось скачать обновление.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        _downloading = false;
        Render();
    }

    // ---------- отрисовка ----------

    private void Render()
    {
        double y = _scroll.VerticalOffset;
        _content.Children.Clear();
        _progressText = null;
        for (int i = 0; i < _nav.Count; i++)
        {
            bool sel = i == _tab;
            _nav[i].Btn.Background = sel ? Pill : Brushes.Transparent;
            _nav[i].Label.Foreground = sel ? BlueDark : Ink;
            _nav[i].Label.FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal;
        }

        if (_tab == 0) RenderOverview();
        else if (_tab == 4) RenderMap();
        else if (_tab == 5) RenderPrograms();
        else if (_tab == 6) RenderCloud();
        else if (_tab == 7) RenderTools();
        else RenderReview(_tab == 1 ? Kind.Junk : _tab == 2 ? Kind.Dup : Kind.Big, new[] { "", "Мусор", "Дубликаты", "Большие файлы" }[_tab]);
        UpdateBar();
        _scroll.ScrollToVerticalOffset(y);
        if (_animateRows != null && !_animateNext) _animateRows = null;
        if (_animateNext)
        {
            _animateNext = false;
            FadeIn(_content, 0);
        }
    }

    private bool _deleting;
    private ProgressBar? _busyBar;
    private TextBlock? _currentText;
    private int _delDone, _delTotal;
    private string _delCurrent = "";

    private UIElement BusyCard()
    {
        var sp = new StackPanel();
        sp.Children.Add(Text(_deleting ? "Удаление…" : "Сканирование…", 17, Ink, true, new Thickness(0)));
        _busyBar = new ProgressBar
        {
            Height = 8, Minimum = 0, Maximum = 1, Foreground = Blue, Background = Br("#DCE5F3"),
            BorderThickness = new Thickness(0), Margin = new Thickness(0, 12, 0, 8),
            IsIndeterminate = !_deleting, Value = _deleting && _delTotal > 0 ? (double)_delDone / _delTotal : 0,
        };
        sp.Children.Add(_busyBar);
        _progressText = Text(_deleting ? $"Удалено {_delDone} из {_delTotal}" : "Просмотрено файлов: 0", 14, Muted, false, new Thickness(0));
        sp.Children.Add(_progressText);
        _currentText = Text(_deleting ? _delCurrent : "", 12, Muted, false, new Thickness(0, 4, 0, 0));
        _currentText.TextTrimming = TextTrimming.CharacterEllipsis;
        _currentText.TextWrapping = TextWrapping.NoWrap;
        sp.Children.Add(_currentText);
        return Card(sp);
    }

    private bool _animateNext = true;
    private string? _animateRows;

    private static void FadeIn(UIElement el, int delayMs)
    {
        var tt = new TranslateTransform(0, 14);
        el.RenderTransform = tt;
        el.Opacity = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(delayMs);
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = d, EasingFunction = ease });
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(320)) { BeginTime = d, EasingFunction = ease });
    }

    private UIElement UpdateCard(Updater.Info info)
    {
        var sp = new StackPanel();
        sp.Children.Add(Text($"Доступна версия {info.Version.ToString(3)}", 16, Ink, true, new Thickness(0)));
        if (_downloading)
        {
            _progressText = Text("Загрузка…", 14, Muted, false, new Thickness(0, 4, 0, 0));
            sp.Children.Add(_progressText);
        }
        else
        {
            sp.Children.Add(Text("Программа скачает новую версию, проверит её и перезапустится.", 14, Muted, false, new Thickness(0, 2, 0, 10)));
            var b = MakeButton("Скачать и установить", Blue, White, 44, () => _ = DownloadUpdateAsync());
            b.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(b);
        }

        return Card(sp);
    }

    private void RenderOverview()
    {
        _content.Children.Add(Text("Память", 28, Ink, true, new Thickness(0, 4, 0, 14)));
        if (_update != null) _content.Children.Add(UpdateCard(_update));

        var sysDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
        DriveInfo main;
        try
        {
            main = new DriveInfo(sysDrive);
        }
        catch (Exception)
        {
            return;
        }

        long total = main.TotalSize, used = main.TotalSize - main.AvailableFreeSpace;
        var ringBox = new Grid { Width = 240, Height = 240, Margin = new Thickness(0, 4, 0, 18), HorizontalAlignment = HorizontalAlignment.Left };
        var ring = new RingControl();
        ringBox.Children.Add(ring);
        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        center.Children.Add(new TextBlock { Text = Format.Size(used), FontSize = 34, FontWeight = FontWeights.Bold, Foreground = Ink, HorizontalAlignment = HorizontalAlignment.Center });
        center.Children.Add(new TextBlock { Text = $"занято из {Format.Size(total)}", FontSize = 14, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center });
        ringBox.Children.Add(center);
        double p = total > 0 ? (double)used / total : 0;
        System.Windows.Automation.AutomationProperties.SetName(ringBox, $"Диск {sysDrive}: занято {Math.Round(p * 100)} процентов");
        if (_ringShown) ring.Progress = p;
        else
        {
            _ringShown = true;
            ring.BeginAnimation(RingControl.ProgressProperty, new DoubleAnimation(0, p, TimeSpan.FromMilliseconds(900)));
        }

        _content.Children.Add(ringBox);

        // Диски
        var drives = new StackPanel();
        var list = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var d = list[i];
            long du = d.TotalSize - d.AvailableFreeSpace;
            var row = new Grid { Margin = new Thickness(0, i == 0 ? 0 : 12, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition());
            row.RowDefinitions.Add(new RowDefinition());
            var name = Text(string.IsNullOrWhiteSpace(d.VolumeLabel) ? $"Диск {d.Name.TrimEnd('\\')}" : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})", 15, Ink, true, new Thickness(0));
            var sz = Text($"{Format.Size(du)} из {Format.Size(d.TotalSize)}", 14, Muted, false, new Thickness(0));
            Grid.SetColumn(sz, 1);
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = d.TotalSize > 0 ? (double)du / d.TotalSize : 0, Height = 8, Foreground = Blue, Background = Br("#DCE5F3"), BorderThickness = new Thickness(0), Margin = new Thickness(0, 6, 0, 0) };
            Grid.SetRow(bar, 1);
            Grid.SetColumnSpan(bar, 2);
            row.Children.Add(name);
            row.Children.Add(sz);
            row.Children.Add(bar);
            drives.Children.Add(row);
        }

        _content.Children.Add(Card(drives));

        if (_scanning)
        {
            _content.Children.Add(BusyCard());
            return;
        }

        long safeTotal = _groups.Where(g => g.Safe).Sum(g => g.Total);
        var cta = new StackPanel();
        cta.Children.Add(Text(safeTotal > 0 ? $"Найдено {Format.Size(safeTotal)} мусора" : "Мусора не найдено", 20, White, true, new Thickness(0)));
        cta.Children.Add(Text("Временные файлы, кэш браузеров и Windows", 14, White, false, new Thickness(0, 2, 0, 14)));
        var btn = MakeButton(safeTotal > 0 ? "Очистить сейчас" : "Проверить ещё раз", White, BlueDark, 46, () =>
        {
            if (safeTotal > 0)
            {
                _tab = 1;
                Render();
                _scroll.ScrollToTop();
            }
            else StartScan();
        });
        btn.HorizontalAlignment = HorizontalAlignment.Left;
        cta.Children.Add(btn);
        _content.Children.Add(new Border { Background = Blue, CornerRadius = new CornerRadius(20), Padding = new Thickness(22), Child = cta, Margin = new Thickness(0, 0, 0, 14) });

        var ver = Text($"Версия {CurrentVersion.ToString(3)}", 13, BlueDark, false, new Thickness(0, 6, 0, 0));
        var chk = MakeButton("Проверить обновления", Brushes.Transparent, BlueDark, 36, () => _ = CheckUpdateAsync(true));
        chk.HorizontalAlignment = HorizontalAlignment.Left;
        _content.Children.Add(ver);
        _content.Children.Add(chk);
    }

    private void RenderReview(Kind kind, string title)
    {
        _content.Children.Add(Text(title, 28, Ink, true, new Thickness(0, 4, 0, 14)));
        if (_scanning)
        {
            _content.Children.Add(BusyCard());
            return;
        }

        var gs = _groups.Where(g => g.Kind == kind && g.Items.Count > 0).ToList();
        if (gs.Count == 0)
        {
            var sp = new StackPanel();
            sp.Children.Add(Text("Здесь пока пусто", 17, Ink, true, new Thickness(0)));
            sp.Children.Add(Text("Ничего подходящего не найдено.", 14, Muted, false, new Thickness(0, 4, 10, 10)));
            var b = MakeButton("Проверить заново", Blue, White, 40, StartScan);
            b.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(b);
            _content.Children.Add(Card(sp));
            return;
        }

        if (kind == Kind.Junk)
            _content.Children.Add(Text("Отмеченное удаляется после подтверждения. Корзина, старые загрузки по умолчанию не отмечены; личные файлы уходят в Корзину.", 13, Muted, false, new Thickness(0, 0, 0, 12)));
        foreach (var g in gs) _content.Children.Add(GroupCard(g));
    }

    private UIElement GroupCard(Group g)
    {
        var panel = new StackPanel();
        bool all = g.Items.All(i => _selected.Contains(i.Path));
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cb = new CheckBox { IsChecked = all, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        System.Windows.Automation.AutomationProperties.SetName(cb, "Выбрать всё: " + g.Title);
        cb.Click += (_, _) =>
        {
            if (all) foreach (var i in g.Items) _selected.Remove(i.Path);
            else foreach (var i in g.Items) _selected.Add(i.Path);
            Render();
        };
        head.Children.Add(cb);
        var col = new StackPanel();
        col.Children.Add(Text(g.Title, 16, Ink, true, new Thickness(0)));
        col.Children.Add(Text($"{g.Hint} · {g.Items.Count} шт.", 13, Muted, false, new Thickness(0, 2, 0, 0)));
        Grid.SetColumn(col, 1);
        head.Children.Add(col);
        bool open = _expanded.Contains(g.Id);
        var toggle = MakeButton((open ? "Скрыть · " : "Показать · ") + Format.Size(g.Total), Brushes.Transparent, BlueDark, 36, () =>
        {
            if (!_expanded.Remove(g.Id)) _expanded.Add(g.Id);
            _animateRows = g.Id;
            Render();
        });
        Grid.SetColumn(toggle, 2);
        head.Children.Add(toggle);
        panel.Children.Add(head);

        if (open)
        {
            int n = 0;
            foreach (var it in g.Items.OrderByDescending(i => i.Size).Take(150))
            {
                var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var c = new CheckBox { IsChecked = _selected.Contains(it.Path), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                System.Windows.Automation.AutomationProperties.SetName(c, it.Path);
                var path = it.Path;
                c.Click += (_, _) =>
                {
                    if (!_selected.Remove(path)) _selected.Add(path);
                    Render();
                };
                var name = Text(it.Path == "::recycle" ? "Корзина Windows" : it.Path, 13, Ink, false, new Thickness(0));
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.TextWrapping = TextWrapping.NoWrap;
                name.ToolTip = it.Path;
                Grid.SetColumn(name, 1);
                var sz = Text(Format.Size(it.Size), 13, Muted, false, new Thickness(12, 0, 0, 0));
                Grid.SetColumn(sz, 2);
                var openBtn = MakeButton("Открыть папку", Pill, BlueDark, 30, () =>
                {
                    if (!Reveal.Show(path)) MessageBox.Show(this, "Объект уже не найден.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                });
                ((TextBlock)openBtn.Content).FontSize = 12;
                openBtn.Margin = new Thickness(12, 0, 0, 0);
                openBtn.Padding = new Thickness(12, 0, 12, 0);
                Grid.SetColumn(openBtn, 3);
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(c);
                row.Children.Add(name);
                row.Children.Add(sz);
                row.Children.Add(openBtn);
                panel.Children.Add(row);
                if (_animateRows == g.Id && n < 20) FadeIn(row, n * 25);
                n++;
            }

            if (g.Items.Count > 150)
                panel.Children.Add(Text($"И ещё {g.Items.Count - 150} шт. (выбор группы относится ко всем)", 13, Muted, false, new Thickness(0, 10, 0, 0)));
        }

        return Card(panel);
    }

    // ---------- удаление ----------

    private List<Item> SelectedItems()
    {
        if (_tab == 0 || _tab >= 4) return new List<Item>();
        var kind = _tab == 1 ? Kind.Junk : _tab == 2 ? Kind.Dup : Kind.Big;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var res = new List<Item>();
        foreach (var g in _groups.Where(g => g.Kind == kind))
            foreach (var i in g.Items)
                if (_selected.Contains(i.Path) && seen.Add(i.Path)) res.Add(i);
        return res;
    }

    private void UpdateBar()
    {
        if (_tab == 0 || _tab >= 4 || _scanning)
        {
            _bar.Visibility = Visibility.Collapsed;
            return;
        }

        var items = SelectedItems();
        _bar.Visibility = Visibility.Visible;
        _barBtn.IsEnabled = items.Count > 0;
        SetButtonText(_barBtn, items.Count == 0 ? "Отметьте, что удалить" : $"Удалить выбранное · {Format.Size(items.Sum(i => i.Size))}");
    }

    private void ConfirmDelete()
    {
        var items = SelectedItems();
        if (items.Count == 0) return;
        bool personal = items.Any(i => i.Mode == Mode.Recycle);
        bool recycle = items.Any(i => i.Mode == Mode.EmptyRecycleBin);
        bool wipe = false;
        string head = $"Объектов: {items.Count}, всего {Format.Size(items.Sum(i => i.Size))}.\n\n";
        if (personal)
        {
            var r = MessageBox.Show(this, head +
                "Личные файлы (дубликаты, большие, старые загрузки) можно отправить в Корзину Windows или затереть.\n\n" +
                "Да — в Корзину (можно вернуть)\nНет — затереть и удалить навсегда (на SSD и в облачных папках стирание не гарантируется)\nОтмена — ничего не делать\n\n" +
                "Временные файлы и кэш удаляются сразу" + (recycle ? ", а очистка Корзины необратима." : "."),
                "Удалить выбранное?", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (r == MessageBoxResult.Cancel) return;
            wipe = r == MessageBoxResult.No;
        }
        else
        {
            string msg = head + "Временные файлы и кэш удаляются сразу" + (recycle ? ", а очистка Корзины необратима." : ".");
            if (MessageBox.Show(this, msg, "Удалить выбранное?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }

        _scanning = true;
        _deleting = true;
        _delDone = 0;
        _delTotal = items.Count;
        _delCurrent = "";
        _animateNext = true;
        Render();
        var prog = new Progress<(int Done, int Total, string Current)>(p =>
        {
            _delDone = p.Done;
            _delTotal = p.Total;
            _delCurrent = p.Current == "::recycle" ? "Корзина Windows" : p.Current;
            if (_busyBar != null)
                _busyBar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(p.Total > 0 ? (double)p.Done / p.Total : 0, TimeSpan.FromMilliseconds(250)));
            if (_progressText != null) _progressText.Text = $"Удалено {p.Done} из {p.Total}";
            if (_currentText != null) _currentText.Text = _delCurrent;
        });
        Task.Run(() => Cleaner.Run(items, _policy.Allowed, _policy.Forbidden, prog, wipe)).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            _scanning = false;
            _deleting = false;
            _animateNext = true;
            if (t.IsCompletedSuccessfully)
            {
                var r = t.Result;
                foreach (var g in _groups) g.Items.RemoveAll(i => r.Gone.Contains(i.Path));
                _selected.RemoveWhere(p => r.Gone.Contains(p));
                MessageBox.Show(this, $"Освобождено: {Format.Size(r.Bytes)}." + (r.Skipped > 0 ? $"\nПропущено (занято или запрещено): {r.Skipped}." : ""), Title);
            }
            else MessageBox.Show(this, "Не удалось выполнить удаление.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);

            Render();
        }));
    }
}
