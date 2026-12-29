using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IracingOverlay.App.Interop;
using IracingOverlay.App.Updates;
using IracingOverlay.Core.LiveTiming;
using UpdateState = IracingOverlay.App.Updates.UpdateStatus; // the window already has an UpdateStatus() method

namespace IracingOverlay.App;

/// <summary>Small control panel: overlay toggles, layout edit mode, connection status.</summary>
public partial class MainWindow : Window
{
    private static readonly Brush Connected = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly Brush Disconnected = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));

    private readonly App _app;
    private const int ModeHotkeyId = 1;
    private readonly DispatcherTimer _retryHotkey = new() { Interval = TimeSpan.FromSeconds(2) };
    private HwndSource? _source;
    private bool _hotkeyRegistered;

    public MainWindow(App app)
    {
        _app = app;
        _retryHotkey.Tick += (_, _) => RegisterModeHotkey();
        InitializeComponent();
        ModeText.Text = _app.Mode.ToString();
        DataContext = app.ViewModel;

        StandingsOptions.Attach(app, app.StandingsWindow);
        RelativeOptions.Attach(app, app.RelativeWindow);
        FuelOptions.Attach(app, app.FuelWindow);
        DeltaOptions.Attach(app, app.DeltaWindow);
        RadarOptions.Attach(app, app.RadarWindow);
        FocusCheck.IsChecked = app.Settings.HideWhenSimulatorUnfocused;
        FocusCheck.Checked += OnFocusToggled;
        FocusCheck.Unchecked += OnFocusToggled;
        ShowStartupState();
        StartupCheck.Checked += OnStartupToggled;
        StartupCheck.Unchecked += OnStartupToggled;
        // Task Manager can switch the entry off while this window is open elsewhere.
        Activated += (_, _) => ShowStartupState();

        app.ConnectionStateChanged += UpdateStatus;
        app.Updates.Changed += ShowUpdateState;
        ShowUpdateState();
        LiveTimingUrl.Text = app.Settings.LiveTimingUrl ?? "";
        LiveTimingKey.Password = app.Settings.LiveTimingKey;
        app.LiveTiming.Changed += () => Dispatcher.BeginInvoke(ShowLiveTiming);
        ShowLiveTiming();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        StatusDot.Fill = _app.IsConnected ? Connected : Disconnected;
        StatusText.Text = _app.IsConnected ? "Connected to iRacing"
            : _app.IsSimulatorRunning ? "Waiting for session telemetry…" : "Waiting for iRacing…";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        NativeMethods.UseDarkTitleBar(_source.Handle, 0x11161D); // matches the window background
        _source.AddHook(OnWindowMessage);
        RegisterModeHotkey();
    }

    private void RegisterModeHotkey()
    {
        _hotkeyRegistered = NativeMethods.RegisterHotKey(_source!.Handle, ModeHotkeyId,
            NativeMethods.MOD_NOREPEAT, NativeMethods.VK_F6);
        if (_hotkeyRegistered)
        {
            _retryHotkey.Stop();
            ShortcutHint.Text = "F6 cycles Off → Edit → Live. In Edit, drag to move and scroll to resize.";
        }
        else
        {
            ShortcutHint.Text = "F6 is unavailable. If another app uses it, release F6 there. Retrying…";
            _retryHotkey.Start();
        }
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == NativeMethods.WM_HOTKEY && wParam == ModeHotkeyId && _hotkeyRegistered)
        {
            _app.CycleOverlayMode();
            ModeText.Text = _app.Mode.ToString();
            handled = true;
        }
        return IntPtr.Zero;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_app.IsExiting) return;
        e.Cancel = true;
        SaveLiveTiming();
        Hide();
        _app.Settings.Save();
    }

    protected override void OnClosed(EventArgs e)
    {
        _retryHotkey.Stop();
        if (_source is { IsDisposed: false })
        {
            if (_hotkeyRegistered) NativeMethods.UnregisterHotKey(_source.Handle, ModeHotkeyId);
            _source.RemoveHook(OnWindowMessage);
        }
        base.OnClosed(e);
    }

    private void OnFocusToggled(object sender, RoutedEventArgs e)
    {
        _app.SetHideWhenSimulatorUnfocused(FocusCheck.IsChecked == true);
    }

    private bool _showingStartup;

    private void ShowStartupState()
    {
        _showingStartup = true;
        StartupCheck.IsChecked = WindowsStartup.IsEnabled;
        _showingStartup = false;
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_showingStartup) return;
        bool wanted = StartupCheck.IsChecked == true;
        bool done = WindowsStartup.SetEnabled(wanted);
        ShowStartupState();
        StartupHint.Text = done
            ? "Starts in the tray when you sign in; overlays appear once iRacing runs. Turn this off before deleting the app."
            : "Windows didn't allow changing the startup entry. Try again, or add a shortcut to the Startup folder yourself.";
    }

    private void OnResetPositions(object sender, RoutedEventArgs e) => _app.ResetPositions();

    // ----- Live timing -----

    private void OnLiveTimingTyped(object sender, RoutedEventArgs e) => ShowLiveTiming(); // the button needs both

    private void OnLiveTimingEntered(object sender, RoutedEventArgs e) => SaveLiveTiming();

    private void OnLiveTimingKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SaveLiveTiming();
    }

    private void OnLiveTimingTry(object sender, RoutedEventArgs e)
    {
        SaveLiveTiming();
        _app.LiveTiming.TryNow();
    }

    private void SaveLiveTiming()
    {
        _app.SetLiveTiming(LiveTimingUrl.Text, LiveTimingKey.Password);
        ShowLiveTiming();
    }

    private void ShowLiveTiming()
    {
        LiveTimingUrlHint.Text = Uri.TryCreate(_app.Settings.LiveTimingUrl, UriKind.Absolute, out var url) && url.Scheme == "http" && !url.IsLoopback
            ? "This address isn't encrypted, so others could read your key along the way. Use https if the website has it."
            : "The full address from the website, for example https://example.com/api/live-timing.";

        var status = _app.LiveTiming.Status;
        static string At(DateTimeOffset? time) => time?.ToString("HH:mm:ss") ?? "";
        string again = status.NextTry != null ? $"Trying again at {At(status.NextTry)}." : "";
        (LiveTimingTitle.Text, LiveTimingHint.Text) = status.State switch
        {
            LiveTimingState.NotSetUp => ("Off", status.Problem.Length > 0 ? status.Problem
                : "Fill in the URL and the key to share your team sessions: standings, relative, lap times and fuel, once a second. " +
                    "While a teammate drives, your overlays then show their fuel and wind direction."),
            LiveTimingState.Ready => ("Ready", "Starts by itself in a team session. Send a test packet to check the URL and key."),
            LiveTimingState.Sending => ("Sending", $"Last packet at {At(status.LastAccepted)}." + (status.NoRace
                ? " The website has no race now, so it shows nothing and only shares the fuel and wind with your team." : "")),
            LiveTimingState.TestAccepted => ("The test packet was accepted", $"Sent at {At(status.LastAccepted)}. Starts by itself in a team session."),
            LiveTimingState.KeyRefused => ("The website doesn't accept this key", $"Check the key. {again}"),
            _ => ("Not sending", $"{status.Problem} {again}"),
        };
        LiveTimingTry.Content = status.Trying ? "Sending…" : status.TeamSession ? "Try now" : "Send test";
        LiveTimingTry.IsEnabled = !status.Trying && LiveTimingUrl.Text.Length > 0 && LiveTimingKey.Password.Length > 0;
    }

    // ----- Updates -----

    private string? _installError;

    private void ShowUpdateState()
    {
        var updates = _app.Updates;
        string checkedAt = updates.LastChecked is DateTime at ? $" · checked {at:HH:mm}" : "";
        VersionText.Text = $"Version {UpdateService.Current}";
        UpdateStatusText.Text = updates.Status switch
        {
            _ when updates.IsInstalling => "Preparing the update…",
            _ when _installError != null => $"Update failed: {_installError}",
            UpdateState.Idle => "Checks automatically on startup and every hour.",
            UpdateState.Checking => "Checking for updates…",
            UpdateState.UpToDate => "Up to date" + checkedAt,
            UpdateState.Available when !UpdateService.CanInstall =>
                $"Version {updates.Latest!.Version} is available · development build, install it from the release page",
            UpdateState.Available => $"Version {updates.Latest!.Version} is available · the app restarts to install it",
            UpdateState.NoReleases => "No releases published yet" + checkedAt,
            _ => $"Couldn't check for updates: {updates.Error}{checkedAt}",
        };
        bool available = updates.Status == UpdateState.Available && updates.Latest != null &&
            (updates.Latest.Asset != null || !UpdateService.CanInstall);
        DownloadUpdate.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        DownloadUpdate.IsEnabled = !updates.IsInstalling;
        if (available && !updates.IsInstalling)
            DownloadUpdate.Content = UpdateService.CanInstall ? $"Install {updates.Latest!.Tag}" : "Open release page";
        CheckUpdates.IsEnabled = updates.Status != UpdateState.Checking && !updates.IsInstalling;
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        _installError = null;
        await _app.Updates.CheckAsync();
    }

    private async void OnDownloadUpdate(object sender, RoutedEventArgs e)
    {
        var updates = _app.Updates;
        if (!UpdateService.CanInstall)
        {
            if (updates.Latest is { } release) Process.Start(new ProcessStartInfo(release.PageUrl) { UseShellExecute = true });
            return;
        }

        _installError = null;
        try
        {
            var progress = new Progress<double>(done =>
            {
                if (updates.IsInstalling) DownloadUpdate.Content = done < 1 ? $"Downloading… {done:P0}" : "Verifying…";
            });
            await updates.PrepareInstallAsync(progress);
            DownloadUpdate.Content = "Restarting…";
            UpdateStatusText.Text = "Installing the update. The app restarts in a few seconds.";
            _app.ExitForUpdate();
        }
        catch (Exception ex)
        {
            _installError = ex.Message;
            ShowUpdateState();
        }
    }

    private void OnOpenLink(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }
}
