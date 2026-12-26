using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using HidShaper.Modules.Abstractions;
using HidShaper.Core;
using HidShaper.Core.Dependencies;
using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Sources.HidHide;
using HidShaper.Core.Sources.Interception;
using HidShaper.Core.Storage;
using HidShaper.Core.Translation;
using HidShaper.Core.UsbIp;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace HidShaper.App;

/// <summary>
/// Main window and tray icon. Starts/stops a <see cref="BridgeSession"/> for the selected
/// source device and profile; closing the window hides it to the tray, exit is in the tray menu.
/// </summary>
internal sealed class MainWindow : Window
{
    private const string BusId = "1-1";

    private sealed class ProfileItem(ResolvedProfile profile, bool compatible)
    {
        public ResolvedProfile Profile { get; } = profile;
        public bool IsCompatible { get; } = compatible;

        public string Display
        {
            get
            {
                var p = Profile;
                var title = string.IsNullOrWhiteSpace(p.Label) ? p.Id : $"{p.Id} - {p.Label}";
                return $"{title} [{p.Mode.ToString().ToLowerInvariant()}]";
            }
        }
    }

    private sealed class SourceItem(
        HidDeviceInfo info,
        HidDeviceExplanation explanation,
        IReadOnlyList<string> matchedDevices,
        bool hasAnyHid,
        IReadOnlyList<string> transportBadges)
    {
        public HidDeviceInfo Info { get; } = info;
        public HidDeviceExplanation Explanation { get; } = explanation;
        public IReadOnlyList<string> MatchedDevices { get; } = matchedDevices;
        public bool HasAnyHid { get; } = hasAnyHid;
        public IReadOnlyList<string> TransportBadges { get; } = transportBadges;
        public string Title => Explanation.Title;

        public string Detail
        {
            get
            {
                var parts = new List<string>();
                if (TransportBadges.Count > 0)
                    parts.Add("[" + string.Join("] [", TransportBadges) + "]");
                if (Explanation.Note is not null)
                    parts.Add(Explanation.Note);
                if (MatchedDevices.Count > 0)
                    parts.Add("matches: " + string.Join(", ", MatchedDevices));
                else if (HasAnyHid)
                    parts.Add("monitor only (any-hid)");
                else
                    parts.Add("no matching profile");
                return string.Join(" · ", parts);
            }
        }

        public string Tooltip =>
            $"{Title}\n{Detail}\n" +
            $"VID:PID {Info.VidPid}, usage {Info.UsageText}, interface {Info.InterfaceNumber}\n" +
            $"raw HID strings: manufacturer \"{Info.Manufacturer}\", product \"{Info.Product}\"\n" +
            $"report lengths: in {Info.InputReportLength}, out {Info.OutputReportLength}, feature {Info.FeatureReportLength}\n" +
            (string.IsNullOrEmpty(Info.SerialNumber) ? "" : $"serial: {Info.SerialNumber}\n") +
            $"path: {Info.DevicePath}";

        public bool IsUsableInput => Explanation.IsInputDevice;

        public int SortRank =>
            Explanation.IsInputDevice && MatchedDevices.Count > 0 ? 0
            : Explanation.IsInputDevice ? 1
            : 2;

        public string Display => Title;
    }

    private readonly ComboBox _deviceBox = new()
    {
        Width = 390,
        MinHeight = 42,
        ItemTemplate = BuildSourceTemplate(),
    };

    private readonly CheckBox _onlyInputCheck = new()
    {
        Content = "Input only",
        IsChecked = false,
    };

    private List<SourceItem> _allSourceItems = [];

    private sealed record RoleSourceSelector(string Role, ComboBox Box);

    private readonly StackPanel _roleSourcesPanel = new()
    {
        Margin = new Thickness(0, 8, 0, 0),
    };

    private readonly List<RoleSourceSelector> _roleSourceSelectors = [];

    private readonly Button _refreshButton = new()
    {
        Content = "Refresh",
        Width = 76,
        Height = 24,
        Margin = new Thickness(8, 0, 0, 0),
    };

    private readonly Button _generateButton = new()
    {
        Content = "Generate passthrough",
        Height = 24,
        Margin = new Thickness(8, 0, 0, 0),
        Padding = new Thickness(10, 0, 10, 0),
    };

    private readonly Button _dependenciesButton = new()
    {
        Content = "Dependencies",
        Height = 24,
        Margin = new Thickness(8, 0, 0, 0),
        Padding = new Thickness(10, 0, 10, 0),
        ToolTip = "Check and install usbip-win2 and HidHide",
    };

    private readonly Button _copyLogButton = new()
    {
        Content = "Copy log",
        Margin = new Thickness(16, 0, 0, 0),
        Padding = new Thickness(10, 0, 10, 0),
    };

    private readonly ComboBox _profileBox = new()
    {
        Width = 430,
        DisplayMemberPath = nameof(ProfileItem.Display),
    };

    private readonly Button _reloadProfilesButton = new()
    {
        Content = "Reload",
        Height = 24,
        Padding = new Thickness(10, 0, 10, 0),
        ToolTip = "Reload profiles and devices from disk",
    };

    private readonly ComboBox _bindBox = new()
    {
        IsEditable = true,
        Width = 120,
        Height = 28,
        MinHeight = 0,
        ToolTip = "USB/IP bind address: 127.0.0.1 = local only; 0.0.0.0 or a LAN IP exposes the device to the network without authentication",
    };

    private readonly TextBox _portBox = new()
    {
        Text = "3241",
        Width = 64,
        Height = 28,
        MinHeight = 0,
        Padding = new Thickness(8, 3, 8, 3),
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    private readonly CheckBox _attachCheck = new() { Content = "Auto attach", IsChecked = true };
    private readonly CheckBox _statsCheck = new() { Content = "Status", IsChecked = true };
    private readonly CheckBox _traceCheck = new() { Content = "Trace", IsChecked = false };
    private readonly CheckBox _fileLogCheck = new() { Content = "Write Log", IsChecked = false };
    private readonly CheckBox _writeTraceCheck = new() { Content = "Write Trace", IsChecked = false };
    private readonly CheckBox _minimizeCheck = new() { Content = "Minimize to tray", IsChecked = false };
    private readonly CheckBox _startWithWindowsCheck = new()
    {
        Content = "Start with Windows",
        ToolTip = "Launch at Windows logon via Task Scheduler (highest privileges, no UAC prompt)",
    };
    private readonly Button _startButton = new() { Content = "Start", Width = 76, Height = 28 };
    private readonly Button _stopButton = new() { Content = "Stop", Width = 76, Height = 28, IsEnabled = false };
    private readonly Button _configsButton = new()
    {
        Content = "Configs",
        ToolTip = "Open the configs folder",
    };

    private readonly TextBlock _statusText = new()
    {
        Text = "Stopped",
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(14, 0, 0, 0),
    };

    private readonly TextBox _logBox = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new FontFamily("Consolas"),
        FontSize = 12,
    };

    private readonly ScrollViewer _profileScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Padding = new Thickness(12),
    };

    private readonly SettingsPanel _settingsPanel = new();
    private readonly SettingsStore _settingsStore;
    private readonly SettingsController _settingsController;
    private readonly TabControl _tabs = new();
    private readonly TabItem _controlTab = new() { Header = "Control", Tag = "control" };
    private readonly TabItem _profileTab = new() { Header = "Profile", Tag = "profile" };
    private readonly Dictionary<string, IAppModule> _modules = new(StringComparer.Ordinal);
    private readonly AppModuleContext _moduleContext;

    private readonly SessionTraceWriter _traceWriter;
    private readonly ProfileDirectoryWatcher _profileWatcher;
    private readonly Drawing.Icon _trayIcon;
    private readonly Forms.NotifyIcon _tray;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _toggleItem;

    private volatile IRunSession? _session;
    private ResolvedProfile? _currentProfile;
    private readonly List<ResolvedProfile> _profiles = [];
    private ProfileCatalog? _catalog;
    private KnownDeviceCatalog _knownDevices = KnownDeviceCatalog.Empty;
    private bool _updatingSelectors;
    private bool _attachRequested;
    private bool _busy;
    private bool _exiting;
    private bool _balloonShown;
    private string? _lastError;
    private volatile bool _showTrace;
    private volatile bool _showStats = true;
    private bool _pendingProfileReload;
    private bool _suppressStartupCheck;
    private readonly bool _autoStart;
    private long _ignoreWatcherUntil;
    private string _sessionAttachHost = UsbIpNetwork.DefaultBind;
    private string? _networkDefaultsProfileId;
    private bool _dependenciesPrompted;

    public MainWindow(bool autoStart = false)
    {
        _autoStart = autoStart;
        Title = $"HidShaper {AppVersion.CurrentText}";
        Icon = AppIcon.LoadWindowIcon();
        if (_autoStart)
        {
            ShowInTaskbar = false;
            ShowActivated = false;
            WindowState = WindowState.Minimized;
        }

        Width = 680;
        Height = 660;
        MinWidth = 680;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "AppBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        _startButton.Style = (Style)Application.Current.FindResource("PrimaryButtonStyle");
        _logBox.Style = (Style)Application.Current.FindResource("LogTextBoxStyle");

        _settingsStore = SettingsStore.Load(AppPaths.Current.SettingsPath, msg => Log("warning: " + msg));
        _settingsController = new SettingsController(
            _settingsStore,
            Log,
            () => _session as BridgeSession,
            () => (_deviceBox.SelectedItem as SourceItem)?.Info,
            ResolveWithOverrides,
            OnProfileResolved,
            UpdateSettingsContext);
        _moduleContext = new AppModuleContext
        {
            CurrentProfile = () => (_profileBox.SelectedItem as ProfileItem)?.Profile,
            SelectedSourceInfoForRole = SelectedSourceInfoForRole,
            Session = () => _session as BridgeSession,
            GetFeatureFieldRaw = _settingsController.GetFeatureFieldRaw,
            ManualOutputStatus = () => _settingsController.ManualOutputStatus,
            Log = message => Log(message),
        };
        foreach (var module in ModuleCatalog.CreateModules())
            _modules[module.Id] = module;
        BuildLayout();
        _tabs.SelectionChanged += (_, _) =>
        {
            if ((_tabs.SelectedItem as TabItem)?.Tag is string tag &&
                _modules.TryGetValue(tag, out var module))
                module.Activate();
        };
        _traceWriter = new SessionTraceWriter(() => _showTrace, line => Log(line));
        _traceCheck.Checked += (_, _) => _showTrace = true;
        _traceCheck.Unchecked += (_, _) => _showTrace = false;
        _statsCheck.Checked += (_, _) => _showStats = true;
        _statsCheck.Unchecked += (_, _) => _showStats = false;
        _fileLogCheck.Checked += (_, _) =>
        {
            AppLog.SetEnabled(true);
            Log($"status log: {AppLog.FilePath}");
        };
        _fileLogCheck.Unchecked += (_, _) => AppLog.SetEnabled(false);
        _writeTraceCheck.Checked += (_, _) =>
        {
            TraceLog.SetEnabled(true);
            Log($"trace file: {TraceLog.FilePath}");
        };
        _writeTraceCheck.Unchecked += (_, _) => TraceLog.SetEnabled(false);
        _deviceBox.SelectionChanged += (_, _) =>
        {
            SaveSelectedSource();
            if (!_updatingSelectors)
                UpdateProfilesForDevice();
        };
        _profileBox.SelectionChanged += (_, _) =>
        {
            if (!_updatingSelectors)
            {
                UpdateMapping();
                SaveSelectedProfile();
            }
        };
        _refreshButton.Click += (_, _) => LoadDevices();
        _generateButton.Click += (_, _) => GeneratePassthroughProfile();
        _dependenciesButton.Click += (_, _) => ShowDependencies();
        _reloadProfilesButton.Click += (_, _) => ReloadProfilesManually();
        _onlyInputCheck.Checked += (_, _) => ApplySourceFilter();
        _onlyInputCheck.Unchecked += (_, _) => ApplySourceFilter();
        _copyLogButton.Click += (_, _) => CopyLog();
        _configsButton.Click += (_, _) => OpenConfigsFolder();
        _startWithWindowsCheck.IsChecked = StartupRegistration.IsEnabled();
        _startWithWindowsCheck.Checked += (_, _) => SetStartWithWindows(true);
        _startWithWindowsCheck.Unchecked += (_, _) => SetStartWithWindows(false);
        var bindItems = new List<string> { UsbIpNetwork.DefaultBind, "0.0.0.0" };
        bindItems.AddRange(UsbIpNetwork.LocalIPv4Addresses());
        _bindBox.ItemsSource = bindItems.Distinct(StringComparer.Ordinal).ToList();
        _bindBox.Text = UsbIpNetwork.DefaultBind;

        _menu = new Forms.ContextMenuStrip();
        var showItem = new Forms.ToolStripMenuItem("Show window");
        showItem.Click += (_, _) => ShowFromTray();
        _toggleItem = new Forms.ToolStripMenuItem("Start");
        _toggleItem.Click += async (_, _) => await ToggleFromTray();
        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += async (_, _) => await ExitAsync();
        _menu.Items.Add(showItem);
        _menu.Items.Add(_toggleItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _trayIcon = AppIcon.LoadTrayIcon();
        _tray = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "HidShaper",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowFromTray();

        LoadProfiles();
        _profileWatcher = new ProfileDirectoryWatcher(
            ProfileLocator.FindRoots(),
            OnProfileFilesChanged,
            message => Log("warning: " + message));
        UpdateUi();
        Loaded += async (_, _) => await OnLoadedAsync();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowTheme.Apply(this);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting && _minimizeCheck.IsChecked == true)
        {
            e.Cancel = true;
            Hide();
            if (!_balloonShown)
            {
                _balloonShown = true;
                _tray.ShowBalloonTip(
                    2000,
                    "HidShaper",
                    "The application was minimized to the tray. Use the tray icon menu to exit.",
                    Forms.ToolTipIcon.Info);
            }

            return;
        }

        _exiting = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _exiting = true;
        if (_session is { } session)
        {
            var attach = _attachRequested;
            _session = null;
            if (session is BridgeSession bridge)
                bridge.StatsWindow -= OnStatsWindow;
            session.Log -= Log;
            try
            {
                session.Stop();
                if (attach && session is BridgeSession attachedBridge)
                {
                    UsbIpAttach.DetachAttached(_sessionAttachHost, attachedBridge.Port, attachedBridge.BusId, _ => { });
                    if (UsbIpAttach.FindExecutable() is { } executable)
                        UsbIpAttach.StopAttachAttempts(executable, _ => { });
                }
            }
            catch (Exception)
            {
                // shutting down: nothing to report to
            }

            session.Dispose();
        }

        _profileWatcher.Dispose();
        TraceLog.EndSession();
        foreach (var module in _modules.Values)
            module.Shutdown();
        _tray.Visible = false;
        _tray.Dispose();
        _trayIcon.Dispose();
        _menu.Dispose();
        base.OnClosed(e);
    }

    private void BuildLayout()
    {
        var line1 = new StackPanel { Orientation = Orientation.Horizontal };
        line1.Children.Add(_deviceBox);
        _refreshButton.VerticalAlignment = VerticalAlignment.Center;
        line1.Children.Add(_refreshButton);

        var sourceOptions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        _onlyInputCheck.VerticalAlignment = VerticalAlignment.Center;
        _onlyInputCheck.Margin = new Thickness(0);
        sourceOptions.Children.Add(_onlyInputCheck);
        _generateButton.VerticalAlignment = VerticalAlignment.Center;
        _generateButton.Margin = new Thickness(12, 0, 0, 0);
        sourceOptions.Children.Add(_generateButton);
        _dependenciesButton.VerticalAlignment = VerticalAlignment.Center;
        sourceOptions.Children.Add(_dependenciesButton);

        var line2 = new StackPanel { Orientation = Orientation.Horizontal };
        var profileItemStyle = new Style(typeof(ComboBoxItem), (Style)Application.Current.FindResource("ComboBoxItemStyle"));
        profileItemStyle.Setters.Add(new Setter(IsEnabledProperty, new Binding(nameof(ProfileItem.IsCompatible))));
        _profileBox.ItemContainerStyle = profileItemStyle;
        line2.Children.Add(_profileBox);
        _reloadProfilesButton.VerticalAlignment = VerticalAlignment.Center;
        _reloadProfilesButton.Margin = new Thickness(8, 0, 0, 0);
        line2.Children.Add(_reloadProfilesButton);

        var networkLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        networkLine.Children.Add(new TextBlock
        {
            Text = "Bind:",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        _bindBox.VerticalAlignment = VerticalAlignment.Center;
        networkLine.Children.Add(_bindBox);
        networkLine.Children.Add(new TextBlock
        {
            Text = "Port:",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 6, 0),
        });
        _portBox.VerticalAlignment = VerticalAlignment.Center;
        networkLine.Children.Add(_portBox);
        _startButton.VerticalAlignment = VerticalAlignment.Center;
        _startButton.Margin = new Thickness(8, 0, 0, 0);
        _startButton.Click += async (_, _) => await StartAsync();
        networkLine.Children.Add(_startButton);
        _stopButton.VerticalAlignment = VerticalAlignment.Center;
        _stopButton.Margin = new Thickness(8, 0, 0, 0);
        _stopButton.Click += async (_, _) => await StopAsync();
        networkLine.Children.Add(_stopButton);
        _attachCheck.VerticalAlignment = VerticalAlignment.Center;
        _attachCheck.Margin = new Thickness(12, 0, 0, 0);
        networkLine.Children.Add(_attachCheck);

        var line3 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        _statusText.Margin = new Thickness(0);
        line3.Children.Add(_statusText);

        var logOptions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statsCheck.VerticalAlignment = VerticalAlignment.Center;
        _statsCheck.Margin = new Thickness(0);
        logOptions.Children.Add(_statsCheck);
        _traceCheck.VerticalAlignment = VerticalAlignment.Center;
        _traceCheck.Margin = new Thickness(12, 0, 0, 0);
        logOptions.Children.Add(_traceCheck);
        _fileLogCheck.VerticalAlignment = VerticalAlignment.Center;
        _fileLogCheck.Margin = new Thickness(12, 0, 0, 0);
        logOptions.Children.Add(_fileLogCheck);
        _writeTraceCheck.VerticalAlignment = VerticalAlignment.Center;
        _writeTraceCheck.Margin = new Thickness(12, 0, 0, 0);
        logOptions.Children.Add(_writeTraceCheck);
        _copyLogButton.VerticalAlignment = VerticalAlignment.Center;
        logOptions.Children.Add(_copyLogButton);

        var inputContent = new StackPanel();
        inputContent.Children.Add(line1);
        inputContent.Children.Add(sourceOptions);
        inputContent.Children.Add(_roleSourcesPanel);

        var profileContent = new StackPanel();
        profileContent.Children.Add(line2);
        profileContent.Children.Add(networkLine);
        profileContent.Children.Add(line3);

        var logHeader = new Grid();
        logHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        logHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        logHeader.Children.Add(new TextBlock
        {
            Text = "Log",
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(logOptions, 1);
        logHeader.Children.Add(logOptions);

        var logContent = new Grid();
        logContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_logBox, 0);
        logContent.Children.Add(_logBox);

        // Top bar card: Configs button on the left, app options next to it, GitHub
        // link on the far right.
        var topBar = new Grid();
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _configsButton.VerticalAlignment = VerticalAlignment.Center;
        topBar.Children.Add(_configsButton);
        var topOptions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _startWithWindowsCheck.VerticalAlignment = VerticalAlignment.Center;
        _startWithWindowsCheck.Margin = new Thickness(0);
        topOptions.Children.Add(_startWithWindowsCheck);
        _minimizeCheck.VerticalAlignment = VerticalAlignment.Center;
        _minimizeCheck.Margin = new Thickness(16, 0, 0, 0);
        topOptions.Children.Add(_minimizeCheck);
        Grid.SetColumn(topOptions, 1);
        topBar.Children.Add(topOptions);

        var githubText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var githubLink = new Hyperlink(new Run("GitHub"))
        {
            NavigateUri = new Uri("https://github.com/hmnijp/hidshaper"),
            Foreground = Brushes.DimGray,
        };
        githubLink.RequestNavigate += (_, e) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log("error: cannot open GitHub link: " + ex.Message);
            }

            e.Handled = true;
        };
        githubText.Inlines.Add(githubLink);
        Grid.SetColumn(githubText, 2);
        topBar.Children.Add(githubText);

        var topCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 10),
            Child = topBar,
        };
        topCard.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        topCard.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

        var controlRoot = new Grid { Margin = new Thickness(12) };
        controlRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controlRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controlRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controlRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(topCard, 0);
        controlRoot.Children.Add(topCard);
        var inputSection = CreateSection("Source device", inputContent);
        Grid.SetRow(inputSection, 1);
        controlRoot.Children.Add(inputSection);
        var profileSection = CreateSection("Target profile", profileContent);
        Grid.SetRow(profileSection, 2);
        controlRoot.Children.Add(profileSection);
        var logSection = CreateSection(logHeader, logContent, last: true);
        Grid.SetRow(logSection, 3);
        controlRoot.Children.Add(logSection);

        _controlTab.Content = controlRoot;
        _profileTab.Content = _profileScroll;
        _tabs.Items.Add(_controlTab);
        _tabs.Items.Add(_profileTab);
        Content = _tabs;
    }

    private void RebuildModuleTabs(ResolvedProfile? profile)
    {
        var selectedKey = (_tabs.SelectedItem as TabItem)?.Tag as string;
        _tabs.Items.Clear();
        _tabs.Items.Add(_controlTab);
        _tabs.Items.Add(_profileTab);
        foreach (var module in profile?.Modules ?? [])
        {
            if (module.Id == ModuleCatalog.Settings)
            {
                _tabs.Items.Add(new TabItem
                {
                    Header = module.Label,
                    Content = _settingsPanel,
                    Tag = ModuleCatalog.Settings,
                });
            }
            else if (_modules.TryGetValue(module.Id, out var appModule))
            {
                _tabs.Items.Add(new TabItem
                {
                    Header = module.Label,
                    Content = appModule.Content,
                    Tag = module.Id,
                });
            }
        }

        var target = _tabs.Items.OfType<TabItem>().FirstOrDefault(t => (t.Tag as string) == selectedKey)
                     ?? _controlTab;
        _tabs.SelectedItem = target;
        if ((target.Tag as string) is { } tag && _modules.TryGetValue(tag, out var activeModule))
            activeModule.Activate();
    }

    private static GroupBox CreateSection(object header, UIElement content, bool last = false) => new()
    {
        Header = header,
        Content = content,
        Margin = new Thickness(0, 0, 0, last ? 0 : 10),
    };

    private static DataTemplate BuildSourceTemplate()
    {
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        stack.SetValue(StackPanel.OrientationProperty, Orientation.Vertical);
        stack.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 3));
        stack.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(SourceItem.Tooltip)));

        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(SourceItem.Title)));
        title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);

        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(SourceItem.Detail)));
        detail.SetValue(TextBlock.ForegroundProperty, Brushes.DimGray);
        detail.SetValue(TextBlock.FontSizeProperty, 11.0);
        detail.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);

        stack.AppendChild(title);
        stack.AppendChild(detail);
        return new DataTemplate { VisualTree = stack };
    }

    private void OpenConfigsFolder()
    {
        try
        {
            var folder = AppPaths.Current.ProfilesRoot;
            Directory.CreateDirectory(folder);
            _configsButton.ToolTip = folder;
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log("error: cannot open configs folder: " + ex.Message);
        }
    }

    private void CopyLog()
    {
        var text = _logBox.Text;
        if (string.IsNullOrEmpty(text))
            return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            AppendLog("warning: cannot copy log to clipboard: " + ex.Message);
        }
    }

    private List<SourceItem> VisibleSourceItems() =>
        _onlyInputCheck.IsChecked == true
            ? _allSourceItems.Where(s => s.IsUsableInput).ToList()
            : _allSourceItems.ToList();

    private bool IsProfileCompatible(ResolvedProfile profile, HidDeviceInfo? device)
    {
        if (device is null)
            return false;
        var roles = profile.SourceRoles.Count > 0
            ? profile.SourceRoles
            : [new SourceRole("", profile.FromEntry, false)];
        var firstRead = roles[0].Document.Source;
        if (firstRead is null || !SourceFactory.Matches(firstRead, device))
            return false;
        if (roles.Count <= 1)
            return true;

        var available = VisibleSourceItems();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { device.DevicePath };
        for (var i = 1; i < roles.Count; i++)
        {
            var read = roles[i].Document.Source;
            if (read is null)
                return false;
            var match = available.FirstOrDefault(s =>
                SourceFactory.Matches(read, s.Info) && !used.Contains(s.Info.DevicePath));
            if (match is null)
                return false;
            used.Add(match.Info.DevicePath);
        }

        return true;
    }

    private void UpdateRoleSourceSelectors(ResolvedProfile? profile)
    {
        var previous = _roleSourceSelectors.ToDictionary(
            s => s.Role,
            s => (s.Box.SelectedItem as SourceItem)?.Info.DevicePath,
            StringComparer.Ordinal);
        _roleSourceSelectors.Clear();
        _roleSourcesPanel.Children.Clear();

        if (profile is null || profile.SourceRoles.Count <= 1)
            return;

        var available = VisibleSourceItems();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if ((_deviceBox.SelectedItem as SourceItem)?.Info.DevicePath is { } topPath)
            used.Add(topPath);

        for (var i = 1; i < profile.SourceRoles.Count; i++)
        {
            var role = profile.SourceRoles[i];
            var read = role.Document.Source;
            if (read is null)
                continue;

            var candidates = available.Where(s => SourceFactory.Matches(read!, s.Info)).ToList();
            SourceItem? selected = null;
            if (previous.TryGetValue(role.Role, out var previousPath) && previousPath is not null)
                selected = candidates.FirstOrDefault(s => s.Info.DevicePath == previousPath && !used.Contains(s.Info.DevicePath));
            selected ??= candidates.FirstOrDefault(s => !used.Contains(s.Info.DevicePath)) ?? candidates.FirstOrDefault();
            if (selected is not null)
                used.Add(selected.Info.DevicePath);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            row.Children.Add(new TextBlock
            {
                Text = $"Source ({role.Role}):",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            });
            var box = new ComboBox
            {
                Width = 390,
                MinHeight = 42,
                ItemTemplate = BuildSourceTemplate(),
                ItemsSource = candidates,
                SelectedItem = selected,
            };
            box.SelectionChanged += (_, _) =>
            {
                if (!_updatingSelectors)
                {
                    UpdateUi();
                    RefreshModuleSourceInfo();
                }
            };
            row.Children.Add(box);
            _roleSourcesPanel.Children.Add(row);
            _roleSourceSelectors.Add(new RoleSourceSelector(role.Role, box));
        }
    }

    private void UpdateMapping()
    {
        var profile = (_profileBox.SelectedItem as ProfileItem)?.Profile;
        ApplyProfileNetworkDefaults(profile);
        UpdateRoleSourceSelectors(profile);
        _profileScroll.Content = ProfileTable.Build(profile);
        _profileScroll.ScrollToTop();
        UpdateSettingsContext();
    }

    private void ApplyProfileNetworkDefaults(ResolvedProfile? profile)
    {
        if (profile is null || string.Equals(_networkDefaultsProfileId, profile.Id, StringComparison.Ordinal))
            return;
        _networkDefaultsProfileId = profile.Id;
        _bindBox.Text = profile.Bind;
        _portBox.Text = profile.Port.ToString(CultureInfo.InvariantCulture);
    }

    private void LogNetworkInfo(string bindText, int port, string busId, string attachHost)
    {
        if (UsbIpNetwork.IsLoopbackBind(bindText))
        {
            Log($"attach  {UsbIpNetwork.UsbIpWinAttachCommand(attachHost, port, busId)}");
            return;
        }

        var advertised = UsbIpNetwork.AdvertisedHost(bindText);
        Log($"warning: USB/IP server is bound to {bindText} without authentication or encryption; " +
            "anyone who can reach this port receives the input stream of the selected source device. " +
            "Use a trusted LAN/firewall rule for testing and switch back to 127.0.0.1 afterwards.");
        Log($"attach  {UsbIpNetwork.UsbIpWinAttachCommand(advertised, port, busId)}");
        Log($"linux   {UsbIpNetwork.LinuxAttachCommand(advertised, busId)} " +
            $"(Linux usbip uses TCP 3240; use port 3240 or forward 3240 -> {port})");
        Log($"firewall: allow inbound TCP {port} on this PC for the test client");
    }

    private void GeneratePassthroughProfile()
    {
        if (_busy || _session is not null)
            return;
        if (_deviceBox.SelectedItem is not SourceItem item)
        {
            Log("error: no source device selected");
            return;
        }

        try
        {
            _ignoreWatcherUntil = Environment.TickCount64 + 1500;
            var descriptor = HidReportDescriptorReader.Read(item.Info);
            var result = PassthroughProfileGenerator.Write(item.Info, descriptor, AppPaths.Current, _catalog);
            _lastError = null;
            Log($"generated profile {result.MappingId} ({result.DeviceId}), descriptor {descriptor.Length} bytes");
            Log($"device  {result.DevicePath}");
            Log($"mapping {result.MappingPath}");
            if (HidAccessDeniedException.IsSystemKeyboardOrMouse(item.Info))
            {
                Log("note: generated passthrough uses source.transport \"hid\"; Windows blocks raw reads of " +
                    "system keyboard/mouse collections. Use generic-keyboard/generic-mouse profiles (rawinput) instead.");
            }

            LoadProfiles(result.MappingId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ProfileException or ArgumentException or NotSupportedException)
        {
            _lastError = ex.Message;
            Log("error: cannot generate passthrough profile: " + ex.Message);
            UpdateUi();
        }
    }

    private void LoadProfiles(string? selectProfileId = null, bool reload = false)
    {
        var roots = ProfileLocator.FindRoots();
        if (roots.Count == 0)
        {
            _lastError = "profiles directory not found";
            AppendLog("error: profiles directory not found");
            return;
        }

        var catalog = ProfileLoader.LoadMany(roots);
        _catalog = catalog;
        foreach (var problem in catalog.Problems)
            AppendLog($"warning: {problem}");
        _knownDevices = KnownDeviceCatalog.Load(roots);
        foreach (var problem in _knownDevices.Problems)
            AppendLog($"warning: {problem}");

        if (!reload)
        {
            var paths = AppPaths.Current;
            AppendLog($"data: {paths.WriteRoot} ({(paths.IsPortable ? "portable" : "system fallback")}); " +
                      $"profiles: {string.Join(", ", roots)}");
        }

        _profiles.Clear();
        foreach (var id in catalog.Mappings.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                _profiles.Add(ResolveProfileWithSettings(id));
            }
            catch (ProfileException ex)
            {
                AppendLog($"profile {id}: {ex.Message}");
            }
        }

        if (_profiles.Count == 0)
            _lastError = "no valid profiles found";
        else if (reload)
            _lastError = null;

        if (reload)
            AppendLog($"profiles reloaded: {catalog.Devices.Count} devices, {_profiles.Count} profiles");

        if (_session is not null)
        {
            RefreshProfilesWhileRunning(selectProfileId);
            return;
        }

        LoadDevices();
        if (selectProfileId is not null)
            SelectProfileById(selectProfileId);
    }

    private void ReloadProfilesManually()
    {
        if (_busy)
            return;
        _ignoreWatcherUntil = 0;
        LoadProfiles(null, reload: true);
    }

    private void OnProfileFilesChanged()
    {
        if (_busy || _exiting || Environment.TickCount64 < _ignoreWatcherUntil)
            return;
        LoadProfiles(null, reload: true);
    }

    private void RefreshProfilesWhileRunning(string? selectProfileId)
    {
        var running = _currentProfile;
        if (running is not null)
        {
            var index = _profiles.FindIndex(p => p.Id == running.Id);
            var updated = index >= 0 ? _profiles[index] : null;
            if (updated is null)
            {
                _pendingProfileReload = true;
                _profiles.Insert(0, running);
                AppendLog($"warning: running profile {running.Id} is no longer valid; keeping the active copy");
            }
            else if (!CanHotSwap(running, updated))
            {
                _pendingProfileReload = true;
                _profiles[index] = running;
                AppendLog($"warning: profile {running.Id} changes require a restart " +
                          "(source roles or target device changed); keeping the active copy");
            }
            else
            {
                try
                {
                    if (_session is BridgeSession bridge)
                        bridge.UpdateProfile(updated);
                    _currentProfile = updated;
                    AppendLog($"profile {running.Id} hot-swapped");
                }
                catch (Exception ex)
                {
                    _pendingProfileReload = true;
                    _profiles[index] = running;
                    _lastError = ex.Message;
                    AppendLog("error: cannot hot-swap profile: " + ex.Message);
                }
            }
        }

        var device = (_deviceBox.SelectedItem as SourceItem)?.Info;
        var selectedId = selectProfileId
                         ?? (_profileBox.SelectedItem as ProfileItem)?.Profile.Id
                         ?? _currentProfile?.Id;
        var items = _profiles
            .Select(p => new ProfileItem(p, IsProfileCompatible(p, device)))
            .ToList();
        _updatingSelectors = true;
        try
        {
            _profileBox.ItemsSource = items;
            _profileBox.SelectedItem =
                items.FirstOrDefault(i => i.Profile.Id == selectedId)
                ?? items.FirstOrDefault(i => i.IsCompatible)
                ?? items.FirstOrDefault();
        }
        finally
        {
            _updatingSelectors = false;
        }

        UpdateMapping();
        if (_session is BridgeSession active)
            _settingsController.ApplyToSession(active);
        UpdateUi();
    }

    private static bool CanHotSwap(ResolvedProfile oldProfile, ResolvedProfile newProfile)
    {
        if (!string.Equals(oldProfile.Id, newProfile.Id, StringComparison.Ordinal))
            return false;
        if (oldProfile.SourceRoles.Count != newProfile.SourceRoles.Count)
            return false;
        for (var i = 0; i < oldProfile.SourceRoles.Count; i++)
        {
            var oldRole = oldProfile.SourceRoles[i];
            var newRole = newProfile.SourceRoles[i];
            if (!string.Equals(oldRole.Role, newRole.Role, StringComparison.Ordinal) ||
                !string.Equals(oldRole.Entry.Id, newRole.Entry.Id, StringComparison.Ordinal))
                return false;
        }

        var oldTarget = oldProfile.ToEntry;
        var newTarget = newProfile.ToEntry;
        if (oldTarget is null || newTarget is null)
            return oldTarget is null && newTarget is null;
        if (!string.Equals(oldTarget.Id, newTarget.Id, StringComparison.Ordinal))
            return false;
        return string.Equals(PresentText(oldTarget), PresentText(newTarget), StringComparison.Ordinal);
    }

    private static string PresentText(DeviceEntry entry) =>
        entry.Raw?["target"]?.ToJsonString()
        ?? JsonSerializer.Serialize(entry.Document.Target);

    private void SelectProfileById(string id)
    {
        var match = _profileBox.Items.OfType<ProfileItem>().FirstOrDefault(i => i.Profile.Id == id);
        if (match is null)
            return;
        _updatingSelectors = true;
        try
        {
            _profileBox.SelectedItem = match;
        }
        finally
        {
            _updatingSelectors = false;
        }

        UpdateMapping();
        UpdateUi();
        SaveSelectedProfile(id);
    }

    private void SetStartWithWindows(bool enabled)
    {
        if (_suppressStartupCheck)
            return;
        try
        {
            if (enabled)
                StartupRegistration.Enable();
            else
                StartupRegistration.Disable();
            Log(enabled
                ? $"startup: enabled task {StartupRegistration.TaskName} ({StartupRegistration.Command}, ONLOGON, highest privileges)"
                : "startup: disabled");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException or TimeoutException)
        {
            _suppressStartupCheck = true;
            try
            {
                _startWithWindowsCheck.IsChecked = !enabled;
            }
            finally
            {
                _suppressStartupCheck = false;
            }

            _lastError = ex.Message;
            Log("error: cannot update Windows startup: " + ex.Message);
            UpdateUi();
        }
    }

    private void SaveSelectedProfile(string? profileId = null)
    {
        var id = profileId ?? (_profileBox.SelectedItem as ProfileItem)?.Profile.Id;
        if (id is null || string.Equals(_settingsStore.SelectedProfile, id, StringComparison.Ordinal))
            return;
        _settingsStore.SelectedProfile = id;
        _settingsStore.Save();
    }

    private void SaveSelectedSource()
    {
        var path = (_deviceBox.SelectedItem as SourceItem)?.Info.DevicePath;
        if (string.IsNullOrWhiteSpace(path) ||
            string.Equals(_settingsStore.SelectedSource, path, StringComparison.OrdinalIgnoreCase))
            return;
        _settingsStore.SelectedSource = path;
        _settingsStore.Save();
    }

    private void LoadDevices()
    {
        if (_catalog is null)
        {
            UpdateProfilesForDevice();
            return;
        }

        var readerDevices = _catalog.Devices.Values
            .Where(e => e.Document.Source is not null)
            .ToList();
        var previousPath = (_deviceBox.SelectedItem as SourceItem)?.Info.DevicePath;

        List<HidDeviceInfo> found;
        try
        {
            found = HidEnumerator.Enumerate()
                .Where(info => readerDevices.Any(e => SourceFactory.Matches(e.Document.Source!, info)))
                .ToList();
        }
        catch (IOException ex)
        {
            _allSourceItems = [];
            _updatingSelectors = true;
            try
            {
                _deviceBox.ItemsSource = null;
            }
            finally
            {
                _updatingSelectors = false;
            }

            AppendLog("error: cannot enumerate HID devices: " + ex.Message);
            UpdateProfilesForDevice();
            return;
        }

        _allSourceItems = found
            .Select(info =>
            {
                var matches = readerDevices
                    .Where(e => SourceFactory.Matches(e.Document.Source!, info))
                    .ToList();
                var specific = matches
                    .Where(e => SourceFactory.Specificity(e.Document.Source!) > 0)
                    .OrderByDescending(e => SourceFactory.Specificity(e.Document.Source!))
                    .ThenBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(e => e.Id)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var hasAny = matches.Any(e => SourceFactory.Specificity(e.Document.Source!) == 0);
                var badges = matches
                    .Select(e => (e.Document.Source!.Transport ?? "").ToLowerInvariant())
                    .Where(t => t.Length > 0 && t != "hid")
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(t => t, StringComparer.Ordinal)
                    .ToList();
                var known = _knownDevices.Find(info.VendorId, info.ProductId);
                return new SourceItem(info, HidUsageNames.Explain(info, known), specific, hasAny, badges);
            })
            .OrderBy(s => s.SortRank)
            .ThenBy(s => s.Explanation.Vendor, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Explanation.Product, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Info.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ApplySourceFilter(previousPath);

        if (_allSourceItems.Count == 0)
            AppendLog("warning: no matching source devices found; connect a device and press Refresh");
        else
            AppendLog($"found {_allSourceItems.Count} HID collections " +
                      $"({_allSourceItems.Count(s => s.MatchedDevices.Count > 0)} matched by profiles)");
    }

    private void ApplySourceFilter(string? preferredPath = null)
    {
        var previousPath = preferredPath ?? (_deviceBox.SelectedItem as SourceItem)?.Info.DevicePath;
        if (previousPath is null && !string.IsNullOrWhiteSpace(_settingsStore.SelectedSource))
            previousPath = _settingsStore.SelectedSource;
        var sources = _onlyInputCheck.IsChecked == true
            ? _allSourceItems.Where(s => s.IsUsableInput).ToList()
            : _allSourceItems.ToList();

        _updatingSelectors = true;
        try
        {
            _deviceBox.ItemsSource = sources;
            _deviceBox.SelectedItem = sources.FirstOrDefault(s => s.Info.DevicePath == previousPath) ?? sources.FirstOrDefault();
        }
        finally
        {
            _updatingSelectors = false;
        }

        SaveSelectedSource();
        UpdateProfilesForDevice();
    }

    private ResolvedProfile? ResolveWithOverrides(string id, IReadOnlyDictionary<string, JsonElement> overrides)
    {
        if (_catalog is null)
            return null;
        try
        {
            return ModuleCatalog.Resolve(_catalog, id, overrides);
        }
        catch (ProfileException ex)
        {
            _lastError = ex.Message;
            Log("error: " + ex.Message);
            return null;
        }
    }

    private ResolvedProfile ResolveProfileWithSettings(string id)
    {
        var catalog = _catalog ?? throw new InvalidOperationException("profile catalog is not loaded");
        var baseline = ModuleCatalog.Resolve(catalog, id);
        var overrides = _settingsStore.EffectiveValues(baseline);
        return overrides.Count > 0 ? ModuleCatalog.Resolve(catalog, id, overrides) : baseline;
    }

    private void OnProfileResolved(ResolvedProfile resolved)
    {
        var index = _profiles.FindIndex(p => p.Id == resolved.Id);
        if (index >= 0)
            _profiles[index] = resolved;

        var selectedId = (_profileBox.SelectedItem as ProfileItem)?.Profile.Id;
        var device = (_deviceBox.SelectedItem as SourceItem)?.Info;
        var items = _profiles.Select(p => new ProfileItem(p, IsProfileCompatible(p, device))).ToList();
        _updatingSelectors = true;
        try
        {
            _profileBox.ItemsSource = items;
            _profileBox.SelectedItem =
                items.FirstOrDefault(i => i.Profile.Id == selectedId)
                ?? items.FirstOrDefault(i => i.IsCompatible);
        }
        finally
        {
            _updatingSelectors = false;
        }

        _profileScroll.Content = ProfileTable.Build(resolved);
        if (_session is BridgeSession session)
        {
            try
            {
                session.UpdateProfile(resolved);
                _settingsController.ApplyToSession(session);
                _currentProfile = resolved;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                Log("error: cannot apply settings: " + ex.Message);
            }
        }

        UpdateUi();
    }

    private void UpdateSettingsContext()
    {
        var profile = (_profileBox.SelectedItem as ProfileItem)?.Profile;
        _settingsController.Load(profile);
        _settingsPanel.Load(
            profile,
            _settingsController.IsOverrideOn,
            _settingsController.GetValue,
            _settingsController.SetOverride,
            _settingsController.SetValue,
            _settingsController.ResetProfile);

        foreach (var module in _modules.Values)
        {
            var resolved = profile?.Modules.FirstOrDefault(m => m.Id == module.Id);
            module.Configure(resolved, _moduleContext);
        }

        RebuildModuleTabs(profile);
    }

    private HidDeviceInfo? SelectedSourceInfoForRole(string role)
    {
        var profile = (_profileBox.SelectedItem as ProfileItem)?.Profile;
        var primaryRole = profile?.SourceRoles.Count > 0 ? profile.SourceRoles[0].Role : "";
        if (string.IsNullOrEmpty(role) || role == primaryRole)
            return (_deviceBox.SelectedItem as SourceItem)?.Info;
        var selector = _roleSourceSelectors.FirstOrDefault(s => s.Role == role);
        return (selector?.Box.SelectedItem as SourceItem)?.Info;
    }

    private void RefreshModuleSourceInfo()
    {
        foreach (var module in _modules.Values)
            module.RefreshSourceInfo();
    }

    private void CloseModuleDirectWriters()
    {
        foreach (var module in _modules.Values)
            module.CloseDirectWriters();
    }

    private void UpdateProfilesForDevice()
    {
        var device = (_deviceBox.SelectedItem as SourceItem)?.Info;
        var previousId = (_profileBox.SelectedItem as ProfileItem)?.Profile.Id ?? _settingsStore.SelectedProfile;

        var items = _profiles
            .Select(p => new ProfileItem(p, IsProfileCompatible(p, device)))
            .ToList();

        _updatingSelectors = true;
        try
        {
            _profileBox.ItemsSource = items;
            _profileBox.SelectedItem =
                items.FirstOrDefault(i => i.IsCompatible && i.Profile.Id == previousId)
                ?? items.FirstOrDefault(i => i.IsCompatible);
        }
        finally
        {
            _updatingSelectors = false;
        }

        SaveSelectedProfile();
        UpdateMapping();
        UpdateUi();
    }

    private async Task StartAsync()
    {
        if (_busy || _session is not null)
            return;
        if (_profileBox.SelectedItem is not ProfileItem item)
        {
            Log("error: no profile selected");
            return;
        }

        if (!item.IsCompatible)
        {
            Log("error: profile is not compatible with the selected source device");
            return;
        }

        if (_deviceBox.SelectedItem is not SourceItem deviceItem)
        {
            Log("error: no source device selected");
            return;
        }

        if (!int.TryParse(_portBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 0 or > 65535)
        {
            _lastError = "invalid port";
            Log("error: invalid port");
            UpdateUi();
            return;
        }

        var dependencyStatuses = DependencyChecker.CheckRuntimeDependencies();
        foreach (var status in dependencyStatuses.Where(s => s.NeedsAttention))
            Log("warning: " + DependencyStatusText(status));
        if (dependencyStatuses.Any(s => s.NeedsAttention) && !_dependenciesPrompted)
        {
            _dependenciesPrompted = true;
            ShowDependencies();
        }

        var bindText = _bindBox.Text.Trim();
        if (!UsbIpNetwork.TryValidateBind(bindText, out _, out var bindError))
        {
            _lastError = "invalid bind address: " + bindError;
            Log("error: " + _lastError);
            UpdateUi();
            return;
        }

        _busy = true;
        _lastError = null;
        _statusText.Text = "Starting…";
        _statusText.Foreground = Brushes.DarkOrange;
        UpdateUi();

        IRunSession? session = null;
        try
        {
            var profile = item.Profile;
            CloseModuleDirectWriters();
            if (SourceFactory.UsesTransport(profile, "hidhide") && !HidHideEnvironment.IsInstalled())
                Log("warning: " + HidHideEnvironment.NotInstalledHint);
            if (SourceFactory.UsesTransport(profile, "interception"))
            {
                if (!InterceptionEnvironment.IsAvailable())
                    Log("warning: " + InterceptionEnvironment.NotInstalledHint);
                if (profile.SourceRoles.Any(r =>
                        r.Document.Source is { } read &&
                        string.Equals(read.Transport, "interception", StringComparison.OrdinalIgnoreCase) &&
                        read.SuppressOriginal == true))
                {
                    Log("warning: intercept: suppressOriginal is enabled - the physical keyboard/mouse " +
                        "will not work in Windows until Stop.");
                }
            }

            if (profile.Mode == BridgeMode.Monitor)
            {
                var monitorSource = SourceFactory.Create(profile.From, deviceItem.Info);
                if (_writeTraceCheck.IsChecked != true)
                    _writeTraceCheck.IsChecked = true;
                var monitor = new MonitorSession(
                    monitorSource,
                    AppPaths.Current.DumpPath,
                    TraceLog.WriteSource,
                    profile.From.Id);
                session = monitor;
                monitor.Log += Log;
                TraceLog.BeginSession(profile.Id, monitorSource.Description);
                monitor.Start();
                _session = monitor;
                _currentProfile = profile;
                _attachRequested = false;

                Log($"monitor {monitorSource.Description}");
                Log($"profile {profile.Id} (monitor), no USB/IP device");
                Log($"dump    {monitor.DumpPath}");
                Log($"trace   {TraceLog.FilePath}");
                return;
            }

            BridgeSession bridge;
            var sourceDescriptions = new List<string>();
            if (profile.UsesRolePrefixes)
            {
                var bindings = new List<(string Role, ISourceDevice Device)>();
                for (var i = 0; i < profile.SourceRoles.Count; i++)
                {
                    var role = profile.SourceRoles[i];
                    HidDeviceInfo roleInfo;
                    if (i == 0)
                    {
                        roleInfo = deviceItem.Info;
                    }
                    else
                    {
                        var selector = _roleSourceSelectors.FirstOrDefault(s => s.Role == role.Role);
                        if (selector?.Box.SelectedItem is not SourceItem roleItem)
                            throw new ProfileException($"no source device selected for role '{role.Role}'");
                        roleInfo = roleItem.Info;
                    }

                    var roleSource = SourceFactory.Create(role.Document, roleInfo);
                    bindings.Add((role.Role, roleSource));
                    sourceDescriptions.Add(profile.SourceRoles.Count > 1
                        ? $"{role.Role}: {roleSource.Description}"
                        : roleSource.Description);
                }

                bridge = new BridgeSession(
                    profile,
                    bindings,
                    bindText,
                    port,
                    busId: BusId,
                    intervalMs: 0,
                    trace: _traceWriter,
                    sourceTrace: TraceLog.WriteSource);
            }
            else
            {
                var source = SourceFactory.Create(profile.From, deviceItem.Info);
                sourceDescriptions.Add(source.Description);
                bridge = new BridgeSession(
                    profile,
                    source,
                    bindText,
                    port,
                    busId: BusId,
                    intervalMs: 0,
                    trace: _traceWriter,
                    sourceTrace: TraceLog.WriteSource);
            }

            bridge.StatsWindow += OnStatsWindow;
            bridge.Log += Log;
            session = bridge;
            TraceLog.BeginSession(profile.Id, string.Join("; ", sourceDescriptions));
            bridge.Start();
            _session = bridge;
            _currentProfile = profile;
            _sessionAttachHost = UsbIpNetwork.AttachHost(bindText);
            _attachRequested = _attachCheck.IsChecked == true;
            _settingsController.ApplyToSession(bridge);

            var descriptors = bridge.Descriptors;
            Log($"usb/ip  {bindText}:{bridge.Port} busid {bridge.BusId}, presenting {profile.To!.Id} " +
                $"{HexUtil.FormatUInt16(descriptors.VendorId)}:{HexUtil.FormatUInt16(descriptors.ProductId)} " +
                $"\"{descriptors.Product}\"");
            Log($"profile {profile.Id} ({profile.Mode.ToString().ToLowerInvariant()}), " +
                $"timer 1 ms: {(bridge.TimerActive ? "yes" : "no")}");
            foreach (var description in sourceDescriptions)
                Log($"source  {description}");

            if (!_attachRequested || !UsbIpNetwork.IsLoopbackBind(bindText))
                LogNetworkInfo(bindText, bridge.Port, bridge.BusId, _sessionAttachHost);

            if (_attachRequested)
            {
                _statusText.Text = "Connecting (usbip attach)…";
                var attached = await Task.Run(() =>
                    UsbIpAttach.TryAttach(_sessionAttachHost, bridge.Port, bridge.BusId, Log));
                if (ReferenceEquals(_session, session))
                {
                    Log(attached
                        ? "usbip attach: device attached"
                        : "usbip attach: failed (you can attach manually)");
                }
            }
        }
        catch (Exception ex)
        {
            TraceLog.EndSession();
            _lastError = ex.Message;
            Log("error: " + ex.Message);
            if (session is not null)
            {
                if (session is BridgeSession failedBridge)
                    failedBridge.StatsWindow -= OnStatsWindow;
                session.Log -= Log;
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                    _currentProfile = null;
                    _attachRequested = false;
                }

                session.Dispose();
            }
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    private async Task StopAsync()
    {
        if (_busy || _session is not { } session)
            return;

        var attach = _attachRequested;
        _busy = true;
        _statusText.Text = "Stopping…";
        _statusText.Foreground = Brushes.DarkOrange;
        UpdateUi();
        if (session is BridgeSession bridgeSession)
            bridgeSession.StatsWindow -= OnStatsWindow;
        session.Log -= Log;

        try
        {
            if (session is BridgeSession bridge)
            {
                var port = bridge.Port;
                var busId = bridge.BusId;
                await Task.Run(() =>
                {
                    bridge.Stop();
                    if (attach)
                    {
                        UsbIpAttach.DetachAttached(_sessionAttachHost, port, busId, Log);
                        if (UsbIpAttach.FindExecutable() is { } executable)
                            UsbIpAttach.StopAttachAttempts(executable, Log);
                    }
                });

                var device = bridge.Device;
                Log($"reports: {device.ReportsSent}, unlinks: {device.UnlinkCount}, " +
                    $"duration: {bridge.DurationSeconds.ToString("0.000", CultureInfo.InvariantCulture)}s");
            }
            else
            {
                await Task.Run(() => session.Stop());
                if (session is MonitorSession monitor)
                {
                    Log($"reports: {monitor.Reports}, " +
                        $"duration: {monitor.DurationSeconds.ToString("0.000", CultureInfo.InvariantCulture)}s, " +
                        $"dump: {monitor.DumpPath}");
                }
            }
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            Log("error: " + ex.Message);
        }
        finally
        {
            session.Dispose();
                _settingsController.Load((_profileBox.SelectedItem as ProfileItem)?.Profile);
            TraceLog.EndSession();
            if (ReferenceEquals(_session, session))
            {
                _session = null;
                _currentProfile = null;
                _attachRequested = false;
            }

            _busy = false;
            if (_pendingProfileReload && !_exiting)
            {
                _pendingProfileReload = false;
                LoadProfiles(null, reload: true);
            }

            UpdateUi();
        }
    }

    private async Task ToggleFromTray()
    {
        if (_session is null)
            await StartAsync();
        else
            await StopAsync();
    }

    private async Task ExitAsync()
    {
        if (_exiting)
            return;
        _exiting = true;
        try
        {
            while (_busy)
                await Task.Delay(50);
            if (_session is not null)
                await StopAsync();
        }
        finally
        {
            Application.Current.Shutdown();
        }
    }

    private void ShowFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void UpdateUi()
    {
        var running = _session is not null;
        var hasDevice = _deviceBox.SelectedItem is SourceItem;
        var hasCompatibleProfile = _profileBox.SelectedItem is ProfileItem { IsCompatible: true };
        _startButton.IsEnabled = !_busy && !running && hasDevice && hasCompatibleProfile;
        _stopButton.IsEnabled = !_busy && running;
        _deviceBox.IsEnabled = !_busy && !running;
        _refreshButton.IsEnabled = !_busy && !running;
        _reloadProfilesButton.IsEnabled = !_busy;
        _generateButton.IsEnabled = !_busy && !running && hasDevice;
        _dependenciesButton.IsEnabled = !_busy;
        _onlyInputCheck.IsEnabled = !_busy && !running;
        foreach (var selector in _roleSourceSelectors)
            selector.Box.IsEnabled = !_busy && !running;
        _profileBox.IsEnabled = !_busy && !running;
        _bindBox.IsEnabled = !_busy && !running;
        _portBox.IsEnabled = !_busy && !running;
        _attachCheck.IsEnabled = !_busy && !running;

        if (_busy)
        {
            _statusText.Foreground = Brushes.DarkOrange;
        }
        else if (running)
        {
            _statusText.Text = _session is BridgeSession bridge
                ? $"Running: {_currentProfile?.Id} (port {bridge.Port})"
                : $"Monitoring: {_currentProfile?.Id}";
            _statusText.Foreground = Brushes.ForestGreen;
        }
        else if (_lastError is not null)
        {
            _statusText.Text = "Error: " + _lastError;
            _statusText.Foreground = Brushes.Firebrick;
        }
        else
        {
            _statusText.Text = "Stopped";
            _statusText.Foreground = Brushes.DimGray;
        }

        var trayText = _busy
            ? "HidShaper - connecting…"
            : running && _currentProfile is not null
                ? $"HidShaper - {_currentProfile.Id}"
                : "HidShaper - stopped";
        if (trayText.Length > 63)
            trayText = trayText[..63];
        _tray.Text = trayText;

        _toggleItem.Enabled = !_busy && (running || (hasDevice && hasCompatibleProfile));
        _toggleItem.Text = running ? "Stop" : "Start";
    }

    private static string DependencyStatusText(DependencyStatus status) =>
        $"{status.Name}: {status.Summary}; minimum {DependencyChecker.Format(status.MinimumVersion)}; " +
        $"install with: {status.InstallCommand} (or {status.ReleaseUrl})";

    private async Task OnLoadedAsync()
    {
        PromptDependenciesAtStartup(showDialog: !_autoStart);
        if (!_autoStart)
            return;

        Hide();
        AppendLog("autostart: starting server and attach");
        await StartAsync();
    }

    private void PromptDependenciesAtStartup(bool showDialog = true)
    {
        if (_dependenciesPrompted)
            return;
        _dependenciesPrompted = true;
        var statuses = DependencyChecker.CheckRuntimeDependencies();
        foreach (var status in statuses)
        {
            if (status.NeedsAttention)
                Log("warning: " + DependencyStatusText(status));
        }

        if (showDialog && statuses.Any(s => s.NeedsAttention))
            ShowDependencies();
    }

    private void ShowDependencies()
    {
        try
        {
            DependencyDialog.Show(this);
        }
        catch (Exception ex)
        {
            Log("error: cannot open dependencies dialog: " + ex.Message);
        }

        foreach (var status in DependencyChecker.CheckRuntimeDependencies())
            Log($"{status.Name}: {status.Summary}");
    }

    private void OnStatsWindow(string line)
    {
        if (!_showStats || Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_showStats)
                AppendLog(line);
        }));
    }

    private void Log(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
            return;
        }

        AppendLog(message);
    }

    private void AppendLog(string message)
    {
        var line = $"{DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {message}{Environment.NewLine}";
        _logBox.AppendText(line);
        if (_logBox.Text.Length > 200_000)
            _logBox.Text = _logBox.Text[^100_000..];
        _logBox.ScrollToEnd();

        var important = message.StartsWith("error", StringComparison.OrdinalIgnoreCase)
                        || message.StartsWith("warning", StringComparison.OrdinalIgnoreCase);
        AppLog.Add(line.TrimEnd('\r', '\n'), important);
    }
}
