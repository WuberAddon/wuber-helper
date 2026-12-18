using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using WuberHelper.Core;

namespace WuberHelper.Linux;

/// <summary>The tray icon and the timer; the same work as TrayApp in the Windows Helper.</summary>
public sealed class App : Application
{
    private CoreEngineAdapter _engine = null!;
    private UpdateNotice _updates = null!;
    private readonly IStartupRegistry _startup = new XdgAutostart();
    private readonly PollSchedule _schedule = new(DateTimeOffset.UtcNow);
    private NativeMenuItem _pauseItem = null!;
    private bool _polling, _checkingUpdate;
    private DateTimeOffset _viewRefreshedAt;
    private Window? _window;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        HelperSettings settings = HelperSettings.Load();
        ServiceEndpoints endpoints = Task.Run(() => HelperSettings.FetchEndpointsAsync()).GetAwaiter().GetResult();
        _engine = new CoreEngineAdapter(settings, endpoints, Program.Version);
        _updates = _engine.CreateUpdateNotice();

        _pauseItem = new NativeMenuItem(settings.Paused ? "Resume" : "Pause");
        _pauseItem.Click += (_, _) => TogglePause();
        var open = new NativeMenuItem("Open");
        open.Click += (_, _) => ShowWindow();
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) => Quit();
        var tray = new TrayIcon
        {
            Icon = Ui.Icon(), ToolTipText = $"Wuber Helper {Program.Version}",
            Menu = new NativeMenu { Items = { open, _pauseItem, quit } }
        };
        tray.Clicked += (_, _) => ShowWindow();
        TrayIcon.SetIcons(this, [tray]);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += async (_, _) =>
        {
            if (File.Exists(Program.ShowRequest))
            {
                try { File.Delete(Program.ShowRequest); } catch (IOException) { }
                ShowWindow();
            }
            _ = CheckForUpdateAsync();
            await PollAsync();
        };
        timer.Start();
        if (!settings.StartMinimized) ShowWindow();
        if (!settings.Paused && (settings.Characters.Count > 0 || settings.HasPendingRemovals)) _ = RefreshAndUpdateAsync();
        base.OnFrameworkInitializationCompleted();
    }

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            PollAction action = _schedule.Next(DateTimeOffset.UtcNow, _engine.Settings, GameProcess.IsRunning);
            if (action == PollAction.None) return;
            if (action == PollAction.SyncRemovals) await _engine.SyncAsync();
            else _schedule.Report(DateTimeOffset.UtcNow, await _engine.RefreshAsync());
            if (action == PollAction.SyncRemovals || DateTimeOffset.UtcNow - _viewRefreshedAt >= TimeSpan.FromMinutes(1))
            {
                _viewRefreshedAt = DateTimeOffset.UtcNow;
                (_window as MainWindow)?.RefreshView();
            }
        }
        finally { _polling = false; }
    }

    private async Task CheckForUpdateAsync()
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        try
        {
            if (await _updates.CheckIfDueAsync(DateTimeOffset.UtcNow)) ShowUpdateInWindow();
        }
        finally { _checkingUpdate = false; }
    }

    private void ShowUpdateInWindow() => (_window as MainWindow)?.ShowUpdate(_updates.Visible, _updates.Dismiss);

    internal static void OpenUrl(string url)
    {
        // Needs xdg-open, which a desktop without xdg-utils does not have.
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private async Task RefreshAndUpdateAsync()
    {
        if (!_engine.Settings.Paused && _engine.Settings.HasPendingRemovals) await _engine.SyncAsync();
        else await _engine.RefreshAsync();
        (_window as MainWindow)?.RefreshView();
    }

    private async void TogglePause()
    {
        _engine.SetPaused(!_engine.Settings.Paused);
        _pauseItem.Header = _engine.Settings.Paused ? "Resume" : "Pause";
        (_window as MainWindow)?.RefreshView();
        if (!_engine.Settings.Paused && _engine.Settings.HasPendingRemovals)
        {
            await _engine.SyncAsync();
            (_window as MainWindow)?.RefreshView();
        }
    }

    private void ShowWindow()
    {
        if (_window is null)
        {
            _window = _engine.Settings.Characters.Count == 0
                ? new FirstRunWindow(_engine, OnJoined)
                : new MainWindow(_engine, _startup, paused => _pauseItem.Header = paused ? "Resume" : "Pause");
            _window.Closed += (sender, _) => { if (sender == _window) _window = null; };
            ShowUpdateInWindow();
        }
        (_window as MainWindow)?.RefreshView();
        _window.Show();
        _window.Activate();
    }

    private void OnJoined()
    {
        _engine.AttachWatcher();
        Window? first = _window;
        _window = null;
        first?.Close();
        ShowWindow();
    }

    private void Quit()
    {
        _engine.Dispose();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }
}
