using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using WuberHelper.Core;

namespace WuberHelper;

/// <summary>The menu bar app: the same timers and the same engine as the Windows tray app.</summary>
internal sealed class TrayApp : Application
{
    private readonly LoginItem _startup = new();
    private readonly PollSchedule _schedule = new(DateTimeOffset.UtcNow);
    private readonly NativeMenuItem _pauseItem = new("Pause");
    private CoreEngineAdapter _engine = null!;
    private UpdateNotice _updates = null!;
    private DispatcherTimer? _timer;
    private TrayIcon? _tray;
    private Window? _window;
    private bool _polling;
    private bool _checkingUpdate;
    private DateTimeOffset _viewRefreshedAt;
    private DateTimeOffset _lookedAt;

    public override void Initialize()
    {
        Name = "Wuber Helper";
        RequestedThemeVariant = ThemeVariant.Dark;
        Look.AddTo(this);
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return; // tests
        Dispatcher.UIThread.UnhandledException += (_, e) => { Program.LogUnhandledError("UI", e.Exception); e.Handled = true; };
        _startup.KeepPathCurrent();

        HelperSettings settings = HelperSettings.Load();
        ServiceEndpoints endpoints = await HelperSettings.FetchEndpointsAsync();
        _engine = new CoreEngineAdapter(settings, endpoints);
        _updates = _engine.CreateUpdateNotice();

        var open = new NativeMenuItem("Open");
        open.Click += (_, _) => ShowWindow();
        _pauseItem.Header = settings.Paused ? "Resume" : "Pause";
        _pauseItem.Click += (_, _) => TogglePause();
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) => { _timer?.Stop(); _tray?.Dispose(); _engine.Dispose(); desktop.Shutdown(); };
        _tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(Look.Resource("logo-96.png"))),
            ToolTipText = $"Wuber Helper {Program.GetDisplayVersion()}",
            Menu = new NativeMenu { Items = { open, _pauseItem, quit } }
        };
        TrayIcon.SetIcons(this, [_tray]);

        // Opening the app again from Finder or Spotlight shows the window, also when the menu bar has no room for the icon.
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
            activatable.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) ShowWindow(); };

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, async (_, _) =>
        {
            _ = CheckForUpdateAsync();
            await PollAsync();
        });
        _timer.Start();
        if (!settings.StartMinimized) ShowWindow();
        if (!settings.Paused && (settings.Characters.Count > 0 || settings.HasPendingRemovals))
        {
            if (settings.HasPendingRemovals) await _engine.SyncAsync();
            else await _engine.RefreshAsync();
            (_window as MainWindow)?.RefreshView();
        }
    }

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            // The game is often on another disk, which can appear after login or be unplugged for a while.
            if (now - _lookedAt >= TimeSpan.FromMinutes(1))
            {
                _lookedAt = now;
                await Task.Run(_engine.ReadSnapshots);
            }
            PollAction action = _schedule.Next(now, _engine.Settings, GameProcess.IsRunning);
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

    private async void TogglePause()
    {
        _engine.SetPaused(!_engine.Settings.Paused);
        ShowPaused();
        (_window as MainWindow)?.RefreshView();
        if (!_engine.Settings.Paused && _engine.Settings.HasPendingRemovals)
        {
            await _engine.SyncAsync();
            (_window as MainWindow)?.RefreshView();
        }
    }

    private void ShowPaused() => _pauseItem.Header = _engine.Settings.Paused ? "Resume" : "Pause";

    private void ShowWindow()
    {
        if (_window is null)
        {
            _window = _engine.Settings.Characters.Count == 0
                ? new FirstRunWindow(_engine, OnJoined)
                : new MainWindow(_engine, _startup, OpenUrl, ShowPaused);
            _window.Closed += (sender, _) => { if (ReferenceEquals(_window, sender)) _window = null; };
            ShowUpdateInWindow();
        }
        _window.Show();
        _window.Activate();
    }

    private void OnJoined()
    {
        _engine.AttachWatcher();
        _window?.Close();
        ShowWindow();
    }

    private static void OpenUrl(string url)
    {
        if (HelperSettings.IsAllowedWuberUrl(url)) Process.Start("/usr/bin/open", [new Uri(url).AbsoluteUri]);
    }
}
