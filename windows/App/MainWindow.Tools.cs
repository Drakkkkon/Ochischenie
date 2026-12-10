using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoeOchistka.Core;

namespace MoeOchistka;

public sealed partial class MainWindow
{
    private string? _toolSub;
    private List<SystemTools.StartupEntry>? _startup;
    private List<SystemTools.SystemFolder>? _sysFolders;
    private List<SystemTools.Leftover>? _leftovers;
    private bool _toolLoading;

    private void ToolGo(string? sub)
    {
        _toolSub = sub;
        _animateNext = true;
        Render();
        _scroll.ScrollToTop();
    }

    private void RenderTools()
    {
        if (_toolSub != null)
        {
            var back = MakeButton("‹ Инструменты", Pill, BlueDark, 34, () => ToolGo(null));
            back.HorizontalAlignment = HorizontalAlignment.Left;
            back.Margin = new Thickness(0, 4, 0, 12);
            _content.Children.Add(back);
        }

        switch (_toolSub)
        {
            case "startup": ToolStartup(); break;
            case "system": ToolSystem(); break;
            case "leftovers": ToolLeftovers(); break;
            case "bg": ToolBackground(); break;
            default: ToolMenu(); break;
        }
    }

    private void ToolMenu()
    {
        _content.Children.Add(Text("Инструменты", 28, Ink, true, new Thickness(0, 4, 0, 14)));
        var items = new[]
        {
            ("startup", "Автозагрузка", "Что запускается вместе с Windows: можно отключить, не удаляя"),
            ("system", "Системная очистка Windows", "Windows.old, файлы обновлений, журналы: через штатную «Очистку диска»"),
            ("leftovers", "Следы удалённых программ", "Папки в AppData, у которых не нашлось программы (только список)"),
            ("bg", "Фон, значок у часов и меню проводника", "Проверка раз в неделю, мини-окно, пункт в меню папки"),
        };
        foreach (var (id, title, hint) in items)
        {
            var sp = new StackPanel();
            sp.Children.Add(Text(title, 16, Ink, true, new Thickness(0)));
            sp.Children.Add(Text(hint, 13, Muted, false, new Thickness(0, 2, 0, 0)));
            var card = Card(sp);
            card.Cursor = System.Windows.Input.Cursors.Hand;
            var sub = id;
            card.MouseLeftButtonUp += (_, _) => ToolGo(sub);
            _content.Children.Add(card);
        }
    }

    private UIElement Busy(string title)
    {
        var sp = new StackPanel();
        sp.Children.Add(Text(title, 17, Ink, true, new Thickness(0)));
        sp.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 8, Foreground = Blue, Background = Br("#DCE5F3"), BorderThickness = new Thickness(0), Margin = new Thickness(0, 12, 0, 0) });
        return Card(sp);
    }

    private void Load<T>(Func<T> work, Action<T> store)
    {
        _toolLoading = true;
        Task.Run(work).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            _toolLoading = false;
            store(t.IsCompletedSuccessfully ? t.Result : default!);
            Render();
        }));
    }

    // ---------- автозагрузка ----------

    private void ToolStartup()
    {
        _content.Children.Add(Text("Автозагрузка", 28, Ink, true, new Thickness(0, 0, 0, 6)));
        _content.Children.Add(Text("Отключение действует со следующего входа в Windows и обратимо: записи не удаляются, используется тот же механизм, что в Диспетчере задач. Системные записи Windows защищены от изменения. Насколько программа замедляет запуск, здесь не измеряется.", 13, Muted, false, new Thickness(0, 0, 0, 12)));
        if (_startup == null)
        {
            if (!_toolLoading) Load(SystemTools.ListStartup, r => _startup = r ?? new());
            _content.Children.Add(Busy("Читаем список…"));
            return;
        }

        if (_startup.Count == 0) _content.Children.Add(Card(Text("Записей не найдено.", 15, Muted, false, new Thickness(0))));
        foreach (var e in _startup)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var col = new StackPanel();
            col.Children.Add(Text(e.Name, 15, Ink, true, new Thickness(0)));
            var cmd = Text(e.Command, 12, Muted, false, new Thickness(0, 2, 0, 0));
            cmd.TextTrimming = TextTrimming.CharacterEllipsis;
            cmd.TextWrapping = TextWrapping.NoWrap;
            cmd.ToolTip = e.Command;
            col.Children.Add(cmd);
            col.Children.Add(Text(e.Source + (e.CanToggle ? "" : " · системная, не меняется"), 12, Muted, false, new Thickness(0, 2, 0, 0)));
            g.Children.Add(col);
            var cb = new CheckBox { IsChecked = e.Enabled, IsEnabled = e.CanToggle, Content = "Запускать", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(cb, "Запускать " + e.Name);
            var entry = e;
            cb.Click += (_, _) =>
            {
                bool want = cb.IsChecked == true;
                if (!SystemTools.SetStartupEnabled(entry, want))
                {
                    cb.IsChecked = !want;
                    MessageBox.Show(this, "Не удалось изменить запись.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else _startup = SystemTools.ListStartup();
            };
            Grid.SetColumn(cb, 1);
            g.Children.Add(cb);
            _content.Children.Add(Card(g, new Thickness(16, 12, 16, 12)));
        }
    }

    // ---------- системная очистка ----------

    private void ToolSystem()
    {
        _content.Children.Add(Text("Системная очистка Windows", 28, Ink, true, new Thickness(0, 0, 0, 6)));
        _content.Children.Add(Text("Эти папки принадлежат системе, поэтому программа их не удаляет. Размеры показаны для информации, а чистить их надёжнее штатными средствами Windows: они делают это безопасно и сами просят права администратора, если нужно.", 13, Muted, false, new Thickness(0, 0, 0, 12)));
        var btns = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var b1 = MakeButton("Открыть «Очистку диска»", Blue, White, 40, SystemTools.OpenDiskCleanup);
        b1.Margin = new Thickness(0, 0, 8, 8);
        var b2 = MakeButton("Параметры → Память", Pill, BlueDark, 40, SystemTools.OpenStorageSettings);
        b2.Margin = new Thickness(0, 0, 8, 8);
        btns.Children.Add(b1);
        btns.Children.Add(b2);
        _content.Children.Add(btns);
        if (_sysFolders == null)
        {
            if (!_toolLoading) Load(() => SystemTools.SystemFolders(CancellationToken.None), r => _sysFolders = r ?? new());
            _content.Children.Add(Busy("Измеряем…"));
            return;
        }

        if (_sysFolders.Count == 0) _content.Children.Add(Card(Text("Крупных системных остатков не найдено или к ним нет доступа.", 15, Muted, false, new Thickness(0))));
        foreach (var f in _sysFolders)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var col = new StackPanel();
            col.Children.Add(Text(f.Title, 15, Ink, true, new Thickness(0)));
            col.Children.Add(Text(f.Path, 12, Muted, false, new Thickness(0, 2, 0, 0)));
            g.Children.Add(col);
            var sz = Text(f.Size.HasValue ? Format.Size(f.Size.Value) : "нет доступа", 15, Ink, true, new Thickness(12, 0, 0, 0));
            Grid.SetColumn(sz, 1);
            g.Children.Add(sz);
            _content.Children.Add(Card(g, new Thickness(16, 12, 16, 12)));
        }
    }

    // ---------- следы программ ----------

    private void ToolLeftovers()
    {
        _content.Children.Add(Text("Следы удалённых программ", 28, Ink, true, new Thickness(0, 0, 0, 6)));
        _content.Children.Add(Text("Это папки в AppData старше 90 дней от 20 МБ, для которых не нашлось установленной программы. Список приблизительный: у программ бывают другие названия папок. Поэтому здесь нет кнопки удаления: откройте папку, проверьте и решите сами.", 13, Muted, false, new Thickness(0, 0, 0, 12)));
        if (_leftovers == null)
        {
            if (!_toolLoading) Load(() => SystemTools.FindLeftovers(CancellationToken.None), r => _leftovers = r ?? new());
            _content.Children.Add(Busy("Ищем…"));
            return;
        }

        if (_leftovers.Count == 0) _content.Children.Add(Card(Text("Ничего подозрительного не найдено.", 15, Muted, false, new Thickness(0))));
        foreach (var l in _leftovers)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var col = new StackPanel();
            col.Children.Add(Text(l.Name, 15, Ink, true, new Thickness(0)));
            col.Children.Add(Text($"{l.Path} · {Format.Size(l.Size)} · изменено {l.LastWrite:dd.MM.yyyy}", 12, Muted, false, new Thickness(0, 2, 0, 0)));
            g.Children.Add(col);
            var path = l.Path;
            var open = MakeButton("Открыть папку", Pill, BlueDark, 32, () => Reveal.Show(path));
            ((TextBlock)open.Content).FontSize = 12;
            Grid.SetColumn(open, 1);
            g.Children.Add(open);
            _content.Children.Add(Card(g, new Thickness(16, 12, 16, 12)));
        }
    }

    // ---------- фон ----------

    private void ToolBackground()
    {
        _content.Children.Add(Text("Фон, значок и меню проводника", 28, Ink, true, new Thickness(0, 0, 0, 12)));
        CheckBox Toggle(string text, bool on, Action<bool> set)
        {
            var cb = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = Ink }, IsChecked = on, Margin = new Thickness(0, 4, 0, 4) };
            cb.Click += (_, _) => set(cb.IsChecked == true);
            return cb;
        }

        var sp = new StackPanel();
        sp.Children.Add(Toggle("Работать в фоне: значок возле часов, запуск вместе с Windows, проверка раз в неделю (уведомление, ничего не удаляется)", App.Cfg.Background, on => App.SetBackground(on)));
        sp.Children.Add(Toggle("Раз в неделю автоматически чистить безопасное: Temp, кэш браузеров и Windows (кэши разработчика, Корзина и личные файлы не затрагиваются)", App.Cfg.AutoClean, on =>
        {
            App.Cfg.AutoClean = on;
            App.Cfg.Save();
        }));
        sp.Children.Add(Toggle("Пункт «Что занимает место» в меню папки (в Windows 11 — «Показать дополнительные параметры»)", SystemTools.ContextMenuOn(), on => SystemTools.SetContextMenu(on)));
        _content.Children.Add(Card(sp));
        _content.Children.Add(Text("Всё сохраняется только для вашей учётной записи, права администратора не нужны. Выключите переключатели, и записи будут убраны.", 13, Muted, false, new Thickness(0, 4, 0, 0)));
    }
}
