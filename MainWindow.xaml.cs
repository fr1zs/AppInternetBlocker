using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace AppInternetBlocker;

public class AppSettings
{
    public bool OpenOnBoot { get; set; }
    public bool KeepInTray { get; set; }
    public string Theme { get; set; } = "Device"; // Device, Dark, Light
    public List<string> CustomAppPaths { get; set; } = new();
}

public class CustomAppEntry
{
    public string DisplayName { get; init; } = "";
    public string ExePath { get; init; } = "";
    public ImageSource? Icon { get; init; }
}

public class RunningAppItem : INotifyPropertyChanged
{
    private bool _isAllowed;

    public string DisplayName { get; init; } = "";
    public string ExePath { get; init; } = "";
    public bool HasWindow { get; init; }
    public bool IsManual { get; init; }
    public ImageSource? Icon { get; init; }

    public bool IsAllowed
    {
        get => _isAllowed;
        set
        {
            if (_isAllowed == value) return;
            _isAllowed = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class MainWindow : Window
{
    private List<RunningAppItem> _allApps = new();
    private readonly HashSet<string> _manualPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _blockAllPaths = new(StringComparer.OrdinalIgnoreCase);

    private bool _isRefreshing;
    private bool _isUnblocking;
    private bool _blockAllMode;
    private bool _isPollingNewApps;
    private bool _isLoadingSettings;
    private bool _forceExit;
    private bool _windowInitialized;

    private readonly DispatcherTimer _blockAllTimer;
    private WinForms.NotifyIcon? _trayIcon;
    private AppSettings _settings = new();

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AppInternetBlocker",
        "settings.json");

    private const string BootTaskName = "AppInternetBlocker_AutoStart";

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left, Right, Top, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr ExtractIcon(IntPtr hInst, string lpszExeFileName, int nIconIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_MAINWINDOW = 2; // Windows 11 Mica

    public MainWindow()
    {
        InitializeComponent();

        _blockAllTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _blockAllTimer.Tick += BlockAllTimer_Tick;

        LoadSettings();
        SetupTrayIcon();
        UpdateDeviceInternetStatus();

        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        Loaded += async (_, _) => await LoadAppsAsync();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _windowInitialized = true;
        ApplyTheme(_settings.Theme);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_settings.KeepInTray && !_forceExit)
        {
            e.Cancel = true;
            Hide();
            if (_trayIcon != null) _trayIcon.Visible = true;
            return;
        }

        _blockAllTimer.Stop();
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        base.OnClosing(e);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        if (BlockAllConfirmOverlay.Visibility == Visibility.Visible)
        {
            BlockAllConfirmOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
        else if (SettingsView.Visibility == Visibility.Visible)
        {
            CloseSettings_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    // --- Theme Engine (Device / Dark / Light) ---

    private static SolidColorBrush MakeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static bool IsWindowsLightMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int val && val == 1;
        }
        catch
        {
            return false;
        }
    }

    private void ApplyTheme(string theme)
    {
        bool isLight = theme == "Light" || (theme == "Device" && IsWindowsLightMode());
        bool isPitchBlack = theme == "Dark";

        if (isLight)
        {
            Resources["TextPrimaryBrush"] = MakeBrush("#181818");
            Resources["TextSecondaryBrush"] = MakeBrush("#484848");
            Resources["TextMutedBrush"] = MakeBrush("#707070");
            Resources["SurfaceBrush"] = MakeBrush("#0F000000");
            Resources["SurfaceHoverBrush"] = MakeBrush("#1C000000");
            Resources["SurfacePressedBrush"] = MakeBrush("#26000000");
            Resources["ListContainerBrush"] = MakeBrush("#0A000000");
            Resources["RowBrush"] = MakeBrush("#CCFFFFFF");
            Resources["RowHoverBrush"] = MakeBrush("#FFFFFFFF");
            Resources["BorderBrushTheme"] = MakeBrush("#22000000");
            Resources["BorderHoverBrush"] = MakeBrush("#38000000");
            Resources["RowBorderBrush"] = MakeBrush("#16000000");
            Resources["SearchBgBrush"] = MakeBrush("#CCFFFFFF");
            Resources["SearchBgFocusBrush"] = MakeBrush("#FFFFFFFF");
            Resources["SearchBorderBrush"] = MakeBrush("#28000000");
            Resources["SearchBorderFocusBrush"] = MakeBrush("#88000000");
            Resources["MenuBgBrush"] = MakeBrush("#F9F9F9");
            Resources["MenuBorderBrush"] = MakeBrush("#D4D4D4");
            Resources["ModalBackdropBrush"] = MakeBrush("#70000000");
            Resources["ModalBgBrush"] = MakeBrush("#FFFFFF");
            Resources["ScrollThumbBrush"] = MakeBrush("#44000000");
            Resources["ScrollThumbHoverBrush"] = MakeBrush("#78000000");
            Resources["BlockAllBgBrush"] = MakeBrush("#24ED1C24");
        }
        else if (isPitchBlack)
        {
            Resources["TextPrimaryBrush"] = MakeBrush("#FFFFFF");
            Resources["TextSecondaryBrush"] = MakeBrush("#CCCCCC");
            Resources["TextMutedBrush"] = MakeBrush("#888888");
            Resources["SurfaceBrush"] = MakeBrush("#121212");
            Resources["SurfaceHoverBrush"] = MakeBrush("#1E1E1E");
            Resources["SurfacePressedBrush"] = MakeBrush("#0A0A0A");
            Resources["ListContainerBrush"] = MakeBrush("#080808");
            Resources["RowBrush"] = MakeBrush("#101010");
            Resources["RowHoverBrush"] = MakeBrush("#1A1A1A");
            Resources["BorderBrushTheme"] = MakeBrush("#222222");
            Resources["BorderHoverBrush"] = MakeBrush("#383838");
            Resources["RowBorderBrush"] = MakeBrush("#1B1B1B");
            Resources["SearchBgBrush"] = MakeBrush("#0D0D0D");
            Resources["SearchBgFocusBrush"] = MakeBrush("#141414");
            Resources["SearchBorderBrush"] = MakeBrush("#262626");
            Resources["SearchBorderFocusBrush"] = MakeBrush("#70FFFFFF");
            Resources["MenuBgBrush"] = MakeBrush("#101010");
            Resources["MenuBorderBrush"] = MakeBrush("#2C2C2C");
            Resources["ModalBackdropBrush"] = MakeBrush("#CC000000");
            Resources["ModalBgBrush"] = MakeBrush("#0D0D0D");
            Resources["ScrollThumbBrush"] = MakeBrush("#333333");
            Resources["ScrollThumbHoverBrush"] = MakeBrush("#555555");
            Resources["BlockAllBgBrush"] = MakeBrush("#FF000000");
        }
        else
        {
            // Device (Windows 11 Dark Mica)
            Resources["TextPrimaryBrush"] = MakeBrush("#F3F3F3");
            Resources["TextSecondaryBrush"] = MakeBrush("#CFCFCF");
            Resources["TextMutedBrush"] = MakeBrush("#9A9A9A");
            Resources["SurfaceBrush"] = MakeBrush("#14FFFFFF");
            Resources["SurfaceHoverBrush"] = MakeBrush("#22FFFFFF");
            Resources["SurfacePressedBrush"] = MakeBrush("#0DFFFFFF");
            Resources["ListContainerBrush"] = MakeBrush("#0DFFFFFF");
            Resources["RowBrush"] = MakeBrush("#12FFFFFF");
            Resources["RowHoverBrush"] = MakeBrush("#1EFFFFFF");
            Resources["BorderBrushTheme"] = MakeBrush("#24FFFFFF");
            Resources["BorderHoverBrush"] = MakeBrush("#38FFFFFF");
            Resources["RowBorderBrush"] = MakeBrush("#14FFFFFF");
            Resources["SearchBgBrush"] = MakeBrush("#14FFFFFF");
            Resources["SearchBgFocusBrush"] = MakeBrush("#1CFFFFFF");
            Resources["SearchBorderBrush"] = MakeBrush("#26FFFFFF");
            Resources["SearchBorderFocusBrush"] = MakeBrush("#88FFFFFF");
            Resources["MenuBgBrush"] = MakeBrush("#262626");
            Resources["MenuBorderBrush"] = MakeBrush("#3A3A3A");
            Resources["ModalBackdropBrush"] = MakeBrush("#B0000000");
            Resources["ModalBgBrush"] = MakeBrush("#202020");
            Resources["ScrollThumbBrush"] = MakeBrush("#38FFFFFF");
            Resources["ScrollThumbHoverBrush"] = MakeBrush("#66FFFFFF");
            Resources["BlockAllBgBrush"] = MakeBrush("#26ED1C24");
        }

        if (!_windowInitialized) return;

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);

        int darkMode = isLight ? 0 : 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

        int backdrop = theme == "Device" ? DWMSBT_MAINWINDOW : DWMSBT_NONE;
        DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

        if (theme == "Device")
        {
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                target.BackgroundColor = Colors.Transparent;
            Background = Brushes.Transparent;
        }
        else if (theme == "Dark")
        {
            Background = MakeBrush("#000000");
        }
        else
        {
            Background = MakeBrush("#F3F3F3");
        }
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isLoadingSettings) return;

        string selected = ThemeDarkRadio.IsChecked == true ? "Dark"
            : ThemeLightRadio.IsChecked == true ? "Light"
            : "Device";

        _settings.Theme = selected;
        ApplyTheme(selected);
        SaveSettings();
    }

    // --- System Tray & Settings ---

    private void SetupTrayIcon()
    {
        string exePath = Environment.ProcessPath ?? "";
        Drawing.Icon? icon = File.Exists(exePath)
            ? Drawing.Icon.ExtractAssociatedIcon(exePath)
            : Drawing.SystemIcons.Shield;

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open App Internet Blocker", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Unblock All", null, (_, _) => Dispatcher.Invoke(() => UnblockAll_Click(this, new RoutedEventArgs())));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) =>
        {
            _forceExit = true;
            Dispatcher.Invoke(Close);
        });

        _trayIcon = new WinForms.NotifyIcon
        {
            Icon = icon,
            Text = "App Internet Blocker",
            ContextMenuStrip = menu,
            Visible = _settings.KeepInTray
        };

        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        });
    }

    private void LoadSettings()
    {
        _isLoadingSettings = true;
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                _settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch
        {
            _settings = new AppSettings();
        }

        if (string.IsNullOrWhiteSpace(_settings.Theme))
            _settings.Theme = "Device";

        _manualPaths.Clear();
        if (_settings.CustomAppPaths != null)
        {
            foreach (string path in _settings.CustomAppPaths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                    _manualPaths.Add(path);
            }
        }

        ThemeDeviceRadio.IsChecked = _settings.Theme == "Device";
        ThemeDarkRadio.IsChecked = _settings.Theme == "Dark";
        ThemeLightRadio.IsChecked = _settings.Theme == "Light";

        OpenOnBootCheck.IsChecked = _settings.OpenOnBoot;
        KeepInTrayCheck.IsChecked = _settings.KeepInTray;
        RefreshCustomAppsUi();
        _isLoadingSettings = false;
    }

    private void SaveSettings()
    {
        try
        {
            _settings.CustomAppPaths = _manualPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        RefreshCustomAppsUi();
        MainView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Visible;
    }

    private void CloseSettings_Click(object sender, RoutedEventArgs e)
    {
        SettingsView.Visibility = Visibility.Collapsed;
        MainView.Visibility = Visibility.Visible;
    }

    private void RefreshCustomAppsUi()
    {
        var entries = _manualPaths
            .OrderBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase)
            .Select(path => new CustomAppEntry
            {
                DisplayName = GetFriendlyName(path, Path.GetFileNameWithoutExtension(path)),
                ExePath = path,
                Icon = GetExeIcon(path)
            })
            .ToList();

        CustomAppsHeaderText.Text = $"Custom apps ({entries.Count})";
        CustomAppsList.ItemsSource = entries;
        NoCustomAppsText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RemoveCustomApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path)
        {
            _manualPaths.Remove(path);
            SaveSettings();
            RefreshCustomAppsUi();
            await LoadAppsAsync();
        }
    }

    private void SettingsOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingSettings) return;

        bool bootEnabled = OpenOnBootCheck.IsChecked == true;
        bool trayEnabled = KeepInTrayCheck.IsChecked == true;

        if (bootEnabled != _settings.OpenOnBoot)
        {
            if (SetBootTask(bootEnabled))
            {
                _settings.OpenOnBoot = bootEnabled;
            }
            else
            {
                _isLoadingSettings = true;
                OpenOnBootCheck.IsChecked = _settings.OpenOnBoot;
                _isLoadingSettings = false;
                MessageBox.Show("Could not update startup task in Windows Task Scheduler.", "Settings Error",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        _settings.KeepInTray = trayEnabled;
        if (_trayIcon != null) _trayIcon.Visible = trayEnabled;

        SaveSettings();
    }

    private static bool SetBootTask(bool enable)
    {
        try
        {
            string exePath = Environment.ProcessPath ?? "";
            string args = enable
                ? $"/Create /TN \"{BootTaskName}\" /TR \"\\\"{exePath}\\\"\" /SC ONLOGON /RL HIGHEST /F"
                : $"/Delete /TN \"{BootTaskName}\" /F";

            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            proc?.WaitForExit(5000);
            return proc != null && (proc.ExitCode == 0 || !enable);
        }
        catch
        {
            return false;
        }
    }

    // --- Device Network Status ---

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(UpdateDeviceInternetStatus);
    }

    private void UpdateDeviceInternetStatus()
    {
        bool online = IsDeviceOnline();
        DeviceNetDot.Fill = new SolidColorBrush(online
            ? Color.FromRgb(0x22, 0xC5, 0x5E)
            : Color.FromRgb(0xED, 0x1C, 0x24));
        DeviceNetText.Text = online
            ? "Device is connected to internet"
            : "Device is not connected to internet";
    }

    private static bool IsDeviceOnline()
    {
        if (!NetworkInterface.GetIsNetworkAvailable())
            return false;

        return NetworkInterface.GetAllNetworkInterfaces().Any(ni =>
            ni.OperationalStatus == OperationalStatus.Up &&
            ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
            ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel &&
            ni.GetIPProperties().GatewayAddresses.Count > 0);
    }

    // --- Block All Mode (In-App Modal + Full-Window Screen) ---

    private void BlockAll_Click(object sender, RoutedEventArgs e)
    {
        if (_blockAllMode || _isUnblocking) return;
        BlockAllConfirmOverlay.Visibility = Visibility.Visible;
    }

    private void CancelBlockAll_Click(object sender, RoutedEventArgs e)
    {
        BlockAllConfirmOverlay.Visibility = Visibility.Collapsed;
    }

    private async void ConfirmBlockAll_Click(object sender, RoutedEventArgs e)
    {
        BlockAllConfirmOverlay.Visibility = Visibility.Collapsed;

        _blockAllMode = true;
        _blockAllPaths.Clear();

        MainView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Collapsed;
        BlockAllFullView.Visibility = Visibility.Visible;

        BlockAllSubtext.Text = "Blocking all running apps...";

        await BlockAllNewRunningAppsAsync();
        _blockAllTimer.Start();
    }

    private async void BlockAllTimer_Tick(object? sender, EventArgs e)
    {
        if (!_blockAllMode || _isPollingNewApps) return;
        await BlockAllNewRunningAppsAsync();
    }

    private async Task BlockAllNewRunningAppsAsync()
    {
        _isPollingNewApps = true;
        string currentExe = Environment.ProcessPath ?? "";

        try
        {
            var newPaths = await Task.Run(() =>
            {
                var found = new List<string>();
                foreach (var proc in Process.GetProcesses())
                {
                    try
                    {
                        string? path = proc.MainModule?.FileName;
                        if (string.IsNullOrEmpty(path)) continue;
                        if (path.Equals(currentExe, StringComparison.OrdinalIgnoreCase)) continue;
                        if (_blockAllPaths.Contains(path)) continue;

                        found.Add(path);
                    }
                    catch { }
                }

                var distinct = found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (distinct.Count > 0)
                {
                    FirewallManager.BlockMany(distinct);
                }
                return distinct;
            });

            if (!_blockAllMode) return;

            foreach (string p in newPaths) _blockAllPaths.Add(p);

            BlockAllSubtext.Text = $"Internet access is blocked for {_blockAllPaths.Count} running apps. Actively monitoring and blocking any new apps that open.";
        }
        finally
        {
            _isPollingNewApps = false;
        }
    }

    private void ExitBlockAllMode()
    {
        _blockAllMode = false;
        _blockAllTimer.Stop();
        _blockAllPaths.Clear();

        BlockAllFullView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Collapsed;
        MainView.Visibility = Visibility.Visible;
    }

    // --- Scanning & List Management ---

    private async Task LoadAppsAsync(int minDelayMs = 250)
    {
        if (_isRefreshing) return;
        _isRefreshing = true;

        RefreshButton.IsEnabled = false;
        RefreshSpinner.Visibility = Visibility.Visible;
        RefreshButtonText.Text = "Refreshing";

        var manualSnapshot = _manualPaths.ToList();
        string currentExe = Environment.ProcessPath ?? "";

        try
        {
            var scanTask = Task.Run(() => ScanApps(manualSnapshot, currentExe));
            await Task.WhenAll(scanTask, Task.Delay(minDelayMs));
            _allApps = scanTask.Result;
            if (!_blockAllMode) ApplyFilter();
        }
        finally
        {
            RefreshSpinner.Visibility = Visibility.Collapsed;
            RefreshButtonText.Text = "Refresh";
            RefreshButton.IsEnabled = true;
            _isRefreshing = false;
        }
    }

    private static List<RunningAppItem> ScanApps(List<string> manualPaths, string currentExe)
    {
        var blockedPaths = FirewallManager.GetBlockedExePaths();
        var manualSet = new HashSet<string>(manualPaths, StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<RunningAppItem>();

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                string? path = proc.MainModule?.FileName;
                if (string.IsNullOrEmpty(path)) continue;
                if (path.Equals(currentExe, StringComparison.OrdinalIgnoreCase)) continue;
                if (!seenPaths.Add(path)) continue;

                items.Add(CreateAppItem(
                    path,
                    fallbackName: proc.ProcessName,
                    hasWindow: proc.MainWindowHandle != IntPtr.Zero,
                    isBlocked: blockedPaths.Contains(path),
                    isManual: manualSet.Contains(path)));
            }
            catch { }
        }

        foreach (string extraPath in blockedPaths.Concat(manualPaths))
        {
            if (string.IsNullOrEmpty(extraPath) || !seenPaths.Add(extraPath)) continue;

            items.Add(CreateAppItem(
                extraPath,
                fallbackName: Path.GetFileNameWithoutExtension(extraPath),
                hasWindow: true,
                isBlocked: blockedPaths.Contains(extraPath),
                isManual: true));
        }

        return items
            .OrderBy(a => a.IsAllowed)
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string GetFriendlyName(string path, string fallbackName)
    {
        if (File.Exists(path))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.FileDescription))
                    return info.FileDescription;
            }
            catch { }
        }
        return fallbackName;
    }

    private static RunningAppItem CreateAppItem(string path, string fallbackName, bool hasWindow, bool isBlocked, bool isManual)
    {
        return new RunningAppItem
        {
            DisplayName = GetFriendlyName(path, fallbackName),
            ExePath = path,
            HasWindow = hasWindow,
            IsManual = isManual,
            IsAllowed = !isBlocked,
            Icon = GetExeIcon(path)
        };
    }

    private void ApplyFilter()
    {
        string query = CleanPathInput(SearchBox.Text);
        bool includeBackground = ShowBackgroundCheck.IsChecked == true;
        bool blockedOnly = ShowBlockedToggle.IsChecked == true;

        var filtered = _allApps.Where(app =>
        {
            if (blockedOnly && app.IsAllowed)
                return false;

            if (!includeBackground && !app.HasWindow && app.IsAllowed && !app.IsManual)
                return false;

            if (string.IsNullOrEmpty(query))
                return true;

            return app.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || app.ExePath.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        AppList.ItemsSource = filtered;
        UpdateFooterStatus(filtered.Count);
    }

    private void UpdateFooterStatus(int shownCount)
    {
        int blockedCount = _allApps.Count(a => !a.IsAllowed);
        StatusText.Text = $"{shownCount} apps detected  •  {blockedCount} blocked";
    }

    private static string CleanPathInput(string text) => text.Trim().Trim('"');

    private bool IsAddableExePath(string cleanPath)
    {
        return cleanPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(cleanPath)
            && !_manualPaths.Contains(cleanPath);
    }

    private void AddAppFromSearchPath()
    {
        string cleanPath = CleanPathInput(SearchBox.Text);
        if (!cleanPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(cleanPath))
            return;

        string fullPath = Path.GetFullPath(cleanPath);
        _manualPaths.Add(fullPath);
        SaveSettings();
        RefreshCustomAppsUi();

        if (!_allApps.Any(a => a.ExePath.Equals(fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            var blockedPaths = FirewallManager.GetBlockedExePaths();
            var item = CreateAppItem(
                fullPath,
                fallbackName: Path.GetFileNameWithoutExtension(fullPath),
                hasWindow: true,
                isBlocked: blockedPaths.Contains(fullPath),
                isManual: true);

            _allApps.Insert(0, item);
        }

        SearchBox.Clear();
        ShowBlockedToggle.IsChecked = false;
        ApplyFilter();
    }

    private static ImageSource? GetExeIcon(string exePath)
    {
        if (!File.Exists(exePath)) return null;
        IntPtr hIcon = ExtractIcon(IntPtr.Zero, exePath, 0);
        if (hIcon == IntPtr.Zero || hIcon == new IntPtr(1)) return null;

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private void ToggleInternet_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox cb && cb.Tag is RunningAppItem item)
        {
            bool allow = cb.IsChecked == true;
            try
            {
                FirewallManager.SetInternetBlocked(item.ExePath, !allow);
                item.IsAllowed = allow;
                if (ShowBlockedToggle.IsChecked == true)
                    ApplyFilter();
                else
                    UpdateFooterStatus(AppList.Items.Count);
            }
            catch (Exception ex)
            {
                item.IsAllowed = !allow;
                MessageBox.Show($"Failed to update firewall rule:\n{ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OpenAppLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.DataContext is RunningAppItem item)
        {
            if (File.Exists(item.ExePath))
            {
                Process.Start("explorer.exe", $"/select,\"{item.ExePath}\"");
            }
            else
            {
                MessageBox.Show($"File not found:\n{item.ExePath}", "Location Not Found",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private async void UnblockAll_Click(object sender, RoutedEventArgs e)
    {
        if (_isUnblocking) return;
        _isUnblocking = true;

        BlockAllButton.IsEnabled = false;
        AllowAllButton.IsEnabled = false;
        UnblockAllOverlayButton.IsEnabled = false;

        try
        {
            if (_blockAllMode) ExitBlockAllMode();
            var cooldown = Task.Delay(1000);
            await Task.Run(FirewallManager.UnblockAll);
            await LoadAppsAsync(minDelayMs: 1000);
            await cooldown;
        }
        finally
        {
            BlockAllButton.IsEnabled = true;
            AllowAllButton.IsEnabled = true;
            UnblockAllOverlayButton.IsEnabled = true;
            _isUnblocking = false;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        UpdateDeviceInternetStatus();
        await LoadAppsAsync();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool hasText = !string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        AddByPathButton.Visibility = IsAddableExePath(CleanPathInput(SearchBox.Text))
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApplyFilter();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && IsAddableExePath(CleanPathInput(SearchBox.Text)))
        {
            AddAppFromSearchPath();
            e.Handled = true;
        }
    }

    private void AddByPath_Click(object sender, RoutedEventArgs e) => AddAppFromSearchPath();

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        SearchBorder.BorderBrush = (Brush)Resources["SearchBorderFocusBrush"];
        SearchBorder.Background = (Brush)Resources["SearchBgFocusBrush"];
    }

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        SearchBorder.BorderBrush = (Brush)Resources["SearchBorderBrush"];
        SearchBorder.Background = (Brush)Resources["SearchBgBrush"];
    }

    private void FilterOption_Changed(object sender, RoutedEventArgs e) => ApplyFilter();
}