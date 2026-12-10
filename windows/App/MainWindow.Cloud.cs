using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using MoeOchistka.Core;
using MoeOchistka.Core.Cloud;

namespace MoeOchistka;

public sealed partial class MainWindow
{
    private string _cloudId = "", _cloudSecret = "", _cloudStatus = "", _cloudNewRemote = "";
    private bool _cloudFull = true, _cloudBusy;
    private CancellationTokenSource? _cloudCts;
    private SyncPair? _cloudPair;
    private ScanReport? _cloudReport;
    private bool _cloudLogHooked;

    private void RenderCloud()
    {
        if (!_cloudLogHooked)
        {
            _cloudLogHooked = true;
            CloudHost.LogChanged += () => Dispatcher.BeginInvoke(() =>
            {
                if (_tab == 6 && !_cloudBusy) Render();
            });
        }

        _content.Children.Add(Text("Облако: Google Диск", 28, Ink, true, new Thickness(0, 4, 0, 6)));
        _content.Children.Add(Text(
            "Выгрузка выбранной папки на Google Диск, автоматическая загрузка новых файлов и сверка: что уже есть в облаке, а чего не хватает. " +
            "Программа только добавляет новые файлы. Она ничего не удаляет и не заменяет ни на компьютере, ни на Диске: файлы с тем же именем, но другим содержимым только показываются в отчёте.",
            13, Muted, false, new Thickness(0, 0, 0, 12)));

        if (!CloudHost.Session.Connected) RenderCloudSetup();
        else RenderCloudMain();
    }

    private TextBox CloudBox(string text, double width, Action<string> set, string name)
    {
        var b = new TextBox
        {
            Width = width, Height = 36, FontSize = 14, Padding = new Thickness(10, 7, 10, 7), Text = text,
            BorderBrush = Br("#C9D3E3"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 8),
        };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        b.TextChanged += (_, _) => set(b.Text);
        return b;
    }

    private void RenderCloudSetup()
    {
        var sp = new StackPanel();
        sp.Children.Add(Text("Подключение (один раз)", 17, Ink, true, new Thickness(0, 0, 0, 6)));
        sp.Children.Add(Text(
            "Чтобы программа могла работать с вашим Диском, нужны ваши собственные ключи доступа Google. Они бесплатны и хранятся только у вас, на этом компьютере, в зашифрованном виде (шифрование Windows).\n\n" +
            "1. Откройте console.cloud.google.com, создайте проект.\n" +
            "2. «API и сервисы» → «Библиотека» → включите Google Drive API.\n" +
            "3. «Экран согласия OAuth»: тип «Внешний», добавьте свою почту как тестового пользователя. Чтобы доступ не истекал через 7 дней, переведите приложение в статус «В production» (проверка Google не нужна, будет предупреждение «непроверенное приложение»).\n" +
            "4. «Учётные данные» → «Создать» → «Идентификатор клиента OAuth» → тип «Приложение для ПК».\n" +
            "5. Скопируйте Client ID и Client secret сюда. Названия пунктов в консоли Google могут немного отличаться.",
            13, Muted, false, new Thickness(0, 0, 0, 10)));
        var open = MakeButton("Открыть консоль Google", Pill, BlueDark, 34, () => CloudHost.OpenConsole());
        ((TextBlock)open.Content).FontSize = 13;
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new Thickness(0, 0, 0, 12);
        sp.Children.Add(open);
        var w = new WrapPanel();
        w.Children.Add(CloudBox(_cloudId, 380, v => _cloudId = v, "Client ID"));
        var pw = new PasswordBox { Width = 260, Height = 36, FontSize = 14, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 10, 8), BorderBrush = Br("#C9D3E3"), Password = _cloudSecret };
        System.Windows.Automation.AutomationProperties.SetName(pw, "Client secret");
        pw.PasswordChanged += (_, _) => _cloudSecret = pw.Password;
        w.Children.Add(pw);
        sp.Children.Add(w);
        sp.Children.Add(Text("Подписи полей: слева Client ID, справа Client secret.", 12, Muted, false, new Thickness(0, 0, 0, 8)));

        var r1 = new RadioButton { Content = "Полный доступ к Диску (нужен, чтобы видеть уже загруженные файлы и сверять их) — рекомендуется", IsChecked = _cloudFull, GroupName = "scope", Margin = new Thickness(0, 0, 0, 4) };
        var r2 = new RadioButton { Content = "Только файлы, созданные этой программой (сверка с чужими файлами будет неполной)", IsChecked = !_cloudFull, GroupName = "scope", Margin = new Thickness(0, 0, 0, 10) };
        r1.Click += (_, _) => _cloudFull = true;
        r2.Click += (_, _) => _cloudFull = false;
        sp.Children.Add(r1);
        sp.Children.Add(r2);
        var go = MakeButton(_cloudBusy ? "Ждём вход в браузере…" : "Подключить Google Диск", Blue, White, 40, async () =>
        {
            if (_cloudBusy) return;
            _cloudBusy = true;
            _cloudStatus = "Откройте браузер и разрешите доступ. Ждём до 5 минут.";
            Render();
            _cloudCts = new CancellationTokenSource();
            try
            {
                await CloudHost.Session.ConnectAsync(_cloudId, _cloudSecret, _cloudFull ? CloudRules.ScopeFull : CloudRules.ScopeFile, CloudHost.OpenBrowser, TimeSpan.FromMinutes(5), _cloudCts.Token);
                var mail = await CloudHost.Drive.UserEmailAsync(CancellationToken.None);
                CloudHost.Session.SaveEmail(mail);
                _cloudStatus = "Подключено.";
                _cloudSecret = "";
                CloudHost.RestartAuto();
            }
            catch (OperationCanceledException)
            {
                _cloudStatus = "Подключение отменено или время вышло.";
            }
            catch (Exception e)
            {
                _cloudStatus = e.Message;
            }
            finally
            {
                _cloudBusy = false;
            }

            Render();
        });
        go.HorizontalAlignment = HorizontalAlignment.Left;
        sp.Children.Add(go);
        if (_cloudStatus.Length > 0) sp.Children.Add(Text(_cloudStatus, 13, Ink, false, new Thickness(0, 10, 0, 0)));
        _content.Children.Add(Card(sp));
    }

    private void RenderCloudMain()
    {
        var s = CloudHost.Session.Secrets!;
        var head = new StackPanel();
        head.Children.Add(Text("Подключено" + (string.IsNullOrEmpty(s.Email) ? "" : ": " + s.Email), 17, Ink, true, new Thickness(0)));
        head.Children.Add(Text((s.Scope == CloudRules.ScopeFull ? "Полный доступ к Диску." : "Доступ только к файлам программы.") +
                               " Автозагрузка работает, пока запущена программа (в том числе в значке у часов). Сейчас следит за папок: " + CloudHost.AutoCount + ".",
            13, Muted, false, new Thickness(0, 2, 0, 8)));
        if (CloudHost.LastLog.Length > 0) head.Children.Add(Text("Последнее: " + CloudHost.LastLog, 12, Muted, false, new Thickness(0, 0, 0, 8)));
        var dis = MakeButton("Отключить Диск", Pill, BlueDark, 34, async () =>
        {
            if (MessageBox.Show(this, "Отключить Google Диск? Файлы на Диске и на компьютере не изменятся. Доступ программы будет отозван, ключи удалены с этого компьютера.",
                    "Отключить", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            CloudHost.StopAuto();
            await CloudHost.Session.DisconnectAsync(CancellationToken.None);
            _cloudReport = null;
            _cloudPair = null;
            _cloudStatus = "";
            Render();
        });
        ((TextBlock)dis.Content).FontSize = 13;
        dis.HorizontalAlignment = HorizontalAlignment.Left;
        head.Children.Add(dis);
        _content.Children.Add(Card(head));

        RenderCloudAdd();
        var cfg = CloudConfig.Load();
        foreach (var p in cfg.Pairs) _content.Children.Add(CloudPairCard(cfg, p));
        if (_cloudStatus.Length > 0) _content.Children.Add(Card(Text(_cloudStatus, 13, Ink, false, new Thickness(0))));
        if (_cloudReport != null && _cloudPair != null) RenderCloudReport(_cloudPair, _cloudReport);
    }

    private void RenderCloudAdd()
    {
        var sp = new StackPanel();
        sp.Children.Add(Text("Добавить папку", 17, Ink, true, new Thickness(0, 0, 0, 4)));
        sp.Children.Add(Text("Выберите папку на компьютере и укажите папку на Диске: вставьте ссылку на неё или оставьте поле пустым, чтобы создать новую папку с именем выбранной. Системные папки, профиль пользователя целиком и AppData выбрать нельзя.",
            13, Muted, false, new Thickness(0, 0, 0, 8)));
        var w = new WrapPanel();
        w.Children.Add(CloudBox(_cloudNewRemote, 420, v => _cloudNewRemote = v, "Ссылка на папку Google Диска"));
        var pick = MakeButton("Выбрать папку и добавить…", Blue, White, 36, async () =>
        {
            if (_cloudBusy) return;
            var dlg = new OpenFolderDialog { Title = "Папка для выгрузки на Google Диск" };
            if (dlg.ShowDialog(this) != true) return;
            var path = dlg.FolderName;
            var problem = CloudRules.LocalFolderProblem(path);
            if (problem != null)
            {
                _cloudStatus = problem;
                Render();
                return;
            }

            _cloudBusy = true;
            _cloudStatus = "Проверяю папку на Диске…";
            Render();
            try
            {
                string id, name;
                if (string.IsNullOrWhiteSpace(_cloudNewRemote))
                {
                    name = new DirectoryInfo(path).Name;
                    var root = "root";
                    id = await CloudHost.Drive.CreateFolderAsync(name, root, CancellationToken.None);
                }
                else
                {
                    var pid = CloudRules.ParseFolderId(_cloudNewRemote) ?? throw new CloudException("Не удалось найти идентификатор папки в ссылке.");
                    var f = await CloudHost.Drive.GetFolderAsync(pid, CancellationToken.None);
                    if (!f.IsFolder) throw new CloudException("По этой ссылке не папка.");
                    id = f.Id;
                    name = f.Name;
                }

                var cfg = CloudConfig.Load();
                if (cfg.Pairs.Any(p => Policy.Norm(p.LocalPath).Equals(Policy.Norm(path), StringComparison.OrdinalIgnoreCase)))
                    throw new CloudException("Эта папка уже добавлена.");
                cfg.Pairs.Add(new SyncPair { LocalPath = path, RemoteId = id, RemoteName = name });
                cfg.Save();
                _cloudNewRemote = "";
                _cloudStatus = "Папка добавлена. Нажмите «Сверить».";
            }
            catch (Exception e)
            {
                _cloudStatus = e.Message;
            }
            finally
            {
                _cloudBusy = false;
            }

            Render();
        });
        w.Children.Add(pick);
        sp.Children.Add(w);
        _content.Children.Add(Card(sp));
    }

    private UIElement CloudPairCard(CloudConfig cfg, SyncPair p)
    {
        var sp = new StackPanel();
        sp.Children.Add(Text(p.LocalPath, 15, Ink, true, new Thickness(0)));
        sp.Children.Add(Text("→ Google Диск: " + p.RemoteName, 13, Muted, false, new Thickness(0, 2, 0, 8)));
        var w = new WrapPanel();
        Button B(string t, Action a, bool primary = false)
        {
            var b = MakeButton(t, primary ? Blue : Pill, primary ? White : BlueDark, 34, a);
            ((TextBlock)b.Content).FontSize = 13;
            b.Margin = new Thickness(0, 0, 8, 6);
            return b;
        }

        w.Children.Add(B("Сверить", async () => await CloudScan(p), true));
        w.Children.Add(B("Открыть на Диске", () => CloudHost.OpenDriveFolder(p.RemoteId)));
        w.Children.Add(B("Убрать из списка", () =>
        {
            cfg.Pairs.RemoveAll(x => x.Id == p.Id);
            cfg.Save();
            if (_cloudPair?.Id == p.Id)
            {
                _cloudPair = null;
                _cloudReport = null;
            }

            CloudHost.RestartAuto();
            Render();
        }));
        var auto = new CheckBox
        {
            Content = new TextBlock { Text = "Автоматически загружать новые файлы", FontSize = 13, Foreground = Ink },
            IsChecked = p.Auto, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 6),
        };
        auto.Click += (_, _) =>
        {
            p.Auto = auto.IsChecked == true;
            cfg.Save();
            CloudHost.RestartAuto();
            Render();
        };
        w.Children.Add(auto);
        sp.Children.Add(w);
        return Card(sp);
    }

    private async Task CloudScan(SyncPair p)
    {
        if (_cloudBusy) return;
        _cloudBusy = true;
        _cloudReport = null;
        _cloudPair = p;
        _cloudStatus = "Сверяю…";
        Render();
        _cloudCts = new CancellationTokenSource();
        try
        {
            _cloudReport = await CloudHost.Engine.ScanAsync(p, new Progress<string>(t =>
            {
                _cloudStatus = t;
            }), _cloudCts.Token);
            var r = _cloudReport.Result;
            _cloudStatus = $"Готово: есть в облаке {r.Same.Count}, не хватает {r.Missing.Count} ({Format.Size(_cloudReport.MissingBytes)}), отличаются {r.Different.Count}, только в облаке {r.CloudOnly.Count}.";
        }
        catch (Exception e)
        {
            _cloudStatus = e.Message;
        }
        finally
        {
            _cloudBusy = false;
        }

        Render();
    }

    private void RenderCloudReport(SyncPair p, ScanReport rep)
    {
        var r = rep.Result;
        var sp = new StackPanel();
        sp.Children.Add(Text("Результат сверки", 17, Ink, true, new Thickness(0, 0, 0, 6)));
        sp.Children.Add(Text($"Уже есть в облаке: {r.Same.Count}\nНе хватает в облаке: {r.Missing.Count} ({Format.Size(rep.MissingBytes)})\nОтличаются по содержимому: {r.Different.Count} (не заменяются)\nЕсть только в облаке: {r.CloudOnly.Count}\nПропущено временных, скрытых и системных файлов: {rep.Skipped}",
            14, Ink, false, new Thickness(0, 0, 0, 8)));
        if (r.Missing.Count > 0)
        {
            var up = MakeButton($"Загрузить недостающие ({r.Missing.Count})", Blue, White, 38, async () =>
            {
                if (_cloudBusy) return;
                if (MessageBox.Show(this, $"Загрузить {r.Missing.Count} файлов ({Format.Size(rep.MissingBytes)}) на Google Диск? Существующие файлы затронуты не будут.",
                        "Загрузка", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                _cloudBusy = true;
                _cloudStatus = "Загружаю…";
                Render();
                _cloudCts = new CancellationTokenSource();
                try
                {
                    var res = await Task.Run(() => CloudHost.Engine.UploadAsync(p, r.Missing.ToList(), rep.Folders, null, _cloudCts.Token));
                    _cloudStatus = $"Загружено файлов: {res.Uploaded} ({Format.Size(res.Bytes)})." + (res.Failed.Count > 0 ? $" Ошибок: {res.Failed.Count}. Первая: {res.Failed[0]}" : "") +
                                   (res.Stopped != null ? " Остановлено: " + res.Stopped : "");
                    _cloudReport = null;
                }
                catch (Exception e)
                {
                    _cloudStatus = e.Message;
                }
                finally
                {
                    _cloudBusy = false;
                }

                Render();
            });
            up.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(up);
        }

        if (_cloudBusy)
        {
            var stop = MakeButton("Остановить", Pill, BlueDark, 34, () => _cloudCts?.Cancel());
            stop.HorizontalAlignment = HorizontalAlignment.Left;
            stop.Margin = new Thickness(0, 8, 0, 0);
            sp.Children.Add(stop);
        }

        void List(string title, IEnumerable<string> items, int total)
        {
            if (total == 0) return;
            sp.Children.Add(Text(title + " (" + total + ")", 14, Ink, true, new Thickness(0, 12, 0, 4)));
            var tb = new TextBlock { Text = string.Join("\n", items.Take(150)) + (total > 150 ? $"\n… и ещё {total - 150}" : ""), FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
            sp.Children.Add(tb);
        }

        List("Не хватает в облаке", r.Missing.Select(f => f.Rel + "  ·  " + Format.Size(f.Size)), r.Missing.Count);
        List("Отличаются по содержимому", r.Different.Select(d => d.Local.Rel), r.Different.Count);
        List("Только в облаке", r.CloudOnly.Select(f => f.Rel + (f.Native ? "  (документ Google)" : "")), r.CloudOnly.Count);
        _content.Children.Add(Card(sp));
    }
}
