using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoeOchistka.Core;

namespace MoeOchistka;

public sealed partial class MainWindow
{
    private List<Programs.Item>? _progItems;
    private int _progHidden;
    private bool _progLoading, _progSizing, _progShowProtected;
    private string _progQuery = "";
    private int _progSort; // 0 размер, 1 имя, 2 дата установки
    private StackPanel? _progList;
    private TextBlock? _progSummary, _progStatus;
    private CancellationTokenSource? _progCts;
    private readonly Dictionary<Programs.Item, TextBlock> _progSizeLabels = new();
    private int _progSized;

    private void RenderPrograms()
    {
        _content.Children.Add(Text("Программы", 28, Ink, true, new Thickness(0, 4, 0, 6)));
        _content.Children.Add(Text(
            "Показан реальный размер папки установки (сумма файлов на диске). Данные программы в AppData сюда не входят; если папка установки неизвестна, берётся оценка установщика, она помечена значком «≈». " +
            "Кнопка «Удалить…» запускает штатный деинсталлятор самой программы, только после вашего подтверждения; Моя очистка сама ничего не стирает. " +
            "Системные компоненты, драйверы, библиотеки (Visual C++, .NET), обновления Windows и компоненты Windows не удаляются и помечены как защищённые.",
            13, Muted, false, new Thickness(0, 0, 0, 12)));

        if (_progItems == null)
        {
            if (!_progLoading) LoadPrograms();
            _content.Children.Add(Busy("Читаем список программ…"));
            return;
        }

        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var box = new TextBox
        {
            Width = 280, Height = 36, FontSize = 14, Padding = new Thickness(10, 7, 10, 7), Text = _progQuery,
            BorderBrush = Br("#C9D3E3"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 8),
            ToolTip = "Поиск по названию и издателю",
        };
        System.Windows.Automation.AutomationProperties.SetName(box, "Поиск по программам");
        box.TextChanged += (_, _) =>
        {
            _progQuery = box.Text.Trim();
            FillProgList();
        };
        tools.Children.Add(box);
        foreach (var (i, t) in new[] { (0, "По размеру"), (1, "По имени"), (2, "По дате") })
        {
            int idx = i;
            var b = MakeButton(t, _progSort == i ? Blue : Pill, _progSort == i ? White : BlueDark, 36, () =>
            {
                _progSort = idx;
                Render();
            });
            ((TextBlock)b.Content).FontSize = 13;
            b.Margin = new Thickness(0, 0, 8, 8);
            tools.Children.Add(b);
        }

        var prot = new CheckBox
        {
            Content = new TextBlock { Text = "Показывать защищённые", FontSize = 13, Foreground = Ink },
            IsChecked = _progShowProtected, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 8),
        };
        prot.Click += (_, _) =>
        {
            _progShowProtected = prot.IsChecked == true;
            FillProgList();
        };
        tools.Children.Add(prot);
        var refresh = MakeButton("Обновить", Pill, BlueDark, 36, () =>
        {
            _progCts?.Cancel();
            _progItems = null;
            Render();
        });
        ((TextBlock)refresh.Content).FontSize = 13;
        refresh.Margin = new Thickness(0, 0, 0, 8);
        tools.Children.Add(refresh);
        _content.Children.Add(tools);

        _progSummary = Text("", 13, Muted, false, new Thickness(0, 0, 0, 4));
        _progStatus = Text("", 13, BlueDark, true, new Thickness(0, 0, 0, 8));
        _content.Children.Add(_progSummary);
        _content.Children.Add(_progStatus);
        _progList = new StackPanel();
        _content.Children.Add(_progList);
        FillProgList();
    }

    private void LoadPrograms()
    {
        _progLoading = true;
        Task.Run(Programs.Read).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            _progLoading = false;
            if (t.IsCompletedSuccessfully)
            {
                _progItems = t.Result.Items;
                _progHidden = t.Result.Hidden;
            }
            else
            {
                _progItems = new List<Programs.Item>();
                _progHidden = 0;
            }

            StartProgSizes();
            Render();
        }));
    }

    private void StartProgSizes()
    {
        _progCts?.Cancel();
        var cts = _progCts = new CancellationTokenSource();
        var items = _progItems!.ToList();
        _progSizing = items.Count > 0;
        _progSized = 0;
        Task.Run(() => Programs.ComputeSizes(items, it => Dispatcher.BeginInvoke(() =>
        {
            if (cts.IsCancellationRequested) return;
            _progSized++;
            if (_progSizeLabels.TryGetValue(it, out var tb)) tb.Text = SizeText(it);
            if (_progSummary != null && _progSizing) _progSummary.Text = SummaryText();
        }), cts.Token)).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (cts.IsCancellationRequested) return;
            _progSizing = false;
            if (_tab == 5 && _progItems != null) FillProgList();
        }));
    }

    private static string SizeText(Programs.Item it) =>
        it.Size.HasValue ? (it.Exact ? "" : "≈ ") + Format.Size(it.Size.Value) : it.SizeDone ? "—" : "считаем…";

    private IEnumerable<Programs.Item> ProgView()
    {
        var q = _progQuery;
        var list = _progItems!.Where(i => (_progShowProtected || i.Removable) &&
            (q.Length == 0 || i.Entry.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
             i.Entry.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase)));
        return _progSort switch
        {
            1 => list.OrderBy(i => i.Entry.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => list.OrderByDescending(i => i.Entry.InstallDate ?? ""),
            _ => list.OrderByDescending(i => i.Size ?? -1).ThenBy(i => i.Entry.Name, StringComparer.CurrentCultureIgnoreCase),
        };
    }

    private string SummaryText()
    {
        var view = ProgView().ToList();
        long total = view.Where(i => i.Size.HasValue).Sum(i => i.Size!.Value);
        var s = $"Программ: {view.Count} · общий размер: {Format.Size(total)}";
        if (_progSizing) s += $" · считаем размеры: {_progSized} из {_progItems!.Count}";
        if (_progHidden > 0) s += $" · скрыто системных компонентов и обновлений: {_progHidden}";
        return s;
    }

    private void FillProgList()
    {
        if (_progList == null || _progItems == null) return;
        _progList.Children.Clear();
        _progSizeLabels.Clear();
        var view = ProgView().ToList();
        if (_progSummary != null) _progSummary.Text = SummaryText();
        if (view.Count == 0)
        {
            _progList.Children.Add(Card(Text(_progQuery.Length > 0 ? "Ничего не найдено." : "Программ не найдено.", 15, Muted, false, new Thickness(0))));
            return;
        }

        foreach (var it in view.Take(300)) _progList.Children.Add(ProgRow(it));
        if (view.Count > 300) _progList.Children.Add(Text($"Показаны первые 300 из {view.Count}. Уточните поиск.", 13, Muted, false, new Thickness(0, 4, 0, 0)));
    }

    private UIElement ProgRow(Programs.Item it)
    {
        var e = it.Entry;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var col = new StackPanel();
        col.Children.Add(Text(e.Name, 15, Ink, true, new Thickness(0)));
        var meta = new List<string>();
        if (e.Publisher.Length > 0) meta.Add(e.Publisher);
        if (e.Version.Length > 0) meta.Add("версия " + e.Version);
        if (DateTime.TryParseExact(e.InstallDate, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d)) meta.Add("установлена " + d.ToString("dd.MM.yyyy"));
        if (meta.Count > 0) col.Children.Add(Text(string.Join(" · ", meta), 12, Muted, false, new Thickness(0, 2, 0, 0)));
        var path = Text(it.Dir ?? "папка установки неизвестна", 12, Muted, false, new Thickness(0, 2, 0, 0));
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        path.TextWrapping = TextWrapping.NoWrap;
        path.ToolTip = it.Dir;
        col.Children.Add(path);
        if (!it.Removable) col.Children.Add(Text("Защищено: " + it.Verdict.Reason, 12, BlueDark, false, new Thickness(0, 2, 0, 0)));
        g.Children.Add(col);

        var size = Text(SizeText(it), 15, Ink, true, new Thickness(14, 0, 14, 0));
        size.VerticalAlignment = VerticalAlignment.Center;
        _progSizeLabels[it] = size;
        Grid.SetColumn(size, 1);
        g.Children.Add(size);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (it.Dir != null)
        {
            var dir = it.Dir;
            var open = MakeButton("Открыть папку", Pill, BlueDark, 32, () => Reveal.Show(dir));
            ((TextBlock)open.Content).FontSize = 12;
            open.Margin = new Thickness(0, 0, 6, 0);
            btns.Children.Add(open);
        }

        if (it.Removable)
        {
            var del = MakeButton("Удалить…", Br("#E5484D"), White, 32, () => ConfirmUninstall(it));
            ((TextBlock)del.Content).FontSize = 12;
            System.Windows.Automation.AutomationProperties.SetName(del, "Удалить " + e.Name);
            btns.Children.Add(del);
        }

        Grid.SetColumn(btns, 2);
        g.Children.Add(btns);
        return Card(g, new Thickness(16, 12, 16, 12));
    }

    private void ConfirmUninstall(Programs.Item it)
    {
        var e = it.Entry;
        var msg = $"Удалить программу «{e.Name}»?\n\n" +
                  (e.Publisher.Length > 0 ? $"Издатель: {e.Publisher}\n" : "") +
                  (it.Size.HasValue ? $"Размер: {(it.Exact ? "" : "≈ ")}{Format.Size(it.Size.Value)}\n" : "") +
                  "\nБудет запущен штатный деинсталлятор этой программы: он может запросить права администратора и задать свои вопросы. " +
                  "Моя очистка сама ничего не удаляет. Отменить удаление после запуска нельзя.\n\nПродолжить?";
        if (MessageBox.Show(this, msg, "Удалить программу?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var err = Programs.Launch(it);
        if (err != null)
        {
            if (_progStatus != null) _progStatus.Text = err;
            return;
        }

        if (_progStatus != null) _progStatus.Text = $"Запущен деинсталлятор «{e.Name}». Когда он закончит, программа пропадёт из списка.";
        WatchRemoval(it);
    }

    private void WatchRemoval(Programs.Item it)
    {
        var cts = _progCts;
        Task.Run(async () =>
        {
            for (int i = 0; i < 100; i++)
            {
                await Task.Delay(3000);
                if (cts != null && cts.IsCancellationRequested) return;
                if (Programs.StillInstalled(it.Entry)) continue;
                await Dispatcher.BeginInvoke(() =>
                {
                    _progItems?.Remove(it);
                    if (_tab == 5)
                    {
                        FillProgList();
                        if (_progStatus != null) _progStatus.Text = $"«{it.Entry.Name}» удалена. Остатки данных в AppData можно найти в «Инструменты → Следы удалённых программ».";
                    }
                });
                return;
            }
        });
    }
}
