using System.Threading;
using System.Windows;
using MoeOchistka.Core;

namespace MoeOchistka;

public partial class App : Application
{
    public static Settings Cfg { get; private set; } = new();
    public static bool HasTray => _tray != null;
    private static TrayHost? _tray;
    private static MainWindow? _main;
    private static Mutex? _mutex;
    private static bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Cfg = Settings.Load();
        bool trayArg = false;
        string? map = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--tray") trayArg = true;
            else if (e.Args[i] == "--map" && i + 1 < e.Args.Length) map = e.Args[++i].TrimEnd('"');
        }

        if (map != null && !System.IO.Directory.Exists(map)) map = null;
        if (map != null && map.Length == 2 && map[1] == ':') map += "\\";
        if (Cfg.Background || trayArg) StartTray();
        try { CloudHost.RestartAuto(); } catch (Exception) { }
        if (trayArg && map == null)
        {
            // запуск вместе с Windows: окно не нужно; если значок уже держит другой экземпляр, выходим
            if (!HasTray) Shutdown();
            return;
        }

        ShowMain(map);
    }

    private static void StartTray()
    {
        if (_tray != null) return;
        _mutex ??= new Mutex(true, "Moe_ochistka_tray_" + Environment.UserName, out bool created);
        bool owner = false;
        try
        {
            owner = _mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owner = true;
        }

        if (!owner) return;
        _tray = new TrayHost(() => Current.Dispatcher.Invoke(() => ShowMain(null)), ExitApp);
    }

    /// <summary>Включает или выключает фоновый режим (значок у часов) во время работы.</summary>
    public static void SetBackground(bool on)
    {
        Cfg.Background = on;
        Cfg.Save();
        SystemTools.SetAutostart(on);
        if (on) StartTray();
        else
        {
            _tray?.Dispose();
            _tray = null;
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch (Exception)
            {
            }
        }
    }

    public static void ShowMain(string? map)
    {
        if (_main == null)
        {
            _main = new MainWindow(map);
            _main.Closed += (_, _) =>
            {
                _main = null;
                if (!HasTray && !_exiting) Current.Shutdown();
            };
            _main.Show();
        }
        else
        {
            if (map != null) _main.OpenMap(map);
            if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
            _main.Show();
        }

        _main.Activate();
    }

    public static bool ShouldHideOnClose => HasTray && !_exiting;

    public static void ExitApp()
    {
        _exiting = true;
        CloudHost.StopAuto();
        _tray?.Dispose();
        _tray = null;
        Current.Dispatcher.Invoke(() =>
        {
            _main?.Close();
            Current.Shutdown();
        });
    }
}
