using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MoeOchistka.Core;

namespace MoeOchistka;

/// <summary>Значок у часов: меню, мини-окно с кольцом и еженедельная проверка в фоне.</summary>
public sealed class TrayHost : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly DispatcherTimer _timer;
    private readonly Action _openMain;
    private readonly Action _exit;
    private MiniWindow? _mini;
    private bool _busy;

    public TrayHost(Action openMain, Action exit)
    {
        _openMain = openMain;
        _exit = exit;
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => _openMain());
        menu.Items.Add("Очистить безопасное", null, async (_, _) => await CleanSafeAsync(true));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => _exit());
        System.Drawing.Icon? ico = null;
        try
        {
            if (Environment.ProcessPath != null) ico = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath);
        }
        catch (Exception)
        {
        }

        _icon = new System.Windows.Forms.NotifyIcon
        {
            Text = "Моя очистка",
            Icon = ico ?? System.Drawing.SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left) ShowMini();
        };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _timer.Tick += async (_, _) => await WeeklyAsync();
        _timer.Start();
        _ = WeeklyAsync();
    }

    private void ShowMini()
    {
        if (_mini == null || !_mini.IsLoaded)
        {
            _mini = new MiniWindow(_openMain, async () => await CleanSafeAsync(false));
        }

        _mini.ShowNear();
    }

    private static List<Item> SafeItems(List<Group> groups) =>
        groups.Where(g => g.Safe).SelectMany(g => g.Items).ToList();

    /// <summary>Очищает только безопасные группы: Temp, кэш браузеров, кэш Windows. Возвращает освобождённое.</summary>
    public async Task<long> CleanSafeAsync(bool balloon)
    {
        if (_busy) return 0;
        _busy = true;
        try
        {
            var freed = await Task.Run(() =>
            {
                var items = SafeItems(Scanner.Scan(null, CancellationToken.None));
                var pol = Policy.Defaults();
                return Cleaner.Run(items, pol.Allowed, pol.Forbidden).Bytes;
            });
            if (balloon) _icon.ShowBalloonTip(5000, "Моя очистка", "Освобождено: " + Format.Size(freed), System.Windows.Forms.ToolTipIcon.Info);
            return freed;
        }
        catch (Exception)
        {
            return 0;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task WeeklyAsync()
    {
        try
        {
            var s = Settings.Load();
            if (DateTime.UtcNow - s.LastRunUtc < TimeSpan.FromDays(7)) return;
            if (_busy) return;
            if (s.AutoClean)
            {
                var freed = await CleanSafeAsync(false);
                _icon.ShowBalloonTip(6000, "Моя очистка", "Автоочистка: освобождено " + Format.Size(freed), System.Windows.Forms.ToolTipIcon.Info);
            }
            else
            {
                _busy = true;
                long total;
                try
                {
                    total = await Task.Run(() => SafeItems(Scanner.Scan(null, CancellationToken.None)).Sum(i => i.Size));
                }
                finally
                {
                    _busy = false;
                }

                if (total >= 100L * 1024 * 1024)
                    _icon.ShowBalloonTip(6000, "Моя очистка", "Можно освободить " + Format.Size(total) + ". Ничего не удалено: решаете вы.", System.Windows.Forms.ToolTipIcon.Info);
            }

            s.LastRunUtc = DateTime.UtcNow;
            s.Save();
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _icon.Visible = false;
        _icon.Dispose();
    }
}

/// <summary>Маленькое окно у значка: кольцо занятого места и кнопка «Очистить безопасное».</summary>
public sealed class MiniWindow : Window
{
    private readonly TextBlock _status = new() { FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(0x5B, 0x66, 0x78)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly RingControl _ring = new() { Width = 150, Height = 150, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _used = new() { FontSize = 22, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x14, 0x21, 0x3D)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Func<Task<long>> _clean;

    public MiniWindow(Action openMain, Func<Task<long>> clean)
    {
        _clean = clean;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 260;
        Height = 330;
        Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF6, 0xFB));
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0xE5, 0xF3));
        BorderThickness = new Thickness(1);
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        var ringBox = new Grid { Height = 150, Margin = new Thickness(0, 6, 0, 0) };
        ringBox.Children.Add(_ring);
        ringBox.Children.Add(_used);

        var clean1 = MkButton("Очистить безопасное", true);
        clean1.Click += async (_, _) =>
        {
            clean1.IsEnabled = false;
            _status.Text = "Очистка…";
            var freed = await _clean();
            _status.Text = "Освобождено: " + Format.Size(freed);
            Refresh();
            clean1.IsEnabled = true;
        };
        var open = MkButton("Открыть программу", false);
        open.Click += (_, _) =>
        {
            Hide();
            openMain();
        };

        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(ringBox);
        sp.Children.Add(_status);
        sp.Children.Add(new Border { Height = 12 });
        sp.Children.Add(clean1);
        sp.Children.Add(new Border { Height = 8 });
        sp.Children.Add(open);
        Content = sp;
        Deactivated += (_, _) => Hide();
    }

    private static Button MkButton(string text, bool primary) => new()
    {
        Content = text,
        Height = 38,
        FontSize = 14,
        Foreground = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x12, 0x57, 0xC4)),
        Background = primary ? new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xEB)) : new SolidColorBrush(Color.FromRgb(0xDD, 0xE9, 0xFD)),
        BorderThickness = new Thickness(0),
        Cursor = System.Windows.Input.Cursors.Hand,
    };

    private void Refresh()
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\");
            long used = d.TotalSize - d.AvailableFreeSpace;
            _ring.Progress = d.TotalSize > 0 ? (double)used / d.TotalSize : 0;
            _used.Text = Format.Size(used);
        }
        catch (Exception)
        {
        }
    }

    public void ShowNear()
    {
        Refresh();
        _status.Text = "Очистка затрагивает только Temp, кэш браузеров и Windows.";
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 12;
        Top = wa.Bottom - Height - 12;
        Show();
        Activate();
    }
}
