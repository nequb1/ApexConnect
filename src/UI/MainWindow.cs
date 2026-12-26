using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using ApexConnect.Models;
using ApexConnect.Services;

namespace ApexConnect.UI
{
    public class MainWindow : Window
    {
        private readonly TlsFragmentProxy _proxy = new TlsFragmentProxy();
        private readonly TelegramWsProxy _tgWs = new TelegramWsProxy();
        private AppConfig _config;
        private SteamApexInfo _steamInfo;
        private readonly ObservableCollection<EndpointCheckResult> _endpoints = new ObservableCollection<EndpointCheckResult>();
        private readonly DispatcherTimer _statusTimer;
        private readonly object _dpiStateLock = new object();
        private bool _dpiPausedByApex;
        private DateTime _apexLaunchGraceUntilUtc = DateTime.MinValue;
        private volatile bool _isShuttingDown;
        private CancellationTokenSource _autoSearchCts;
        private int _proxyPoolProbeBusy;
        private int _discordRestartBusy;
        private string _tgSecretBacking = "";
        private bool _tgSecretRevealed;
        private Button _btnToggleTgSecret;

        private int ActiveProxyPort
        {
            get { return _proxy.IsRunning ? _proxy.ListenPort : (_config != null && _config.ProxyPort > 0 ? _config.ProxyPort : 18080); }
        }

        private bool IsDpiPausedByApex
        {
            get { lock (_dpiStateLock) { return _dpiPausedByApex; } }
            set { lock (_dpiStateLock) { _dpiPausedByApex = value; } }
        }

        private DateTime ApexLaunchGraceUntilUtc
        {
            get { lock (_dpiStateLock) { return _apexLaunchGraceUntilUtc; } }
            set { lock (_dpiStateLock) { _apexLaunchGraceUntilUtc = value; } }
        }

        private void CancelActiveAutoSearch()
        {
            var cts = Interlocked.Exchange(ref _autoSearchCts, null);
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
        }

        private bool CanStartDpiNow(bool isResume, out string blockReason)
        {
            blockReason = null;
            if (_isShuttingDown || _shutdownCts.IsCancellationRequested || EmbeddedZapretEngine.IsShuttingDown)
            {
                blockReason = "Приложение завершает работу.";
                return false;
            }
            if (_config != null && _config.AutoPauseZapretForApex)
            {
                if (EmbeddedZapretEngine.IsApexRunning())
                {
                    blockReason = "Apex Legends запущен — встроенный WinDivert на паузе ради EA Javelin.";
                    return false;
                }
                if (DateTime.UtcNow < ApexLaunchGraceUntilUtc)
                {
                    blockReason = "Идёт запуск Apex Legends — защитный интервал паузы WinDivert ещё активен.";
                    return false;
                }
                if (!isResume && IsDpiPausedByApex)
                {
                    blockReason = "Встроенный DPI-движок на паузе из-за Apex Legends.";
                    return false;
                }
            }
            return true;
        }

        private Grid _rootTransitionHost;
        private Border _outerShell;
        private Button _btnMaximize;
        private Border _contentHost;
        private readonly Dictionary<string, UIElement> _pages = new Dictionary<string, UIElement>();
        private readonly Dictionary<string, Button> _navButtons = new Dictionary<string, Button>();

        // KoalaClash Hero & Sidebar Live Indicators
        private TextBlock _topPillText;
        private Button _topPillActionBtn;
        private TextBlock _steamSummaryText;
        private TextBlock _javelinSummaryText;
        private TextBlock _dpiCardValueText;
        private TextBlock _tgCardValueText;
        private TextBlock _proxyCardValueText;
        private TextBlock _heroStateText;
        private Border _powerCircleBorder;
        private DropShadowEffect _powerGlow;
        private Button _quickDpiPillBtn;
        private Button _quickPacPillBtn;

        // Legacy/Compat Status Texts (on dedicated subpages)
        private TextBlock _dpiEngineStatusText;
        private TextBlock _tgWsStatusText;
        private TextBlock _proxyRouteText;
        private TextBlock _alternativesInfoText;
        private TextBlock _processStatusText;

        // Apex / Proxy / PAC Controls
        private CheckBox _chkDpiProxy;
        private CheckBox _chkPac;
        private CheckBox _chkDoh;
        private CheckBox _chkAutoFailover;
        private CheckBox _chkAutoRefreshHourly;
        private Button _btnRefreshAlternatives;
        private CheckBox _chkSvcApex;
        private CheckBox _chkSvcYouTube;
        private CheckBox _chkSvcDiscord;
        private CheckBox _chkSvcTelegram;
        private CheckBox _chkSvcPopular;
        private CheckBox _chkNovid;
        private CheckBox _chkDx12;
        private ComboBox _cmbFragSize;
        private TextBox _txtExtraArgs;

        // TG WS Proxy Controls
        private CheckBox _chkTgWs;
        private TextBox _txtTgPort;
        private TextBox _txtTgSecret;
        private TextBox _txtTgDcMap;
        private TextBlock _tgPingInfoText;
        private Button _btnTgPingProbe;

        // Built-in DPI Engine Controls
        private CheckBox _chkBuiltInDpi;
        private ComboBox _cmbDpiPreset;
        private RadioButton _rbDpiAutoMode;
        private RadioButton _rbDpiManualHybridMode;
        private StackPanel _manualHybridPanel;
        private ComboBox _cmbHybridDiscord;
        private ComboBox _cmbHybridYoutube;
        private ComboBox _cmbYoutubeWsMode;
        private Button _btnAutoFindWs;
        private bool _isUpdatingWsCombo;
        private CheckBox _chkAutoSwitchDpi;
        private CheckBox _chkAutoPauseDpi;
        private CheckBox _chkAutoResumeDpi;
        private CheckBox _chkDisableQuic;
        private CheckBox _chkGameFilterUdp;
        private Button _btnAutoFindDpi;
        private volatile bool _isSearchingPreset;
        private readonly SemaphoreSlim _autoSearchLock = new SemaphoreSlim(1, 1);
        private int _watchdogTickCounter;
        private int _watchdogBusy;
        private int _dpiToggleBusy;
        private int _consecutiveDpiFails;
        private int _consecutiveYtVideoFails;
        private int _ytVideoCheckCycle;
        private DateTime _lastAutoWsSwitchUtc = DateTime.MinValue;
        private bool _isRunningDiagnostics;
        private bool? _lastQuickDpiActive;
        private bool? _lastQuickPacActive;
        private int _procPollBusy;
        private volatile bool _cachedSteamUp;
        private volatile bool _cachedApexUp;
        private volatile bool _cachedDpiUp;
        private DateTime _lastProcPollUtc = DateTime.MinValue;
        private int _liveProbeBusy;
        private DateTime _lastLiveProbeUtc = DateTime.MinValue;

        // Sites Catalog & User Lists Controls
        private TextBox _txtSiteSearch;
        private TextBox _txtCustomDomain;
        private TextBlock _sitesSummaryText;
        private StackPanel _sitesCatalogPanel;
        private StackPanel _userIncludePanel;
        private StackPanel _userExcludePanel;
        private SiteBypassMode? _siteModeFilter;

        // Failover Pool Controls
        private CheckBox _chkUpstream;
        private ComboBox _cmbUpstreamType;
        private TextBox _txtUpstreamHost;
        private TextBox _txtUpstreamPort;
        private TextBox _txtUpstreamUser;
        private TextBox _txtUpstreamPass;
        private TextBox _txtFailoverPool;

        private StackPanel _conflictsListPanel;
        private ComboBox _cmbAdapters;
        private TextBlock _txtCurrentDns;
        private TextBox _txtLogConsole;

        // Typography & Tray / Autostart customization
        private readonly Dictionary<DependencyObject, double> _baseFontSizes = new Dictionary<DependencyObject, double>();
        private Slider _fontSizeSlider;
        private TextBlock _fontSizeValueText;
        private ComboBox _cmbUiFontFamily;
        private CheckBox _chkAutoStart;
        private CheckBox _chkMinimizeToTray;
        private CheckBox _chkStartMinimized;
        private bool _isUpdatingFontControls;

        private readonly bool _startMinimizedArg;
        private bool _forceRealExit;
        private bool _cleanedUp;
        private readonly CancellationTokenSource _shutdownCts = new CancellationTokenSource();
        private Action<string> _logHandler;
        private System.Windows.Forms.NotifyIcon _trayIcon;
        private EventWaitHandle _showWindowEvent;
        private RegisteredWaitHandle _showWindowWaitHandle;

        private static readonly LinearGradientBrush PowerOnGradient = CreateCircleGrad(Color.FromRgb(0x9E, 0xF0, 0xC8), Color.FromRgb(0x4E, 0xD6, 0x9A));
        private static readonly LinearGradientBrush PowerOffGradient = CreateCircleGrad(Color.FromRgb(0xFB, 0xD2, 0xD4), Color.FromRgb(0xEF, 0x9C, 0xA0));
        private static readonly LinearGradientBrush PowerPartialGradient = CreateCircleGrad(Color.FromRgb(0xFD, 0xE6, 0x9E), Color.FromRgb(0xF5, 0xB8, 0x4E));

        private static LinearGradientBrush CreateCircleGrad(Color c1, Color c2)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0.2, 0), EndPoint = new Point(0.8, 1) };
            g.GradientStops.Add(new GradientStop(c1, 0));
            g.GradientStops.Add(new GradientStop(c2, 1));
            g.Freeze();
            return g;
        }

        private static readonly string[] SupportedUiFonts =
        {
            "Segoe UI Variable Text",
            "Segoe UI Variable Display",
            "Segoe UI",
            "Bahnschrift",
            "Verdana"
        };

        private static string NormalizeUiFontFamily(string family)
        {
            if (!string.IsNullOrWhiteSpace(family))
            {
                foreach (string supported in SupportedUiFonts)
                {
                    if (supported.Equals(family.Trim(), StringComparison.OrdinalIgnoreCase))
                        return supported;
                }
            }
            return SupportedUiFonts[0];
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public MainWindow() : this(false) { }

        public MainWindow(bool startMinimized)
        {
            _startMinimizedArg = startMinimized;
            _config = LauncherService.LoadConfig();
            _config.UiFontFamily = NormalizeUiFontFamily(_config.UiFontFamily);

            Title = "ApexConnect";
            double maxWorkW = Math.Max(780, SystemParameters.WorkArea.Width - 24);
            double maxWorkH = Math.Max(560, SystemParameters.WorkArea.Height - 24);
            Width = (_config.WindowWidth >= 740 && _config.WindowWidth <= maxWorkW) ? _config.WindowWidth : Math.Min(1000, maxWorkW);
            Height = (_config.WindowHeight >= 520 && _config.WindowHeight <= maxWorkH) ? _config.WindowHeight : Math.Min(700, maxWorkH);
            MinWidth = 740;
            MinHeight = 520;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            Background = Theme.BgWindow;

            var chrome = new WindowChrome
            {
                CaptionHeight = 50,
                ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(0),
                GlassFrameThickness = new Thickness(1),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(this, chrome);

            string initFont = NormalizeUiFontFamily(_config.UiFontFamily);
            FontFamily = new FontFamily(initFont + ", Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            RenderOptions.SetClearTypeHint(this, ClearTypeHint.Enabled);

            Theme.RegisterModernInputStyles(Resources);
            TryLoadEmbeddedIcon();

            if (_startMinimizedArg || _config.StartMinimizedToTray)
            {
                ShowInTaskbar = false;
                WindowState = WindowState.Minimized;
            }

            foreach (var ep in DiagnosticsService.CreateDefaultEndpoints())
                _endpoints.Add(ep);

            BuildLayout();
            CaptureAndApplyInitialTypography();
            SetupTrayIcon();
            SetupShowWindowListener();
            SubscribeEvents();

            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            _statusTimer.Tick += (s, e) => OnStatusTimerTick();
            _statusTimer.Start();

            SourceInitialized += (s, e) =>
            {
                try
                {
                    IntPtr hwnd = new WindowInteropHelper(this).Handle;
                    int roundPref = 2; // DWMWCP_ROUND on Windows 11
                    DwmSetWindowAttribute(hwnd, 33, ref roundPref, sizeof(int));
                }
                catch { }
            };

            StateChanged += (s, e) => UpdateWindowStateVisuals();

            Loaded += (s, e) =>
            {
                Initialize();
                UpdateWindowStateVisuals();
                if ((_startMinimizedArg || _config.StartMinimizedToTray) && _trayIcon != null)
                {
                    HideToTray();
                    WindowState = WindowState.Normal;
                }
            };
            Closing += OnMainWindowClosing;
        }

        private void UpdateWindowStateVisuals()
        {
            if (_outerShell != null)
            {
                _outerShell.Margin = WindowState == WindowState.Maximized
                    ? new Thickness(7)
                    : new Thickness(0);
            }
            if (_btnMaximize != null)
            {
                _btnMaximize.Content = WindowState == WindowState.Maximized ? "❐" : "▢";
            }
        }

        private void TryLoadEmbeddedIcon()
        {
            try
            {
                using (Stream iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ApexConnect.ico"))
                {
                    if (iconStream != null)
                    {
                        var decoder = new IconBitmapDecoder(iconStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        if (decoder.Frames.Count > 0)
                            Icon = decoder.Frames[0];
                    }
                }
            }
            catch { }
        }

        private string _currentNavKey = "home";
        private CheckBox _chkDarkTheme;
        private Button _topThemeBtn;
        private Button _topUpdateBtn;
        private UpdateCheckResult _pendingUpdate;
        private bool _isApplyingUpdate;
        private bool _isUpdatingThemeControls;
        private bool _dwmThemeHooked;

        private void TryApplyDwmDarkMode(bool dark)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int useDark = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));
            }
            catch { }
        }

        private Image CaptureShellSnapshotOverlay()
        {
            try
            {
                if (_outerShell == null || !IsVisible || _outerShell.ActualWidth < 16 || _outerShell.ActualHeight < 16)
                    return null;

                var dpi = VisualTreeHelper.GetDpi(_outerShell);
                int pxW = Math.Max(1, (int)Math.Round(_outerShell.ActualWidth * dpi.DpiScaleX));
                int pxH = Math.Max(1, (int)Math.Round(_outerShell.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pxW, pxH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                rtb.Render(_outerShell);
                rtb.Freeze();

                return new Image
                {
                    Source = rtb,
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false,
                    Opacity = 1.0
                };
            }
            catch
            {
                return null;
            }
        }

        private void ClearStaleThemeOverlays()
        {
            if (_rootTransitionHost == null) return;
            for (int i = _rootTransitionHost.Children.Count - 1; i >= 0; i--)
            {
                var img = _rootTransitionHost.Children[i] as Image;
                if (img != null)
                {
                    img.BeginAnimation(UIElement.OpacityProperty, null);
                    _rootTransitionHost.Children.RemoveAt(i);
                }
            }
        }

        private void ApplyDarkThemeLive(bool isDark)
        {
            if (_isUpdatingThemeControls || _config.UiDarkTheme == isDark) return;
            _isUpdatingThemeControls = true;
            try
            {
                ClearStaleThemeOverlays();
                Image fadeOverlay = CaptureShellSnapshotOverlay();

                string savedLogs = _txtLogConsole != null ? _txtLogConsole.Text : "";
                SyncConfigFromUi();
                _config.UiDarkTheme = isDark;
                LauncherService.SaveConfig(_config);

                _pages.Clear();
                _navButtons.Clear();
                _baseFontSizes.Clear();

                BuildLayout();
                _lastQuickDpiActive = null;
                _lastQuickPacActive = null;
                CaptureAndApplyInitialTypography();

                if (_txtLogConsole != null && !string.IsNullOrEmpty(savedLogs))
                {
                    _txtLogConsole.Text = savedLogs;
                    _txtLogConsole.ScrollToEnd();
                }

                RefreshSteamAndApexInfo();
                RefreshAdapters();
                RefreshConflictsList();
                RefreshLiveStatuses();
                UpdateWindowStateVisuals();

                if (fadeOverlay != null && _rootTransitionHost != null)
                {
                    _rootTransitionHost.Children.Add(fadeOverlay);
                    var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.0, new Duration(TimeSpan.FromMilliseconds(240)))
                    {
                        EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
                        FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
                    };
                    fadeOut.Completed += (s, e) =>
                    {
                        if (_rootTransitionHost != null)
                            _rootTransitionHost.Children.Remove(fadeOverlay);
                    };
                    fadeOverlay.BeginAnimation(UIElement.OpacityProperty, fadeOut);
                }
            }
            finally
            {
                _isUpdatingThemeControls = false;
            }
        }

        private void BuildLayout()
        {
            Theme.ApplyDarkTheme(_config.UiDarkTheme);
            Background = Theme.BgWindow;
            Theme.RegisterModernInputStyles(Resources);
            TryApplyDwmDarkMode(_config.UiDarkTheme);
            if (!_dwmThemeHooked)
            {
                _dwmThemeHooked = true;
                Loaded += (s, e) => TryApplyDwmDarkMode(_config.UiDarkTheme);
            }

            _outerShell = new Border
            {
                ClipToBounds = true,
                Background = Theme.CreateWindowBackgroundBrush()
            };

            var bgHost = new Grid();
            // Hex dotted world map behind everything
            bgHost.Children.Add(Theme.CreateHexWorldMapBackground());

            var mainRows = new Grid();
            mainRows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(50) });
            mainRows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Top Window Bar (draggable, centered status pill + window controls)
            var topBar = BuildTopBar();
            Grid.SetRow(topBar, 0);
            mainRows.Children.Add(topBar);

            // Body: floating narrow icon sidebar + main content area
            var bodyCols = new Grid();
            bodyCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            bodyCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var sidebar = BuildSidebar();
            Grid.SetColumn(sidebar, 0);
            bodyCols.Children.Add(sidebar);

            _contentHost = new Border
            {
                Padding = new Thickness(12, 2, 18, 14),
                Background = Brushes.Transparent
            };
            Grid.SetColumn(_contentHost, 1);
            bodyCols.Children.Add(_contentHost);

            Grid.SetRow(bodyCols, 1);
            mainRows.Children.Add(bodyCols);

            bgHost.Children.Add(mainRows);
            _outerShell.Child = bgHost;

            if (_rootTransitionHost == null)
            {
                _rootTransitionHost = new Grid();
                Content = _rootTransitionHost;
            }
            if (_rootTransitionHost.Children.Count > 0 && _rootTransitionHost.Children[0] is Border)
                _rootTransitionHost.Children.RemoveAt(0);
            _rootTransitionHost.Children.Insert(0, _outerShell);

            // Build all pages
            _pages["home"] = BuildHomePage();
            _pages["dpi"] = BuildDpiPage();
            _pages["tg"] = BuildTelegramPage();
            _pages["net"] = BuildNetworkAndProxyPage();
            _pages["sites"] = BuildSitesPage();
            _pages["diag"] = BuildDiagnosticsPage();
            _pages["logs"] = BuildLogsPage();
            _pages["settings"] = BuildSettingsPage();

            string targetKey = (!string.IsNullOrEmpty(_currentNavKey) && _pages.ContainsKey(_currentNavKey))
                ? _currentNavKey
                : "home";
            NavigateTo(targetKey);
        }

        private UIElement BuildTopBar()
        {
            var grid = new Grid { Background = Brushes.Transparent };

            // Center Floating Pill (status + quick theme switch)
            bool isAdmin = NetworkFixerService.IsAdministrator();
            _topPillText = new TextBlock
            {
                Text = isAdmin ? "ApexConnect • Администратор" : "ApexConnect • Обычный режим",
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = Theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 8, 0)
            };

            var pillInner = new StackPanel { Orientation = Orientation.Horizontal };
            pillInner.Children.Add(_topPillText);

            string themeGlyph = _config.UiDarkTheme
                ? "M12 1v2M12 21v2M4.22 4.22l1.42 1.42M18.36 18.36l1.42 1.42M1 12h2M21 12h2M4.22 19.78l1.42-1.42M18.36 5.64l1.42-1.42M12 7a5 5 0 1 0 0 10 5 5 0 0 0 0-10z"
                : "M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z";
            _topThemeBtn = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(2, 0, 4, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = _config.UiDarkTheme ? "Светлая тема оформления" : "Тёмная тема оформления",
                Content = Theme.CreateIcon(themeGlyph, 14, Theme.TextSecondary, false, 1.9)
            };
            _topThemeBtn.Template = Theme.CreateRoundedIconButtonTemplate(13, Theme.BgCardHover);
            _topThemeBtn.Click += (s, e) => ApplyDarkThemeLive(!_config.UiDarkTheme);
            WindowChrome.SetIsHitTestVisibleInChrome(_topThemeBtn, true);
            pillInner.Children.Add(_topThemeBtn);

            if (!isAdmin)
            {
                _topPillActionBtn = Theme.CreateButton(
                    "Права Admin",
                    Theme.AccentDark,
                    Theme.AccentDarkHover,
                    26,
                    11.5);
                _topPillActionBtn.Padding = new Thickness(12, 0, 12, 0);
                _topPillActionBtn.Click += (s, e) => RestartAsAdmin();
                WindowChrome.SetIsHitTestVisibleInChrome(_topPillActionBtn, true);
                pillInner.Children.Add(_topPillActionBtn);
            }

            _topUpdateBtn = Theme.CreateButton(
                "Обновить",
                Theme.StatusGreen,
                Theme.BrushFromHex("#059669"),
                26,
                11.5);
            _topUpdateBtn.Padding = new Thickness(12, 0, 12, 0);
            _topUpdateBtn.Margin = new Thickness(6, 0, 0, 0);
            _topUpdateBtn.Visibility = _pendingUpdate != null && _pendingUpdate.HasUpdate ? Visibility.Visible : Visibility.Collapsed;
            if (_pendingUpdate != null && _pendingUpdate.HasUpdate)
                _topUpdateBtn.Content = "Обнова v" + _pendingUpdate.LatestVersion;
            _topUpdateBtn.Click += async (s, e) => await PromptAndApplyUpdateAsync();
            WindowChrome.SetIsHitTestVisibleInChrome(_topUpdateBtn, true);
            pillInner.Children.Add(_topUpdateBtn);

            var centerPill = Theme.CreateShadowSurface(
                pillInner,
                Theme.BgCard,
                Theme.BorderGlass,
                new CornerRadius(19),
                isAdmin ? new Thickness(6, 5, 6, 5) : new Thickness(6, 4, 5, 4),
                new Thickness(0),
                14,
                0.06,
                3);
            centerPill.HorizontalAlignment = HorizontalAlignment.Center;
            centerPill.VerticalAlignment = VerticalAlignment.Center;
            WindowChrome.SetIsHitTestVisibleInChrome(centerPill, true);
            grid.Children.Add(centerPill);

            // Right Window Controls (_, [], X)
            var winControls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0)
            };

            var btnMin = CreateWinControlButton("—", () => WindowState = WindowState.Minimized);
            _btnMaximize = CreateWinControlButton("▢", () =>
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            var btnClose = CreateWinControlButton("✕", () => Close(), true);
            WindowChrome.SetIsHitTestVisibleInChrome(btnMin, true);
            WindowChrome.SetIsHitTestVisibleInChrome(_btnMaximize, true);
            WindowChrome.SetIsHitTestVisibleInChrome(btnClose, true);

            winControls.Children.Add(btnMin);
            winControls.Children.Add(_btnMaximize);
            winControls.Children.Add(btnClose);

            grid.Children.Add(winControls);
            return grid;
        }

        private Button CreateWinControlButton(string symbol, Action onClick, bool isClose = false)
        {
            var btn = new Button
            {
                Content = symbol,
                Width = 34,
                Height = 28,
                FontSize = 12,
                Foreground = Theme.TextSecondary,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Margin = new Thickness(2, 0, 0, 0),
                Template = Theme.CreateRoundedIconButtonTemplate(8, isClose ? Theme.StatusRedSoft : Theme.BgCardHover, isClose ? Theme.StatusRed : null)
            };
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private UIElement BuildSidebar()
        {
            var container = new Grid { Margin = new Thickness(12, 4, 4, 14) };

            var railBorder = new Border
            {
                Background = Theme.BgCard,
                BorderBrush = Theme.BorderGlass,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(18),
                Padding = new Thickness(5, 8, 5, 8),
                Effect = Theme.CreateSoftShadow(18, 0.07, 4)
            };

            var dock = new DockPanel { LastChildFill = true };

            // Bottom quick toggles + exit (KoalaClash grouped icon style)
            var bottomStack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };

            var quickGroup = new Border
            {
                Background = Theme.BgRailQuickGroup,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(2),
                Margin = new Thickness(0, 0, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var quickGroupStack = new StackPanel();

            // Quick toggle: DPI Engine (Zapret)
            _quickDpiPillBtn = CreateRailQuickToggleButton(
                "M13 2L3 14h9l-1 8 10-12h-9l1-8z",
                "Встроенный DPI-движок (Zapret для Discord/YouTube)",
                () =>
                {
                    SyncConfigFromUi();
                    if (EmbeddedZapretEngine.IsRunning())
                    {
                        CancelActiveAutoSearch();
                        IsDpiPausedByApex = false;
                        EmbeddedZapretEngine.Stop();
                    }
                    else
                    {
                        string reason;
                        if (!CanStartDpiNow(false, out reason))
                        {
                            LoggerService.Warn("Запуск DPI отложен: " + reason);
                        }
                        else
                        {
                            try { EmbeddedZapretEngine.Start(_config.BuiltInDpiPreset); }
                            catch (Exception ex) { LoggerService.Warn(ex.Message); }
                        }
                    }
                    _proxy.RefreshPacIfRunning(_config);
                    RefreshConflictsList();
                    RefreshLiveStatuses();
                });

            // Quick toggle: Apex PAC / Proxy
            _quickPacPillBtn = CreateRailQuickToggleButton(
                "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm-1 17.93A8 8 0 0 1 4.07 13H8v-2H4.07A8 8 0 0 1 11 4.07V8h2V4.07A8 8 0 0 1 19.93 11H16v2h3.93A8 8 0 0 1 13 19.93V16h-2v3.93z",
                string.Format("Apex User-Mode Proxy + PAC (127.0.0.1:{0})", ActiveProxyPort),
                () =>
                {
                    SyncConfigFromUi();
                    try
                    {
                        if (_proxy.IsRunning)
                            _proxy.Stop();
                        else
                            _proxy.Start(_config);
                    }
                    catch (Exception ex)
                    {
                        LoggerService.Warn("User-Mode Proxy: " + ex.Message);
                    }
                    RefreshLiveStatuses();
                });

            quickGroupStack.Children.Add(_quickDpiPillBtn);
            quickGroupStack.Children.Add(_quickPacPillBtn);
            quickGroup.Child = quickGroupStack;
            bottomStack.Children.Add(quickGroup);

            // Full Exit button
            var exitBtn = CreateRailIconButton(
                "M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4M16 17l5-5-5-5M21 12H9",
                "Полный выход из ApexConnect",
                () => ForceExit());
            bottomStack.Children.Add(exitBtn);

            DockPanel.SetDock(bottomStack, Dock.Bottom);
            dock.Children.Add(bottomStack);

            // Top Navigation Icons wrapped in ScrollViewer so they can NEVER overlap bottom quick toggles on small heights
            var navStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            AddRailNavButton(navStack, "home", "M3 10.5L12 3l9 7.5V20a1 1 0 0 1-1 1h-5v-6H9v6H4a1 1 0 0 1-1-1v-9.5z", "Главное управление");
            AddRailNavButton(navStack, "dpi", "M13 2L4 14h7l-1 8 9-12h-7l1-8z", "Встроенный DPI (Discord / YouTube)");
            AddRailNavButton(navStack, "tg", "M22 2L11 13M22 2l-7 20-4-9-9-4 20-7z", "Telegram (TG WS Proxy 1443 + CF)");
            AddRailNavButton(navStack, "net", "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zM2 12h20M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z", "Apex Proxy 18080, PAC, DNS и Hosts");
            AddRailNavButton(navStack, "sites", "M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01", "База сайтов (Zapret vs VPN) и свои домены");
            AddRailNavButton(navStack, "diag", "M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10zM9 12l2 2 4-4", "Диагностика узлов и Javelin");
            AddRailNavButton(navStack, "logs", "M4 6h16M4 12h16M4 18h10", "Журнал операций");
            AddRailNavButton(navStack, "settings", "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z", "Настройки и размер шрифта");

            var navScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = navStack
            };
            dock.Children.Add(navScroll);
            railBorder.Child = dock;
            container.Children.Add(railBorder);
            return container;
        }

        private void AddRailNavButton(StackPanel stack, string key, string pathData, string tooltip)
        {
            var btn = new Button
            {
                Width = 36,
                Height = 36,
                Margin = new Thickness(0, 0, 0, 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Tag = pathData,
                Template = Theme.CreateRoundedIconButtonTemplate(10, Theme.BgCardHover),
                Content = Theme.CreateIcon(pathData, 17, Theme.TextSecondary, false, 1.85)
            };
            btn.Click += (s, e) => NavigateTo(key);

            _navButtons[key] = btn;
            stack.Children.Add(btn);
        }

        private Button CreateRailQuickToggleButton(string pathData, string tooltip, Action onClick)
        {
            var btn = new Button
            {
                Width = 34,
                Height = 30,
                Margin = new Thickness(0, 1, 0, 1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Tag = pathData,
                Template = Theme.CreateRoundedIconButtonTemplate(9, null),
                Content = Theme.CreateIcon(pathData, 15, Theme.TextSecondary, false, 1.8)
            };
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private Button CreateRailIconButton(string pathData, string tooltip, Action onClick)
        {
            var btn = new Button
            {
                Width = 36,
                Height = 32,
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Template = Theme.CreateRoundedIconButtonTemplate(10, Theme.BgCardHover),
                Content = Theme.CreateIcon(pathData, 16, Theme.TextSecondary, false, 1.8)
            };
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private void NavigateTo(string key)
        {
            _currentNavKey = key;
            _contentHost.Child = _pages[key];
            foreach (var kv in _navButtons)
            {
                bool active = kv.Key == key;
                kv.Value.Background = active ? Theme.BgNavActive : Brushes.Transparent;
                string pathData = kv.Value.Tag as string;
                if (!string.IsNullOrEmpty(pathData))
                {
                    kv.Value.Content = Theme.CreateIcon(
                        pathData,
                        17,
                        active ? Theme.AccentBlue : Theme.TextSecondary,
                        false,
                        active ? 2.0 : 1.8);
                }
            }
        }

        private UIElement BuildHomePage()
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var root = new Grid
            {
                MaxWidth = 760,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Card 1: Profile/Apex Summary
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Card 2: 3-col Metrics
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Center Power Button
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Bottom Launch Pill + Links

            // --- Card 1: Centered Summary (KoalaClash style "FlozVPN ⟳") ---
            var headerCardInner = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            };
            titleRow.Children.Add(new TextBlock
            {
                Text = "ApexConnect",
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });
            headerCardInner.Children.Add(titleRow);

            _steamSummaryText = new TextBlock
            {
                Text = "Поиск Steam и Apex Legends...",
                FontSize = 12,
                Foreground = Theme.TextPrimary,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            headerCardInner.Children.Add(_steamSummaryText);

            _javelinSummaryText = new TextBlock
            {
                Text = "Инициализация автономных модулей...",
                FontSize = 11.5,
                Foreground = Theme.TextSecondary,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            };
            headerCardInner.Children.Add(_javelinSummaryText);

            var card1 = Theme.CreateCard(headerCardInner, new Thickness(0, 2, 0, 8), new Thickness(16, 11, 16, 11));
            Grid.SetRow(card1, 0);
            root.Children.Add(card1);

            // --- Card 2: 3-column Metrics Bar (KoalaClash style) ---
            var statsGrid = new Grid();
            for (int i = 0; i < 5; i++)
            {
                statsGrid.ColumnDefinitions.Add(i % 2 == 0
                    ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
                    : new ColumnDefinition { Width = new GridLength(1) });
            }

            _dpiCardValueText = CreateMetricValueText("Запуск...");
            _tgCardValueText = CreateMetricValueText("Запуск...");
            _proxyCardValueText = CreateMetricValueText("Запуск...");

            AddMetricColumn(statsGrid, 0, "DPI-движок (Discord / YT):", _dpiCardValueText);
            AddVerticalDivider(statsGrid, 1);
            AddMetricColumn(statsGrid, 2, "Telegram (MTProto 1443):", _tgCardValueText);
            AddVerticalDivider(statsGrid, 3);
            AddMetricColumn(statsGrid, 4, "Apex Proxy (18080):", _proxyCardValueText);

            var card2 = Theme.CreateCard(statsGrid, new Thickness(0, 0, 0, 8), new Thickness(12, 10, 12, 10));
            Grid.SetRow(card2, 1);
            root.Children.Add(card2);

            // --- Center Hero Power Button ---
            var centerStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 4)
            };

            _heroStateText = new TextBlock
            {
                Text = "ПОДКЛЮЧЕНИЕ...",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            };
            centerStack.Children.Add(_heroStateText);

            _powerGlow = new DropShadowEffect
            {
                BlurRadius = 28,
                ShadowDepth = 6,
                Direction = 270,
                Opacity = 0.45,
                Color = Color.FromRgb(0x34, 0xD3, 0x99)
            };

            _powerCircleBorder = new Border
            {
                Width = 124,
                Height = 124,
                CornerRadius = new CornerRadius(62),
                Background = PowerOnGradient,
                BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
                BorderThickness = new Thickness(2),
                Effect = _powerGlow,
                Cursor = Cursors.Hand,
                ToolTip = "Нажмите, чтобы включить или остановить все модули",
                Child = Theme.CreateIcon(
                    "M18.36 6.64a9 9 0 1 1-12.73 0M12 2v10",
                    48,
                    Brushes.White,
                    false,
                    2.8)
            };
            _powerCircleBorder.MouseLeftButtonUp += (s, e) => ToggleAllAction();
            _powerCircleBorder.MouseEnter += (s, e) =>
            {
                _powerCircleBorder.Opacity = 0.92;
            };
            _powerCircleBorder.MouseLeave += (s, e) =>
            {
                _powerCircleBorder.Opacity = 1.0;
            };

            centerStack.Children.Add(_powerCircleBorder);
            Grid.SetRow(centerStack, 2);
            root.Children.Add(centerStack);

            // --- Bottom Launch Pill + Quick Footer Links ---
            var bottomStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 2)
            };

            var launchPill = new Button
            {
                Height = 40,
                MinWidth = 285,
                Background = Theme.BgCard,
                BorderBrush = Theme.BorderGlass,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 8)
            };
            var launchTpl = new ControlTemplate(typeof(Button));
            var lgrid = new FrameworkElementFactory(typeof(Grid));
            var lshadow = new FrameworkElementFactory(typeof(Border), "shadowBd");
            lshadow.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            lshadow.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            lshadow.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            lshadow.SetValue(Border.CornerRadiusProperty, new CornerRadius(22));
            lshadow.SetValue(UIElement.IsHitTestVisibleProperty, false);
            lshadow.SetValue(UIElement.EffectProperty, Theme.CreateSoftShadow(14, 0.08, 3));
            var lbd = new FrameworkElementFactory(typeof(Border), "bd");
            lbd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            lbd.SetValue(Border.CornerRadiusProperty, new CornerRadius(22));
            lbd.SetValue(Border.PaddingProperty, new Thickness(22, 0, 18, 0));
            var lcp = new FrameworkElementFactory(typeof(ContentPresenter));
            lcp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            lcp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            lbd.AppendChild(lcp);
            lgrid.AppendChild(lshadow);
            lgrid.AppendChild(lbd);
            launchTpl.VisualTree = lgrid;
            var lhv = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            lhv.Setters.Add(new Setter(Border.BackgroundProperty, Theme.BgCardHover, "shadowBd"));
            launchTpl.Triggers.Add(lhv);
            launchPill.Template = launchTpl;

            var launchContent = new Grid();
            launchContent.Children.Add(new TextBlock
            {
                Text = "Запустить Apex Legends (Steam)",
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                Foreground = Theme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 22, 0)
            });
            var chevron = Theme.CreateIcon("M9 18l6-6-6-6", 13, Theme.TextPrimary, false, 2.0);
            chevron.HorizontalAlignment = HorizontalAlignment.Right;
            chevron.VerticalAlignment = VerticalAlignment.Center;
            launchContent.Children.Add(chevron);
            launchPill.Content = launchContent;
            launchPill.Click += (s, e) => LaunchApexAction();
            bottomStack.Children.Add(launchPill);

            // Subtle Footer Links (like "✈ Поддержка" on screenshot)
            var linksRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            linksRow.Children.Add(CreateFooterLink("Подключить Telegram (1443)", () => ConnectTelegramMtprotoAction()));
            linksRow.Children.Add(new TextBlock { Text = "•", Foreground = Theme.TextMuted, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            linksRow.Children.Add(CreateFooterLink("Перезапустить Discord", () => { var _ = RestartDiscordAction(true); }));
            linksRow.Children.Add(new TextBlock { Text = "•", Foreground = Theme.TextMuted, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            linksRow.Children.Add(CreateAsyncFooterLink("Диагностика", async () => { NavigateTo("diag"); await RunEndpointDiagnosticsAsync(false); }));
            linksRow.Children.Add(new TextBlock { Text = "•", Foreground = Theme.TextMuted, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            linksRow.Children.Add(CreateFooterLink("Шрифт и вид", () => NavigateTo("settings")));

            bottomStack.Children.Add(linksRow);
            Grid.SetRow(bottomStack, 3);
            root.Children.Add(bottomStack);

            scroll.Content = root;
            return scroll;
        }

        private TextBlock CreateMetricValueText(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = Theme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        private void AddMetricColumn(Grid grid, int col, string label, TextBlock valueBlock)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                Foreground = Theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            });
            stack.Children.Add(valueBlock);
            Grid.SetColumn(stack, col);
            grid.Children.Add(stack);
        }

        private void AddVerticalDivider(Grid grid, int col)
        {
            var div = new Border
            {
                Width = 1,
                Height = 28,
                Background = Theme.BorderSubtle,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(div, col);
            grid.Children.Add(div);
        }

        private Button CreateFooterLinkButton(string text)
        {
            var btn = new Button
            {
                Content = text,
                FontSize = 12,
                Foreground = Theme.TextSecondary,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Padding = new Thickness(4, 2, 4, 2)
            };
            var tpl = new ControlTemplate(typeof(Button));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            tpl.VisualTree = cp;
            var hv = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hv.Setters.Add(new Setter(Control.ForegroundProperty, Theme.TextPrimary));
            tpl.Triggers.Add(hv);
            btn.Template = tpl;
            return btn;
        }

        private Button CreateFooterLink(string text, Action onClick)
        {
            var btn = CreateFooterLinkButton(text);
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private Button CreateAsyncFooterLink(string text, Func<Task> onClick)
        {
            var btn = CreateFooterLinkButton(text);
            btn.Click += async (s, e) =>
            {
                try { await onClick(); }
                catch (Exception ex) { LoggerService.Error(ex.Message); }
            };
            return btn;
        }

        private UIElement BuildDpiPage()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stack = new StackPanel();

            stack.Children.Add(Theme.CreateTitle("Встроенный DPI-движок (Discord, YouTube, голос UDP)", 20));
            stack.Children.Add(Theme.CreateSubtitle(
                "Зашит прямо внутрь ApexConnect.exe — не требует скачивания Zapret. Обеспечивает работу Discord (включая обновления и голос) и YouTube и работает параллельно с Apex Legends."));
            stack.Children.Add(new Border { Height = 10 });

            var dpiStack = new StackPanel();
            _dpiEngineStatusText = Theme.CreateTitle("Состояние: проверка...", 14);
            dpiStack.Children.Add(_dpiEngineStatusText);

            _chkBuiltInDpi = Theme.CreateCheckBox("Включать встроенный DPI-движок при старте приложения", _config.EnableBuiltInDpiEngine);
            dpiStack.Children.Add(_chkBuiltInDpi);

            var presetRow = new Grid { Margin = new Thickness(0, 8, 0, 10) };
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _cmbDpiPreset = new ComboBox { Height = 34, Margin = new Thickness(0, 0, 8, 0) };
            foreach (string preset in EmbeddedZapretEngine.BuiltInPresets)
                _cmbDpiPreset.Items.Add(preset);
            SelectDpiPresetInCombo(_config.BuiltInDpiPreset);

            var btnApplyPreset = Theme.CreateButton("Применить", Theme.AccentDark, Theme.AccentDarkHover, 34, 12.5);
            btnApplyPreset.Margin = new Thickness(0, 0, 8, 0);
            btnApplyPreset.Click += (s, e) => RestartBuiltInDpiAction();

            _btnAutoFindDpi = Theme.CreateButton(string.Format("Автоподбор ({0})", EmbeddedZapretEngine.BuiltInPresets.Length), Theme.StatusGreen, Theme.BrushFromHex("#059669"), 34, 12.5);
            _btnAutoFindDpi.Margin = new Thickness(0, 0, 8, 0);
            _btnAutoFindDpi.Click += async (s, e) => await RunAutoSearchDpiAsync(false);
            if (_isSearchingPreset)
            {
                _btnAutoFindDpi.IsEnabled = false;
                _btnAutoFindDpi.Content = "Подбор...";
            }

            var btnStopDpi = Theme.CreateSecondaryButton("Стоп", 34);
            btnStopDpi.Click += (s, e) =>
            {
                CancelActiveAutoSearch();
                IsDpiPausedByApex = false;
                EmbeddedZapretEngine.Stop();
                _proxy.RefreshPacIfRunning(_config);
                RefreshConflictsList();
                RefreshLiveStatuses();
            };

            Grid.SetColumn(_cmbDpiPreset, 0);
            Grid.SetColumn(btnApplyPreset, 1);
            Grid.SetColumn(_btnAutoFindDpi, 2);
            Grid.SetColumn(btnStopDpi, 3);
            presetRow.Children.Add(_cmbDpiPreset);
            presetRow.Children.Add(btnApplyPreset);
            presetRow.Children.Add(_btnAutoFindDpi);
            presetRow.Children.Add(btnStopDpi);
            dpiStack.Children.Add(presetRow);

            // Auto vs Manual HYBRID builder
            string initDiscordP, initYoutubeP;
            bool isHybridNow = EmbeddedZapretEngine.TryParseHybridPreset(_config.BuiltInDpiPreset, out initDiscordP, out initYoutubeP);

            var modeRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 8) };
            _rbDpiAutoMode = new RadioButton
            {
                Content = "Авто-режим (общий пресет / автоподбор HYBRID)",
                IsChecked = !isHybridNow,
                Foreground = Theme.TextPrimary,
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 16, 4),
                GroupName = "DpiHybridMode"
            };
            _rbDpiManualHybridMode = new RadioButton
            {
                Content = "Ручной конструктор HYBRID (свой Discord + свой YouTube)",
                IsChecked = isHybridNow,
                Foreground = Theme.TextPrimary,
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 0, 4),
                GroupName = "DpiHybridMode"
            };
            modeRow.Children.Add(_rbDpiAutoMode);
            modeRow.Children.Add(_rbDpiManualHybridMode);
            dpiStack.Children.Add(modeRow);

            _manualHybridPanel = new StackPanel
            {
                Visibility = isHybridNow ? Visibility.Visible : Visibility.Collapsed,
                Margin = new Thickness(0, 0, 0, 10)
            };
            var hybridGrid = new Grid();
            hybridGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hybridGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            hybridGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hybridGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            hybridGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dsBox = new StackPanel();
            dsBox.Children.Add(new TextBlock { Text = "Для Discord и игр:", FontSize = 11.5, Foreground = Theme.TextSecondary, Margin = new Thickness(0, 0, 0, 4) });
            _cmbHybridDiscord = new ComboBox { Height = 32 };
            foreach (string preset in EmbeddedZapretEngine.BuiltInPresets)
                _cmbHybridDiscord.Items.Add(preset);
            SelectComboItemByText(_cmbHybridDiscord, isHybridNow ? initDiscordP : "ALT4 (fake + multisplit + badseq 1000)");
            dsBox.Children.Add(_cmbHybridDiscord);

            var ytBox = new StackPanel();
            ytBox.Children.Add(new TextBlock { Text = "Для YouTube и Google:", FontSize = 11.5, Foreground = Theme.TextSecondary, Margin = new Thickness(0, 0, 0, 4) });
            _cmbHybridYoutube = new ComboBox { Height = 32 };
            foreach (string preset in EmbeddedZapretEngine.BuiltInPresets)
                _cmbHybridYoutube.Items.Add(preset);
            SelectComboItemByText(_cmbHybridYoutube, isHybridNow ? initYoutubeP : "FAKE TLS AUTO (Рекомендуемый)");
            ytBox.Children.Add(_cmbHybridYoutube);

            var btnApplyHybrid = Theme.CreateButton("Собрать и применить HYBRID", Theme.AccentBlue, Theme.AccentBlueHover, 32, 12.0);
            btnApplyHybrid.VerticalAlignment = VerticalAlignment.Bottom;
            btnApplyHybrid.Click += (s, e) => ApplyManualHybridAction();

            Grid.SetColumn(dsBox, 0);
            Grid.SetColumn(ytBox, 2);
            Grid.SetColumn(btnApplyHybrid, 4);
            hybridGrid.Children.Add(dsBox);
            hybridGrid.Children.Add(ytBox);
            hybridGrid.Children.Add(btnApplyHybrid);
            _manualHybridPanel.Children.Add(hybridGrid);
            dpiStack.Children.Add(_manualHybridPanel);

            _rbDpiAutoMode.Checked += (s, e) =>
            {
                if (_manualHybridPanel != null) _manualHybridPanel.Visibility = Visibility.Collapsed;
            };
            _rbDpiManualHybridMode.Checked += (s, e) =>
            {
                if (_manualHybridPanel != null) _manualHybridPanel.Visibility = Visibility.Visible;
            };

            // YouTube WS (GooglevideoWS wssize engine from Flowseal 2.0.0)
            var ytWsRow = new Grid { Margin = new Thickness(0, 2, 0, 10) };
            ytWsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ytWsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ytWsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ytWsLbl = new TextBlock
            {
                Text = "YouTube WS (видео):",
                ToolTip = "Режим подключения к видеосерверам YouTube",
                FontSize = 12.5,
                Foreground = Theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            _cmbYoutubeWsMode = new ComboBox { Height = 32, Margin = new Thickness(0, 0, 8, 0) };
            _cmbYoutubeWsMode.Items.Add("ws-4k");
            _cmbYoutubeWsMode.Items.Add("ws-fast (4K60 — 16 МБ окно, мягкий ТСПУ)");
            _cmbYoutubeWsMode.Items.Add("ws-fake (5 фейков + wssize)");
            _cmbYoutubeWsMode.Items.Add("ws-disorder (мультисплит + wssize)");
            _cmbYoutubeWsMode.Items.Add("ws-disorder2 (4-точечный + wssize)");
            _cmbYoutubeWsMode.Items.Add("disabled (без wssize)");
            _cmbYoutubeWsMode.SelectedIndex = EmbeddedZapretEngine.YoutubeWsModeIndex(_config.YoutubeWsMode);
            _cmbYoutubeWsMode.SelectionChanged += (s, e) =>
            {
                if (_isUpdatingWsCombo || _cmbYoutubeWsMode.SelectedIndex < 0) return;
                string newMode = EmbeddedZapretEngine.YoutubeWsModes[Math.Min(_cmbYoutubeWsMode.SelectedIndex, EmbeddedZapretEngine.YoutubeWsModes.Length - 1)];
                if (string.Equals(_config.YoutubeWsMode, newMode, StringComparison.OrdinalIgnoreCase))
                    return;
                _config.YoutubeWsMode = newMode;
                EmbeddedZapretEngine.SetYoutubeWsMode(newMode);
                LauncherService.SaveConfig(_config);
                LoggerService.Info("Режим YouTube WS (GooglevideoWS) изменён на: " + newMode);
                ReloadDpiAfterListChange();
            };
            _btnAutoFindWs = Theme.CreateButton("Автоподбор WS", Theme.StatusGreen, Theme.BrushFromHex("#059669"), 32, 12.0);
            _btnAutoFindWs.Click += async (s, e) => await RunAutoSearchYoutubeWsAsync();
            if (_isSearchingPreset)
                _btnAutoFindWs.IsEnabled = false;

            Grid.SetColumn(ytWsLbl, 0);
            Grid.SetColumn(_cmbYoutubeWsMode, 1);
            Grid.SetColumn(_btnAutoFindWs, 2);
            ytWsRow.Children.Add(ytWsLbl);
            ytWsRow.Children.Add(_cmbYoutubeWsMode);
            ytWsRow.Children.Add(_btnAutoFindWs);
            dpiStack.Children.Add(ytWsRow);

            var ytWsHint = new TextBlock
            {
                Text = "Совет: если YouTube впервые переключил ролик на новый зарубежный сервер и видео зависло — обновите страницу (F5) один раз. После этого сервер кэшируется на 6 часов.",
                Foreground = Theme.TextSecondary,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, -4, 0, 10)
            };
            dpiStack.Children.Add(ytWsHint);

            _chkAutoSwitchDpi = Theme.CreateCheckBox("Проверять связь при запуске и подбирать профиль при сбоях", _config.AutoSwitchDpiPreset);
            _chkAutoSwitchDpi.Click += (s, e) => { _config.AutoSwitchDpiPreset = _chkAutoSwitchDpi.IsChecked == true; LauncherService.SaveConfig(_config); };
            _chkAutoPauseDpi = Theme.CreateCheckBox("Автопауза DPI-движка (выгрузка WinDivert) при запуске Apex Legends", _config.AutoPauseZapretForApex);
            _chkAutoPauseDpi.Click += (s, e) => { _config.AutoPauseZapretForApex = _chkAutoPauseDpi.IsChecked == true; LauncherService.SaveConfig(_config); };
            _chkAutoResumeDpi = Theme.CreateCheckBox("Автовключение DPI-движка обратно после выхода из Apex Legends", _config.AutoResumeZapretAfterApex);
            _chkAutoResumeDpi.Click += (s, e) => { _config.AutoResumeZapretAfterApex = _chkAutoResumeDpi.IsChecked == true; LauncherService.SaveConfig(_config); };
            _chkDisableQuic = Theme.CreateCheckBox("Отключить QUIC (HTTP/3) в Chrome и Edge, если политика не задана", _config.DisableBrowserQuic);
            _chkDisableQuic.Click += (s, e) =>
            {
                bool on = _chkDisableQuic.IsChecked == true;
                _config.DisableBrowserQuic = on;
                LauncherService.SaveConfig(_config);
                if (!NetworkFixerService.IsAdministrator())
                {
                    RunAdminSync(() => { });
                    return;
                }
                NetworkFixerService.ApplyBrowserQuicPolicy(on);
                LoggerService.Info("Для применения изменений QUIC перезапустите браузер. Внешние политики имеют приоритет.");
            };
            _chkGameFilterUdp = Theme.CreateCheckBox("Игровой обход UDP (GameFilter 1024-65535 для Apex / игр)", _config.EnableGameFilterUdp);
            _chkGameFilterUdp.Click += (s, e) =>
            {
                bool on = _chkGameFilterUdp.IsChecked == true;
                _config.EnableGameFilterUdp = on;
                EmbeddedZapretEngine.SetGameFilterUdp(on);
                LauncherService.SaveConfig(_config);
                LoggerService.Info("Игровой обход UDP (GameFilter 1024-65535): " + (on ? "включён" : "выключен"));
                ReloadDpiAfterListChange();
            };
            dpiStack.Children.Add(_chkAutoSwitchDpi);
            dpiStack.Children.Add(_chkGameFilterUdp);
            dpiStack.Children.Add(_chkAutoPauseDpi);
            dpiStack.Children.Add(_chkAutoResumeDpi);
            dpiStack.Children.Add(_chkDisableQuic);

            var discordBtns = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var btnDiscordDirect = Theme.CreateButton("Перезапустить Discord (через встроенный движок)", Theme.StatusGreen, Theme.BrushFromHex("#059669"), 36, 12.5);
            btnDiscordDirect.Margin = new Thickness(0, 0, 10, 6);
            btnDiscordDirect.Click += async (s, e) => await RestartDiscordAction(true);
            discordBtns.Children.Add(btnDiscordDirect);

            var btnDiscordProxy = Theme.CreateSecondaryButton(string.Format("Перезапустить Discord (через прокси {0})", ActiveProxyPort), 36);
            btnDiscordProxy.Margin = new Thickness(0, 0, 10, 6);
            btnDiscordProxy.Click += async (s, e) => await RestartDiscordAction(false);
            discordBtns.Children.Add(btnDiscordProxy);
            dpiStack.Children.Add(discordBtns);

            stack.Children.Add(Theme.CreateCard(dpiStack));
            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildTelegramPage()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stack = new StackPanel();

            stack.Children.Add(Theme.CreateTitle("Встроенный TG WS Proxy + CF-прокси (Telegram)", 20));
            stack.Children.Add(Theme.CreateSubtitle(
                "Автономный MTProto -> WebSocket мост (127.0.0.1:1443) + SOCKS5 (18080). Использует пул из 20 декодированных Cloudflare-прокси доменов и WS/WSS маршрутизацию."));
            stack.Children.Add(new Border { Height = 10 });

            var tgStack = new StackPanel();
            _tgWsStatusText = Theme.CreateTitle("Статус: ожидание...", 14);
            tgStack.Children.Add(_tgWsStatusText);
            _tgPingInfoText = Theme.CreateSubtitle("Маршрут: автовыбор по минимальному пингу + резервный пул прокси.");
            _tgPingInfoText.Foreground = Theme.AccentBlue;
            _tgPingInfoText.Margin = new Thickness(0, 0, 0, 8);
            tgStack.Children.Add(_tgPingInfoText);

            _chkTgWs = Theme.CreateCheckBox("Включить встроенный TG WS Proxy (127.0.0.1:1443)", _config.EnableTgWsProxy);
            tgStack.Children.Add(_chkTgWs);

            var tgGrid = new Grid { Margin = new Thickness(0, 6, 0, 10) };
            tgGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
            tgGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tgGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tgGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _tgSecretBacking = (_config.TgWsSecret ?? "").Trim();
            _tgSecretRevealed = false;

            _txtTgPort = Theme.CreateTextBox(_config.TgWsPort.ToString());
            _txtTgPort.Margin = new Thickness(0, 0, 8, 0);
            _txtTgSecret = Theme.CreateTextBox(new string('•', Math.Max(8, _tgSecretBacking.Length)));
            _txtTgSecret.Margin = new Thickness(0, 0, 8, 0);
            _txtTgSecret.FontFamily = new FontFamily("Consolas");
            _txtTgSecret.IsReadOnly = true;

            _btnToggleTgSecret = Theme.CreateSecondaryButton("Показать", 34);
            _btnToggleTgSecret.Margin = new Thickness(0, 0, 8, 0);
            _btnToggleTgSecret.Click += (s, e) =>
            {
                if (_tgSecretRevealed)
                {
                    _tgSecretBacking = (_txtTgSecret.Text ?? "").Trim();
                    _tgSecretRevealed = false;
                    _txtTgSecret.IsReadOnly = true;
                    _txtTgSecret.Text = new string('•', Math.Max(8, _tgSecretBacking.Length));
                    _btnToggleTgSecret.Content = "Показать";
                }
                else
                {
                    _tgSecretRevealed = true;
                    _txtTgSecret.Text = _tgSecretBacking;
                    _txtTgSecret.IsReadOnly = false;
                    _btnToggleTgSecret.Content = "Скрыть";
                }
            };

            var regenSecretBtn = Theme.CreateSecondaryButton("Новый ключ", 34);
            regenSecretBtn.Click += (s, e) =>
            {
                byte[] b = new byte[16];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
                _tgSecretBacking = BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
                _txtTgSecret.Text = _tgSecretRevealed ? _tgSecretBacking : new string('•', _tgSecretBacking.Length);
            };

            Grid.SetColumn(_txtTgPort, 0);
            Grid.SetColumn(_txtTgSecret, 1);
            Grid.SetColumn(_btnToggleTgSecret, 2);
            Grid.SetColumn(regenSecretBtn, 3);
            tgGrid.Children.Add(_txtTgPort);
            tgGrid.Children.Add(_txtTgSecret);
            tgGrid.Children.Add(_btnToggleTgSecret);
            tgGrid.Children.Add(regenSecretBtn);
            tgStack.Children.Add(tgGrid);

            tgStack.Children.Add(new TextBlock { Text = "DC -> IP маппинг:", FontSize = 12, Foreground = Theme.TextSecondary, Margin = new Thickness(0, 0, 0, 4) });
            _txtTgDcMap = new TextBox
            {
                Text = _config.TgDcMappings ?? "2:149.154.167.220\n4:149.154.167.220",
                AcceptsReturn = true,
                MinHeight = 58,
                Height = 58,
                Background = Theme.BgInput,
                Foreground = Theme.TextPrimary,
                CaretBrush = Theme.TextPrimary,
                BorderBrush = Theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Padding = new Thickness(10, 6, 10, 6)
            };
            tgStack.Children.Add(_txtTgDcMap);

            var tgBtns = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            var btnConnectMtproto = Theme.CreateButton("Подключить Telegram (MTProto 1443)", Theme.AccentDark, Theme.AccentDarkHover, 36, 12.5);
            btnConnectMtproto.Margin = new Thickness(0, 0, 10, 6);
            btnConnectMtproto.Click += (s, e) => ConnectTelegramMtprotoAction();
            tgBtns.Children.Add(btnConnectMtproto);

            var btnConnectSocks = Theme.CreateSecondaryButton(string.Format("Подключить как SOCKS5 ({0})", ActiveProxyPort), 36);
            btnConnectSocks.Margin = new Thickness(0, 0, 10, 6);
            btnConnectSocks.Click += (s, e) => ConnectTelegramDesktopAction();
            tgBtns.Children.Add(btnConnectSocks);

            var btnCopyTgUri = Theme.CreateSecondaryButton("Копировать tg://", 36);
            btnCopyTgUri.Margin = new Thickness(0, 0, 10, 6);
            btnCopyTgUri.Click += (s, e) =>
            {
                try
                {
                    SyncConfigFromUi();
                    int port = _tgWs.IsRunning ? _tgWs.ListenPort : _config.TgWsPort;
                    string uri = LauncherService.BuildTelegramMtprotoUri(port, _config.TgWsSecret);
                    Clipboard.SetText(uri);
                    LoggerService.Success("Ссылка MTProto скопирована в буфер обмена (127.0.0.1:" + port + ").");
                }
                catch (Exception ex)
                {
                    LoggerService.Warn("Не удалось скопировать ссылку Telegram: " + ex.Message);
                }
            };
            tgBtns.Children.Add(btnCopyTgUri);

            var btnSaveTg = Theme.CreateSecondaryButton("Применить настройки TG", 36);
            btnSaveTg.Margin = new Thickness(0, 0, 10, 6);
            btnSaveTg.Click += (s, e) => ApplyAndSaveProxySettings();
            tgBtns.Children.Add(btnSaveTg);

            _btnTgPingProbe = Theme.CreateButton("Проверить скорость / пинг узлов", Theme.StatusGreen, Theme.BrushFromHex("#059669"), 36, 12.5);
            _btnTgPingProbe.Margin = new Thickness(0, 0, 0, 6);
            _btnTgPingProbe.Click += async (s, e) => await ReprobeBestTgRouteAsync();
            tgBtns.Children.Add(_btnTgPingProbe);
            tgStack.Children.Add(tgBtns);

            stack.Children.Add(Theme.CreateCard(tgStack));
            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildNetworkAndProxyPage()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stack = new StackPanel();

            stack.Children.Add(Theme.CreateTitle("Apex Proxy (18080), PAC, Сеть и DNS", 20));
            stack.Children.Add(Theme.CreateSubtitle(
                "User-Mode маршрутизация для Apex Legends, EA App и браузеров, резервный пул прокси, смена DNS и управление hosts."));
            stack.Children.Add(new Border { Height = 10 });

            // User-Mode PAC & Failover Pool Card
            var svcStack = new StackPanel();
            svcStack.Children.Add(Theme.CreateTitle("User-Mode прокси 127.0.0.1:18080 и пул Failover", 15));
            _proxyRouteText = Theme.CreateSubtitle("Маршрут: ожидание");
            _proxyRouteText.Foreground = Theme.AccentBlue;
            _proxyRouteText.Margin = new Thickness(0, 0, 0, 4);
            svcStack.Children.Add(_proxyRouteText);

            _alternativesInfoText = Theme.CreateSubtitle("Альтернативные узлы (авто раз в 1 ч): " + TlsFragmentProxy.LastAlternativesSummary);
            _alternativesInfoText.FontSize = 11.5;
            _alternativesInfoText.Margin = new Thickness(0, 0, 0, 6);
            svcStack.Children.Add(_alternativesInfoText);

            _processStatusText = Theme.CreateSubtitle("Steam: — | Apex: —");
            _processStatusText.Margin = new Thickness(0, 0, 0, 6);
            svcStack.Children.Add(_processStatusText);

            _chkDpiProxy = Theme.CreateCheckBox("Включать User-Mode DPI Proxy (18080) для Apex / EA", _config.EnableUserModeDpiProxy);
            _chkPac = Theme.CreateCheckBox("Системный PAC-маршрут (только выбранные домены)", _config.UseSystemPac);
            _chkDoh = Theme.CreateCheckBox("DoH (1.1.1.1 / dns.google) внутри прокси с ротацией IP", _config.UseDohInProxy);
            _chkSvcApex = Theme.CreateCheckBox("Apex Legends / EA (stryder.respawn.com, ea.com, split.io, vivox.com)", _config.EnableApex);
            _chkSvcYouTube = Theme.CreateCheckBox("YouTube (youtube.com, googlevideo.com, ytimg.com, googleusercontent.com)", _config.EnableYouTube);
            _chkSvcDiscord = Theme.CreateCheckBox("Discord (discord.com, gateway.discord.gg, discordapp.net, discord.media)", _config.EnableDiscord);
            _chkSvcTelegram = Theme.CreateCheckBox("Telegram Web (telegram.org, web.telegram.org, t.me)", _config.EnableTelegram);
            _chkSvcPopular = Theme.CreateCheckBox("Популярные сервисы (Roblox, Twitch, SoundCloud, Rutracker, NNM-Club, 4PDA, Twitter)", _config.EnablePopularSites);
            _chkNovid = Theme.CreateCheckBox("Пропускать заставку Apex (-novid)", _config.SkipIntroVideo);
            _chkDx12 = Theme.CreateCheckBox("Запуск Apex в DirectX 12 (-dx12)", _config.UseDx12);

            svcStack.Children.Add(_chkDpiProxy);
            svcStack.Children.Add(_chkPac);
            svcStack.Children.Add(_chkDoh);
            svcStack.Children.Add(_chkSvcApex);
            svcStack.Children.Add(_chkSvcYouTube);
            svcStack.Children.Add(_chkSvcDiscord);
            svcStack.Children.Add(_chkSvcTelegram);
            svcStack.Children.Add(_chkSvcPopular);
            svcStack.Children.Add(_chkNovid);
            svcStack.Children.Add(_chkDx12);

            var fragRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            var fragLeft = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 6) };
            fragLeft.Children.Add(new TextBlock { Text = "TLS сплит:", Foreground = Theme.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            _cmbFragSize = new ComboBox { MinWidth = 220, Height = 34 };
            _cmbFragSize.Items.Add("2 байта (строгий)");
            _cmbFragSize.Items.Add("3 байта (оптимально)");
            _cmbFragSize.Items.Add("5 байт (быстрый)");
            _cmbFragSize.SelectedIndex = _config.TlsFragmentSize <= 2 ? 0 : (_config.TlsFragmentSize >= 5 ? 2 : 1);
            fragLeft.Children.Add(_cmbFragSize);
            fragRow.Children.Add(fragLeft);

            var fragRight = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            fragRight.Children.Add(new TextBlock { Text = "Доп. аргументы Steam:", Foreground = Theme.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            _txtExtraArgs = Theme.CreateTextBox(_config.ExtraLaunchArgs, 200);
            _txtExtraArgs.Height = 34;
            fragRight.Children.Add(_txtExtraArgs);
            fragRow.Children.Add(fragRight);
            svcStack.Children.Add(fragRow);

            _chkAutoFailover = Theme.CreateCheckBox("Автопереключение (Failover) на пул резервных прокси при сбое", _config.AutoFailover);
            _chkAutoRefreshHourly = Theme.CreateCheckBox("Автоматически проверять и обновлять альтернативные серверы (DoH, CDN, TG) каждый час", _config.AutoRefreshAlternativesHourly);
            _chkUpstream = Theme.CreateCheckBox("Приоритетно использовать указанный внешний SOCKS5 / HTTP прокси", _config.UseUpstreamProxy);
            svcStack.Children.Add(_chkAutoFailover);
            svcStack.Children.Add(_chkAutoRefreshHourly);
            svcStack.Children.Add(_chkUpstream);

            var upGrid = new Grid { Margin = new Thickness(0, 4, 0, 8) };
            for (int i = 0; i < 5; i++)
                upGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _cmbUpstreamType = new ComboBox { Height = 32, Margin = new Thickness(0, 0, 8, 0) };
            _cmbUpstreamType.Items.Add("SOCKS5");
            _cmbUpstreamType.Items.Add("HTTP");
            _cmbUpstreamType.SelectedItem = _config.UpstreamType == "HTTP" ? "HTTP" : "SOCKS5";

            _txtUpstreamHost = Theme.CreateTextBox(_config.UpstreamHost);
            _txtUpstreamHost.Margin = new Thickness(0, 0, 8, 0);
            _txtUpstreamPort = Theme.CreateTextBox(_config.UpstreamPort.ToString());
            _txtUpstreamPort.Margin = new Thickness(0, 0, 8, 0);
            _txtUpstreamUser = Theme.CreateTextBox(_config.UpstreamUser);
            _txtUpstreamUser.Margin = new Thickness(0, 0, 8, 0);
            _txtUpstreamPass = Theme.CreateTextBox(_config.UpstreamPass);

            Grid.SetColumn(_cmbUpstreamType, 0);
            Grid.SetColumn(_txtUpstreamHost, 1);
            Grid.SetColumn(_txtUpstreamPort, 2);
            Grid.SetColumn(_txtUpstreamUser, 3);
            Grid.SetColumn(_txtUpstreamPass, 4);
            upGrid.Children.Add(_cmbUpstreamType);
            upGrid.Children.Add(_txtUpstreamHost);
            upGrid.Children.Add(_txtUpstreamPort);
            upGrid.Children.Add(_txtUpstreamUser);
            upGrid.Children.Add(_txtUpstreamPass);
            svcStack.Children.Add(upGrid);

            svcStack.Children.Add(new TextBlock { Text = "Резервный пул прокси (по одному на строку):", Foreground = Theme.TextSecondary, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 4) });
            _txtFailoverPool = new TextBox
            {
                Text = _config.FailoverProxyList ?? "",
                AcceptsReturn = true,
                MinHeight = 62,
                Height = 62,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Theme.BgInput,
                Foreground = Theme.TextPrimary,
                CaretBrush = Theme.TextPrimary,
                BorderBrush = Theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Padding = new Thickness(8, 5, 8, 5)
            };
            svcStack.Children.Add(_txtFailoverPool);

            var cfgBtnRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var saveCfgBtn = Theme.CreateButton("Сохранить и применить настройки", Theme.AccentDark, Theme.AccentDarkHover, 34, 12.5);
            saveCfgBtn.Margin = new Thickness(0, 0, 10, 6);
            saveCfgBtn.Click += (s, e) => ApplyAndSaveProxySettings();
            var testPoolBtn = Theme.CreateSecondaryButton("Проверить пул прокси", 34);
            testPoolBtn.Margin = new Thickness(0, 0, 10, 6);
            testPoolBtn.Click += async (s, e) => await TestProxyPoolActionAsync();
            _btnRefreshAlternatives = Theme.CreateButton("Обновить альтернативы сейчас", Theme.StatusGreen, Theme.BrushFromHex("#059669"), 34, 12.5);
            _btnRefreshAlternatives.Margin = new Thickness(0, 0, 0, 6);
            _btnRefreshAlternatives.Click += async (s, e) => await RefreshAlternativesNowActionAsync();
            cfgBtnRow.Children.Add(saveCfgBtn);
            cfgBtnRow.Children.Add(testPoolBtn);
            cfgBtnRow.Children.Add(_btnRefreshAlternatives);
            svcStack.Children.Add(cfgBtnRow);

            stack.Children.Add(Theme.CreateCard(svcStack));

            // DNS Card
            var dnsStack = new StackPanel();
            dnsStack.Children.Add(Theme.CreateTitle("Смена DNS и включение DoH (Windows 11)", 15));

            var adapterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
            adapterRow.Children.Add(new TextBlock
            {
                Text = "Активный адаптер:",
                Foreground = Theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            });
            _cmbAdapters = new ComboBox { Width = 280, Height = 32 };
            _cmbAdapters.SelectionChanged += (s, e) => UpdateSelectedAdapterDnsLabel();
            adapterRow.Children.Add(_cmbAdapters);

            var refreshAdaptersBtn = Theme.CreateSecondaryButton("Обновить", 32);
            refreshAdaptersBtn.Margin = new Thickness(8, 0, 0, 0);
            refreshAdaptersBtn.Click += (s, e) => RefreshAdapters();
            adapterRow.Children.Add(refreshAdaptersBtn);
            dnsStack.Children.Add(adapterRow);

            _txtCurrentDns = Theme.CreateSubtitle("Текущие DNS: —");
            _txtCurrentDns.Margin = new Thickness(0, 0, 0, 10);
            dnsStack.Children.Add(_txtCurrentDns);

            var dnsBtns = new WrapPanel();
            AddActionChip(dnsBtns, "Cloudflare 1.1.1.1 (+DoH)", () => ApplyDns("1.1.1.1", "1.0.0.1"), Theme.AccentDark, true);
            AddActionChip(dnsBtns, "Google 8.8.8.8 (+DoH)", () => ApplyDns("8.8.8.8", "8.8.4.4"), Theme.AccentDark, true);
            AddActionChip(dnsBtns, "AdGuard 94.140.14.14 (+DoH)", () => ApplyDns("94.140.14.14", "94.140.15.15"), Theme.BgInput, false);
            AddActionChip(dnsBtns, "Сброс на Авто (DHCP)", () => ApplyDns(null, null), Theme.BgInput, false);
            AddActionChip(dnsBtns, "Очистить кэш DNS", () => NetworkFixerService.FlushDns(), Theme.BgInput, false);
            dnsStack.Children.Add(dnsBtns);
            stack.Children.Add(Theme.CreateCard(dnsStack));

            // Hosts & Windows fixes
            var hostsStack = new StackPanel();
            hostsStack.Children.Add(Theme.CreateTitle("Файл hosts и системные исправления Windows", 15));
            hostsStack.Children.Add(Theme.CreateSubtitle(
                "Закрепление проверенных IP через DoH в hosts, очистка кэшей Steam/EA и исключения Defender."));

            var hostsStatus = new TextBlock
            {
                Text = "Нажмите нужное действие — результат отобразится здесь.",
                Foreground = Theme.TextSecondary,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            };

            Action<WrapPanel, string, Func<Task>, string, Brush, bool> addHostsBtn = (panel, label, work, doneMsg, bg, light) =>
            {
                var btn = CreateChipButton(label, bg, light);
                btn.Click += async (s, e) =>
                {
                    if (!btn.IsEnabled) return;
                    btn.IsEnabled = false;
                    btn.Content = "Выполняется...";
                    hostsStatus.Foreground = Theme.AccentBlue;
                    hostsStatus.Text = "→ Выполняется: " + label + "...";
                    bool ok = false;
                    try
                    {
                        await work();
                        ok = true;
                        hostsStatus.Foreground = Theme.StatusGreen;
                        hostsStatus.Text = "✓ " + doneMsg + " (" + DateTime.Now.ToString("HH:mm:ss") + ")";
                        btn.Content = "✓ Готово";
                    }
                    catch (Exception ex)
                    {
                        LoggerService.Error(ex.Message);
                        hostsStatus.Foreground = Theme.StatusRed;
                        hostsStatus.Text = "✗ Ошибка: " + ex.Message;
                        MessageBox.Show(ex.Message, "ApexConnect", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }

                    if (ok)
                    {
                        try { await Task.Delay(1600); } catch { }
                    }
                    btn.Content = label;
                    btn.IsEnabled = true;
                };
                panel.Children.Add(btn);
            };

            var hostsBtns = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            addHostsBtn(hostsBtns, "Записать DoH IP в hosts",
                () => RunAdminTaskAsync(() => NetworkFixerService.PinCleanIpsToHostsAsync()),
                "Проверенные DoH-маршруты записаны в hosts и DNS-кэш очищен.",
                Theme.StatusGreen, true);
            addHostsBtn(hostsBtns, "Очистить hosts от EA/Respawn",
                () => RunAdminTaskAsync(() => Task.Run(() => NetworkFixerService.CleanHosts())),
                "Файл hosts очищен от записей EA / Respawn / ApexConnect.",
                Theme.BgInput, false);
            addHostsBtn(hostsBtns, "Фикс SCHANNEL (=0)",
                () => RunAdminTaskAsync(() => Task.Run(() => NetworkFixerService.FixSchannelRegistry())),
                "Параметр SCHANNEL\\ManualCredValidation = 0 успешно применён.",
                Theme.BgInput, false);
            addHostsBtn(hostsBtns, "Починить EA Javelin",
                () => { RepairJavelinAction(); return Task.FromResult(0); },
                "Команда запуска/ремонта EA Javelin выполнена.",
                Theme.AccentBlue, true);
            addHostsBtn(hostsBtns, "Исключения Defender (Apex + ApexConnect)",
                () => RunAdminTaskAsync(() => Task.Run(() => NetworkFixerService.AddDefenderExclusion(_steamInfo != null ? _steamInfo.ApexDir : null))),
                "Каталоги Apex Legends и движка добавлены в исключения Защитника Windows.",
                Theme.BgInput, false);
            addHostsBtn(hostsBtns, "Очистить кэш Apex / Steam / EA",
                () => Task.Run(() => NetworkFixerService.ClearSafeCaches()),
                "Безопасные кэши Apex (assets), Steam, EA и DNS очищены (настройки сохранены).",
                Theme.BgInput, false);
            hostsStack.Children.Add(hostsBtns);
            hostsStack.Children.Add(hostsStatus);
            stack.Children.Add(Theme.CreateCard(hostsStack));

            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildSitesPage()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stack = new StackPanel();

            stack.Children.Add(Theme.CreateTitle("База сайтов (Zapret vs VPN) и свои домены", 20));
            stack.Children.Add(Theme.CreateSubtitle(
                "Справочник популярных сервисов: где достаточно встроенного Zapret, где из-за геоблока нужен VPN/Прокси, а какие российские сайты лучше оставить в исключениях."));
            stack.Children.Add(new Border { Height = 10 });

            // User Custom Domains Card
            var userCardStack = new StackPanel();
            userCardStack.Children.Add(Theme.CreateTitle("Мои домены (Zapret и Исключения)", 15));
            userCardStack.Children.Add(Theme.CreateSubtitle(
                "Добавьте любой сайт вручную — он сразу запишется в list-general-user.txt или list-exclude-user.txt и применится к DPI-движку."));

            var addRow = new Grid { Margin = new Thickness(0, 8, 0, 10) };
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _txtCustomDomain = Theme.CreateTextBox("");
            _txtCustomDomain.ToolTip = "Например: rutracker.org или https://example.com";
            _txtCustomDomain.Margin = new Thickness(0, 0, 8, 0);

            var btnAddInclude = Theme.CreateButton("+ В Zapret", Theme.StatusGreen, Theme.BrushFromHex("#059669"), 32, 12.0);
            btnAddInclude.Margin = new Thickness(0, 0, 8, 0);
            btnAddInclude.Click += (s, e) => AddUserDomainFromBox(false);

            var btnAddExclude = Theme.CreateSecondaryButton("+ В исключения", 32);
            btnAddExclude.Click += (s, e) => AddUserDomainFromBox(true);

            Grid.SetColumn(_txtCustomDomain, 0);
            Grid.SetColumn(btnAddInclude, 1);
            Grid.SetColumn(btnAddExclude, 2);
            addRow.Children.Add(_txtCustomDomain);
            addRow.Children.Add(btnAddInclude);
            addRow.Children.Add(btnAddExclude);
            userCardStack.Children.Add(addRow);

            var listsGrid = new Grid();
            listsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            listsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            listsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var incBox = new StackPanel();
            incBox.Children.Add(new TextBlock { Text = "В обходе Zapret (list-general-user.txt):", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.StatusGreen, Margin = new Thickness(0, 0, 0, 4) });
            _userIncludePanel = new StackPanel();
            incBox.Children.Add(_userIncludePanel);

            var excBox = new StackPanel();
            excBox.Children.Add(new TextBlock { Text = "В исключениях (list-exclude-user.txt):", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.TextSecondary, Margin = new Thickness(0, 0, 0, 4) });
            _userExcludePanel = new StackPanel();
            excBox.Children.Add(_userExcludePanel);

            Grid.SetColumn(incBox, 0);
            Grid.SetColumn(excBox, 2);
            listsGrid.Children.Add(incBox);
            listsGrid.Children.Add(excBox);
            userCardStack.Children.Add(listsGrid);
            stack.Children.Add(Theme.CreateCard(userCardStack));

            // Catalog Card
            var catStack = new StackPanel();
            catStack.Children.Add(Theme.CreateTitle("Каталог сайтов (Zapret vs VPN/Прокси)", 15));
            _sitesSummaryText = Theme.CreateSubtitle("Загрузка базы...");
            _sitesSummaryText.Margin = new Thickness(0, 2, 0, 8);
            catStack.Children.Add(_sitesSummaryText);

            var filterRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _txtSiteSearch = Theme.CreateTextBox("");
            _txtSiteSearch.ToolTip = "Поиск по названию, домену или категории (например: youtube, chatgpt, spotify)";
            _txtSiteSearch.Margin = new Thickness(0, 0, 8, 0);
            _txtSiteSearch.TextChanged += (s, e) => RefreshSitesCatalogList();

            var btnAddAllZapret = Theme.CreateButton("Добавить все Zapret-сайты в обход", Theme.AccentBlue, Theme.AccentBlueHover, 32, 12.0);
            btnAddAllZapret.Click += (s, e) =>
            {
                int added = SiteCatalogService.AddAllZapretCatalogDomains();
                ReloadDpiAfterListChange();
                RefreshUserDomainsLists();
                RefreshSitesCatalogList();
                LoggerService.Success(string.Format("База Zapret: добавлено {0} новых доменов в list-general-user.txt.", added));
            };

            Grid.SetColumn(_txtSiteSearch, 0);
            Grid.SetColumn(btnAddAllZapret, 1);
            filterRow.Children.Add(_txtSiteSearch);
            filterRow.Children.Add(btnAddAllZapret);
            catStack.Children.Add(filterRow);

            var chipRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            AddSiteFilterChip(chipRow, "Все сайты", null, Theme.AccentDark);
            AddSiteFilterChip(chipRow, "Работает Zapret", SiteBypassMode.Zapret, Theme.StatusGreen);
            AddSiteFilterChip(chipRow, "Нужен VPN / Прокси", SiteBypassMode.VpnOrProxy, Theme.StatusAmber);
            AddSiteFilterChip(chipRow, "РФ (Исключения)", SiteBypassMode.Direct, Theme.AccentBlue);
            catStack.Children.Add(chipRow);

            _sitesCatalogPanel = new StackPanel();
            catStack.Children.Add(_sitesCatalogPanel);
            stack.Children.Add(Theme.CreateCard(catStack));

            RefreshUserDomainsLists();
            RefreshSitesCatalogList();

            scroll.Content = stack;
            return scroll;
        }

        private void AddSiteFilterChip(WrapPanel panel, string label, SiteBypassMode? mode, SolidColorBrush accent)
        {
            var btn = Theme.CreateButton(label, accent, accent, 28, 11.5);
            btn.Margin = new Thickness(0, 0, 8, 4);
            btn.Click += (s, e) =>
            {
                _siteModeFilter = mode;
                RefreshSitesCatalogList();
            };
            panel.Children.Add(btn);
        }

        private void AddUserDomainFromBox(bool isExclude)
        {
            if (_txtCustomDomain == null) return;
            string raw = (_txtCustomDomain.Text ?? "").Trim();
            string norm = SiteCatalogService.NormalizeDomain(raw);
            if (norm == null)
            {
                MessageBox.Show("Введите корректный домен, например: rutracker.org", "Домены Zapret", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!SiteCatalogService.AddUserDomain(norm, isExclude))
            {
                LoggerService.Warn(string.Format("Не удалось добавить домен '{0}' (возможно, он уже есть или нет доступа к файлу списка).", norm));
                return;
            }
            _txtCustomDomain.Text = "";
            ReloadDpiAfterListChange();
            RefreshUserDomainsLists();
            RefreshSitesCatalogList();
            LoggerService.Success(string.Format("Домен '{0}' добавлен {1}.", norm, isExclude ? "в исключения" : "в обход Zapret"));
        }

        private void ReloadDpiAfterListChange()
        {
            string reason;
            if (!_isSearchingPreset && EmbeddedZapretEngine.IsRunning() && NetworkFixerService.IsAdministrator() && CanStartDpiNow(false, out reason))
            {
                string preset = _config.BuiltInDpiPreset;
                Task.Run(() =>
                {
                    try
                    {
                        string innerReason;
                        if (CanStartDpiNow(false, out innerReason))
                            EmbeddedZapretEngine.Start(preset);
                    }
                    catch { }
                });
            }
        }

        private void RefreshUserDomainsLists()
        {
            if (_userIncludePanel == null || _userExcludePanel == null) return;
            PopulateDomainChips(_userIncludePanel, SiteCatalogService.GetUserIncludeDomains(), false);
            PopulateDomainChips(_userExcludePanel, SiteCatalogService.GetUserExcludeDomains(), true);
        }

        private void PopulateDomainChips(StackPanel panel, List<string> domains, bool isExclude)
        {
            panel.Children.Clear();
            if (domains == null || domains.Count == 0)
            {
                panel.Children.Add(new TextBlock { Text = "Список пуст", FontSize = 11.5, Foreground = Theme.TextMuted });
                return;
            }
            var wrap = new WrapPanel();
            foreach (string d in domains)
            {
                string domain = d;
                var pill = new Border
                {
                    Background = Theme.BgInput,
                    BorderBrush = Theme.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 3, 6, 3),
                    Margin = new Thickness(0, 0, 6, 6)
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new TextBlock { Text = domain, FontSize = 11.5, Foreground = Theme.TextPrimary, VerticalAlignment = VerticalAlignment.Center });
                var delBtn = new Button
                {
                    Content = "×",
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    Foreground = Theme.StatusRed,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(5, 0, 2, 0),
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center
                };
                delBtn.Click += (s, e) =>
                {
                    if (!SiteCatalogService.RemoveUserDomain(domain, isExclude))
                    {
                        LoggerService.Warn("Не удалось удалить домен из списка: " + domain);
                        return;
                    }
                    ReloadDpiAfterListChange();
                    RefreshUserDomainsLists();
                    RefreshSitesCatalogList();
                };
                sp.Children.Add(delBtn);
                pill.Child = sp;
                wrap.Children.Add(pill);
            }
            panel.Children.Add(wrap);
        }

        private void RefreshSitesCatalogList()
        {
            if (_sitesCatalogPanel == null) return;
            _sitesCatalogPanel.Children.Clear();

            SiteCatalogEntry[] catalog = SiteCatalogService.GetCatalog();
            int zCnt = 0, vCnt = 0, dCnt = 0;
            foreach (var c in catalog)
            {
                if (c.Mode == SiteBypassMode.Zapret) zCnt++;
                else if (c.Mode == SiteBypassMode.VpnOrProxy) vCnt++;
                else dCnt++;
            }
            if (_sitesSummaryText != null)
            {
                _sitesSummaryText.Text = string.Format(
                    "Всего в базе: {0} сервисов • Zapret: {1} • Нужен VPN/Прокси: {2} • РФ (прямой): {3}",
                    catalog.Length, zCnt, vCnt, dCnt);
            }

            string q = (_txtSiteSearch != null ? _txtSiteSearch.Text : "") ?? "";
            q = q.Trim().ToLowerInvariant();

            HashSet<string> activeZapret = SiteCatalogService.GetAllActiveZapretDomains();
            HashSet<string> activeExclude = SiteCatalogService.GetAllActiveExcludeDomains();

            int shown = 0;
            foreach (SiteCatalogEntry entry in catalog)
            {
                if (_siteModeFilter.HasValue && entry.Mode != _siteModeFilter.Value)
                    continue;
                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = (entry.Name != null && entry.Name.ToLowerInvariant().Contains(q)) ||
                               (entry.Domain != null && entry.Domain.ToLowerInvariant().Contains(q)) ||
                               (entry.Category != null && entry.Category.ToLowerInvariant().Contains(q)) ||
                               (entry.Note != null && entry.Note.ToLowerInvariant().Contains(q));
                    if (!hit) continue;
                }

                shown++;
                var rowBorder = new Border
                {
                    Background = Theme.BgInput,
                    BorderBrush = Theme.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var infoStack = new StackPanel();
                var titleLine = new StackPanel { Orientation = Orientation.Horizontal };
                titleLine.Children.Add(new TextBlock
                {
                    Text = entry.Name + " (" + entry.Domain + ")",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Theme.TextPrimary
                });
                titleLine.Children.Add(new TextBlock
                {
                    Text = "  •  " + entry.Category,
                    FontSize = 11.5,
                    Foreground = Theme.TextMuted,
                    VerticalAlignment = VerticalAlignment.Center
                });
                infoStack.Children.Add(titleLine);
                infoStack.Children.Add(new TextBlock
                {
                    Text = entry.Note,
                    FontSize = 11.5,
                    Foreground = Theme.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });

                string badgeText = entry.Mode == SiteBypassMode.Zapret
                    ? "ZAPRET"
                    : (entry.Mode == SiteBypassMode.VpnOrProxy ? "НУЖЕН VPN" : "РФ / ПРЯМОЙ");
                Brush badgeColor = entry.Mode == SiteBypassMode.Zapret
                    ? Theme.StatusGreen
                    : (entry.Mode == SiteBypassMode.VpnOrProxy ? Theme.StatusAmber : Theme.AccentBlue);

                var badge = new Border
                {
                    Background = badgeColor,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(8, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = badgeText, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
                };

                UIElement actionEl = new Border { Width = 1 };
                if (entry.Mode == SiteBypassMode.Zapret)
                {
                    bool inList = activeZapret.Contains(entry.Domain);
                    if (inList)
                    {
                        actionEl = new TextBlock { Text = "В обходе ✓", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.StatusGreen, VerticalAlignment = VerticalAlignment.Center };
                    }
                    else
                    {
                        var btn = Theme.CreateButton("+ В Zapret", Theme.StatusGreen, Theme.BrushFromHex("#059669"), 26, 11.0);
                        SiteCatalogEntry captured = entry;
                        btn.Click += (s, e) =>
                        {
                            var toAdd = new List<string> { captured.Domain };
                            if (captured.ExtraDomains != null) toAdd.AddRange(captured.ExtraDomains);
                            if (SiteCatalogService.AddUserDomains(toAdd, false) <= 0)
                            {
                                LoggerService.Warn("Не удалось обновить список доменов для " + captured.Domain);
                                return;
                            }
                            ReloadDpiAfterListChange();
                            RefreshUserDomainsLists();
                            RefreshSitesCatalogList();
                        };
                        actionEl = btn;
                    }
                }
                else if (entry.Mode == SiteBypassMode.Direct)
                {
                    bool inEx = activeExclude.Contains(entry.Domain);
                    if (inEx)
                    {
                        actionEl = new TextBlock { Text = "Исключён ✓", FontSize = 11.5, Foreground = Theme.TextSecondary, VerticalAlignment = VerticalAlignment.Center };
                    }
                    else
                    {
                        var btn = Theme.CreateSecondaryButton("+ В исключения", 26);
                        SiteCatalogEntry captured = entry;
                        btn.Click += (s, e) =>
                        {
                            var toAdd = new List<string> { captured.Domain };
                            if (captured.ExtraDomains != null) toAdd.AddRange(captured.ExtraDomains);
                            if (SiteCatalogService.AddUserDomains(toAdd, true) <= 0)
                            {
                                LoggerService.Warn("Не удалось обновить список исключений для " + captured.Domain);
                                return;
                            }
                            ReloadDpiAfterListChange();
                            RefreshUserDomainsLists();
                            RefreshSitesCatalogList();
                        };
                        actionEl = btn;
                    }
                }
                else
                {
                    actionEl = new TextBlock { Text = "Внешний прокси / VPN", FontSize = 11.0, Foreground = Theme.StatusAmber, VerticalAlignment = VerticalAlignment.Center };
                }

                Grid.SetColumn(infoStack, 0);
                Grid.SetColumn(badge, 1);
                Grid.SetColumn(actionEl, 2);
                grid.Children.Add(infoStack);
                grid.Children.Add(badge);
                grid.Children.Add(actionEl);
                rowBorder.Child = grid;
                _sitesCatalogPanel.Children.Add(rowBorder);
            }

            if (shown == 0)
            {
                _sitesCatalogPanel.Children.Add(new TextBlock { Text = "Ничего не найдено по фильтру.", FontSize = 12, Foreground = Theme.TextMuted });
            }
        }

        private UIElement BuildDiagnosticsPage()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new StackPanel();
            header.Children.Add(Theme.CreateTitle("Диагностика Apex / YouTube / Discord / Telegram", 20));
            header.Children.Add(Theme.CreateSubtitle(
                "Проверьте доступность узлов через встроенный DPI-движок или через User-Mode прокси 18080."));
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            var btnBar = new WrapPanel { Margin = new Thickness(0, 12, 0, 12) };
            var btnDirect = Theme.CreateButton("Проверить (через встроенный DPI)", Theme.AccentDark, Theme.AccentDarkHover, 36, 12.5);
            btnDirect.Margin = new Thickness(0, 0, 10, 4);
            btnDirect.Click += async (s, e) => await RunEndpointDiagnosticsAsync(false);

            var btnProxyTest = Theme.CreateButton("Проверить через Прокси 18080", Theme.StatusGreen, Theme.BrushFromHex("#059669"), 36, 12.5);
            btnProxyTest.Margin = new Thickness(0, 0, 10, 4);
            btnProxyTest.Click += async (s, e) => await RunEndpointDiagnosticsAsync(true);

            var btnScanJavelin = Theme.CreateSecondaryButton("Обновить проверки", 36);
            btnScanJavelin.Margin = new Thickness(0, 0, 10, 4);
            btnScanJavelin.Click += (s, e) => RefreshConflictsList();

            var btnRepairAc = Theme.CreateSecondaryButton("Починить EA Javelin", 36);
            btnRepairAc.Click += (s, e) => RepairJavelinAction();

            btnBar.Children.Add(btnDirect);
            btnBar.Children.Add(btnProxyTest);
            btnBar.Children.Add(btnScanJavelin);
            btnBar.Children.Add(btnRepairAc);
            Grid.SetRow(btnBar, 1);
            grid.Children.Add(btnBar);

            var dg = new DataGrid
            {
                ItemsSource = _endpoints,
                AutoGenerateColumns = false,
                IsReadOnly = true,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                Background = Theme.BgCardSolid,
                Foreground = Theme.TextPrimary,
                RowBackground = Theme.BgGridRow,
                AlternatingRowBackground = Theme.BgGridAltRow,
                BorderBrush = Theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = Theme.BorderSubtle,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                RowHeight = 32,
                FontSize = 12.5
            };
            VirtualizingPanel.SetScrollUnit(dg, ScrollUnit.Pixel);

            var colHeaderStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
            colHeaderStyle.Setters.Add(new Setter(Control.BackgroundProperty, Theme.BgGridHeader));
            colHeaderStyle.Setters.Add(new Setter(Control.ForegroundProperty, Theme.TextSecondary));
            colHeaderStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 8, 8, 8)));
            colHeaderStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            colHeaderStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
            colHeaderStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Theme.BorderSubtle));
            dg.ColumnHeaderStyle = colHeaderStyle;

            var cellStyle = new Style(typeof(DataGridCell));
            cellStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            cellStyle.Setters.Add(new Setter(Control.ForegroundProperty, Theme.TextPrimary));
            cellStyle.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
            var cellSel = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
            cellSel.Setters.Add(new Setter(Control.BackgroundProperty, Theme.ComboSelected));
            cellSel.Setters.Add(new Setter(Control.ForegroundProperty, Theme.TextPrimary));
            cellStyle.Triggers.Add(cellSel);
            dg.CellStyle = cellStyle;

            var cellTextStyle = new Style(typeof(TextBlock));
            cellTextStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(8, 0, 8, 0)));
            cellTextStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            cellTextStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));

            dg.Columns.Add(new DataGridTextColumn { Header = "Узел", Binding = new Binding("Host"), MinWidth = 185, Width = 220, ElementStyle = cellTextStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Назначение", Binding = new Binding("Role"), MinWidth = 185, Width = 225, ElementStyle = cellTextStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Сист. DNS", Binding = new Binding("SystemDns"), MinWidth = 110, Width = 122, ElementStyle = cellTextStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "DoH DNS", Binding = new Binding("DohDns"), MinWidth = 110, Width = 122, ElementStyle = cellTextStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Задержка", Binding = new Binding("Latency"), MinWidth = 120, Width = 142, ElementStyle = cellTextStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Статус", Binding = new Binding("StatusText"), MinWidth = 120, Width = 136, ElementStyle = cellTextStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Детали", Binding = new Binding("Details"), MinWidth = 340, Width = DataGridLength.Auto, ElementStyle = cellTextStyle });

            Grid.SetRow(dg, 2);
            grid.Children.Add(dg);

            var confCardContent = new StackPanel();
            confCardContent.Children.Add(Theme.CreateTitle("Системные проверки", 14.5));
            _conflictsListPanel = new StackPanel();
            confCardContent.Children.Add(_conflictsListPanel);
            var confCard = Theme.CreateCard(confCardContent, new Thickness(0, 12, 0, 0), new Thickness(14));
            Grid.SetRow(confCard, 3);
            grid.Children.Add(confCard);

            return grid;
        }

        private UIElement BuildLogsPage()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var title = Theme.CreateTitle("Журнал операций ApexConnect", 20);
            Grid.SetRow(title, 0);
            grid.Children.Add(title);

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 12) };
            var copyBtn = Theme.CreateButton("Копировать журнал", Theme.AccentDark, Theme.AccentDarkHover, 34, 12.5);
            copyBtn.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(_txtLogConsole.Text ?? "");
                    LoggerService.Info("Журнал скопирован в буфер обмена.");
                }
                catch (Exception ex)
                {
                    LoggerService.Warn("Не удалось скопировать журнал в буфер обмена: " + ex.Message);
                }
            };
            var openBtn = Theme.CreateSecondaryButton("Открыть файл лога", 34);
            openBtn.Margin = new Thickness(8, 0, 0, 0);
            openBtn.Click += (s, e) =>
            {
                try
                {
                    string path = LoggerService.GetLogFilePath();
                    if (File.Exists(path))
                    {
                        using (Process p = Process.Start("notepad.exe", path)) { }
                    }
                    else
                    {
                        LoggerService.Info("Файл журнала ещё не создан на диске.");
                    }
                }
                catch (Exception ex)
                {
                    LoggerService.Warn("Не удалось открыть файл лога: " + ex.Message);
                }
            };
            var openDirBtn = Theme.CreateSecondaryButton("Папка данных", 34);
            openDirBtn.Margin = new Thickness(8, 0, 0, 0);
            openDirBtn.Click += (s, e) =>
            {
                try
                {
                    string dir = LauncherService.GetDataDirectory();
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    using (Process p = Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = "\"" + dir + "\"", UseShellExecute = true })) { }
                }
                catch (Exception ex)
                {
                    LoggerService.Warn("Не удалось открыть папку данных: " + ex.Message);
                }
            };
            var clearLogBtn = Theme.CreateSecondaryButton("Очистить экран", 34);
            clearLogBtn.Margin = new Thickness(8, 0, 0, 0);
            clearLogBtn.Click += (s, e) =>
            {
                if (_txtLogConsole != null) _txtLogConsole.Clear();
            };
            bar.Children.Add(copyBtn);
            bar.Children.Add(openBtn);
            bar.Children.Add(openDirBtn);
            bar.Children.Add(clearLogBtn);
            Grid.SetRow(bar, 1);
            grid.Children.Add(bar);

            _txtLogConsole = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Brushes.Transparent,
                Foreground = Theme.TextPrimary,
                BorderThickness = new Thickness(0),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Padding = new Thickness(12)
            };
            var logWrap = Theme.CreateCard(_txtLogConsole, new Thickness(0), new Thickness(2));
            Grid.SetRow(logWrap, 2);
            grid.Children.Add(logWrap);

            return grid;
        }

        private UIElement BuildSettingsPage()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stack = new StackPanel();

            stack.Children.Add(Theme.CreateTitle("Настройки, автозапуск и внешний вид", 20));
            stack.Children.Add(Theme.CreateSubtitle(
                "Управляйте автозапуском с Windows, работой в системном трее и размером шрифта. Всё отключается и включается в один клик."));
            stack.Children.Add(new Border { Height = 10 });

            // Card 0: Autostart & Tray (KoalaClash green toggles)
            var sysCardStack = new StackPanel();
            _chkAutoStart = Theme.CreateCheckBox("Автозапуск вместе с Windows (тихий запуск в трей без окна UAC)", _config.AutoStartWithWindows);
            _chkAutoStart.Click += (s, e) =>
            {
                bool on = _chkAutoStart.IsChecked == true;
                _config.AutoStartWithWindows = on;
                LauncherService.ApplyWindowsAutostart(on);
                LauncherService.SaveConfig(_config);
                LoggerService.Info(on ? "Автозапуск с Windows включён." : "Автозапуск с Windows отключён.");
            };

            _chkMinimizeToTray = Theme.CreateCheckBox("Сворачивать в системный трей при нажатии ✕ (работать в фоне)", _config.MinimizeToTrayOnClose);
            _chkMinimizeToTray.Click += (s, e) =>
            {
                _config.MinimizeToTrayOnClose = _chkMinimizeToTray.IsChecked == true;
                LauncherService.SaveConfig(_config);
            };

            _chkStartMinimized = Theme.CreateCheckBox("Всегда запускать свёрнутым в трей (даже при открытии вручную)", _config.StartMinimizedToTray);
            _chkStartMinimized.Click += (s, e) =>
            {
                _config.StartMinimizedToTray = _chkStartMinimized.IsChecked == true;
                LauncherService.SaveConfig(_config);
            };

            sysCardStack.Children.Add(_chkAutoStart);
            sysCardStack.Children.Add(new Border { Height = 1, Background = Theme.BorderSubtle, Margin = new Thickness(0, 4, 0, 4) });
            sysCardStack.Children.Add(_chkMinimizeToTray);
            sysCardStack.Children.Add(new Border { Height = 1, Background = Theme.BorderSubtle, Margin = new Thickness(0, 4, 0, 4) });
            sysCardStack.Children.Add(_chkStartMinimized);
            stack.Children.Add(Theme.CreateCard(sysCardStack));

            // Card 1: Font size + family (KoalaClash grouped rows style)
            var fontCardStack = new StackPanel();

            // Row 1: Font Size Slider + Buttons
            var sizeRow = new Grid { Margin = new Thickness(0, 4, 0, 8) };
            sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sizeLabel = new TextBlock
            {
                Text = "Размер шрифта",
                FontSize = 14,
                FontWeight = FontWeights.Medium,
                Foreground = Theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeLabel, 0);
            sizeRow.Children.Add(sizeLabel);

            double initSize = (_config.UiFontSize >= 10 && _config.UiFontSize <= 18) ? _config.UiFontSize : 13.5;

            var sliderPanel = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 0) };
            sliderPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sliderPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sliderPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btnDec = Theme.CreateSecondaryButton("A−", 30);
            btnDec.Padding = new Thickness(10, 0, 10, 0);
            btnDec.Click += (s, e) => SetFontSizeLive(_fontSizeSlider.Value - 0.5);
            Grid.SetColumn(btnDec, 0);
            sliderPanel.Children.Add(btnDec);

            _fontSizeSlider = new Slider
            {
                Minimum = 10.0,
                Maximum = 18.0,
                TickFrequency = 0.5,
                IsSnapToTickEnabled = true,
                Value = initSize,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 12, 0)
            };
            _fontSizeSlider.ValueChanged += (s, e) =>
            {
                if (_isUpdatingFontControls) return;
                SetFontSizeLive(_fontSizeSlider.Value);
            };
            Grid.SetColumn(_fontSizeSlider, 1);
            sliderPanel.Children.Add(_fontSizeSlider);

            var btnInc = Theme.CreateSecondaryButton("A+", 30);
            btnInc.Padding = new Thickness(10, 0, 10, 0);
            btnInc.Click += (s, e) => SetFontSizeLive(_fontSizeSlider.Value + 0.5);
            Grid.SetColumn(btnInc, 2);
            sliderPanel.Children.Add(btnInc);

            Grid.SetColumn(sliderPanel, 1);
            sizeRow.Children.Add(sliderPanel);

            var rightSizePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _fontSizeValueText = new TextBlock
            {
                Text = string.Format("{0:0.0} px", initSize),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.TextPrimary,
                Width = 60,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            var btnResetFont = Theme.CreateSecondaryButton("Сброс", 30);
            btnResetFont.Click += (s, e) => SetFontSizeLive(13.5);
            rightSizePanel.Children.Add(_fontSizeValueText);
            rightSizePanel.Children.Add(btnResetFont);
            Grid.SetColumn(rightSizePanel, 2);
            sizeRow.Children.Add(rightSizePanel);

            fontCardStack.Children.Add(sizeRow);
            fontCardStack.Children.Add(new Border { Height = 1, Background = Theme.BorderSubtle, Margin = new Thickness(0, 8, 0, 12) });

            // Row 2: Quick Size Presets
            var presetRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var presetLabel = new TextBlock
            {
                Text = "Быстрые пресеты",
                FontSize = 14,
                FontWeight = FontWeights.Medium,
                Foreground = Theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(presetLabel, 0);
            presetRow.Children.Add(presetLabel);

            var presetChips = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            AddFontPresetChip(presetChips, "Компактный (11.5)", 11.5);
            AddFontPresetChip(presetChips, "Стандарт (13.5)", 13.5);
            AddFontPresetChip(presetChips, "Средний (15.0)", 15.0);
            AddFontPresetChip(presetChips, "Крупный (17.0)", 17.0);
            Grid.SetColumn(presetChips, 1);
            presetRow.Children.Add(presetChips);

            fontCardStack.Children.Add(presetRow);
            fontCardStack.Children.Add(new Border { Height = 1, Background = Theme.BorderSubtle, Margin = new Thickness(0, 10, 0, 12) });

            // Row 3: Font Family Picker
            var familyRow = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            familyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            familyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var famLabel = new TextBlock
            {
                Text = "Шрифт интерфейса",
                FontSize = 14,
                FontWeight = FontWeights.Medium,
                Foreground = Theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(famLabel, 0);
            familyRow.Children.Add(famLabel);

            _cmbUiFontFamily = new ComboBox { Width = 260, Height = 34, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (string f in SupportedUiFonts)
                _cmbUiFontFamily.Items.Add(f);
            string curFam = NormalizeUiFontFamily(_config.UiFontFamily);
            int famIdx = Array.FindIndex(SupportedUiFonts, x => x.Equals(curFam, StringComparison.OrdinalIgnoreCase));
            _cmbUiFontFamily.SelectedIndex = famIdx >= 0 ? famIdx : 0;
            _cmbUiFontFamily.SelectionChanged += (s, e) =>
            {
                if (_isUpdatingFontControls) return;
                string selected = _cmbUiFontFamily.SelectedItem as string;
                if (!string.IsNullOrWhiteSpace(selected))
                {
                    _config.UiFontFamily = selected;
                    ApplyUiTypography(_config.UiFontSize, _config.UiFontFamily);
                    LauncherService.SaveConfig(_config);
                }
            };
            Grid.SetColumn(_cmbUiFontFamily, 1);
            familyRow.Children.Add(_cmbUiFontFamily);
            fontCardStack.Children.Add(familyRow);

            stack.Children.Add(Theme.CreateCard(fontCardStack));

            // Card 1.5: Light / Dark Theme Switcher
            var themeCardStack = new StackPanel();
            themeCardStack.Children.Add(Theme.CreateTitle("Тема оформления", 15));
            themeCardStack.Children.Add(Theme.CreateSubtitle(
                "Переключение между светлой (Light Glass) и тёмной (Dark Glass) темами интерфейса с сохранением в настройках."));
            themeCardStack.Children.Add(new Border { Height = 1, Background = Theme.BorderSubtle, Margin = new Thickness(0, 8, 0, 10) });

            _chkDarkTheme = Theme.CreateCheckBox("Тёмная тема оформления (Dark Glass)", _config.UiDarkTheme);
            _chkDarkTheme.Checked += (s, e) => ApplyDarkThemeLive(true);
            _chkDarkTheme.Unchecked += (s, e) => ApplyDarkThemeLive(false);
            themeCardStack.Children.Add(_chkDarkTheme);

            var themeChips = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            AddActionChip(themeChips, "Светлая тема (Light)", () => ApplyDarkThemeLive(false), !_config.UiDarkTheme ? Theme.AccentDark : Theme.BgInput, !_config.UiDarkTheme);
            AddActionChip(themeChips, "Тёмная тема (Dark)", () => ApplyDarkThemeLive(true), _config.UiDarkTheme ? Theme.AccentDark : Theme.BgInput, _config.UiDarkTheme);
            themeCardStack.Children.Add(themeChips);
            stack.Children.Add(Theme.CreateCard(themeCardStack));

            // Card 2: Quick Navigation Links (like KoalaClash expandable sections)
            var linksCard = new StackPanel();
            linksCard.Children.Add(Theme.CreateTitle("Быстрый переход к разделам", 15));
            linksCard.Children.Add(new Border { Height = 1, Background = Theme.BorderSubtle, Margin = new Thickness(0, 6, 0, 10) });

            var navRow = new WrapPanel();
            AddActionChip(navRow, "Встроенный DPI (Discord / YT)", () => NavigateTo("dpi"), Theme.BgInput, false);
            AddActionChip(navRow, "Telegram (1443 + CF)", () => NavigateTo("tg"), Theme.BgInput, false);
            AddActionChip(navRow, "Apex Proxy, PAC и DNS", () => NavigateTo("net"), Theme.BgInput, false);
            AddActionChip(navRow, "Диагностика узлов", () => NavigateTo("diag"), Theme.BgInput, false);
            AddActionChip(navRow, "Журнал работы", () => NavigateTo("logs"), Theme.BgInput, false);
            AddAsyncActionChip(navRow, "Проверить обновления (v" + UpdateService.DisplayVersion + ")", () => CheckForUpdatesManualAsync(), Theme.AccentBlue, true);
            AddActionChip(navRow, "Сбросить настройки", () => ResetAllSettingsAction(), Theme.StatusRed, true);
            linksCard.Children.Add(navRow);

            stack.Children.Add(Theme.CreateCard(linksCard));

            // Card 3: Open Source, Credits & Licenses
            var licCard = new StackPanel();
            licCard.Children.Add(Theme.CreateTitle("Открытый код, авторы и лицензии", 15));
            licCard.Children.Add(Theme.CreateSubtitle(
                "ApexConnect — открытое ПО под лицензией MIT. В работе используются компоненты и наработки проектов: " +
                "Flowseal/zapret-discord-youtube (MIT), Flowseal/tg-ws-proxy (MIT), bol-van/zapret (MIT), basil00/WinDivert (LGPL-3.0 / GPL-2.0) и Cygwin (GPL-3.0 + exception)."));
            licCard.Children.Add(new Border { Height = 1, Background = Theme.BorderSubtle, Margin = new Thickness(0, 6, 0, 10) });

            var licRow = new WrapPanel();
            AddActionChip(licRow, "GitHub: ApexConnect (MIT)", () => OpenExternalUrl("https://github.com/nequb1/ApexConnect"), Theme.AccentDark, true);
            AddActionChip(licRow, "Flowseal/zapret-discord-youtube", () => OpenExternalUrl("https://github.com/Flowseal/zapret-discord-youtube"), Theme.BgInput, false);
            AddActionChip(licRow, "Flowseal/tg-ws-proxy", () => OpenExternalUrl("https://github.com/Flowseal/tg-ws-proxy"), Theme.BgInput, false);
            AddActionChip(licRow, "bol-van/zapret", () => OpenExternalUrl("https://github.com/bol-van/zapret"), Theme.BgInput, false);
            AddActionChip(licRow, "basil00/WinDivert", () => OpenExternalUrl("https://github.com/basil00/WinDivert"), Theme.BgInput, false);
            licCard.Children.Add(licRow);
            stack.Children.Add(Theme.CreateCard(licCard));

            scroll.Content = stack;
            return scroll;
        }

        private static void OpenExternalUrl(string url)
        {
            try
            {
                using (Process p = Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true })) { }
            }
            catch { }
        }

        private void AddFontPresetChip(WrapPanel panel, string label, double size)
        {
            var btn = Theme.CreateSecondaryButton(label, 32);
            btn.Margin = new Thickness(0, 0, 8, 6);
            btn.Click += (s, e) => SetFontSizeLive(size);
            panel.Children.Add(btn);
        }

        private void SetFontSizeLive(double newSize)
        {
            double clamped = Math.Max(10.0, Math.Min(18.0, Math.Round(newSize * 2.0) / 2.0));
            _config.UiFontSize = clamped;
            _isUpdatingFontControls = true;
            try
            {
                if (_fontSizeSlider != null) _fontSizeSlider.Value = clamped;
                if (_fontSizeValueText != null) _fontSizeValueText.Text = string.Format("{0:0.0} px", clamped);
            }
            finally
            {
                _isUpdatingFontControls = false;
            }
            ApplyUiTypography(_config.UiFontSize, _config.UiFontFamily);
            LauncherService.SaveConfig(_config);
        }

        private void CaptureAndApplyInitialTypography()
        {
            CaptureBaseFontSizesRecursive(Content as DependencyObject);
            foreach (UIElement page in _pages.Values)
                CaptureBaseFontSizesRecursive(page);

            double size = (_config.UiFontSize >= 10.0 && _config.UiFontSize <= 18.0) ? _config.UiFontSize : 13.5;
            string fam = string.IsNullOrWhiteSpace(_config.UiFontFamily) ? "Segoe UI Variable Text" : _config.UiFontFamily;
            ApplyUiTypography(size, fam);
        }

        private void CaptureBaseFontSizesRecursive(DependencyObject obj)
        {
            if (obj == null) return;

            var tb = obj as TextBlock;
            if (tb != null && !_baseFontSizes.ContainsKey(tb))
            {
                _baseFontSizes[tb] = tb.FontSize;
            }
            else
            {
                var ctrl = obj as Control;
                if (ctrl != null && !_baseFontSizes.ContainsKey(ctrl))
                    _baseFontSizes[ctrl] = ctrl.FontSize;
            }

            var dec = obj as Decorator;
            if (dec != null)
            {
                CaptureBaseFontSizesRecursive(dec.Child);
                return;
            }

            var panel = obj as Panel;
            if (panel != null)
            {
                foreach (UIElement child in panel.Children)
                    CaptureBaseFontSizesRecursive(child);
                return;
            }

            var cc = obj as ContentControl;
            if (cc != null)
            {
                var contentDep = cc.Content as DependencyObject;
                if (contentDep != null)
                    CaptureBaseFontSizesRecursive(contentDep);
                return;
            }

            var ic = obj as ItemsControl;
            if (ic != null)
            {
                foreach (object item in ic.Items)
                {
                    var itemDep = item as DependencyObject;
                    if (itemDep != null)
                        CaptureBaseFontSizesRecursive(itemDep);
                }
            }
        }

        private void ApplyUiTypography(double targetBaseSize, string fontFamilyName)
        {
            double clamped = (targetBaseSize >= 10.0 && targetBaseSize <= 18.0) ? targetBaseSize : 13.5;
            double scale = clamped / 13.5;
            string famStr = string.IsNullOrWhiteSpace(fontFamilyName) ? "Segoe UI Variable Text" : fontFamilyName;
            var family = new FontFamily(famStr + ", Segoe UI");

            try { FontFamily = family; } catch { }

            foreach (var kv in _baseFontSizes)
            {
                double scaled = Math.Max(9.0, Math.Round(kv.Value * scale, 1));
                var tb = kv.Key as TextBlock;
                if (tb != null)
                {
                    tb.FontSize = scaled;
                    if (tb.FontFamily == null || tb.FontFamily.Source.IndexOf("Consolas", StringComparison.OrdinalIgnoreCase) < 0)
                        tb.FontFamily = family;
                    continue;
                }

                var ctrl = kv.Key as Control;
                if (ctrl != null)
                {
                    ctrl.FontSize = scaled;
                    if (ctrl.FontFamily == null || ctrl.FontFamily.Source.IndexOf("Consolas", StringComparison.OrdinalIgnoreCase) < 0)
                        ctrl.FontFamily = family;
                    var dg = ctrl as DataGrid;
                    if (dg != null)
                        dg.RowHeight = Math.Max(26, Math.Round(32 * scale));
                }
            }
        }

        private Button CreateChipButton(string text, Brush bg, bool lightText)
        {
            var sb = bg as SolidColorBrush;
            var btn = (sb != null && lightText)
                ? Theme.CreateButton(text, sb, Theme.AccentDarkHover, 34, 12, true)
                : Theme.CreateSecondaryButton(text, 34);
            btn.Margin = new Thickness(0, 0, 8, 8);
            return btn;
        }

        private void AddActionChip(WrapPanel panel, string text, Action onClick, Brush bg, bool lightText)
        {
            var btn = CreateChipButton(text, bg, lightText);
            btn.Click += (s, e) =>
            {
                try { onClick(); }
                catch (Exception ex)
                {
                    LoggerService.Error(ex.Message);
                    MessageBox.Show(ex.Message, "ApexConnect", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            panel.Children.Add(btn);
        }

        private void AddAsyncActionChip(WrapPanel panel, string text, Func<Task> onClick, Brush bg, bool lightText)
        {
            var btn = CreateChipButton(text, bg, lightText);
            btn.Click += async (s, e) =>
            {
                try { await onClick(); }
                catch (Exception ex)
                {
                    LoggerService.Error(ex.Message);
                    MessageBox.Show(ex.Message, "ApexConnect", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            panel.Children.Add(btn);
        }

        private void SubscribeEvents()
        {
            _logHandler = line =>
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                    return;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_txtLogConsole != null && !Dispatcher.HasShutdownStarted)
                    {
                        string current = _txtLogConsole.Text ?? "";
                        if (current.Length > 40000)
                        {
                            int cut = current.IndexOf('\n', current.Length - 20000);
                            _txtLogConsole.Text = (cut > 0 && cut + 1 < current.Length)
                                ? current.Substring(cut + 1)
                                : current.Substring(current.Length - 20000);
                        }
                        _txtLogConsole.AppendText(line + Environment.NewLine);
                        _txtLogConsole.ScrollToEnd();
                    }
                }));
            };
            LoggerService.OnLog += _logHandler;
        }

        private void Initialize()
        {
            LoggerService.Info("ApexConnect запущен (полностью автономный режим — все модули стартуют автоматически).");
            RefreshSteamAndApexInfo();
            RefreshAdapters();

            try
            {
                string selfExe = Assembly.GetExecutingAssembly().Location ?? "";
                bool isTestBuildPath = selfExe.IndexOf(@"\ApexConnect\build\", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isTestBuildPath && _config.AutoStartWithWindows)
                    Task.Run(() => LauncherService.ApplyWindowsAutostart(true));

                LauncherService.EnsureDiscordSkipHostUpdate();
                NetworkFixerService.ApplyBrowserQuicPolicy(_config.DisableBrowserQuic);
                EmbeddedZapretEngine.SetYoutubeWsMode(_config.YoutubeWsMode);
                EmbeddedZapretEngine.SetGameFilterUdp(_config.EnableGameFilterUdp);

                if (NetworkFixerService.IsAdministrator())
                {
                    NetworkFixerService.EnsureSchannelFixedSilently();
                    Task.Run(() => { try { NetworkFixerService.FlushDns(); } catch { } });
                }

                bool blockDpiByApex = _config.AutoPauseZapretForApex && EmbeddedZapretEngine.IsApexRunning();
                if (blockDpiByApex && _config.EnableBuiltInDpiEngine)
                    _dpiPausedByApex = true;
                if (!blockDpiByApex && _config.EnableBuiltInDpiEngine && !EmbeddedZapretEngine.IsRunning())
                {
                    try { EmbeddedZapretEngine.Start(_config.BuiltInDpiPreset); }
                    catch (Exception dex) { LoggerService.Warn("Запуск встроенного DPI-движка: " + dex.Message); }
                }

                if (_config.EnableUserModeDpiProxy && !_proxy.IsRunning)
                    _proxy.Start(_config);
                else
                    _proxy.RefreshPacIfRunning(_config);

                if (_config.EnableTgWsProxy && !_tgWs.IsRunning)
                    _tgWs.Start(_config);

                if (!blockDpiByApex && _config.EnableBuiltInDpiEngine && _config.AutoSwitchDpiPreset && NetworkFixerService.IsAdministrator())
                {
                    Task unusedStartup = RunStartupDpiVerifyAndAutoSwitchAsync();
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Автозапуск сервисов: " + ex.Message);
            }

            RefreshConflictsList();
            RefreshLiveStatuses();
            Task unusedUpdateCheck = CheckForUpdatesSilentlyAsync();
        }

        private async Task CheckForUpdatesSilentlyAsync()
        {
            CancellationToken ct = _shutdownCts.Token;
            try
            {
                await Task.Delay(3000, ct).ConfigureAwait(false);
                var res = await UpdateService.CheckForUpdateAsync(_config.UpdateRepoSlug, ct).ConfigureAwait(false);
                if (res != null && res.HasUpdate)
                {
                    _pendingUpdate = res;
                    LoggerService.Success(string.Format("Доступно обновление ApexConnect v{0}! Нажмите «Обнова v{0}» в верхней панели.", res.LatestVersion));
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (_topUpdateBtn != null)
                        {
                            _topUpdateBtn.Content = "Обнова v" + res.LatestVersion;
                            _topUpdateBtn.Visibility = Visibility.Visible;
                        }
                    });
                }
            }
            catch { }
        }

        private async Task CheckForUpdatesManualAsync()
        {
            var res = await UpdateService.CheckForUpdateAsync(_config.UpdateRepoSlug, CancellationToken.None);
            if (res == null || !string.IsNullOrEmpty(res.Error))
            {
                string err = res != null && !string.IsNullOrEmpty(res.Error) ? res.Error : "нет ответа";
                MessageBox.Show("Не удалось проверить обновления: " + err, "Обновление ApexConnect", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!res.HasUpdate)
            {
                MessageBox.Show(string.Format("У вас уже установлена последняя версия (v{0}).", UpdateService.DisplayVersion), "Обновление ApexConnect", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _pendingUpdate = res;
            if (_topUpdateBtn != null)
            {
                _topUpdateBtn.Content = "Обнова v" + res.LatestVersion;
                _topUpdateBtn.Visibility = Visibility.Visible;
            }
            await PromptAndApplyUpdateAsync();
        }

        private async Task PromptAndApplyUpdateAsync()
        {
            if (_isApplyingUpdate || _pendingUpdate == null || !_pendingUpdate.HasUpdate) return;

            string notes = string.IsNullOrWhiteSpace(_pendingUpdate.ReleaseNotes)
                ? ""
                : ("\n\nЧто нового:\n" + _pendingUpdate.ReleaseNotes.Trim());
            var ans = MessageBox.Show(
                string.Format("Доступна новая версия ApexConnect v{0} (сейчас v{1}).\nСкачать и установить обновление прямо сейчас?{2}",
                    _pendingUpdate.LatestVersion, UpdateService.DisplayVersion, notes),
                "Обновление ApexConnect",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) return;

            _isApplyingUpdate = true;
            try
            {
                await UpdateService.DownloadAndScheduleInstallAsync(
                    _pendingUpdate.DownloadUrl,
                    _pendingUpdate.IsInstallerAsset,
                    pct => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_topUpdateBtn != null) _topUpdateBtn.Content = string.Format("Загрузка {0}%", pct);
                    })),
                    _shutdownCts.Token);

                LoggerService.Success("Обновление скачано — перезапуск ApexConnect...");
                ForceExit();
            }
            catch (Exception ex)
            {
                _isApplyingUpdate = false;
                if (_topUpdateBtn != null) _topUpdateBtn.Content = "Обнова v" + _pendingUpdate.LatestVersion;
                LoggerService.Error("Ошибка обновления: " + ex.Message);
                MessageBox.Show("Не удалось установить обновление: " + ex.Message, "Обновление ApexConnect", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void RefreshSteamAndApexInfo()
        {
            _steamInfo = SteamDetectorService.Detect();
            _steamSummaryText.Text = _steamInfo.SteamFound
                ? (_steamInfo.ApexFound
                    ? string.Format("Steam и Apex Legends найдены • {0}", _steamInfo.ApexDir)
                    : string.Format("Steam найден ({0}), но папка Apex Legends не обнаружена.", _steamInfo.SteamExePath))
                : "Steam не найден автоматически. Убедитесь, что клиент установлен.";

            bool steamUp = _steamInfo.IsSteamRunning;
            bool apexUp = _steamInfo.IsApexRunning;
            _cachedSteamUp = steamUp;
            _cachedApexUp = apexUp;
            _lastProcPollUtc = DateTime.UtcNow;
            string javelinTag = !string.IsNullOrEmpty(_steamInfo.JavelinInstallerPath) ? "EA Javelin готов" : "EA Javelin через Steam";
            _javelinSummaryText.Text = string.Format("Steam: {0}  •  Apex: {1}  •  {2}",
                steamUp ? "ВКЛ" : "выкл",
                apexUp ? "В ИГРЕ" : "выкл",
                javelinTag);
        }

        private void RefreshAdapters()
        {
            var adapters = NetworkFixerService.GetActiveAdapters();
            _cmbAdapters.ItemsSource = adapters;
            _cmbAdapters.DisplayMemberPath = "Name";
            if (adapters.Count > 0)
                _cmbAdapters.SelectedIndex = 0;
            UpdateSelectedAdapterDnsLabel();
        }

        private void UpdateSelectedAdapterDnsLabel()
        {
            var nic = _cmbAdapters.SelectedItem as NetworkAdapterInfo;
            if (nic != null)
                _txtCurrentDns.Text = string.Format("Текущие DNS ({0}): {1}", nic.Description, nic.CurrentDns);
            else
                _txtCurrentDns.Text = "Текущие DNS: не выбрано";
        }

        private int _conflictsScanGen;

        private void RefreshConflictsList()
        {
            if (_conflictsListPanel == null)
                return;

            int gen = System.Threading.Interlocked.Increment(ref _conflictsScanGen);
            bool autoPause = _config.AutoPauseZapretForApex;

            Task.Run(() =>
            {
                try { return DiagnosticsService.ScanJavelinAndSystemConflicts(); }
                catch { return new List<ConflictItem>(); }
            }).ContinueWith(t =>
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                    return;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (gen != System.Threading.Volatile.Read(ref _conflictsScanGen) || _conflictsListPanel == null)
                        return;

                    var scanned = (t.IsFaulted || t.Result == null)
                        ? new List<ConflictItem>()
                        : t.Result;
                    ApplyConflictsToPanel(scanned, autoPause);
                }));
            });
        }

        private void ApplyConflictsToPanel(List<ConflictItem> conflicts, bool autoPause)
        {
            _conflictsListPanel.Children.Clear();

            if (!autoPause)
            {
                conflicts = conflicts.Where(c =>
                    !((c.TargetId != null && c.TargetId.IndexOf("WinDivert", StringComparison.OrdinalIgnoreCase) >= 0) ||
                      string.Equals(c.TargetId, "winws", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(c.TargetId, "zapret", StringComparison.OrdinalIgnoreCase))
                ).ToList();
            }

            double uiScale = ((_config.UiFontSize >= 10.0 && _config.UiFontSize <= 18.0) ? _config.UiFontSize : 13.5) / 13.5;
            if (conflicts.Count == 0)
            {
                _conflictsListPanel.Children.Add(new TextBlock
                {
                    Text = "Конфликтов и системных проблем не обнаружено — встроенный DPI-движок работает в штатном режиме.",
                    Foreground = Theme.StatusGreen,
                    FontSize = Math.Round(12.5 * uiScale, 1),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
                return;
            }

            foreach (var c in conflicts)
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel();
                info.Children.Add(new TextBlock
                {
                    Text = string.Format("[{0}] {1}", c.Severity, c.Name),
                    Foreground = c.Severity == "Critical" ? Theme.StatusRed : (c.Severity == "Info" ? Theme.AccentBlue : Theme.StatusAmber),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = Math.Round(12.5 * uiScale, 1),
                    TextWrapping = TextWrapping.Wrap
                });
                info.Children.Add(new TextBlock
                {
                    Text = c.Description,
                    Foreground = Theme.TextSecondary,
                    FontSize = Math.Round(11.5 * uiScale, 1),
                    TextWrapping = TextWrapping.Wrap
                });
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                if (c.CanAutoFix)
                {
                    var fixBtn = Theme.CreateSecondaryButton("Исправить", 28);
                    fixBtn.Margin = new Thickness(10, 0, 0, 0);
                    ConflictItem captured = c;
                    fixBtn.Click += (s, e) => RunAdminSync(() =>
                    {
                        NetworkFixerService.FixConflict(captured);
                        RefreshConflictsList();
                    });
                    Grid.SetColumn(fixBtn, 1);
                    row.Children.Add(fixBtn);
                }

                _conflictsListPanel.Children.Add(row);
            }
        }

        private async Task RunEndpointDiagnosticsAsync(bool viaProxy)
        {
            if (_isRunningDiagnostics) return;
            _isRunningDiagnostics = true;
            try
            {
                SyncConfigFromUi();
                int? proxyPort = null;
                if (viaProxy)
                {
                    if (!_proxy.IsRunning)
                        _proxy.Start(_config);
                    proxyPort = _proxy.ListenPort;
                }

                LoggerService.Info(viaProxy
                    ? string.Format("Запуск проверки узлов через локальный прокси {0}...", proxyPort.Value)
                    : "Запуск прямой проверки узлов (через встроенный DPI-движок / сеть)...");

                var tasks = new List<Task>();
                foreach (var ep in _endpoints)
                    tasks.Add(DiagnosticsService.CheckEndpointAsync(ep, proxyPort));

                await Task.WhenAll(tasks);
                LoggerService.Success("Диагностика узлов завершена.");
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Ошибка диагностики: " + ex.Message);
            }
            finally
            {
                _isRunningDiagnostics = false;
            }
        }

        private async Task TestProxyPoolActionAsync()
        {
            if (Interlocked.CompareExchange(ref _proxyPoolProbeBusy, 1, 0) != 0)
                return;
            try
            {
                SyncConfigFromUi();
                LauncherService.SaveConfig(_config);
                string report = await DiagnosticsService.ProbeProxyPoolAsync(_config, _proxy.ListenPort);
                LoggerService.Info("Проверка пула прокси:\n" + report);
                MessageBox.Show(report, "Пул резервных прокси", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Ошибка проверки пула прокси: " + ex.Message);
                MessageBox.Show("Ошибка проверки пула прокси:\n" + ex.Message, "Пул резервных прокси", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                Interlocked.Exchange(ref _proxyPoolProbeBusy, 0);
            }
        }

        private async Task RefreshAlternativesNowActionAsync()
        {
            if (_btnRefreshAlternatives != null)
            {
                _btnRefreshAlternatives.IsEnabled = false;
                _btnRefreshAlternatives.Content = "Проверка узлов...";
            }
            if (_alternativesInfoText != null)
                _alternativesInfoText.Text = "Альтернативные узлы (авто раз в 1 ч): идёт перепроверка DoH / CDN / TG...";

            try
            {
                SyncConfigFromUi();
                LauncherService.SaveConfig(_config);
                Task<string> poolTask = _proxy.RefreshAllAlternativePoolsAsync(_config, CancellationToken.None);
                Task<string> tgTask = _tgWs.ForceReprobeBestRoutesAsync(_config, CancellationToken.None);
                await Task.WhenAll(poolTask, tgTask);
                RefreshLiveStatuses();
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Обновление альтернатив: " + ex.Message);
            }
            finally
            {
                if (_btnRefreshAlternatives != null)
                {
                    _btnRefreshAlternatives.Content = "Обновить альтернативы сейчас";
                    _btnRefreshAlternatives.IsEnabled = true;
                }
            }
        }

        private void ToggleAllAction()
        {
            SyncConfigFromUi();
            LauncherService.SaveConfig(_config);

            if (_proxy.IsRunning || _tgWs.IsRunning || EmbeddedZapretEngine.IsRunning())
            {
                CancelActiveAutoSearch();
                IsDpiPausedByApex = false;
                _proxy.Stop();
                _tgWs.Stop();
                EmbeddedZapretEngine.Stop();
            }
            else
            {
                if (_config.EnableUserModeDpiProxy) _proxy.Start(_config);
                if (_config.EnableTgWsProxy) _tgWs.Start(_config);
                if (_config.EnableBuiltInDpiEngine)
                {
                    string reason;
                    if (!CanStartDpiNow(false, out reason))
                    {
                        LoggerService.Warn("DPI-движок не запущен: " + reason);
                    }
                    else
                    {
                        try { EmbeddedZapretEngine.Start(_config.BuiltInDpiPreset); }
                        catch (Exception ex) { LoggerService.Warn("DPI-движок: " + ex.Message); }
                    }
                }
            }

            RefreshConflictsList();
            RefreshLiveStatuses();
        }

        private void RestartBuiltInDpiAction()
        {
            if (_isSearchingPreset) return;
            try
            {
                SyncConfigFromUi();
                LauncherService.SaveConfig(_config);
                string reason;
                if (!CanStartDpiNow(false, out reason))
                {
                    LoggerService.Warn("Применение стратегии отложено: " + reason);
                    MessageBox.Show(reason, "Встроенный DPI-движок", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                IsDpiPausedByApex = false;
                string preset = _config.BuiltInDpiPreset;
                Task.Run(async () =>
                {
                    try
                    {
                        string innerReason;
                        if (!CanStartDpiNow(false, out innerReason))
                            return;
                        EmbeddedZapretEngine.Start(preset);
                        await Task.Delay(1000, _shutdownCts.Token).ConfigureAwait(false);
                        await EmbeddedZapretEngine.ProbeDiscordAndYouTubeDirectAsync(_shutdownCts.Token).ConfigureAwait(false);
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (_isShuttingDown) return;
                            _proxy.RefreshPacIfRunning(_config);
                            RefreshConflictsList();
                            RefreshLiveStatuses();
                        });
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        LoggerService.Warn(ex.Message);
                        if (!_isShuttingDown)
                        {
                            var unusedOp = Dispatcher.BeginInvoke(new Action(() =>
                                MessageBox.Show(ex.Message, "Встроенный DPI-движок", MessageBoxButton.OK, MessageBoxImage.Warning)));
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                LoggerService.Warn(ex.Message);
                MessageBox.Show(ex.Message, "Встроенный DPI-движок", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ConnectTelegramMtprotoAction()
        {
            try
            {
                SyncConfigFromUi();
                LauncherService.SaveConfig(_config);
                if (!_tgWs.IsRunning)
                    _tgWs.Start(_config);
                LauncherService.OpenTelegramMtprotoSetup(_tgWs.ListenPort, _config.TgWsSecret);
                RefreshLiveStatuses();
            }
            catch (Exception ex)
            {
                LoggerService.Error("Не удалось открыть Telegram: " + ex.Message);
                MessageBox.Show(
                    string.Format("Добавьте прокси в Telegram Desktop вручную:\nТип: MTProto\nСервер: 127.0.0.1\nПорт: {0}\nКлюч: используйте кнопку «Копировать tg://» или «Показать» на вкладке Telegram.",
                        _tgWs.IsRunning ? _tgWs.ListenPort : _config.TgWsPort),
                    "TG WS Proxy (MTProto)", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ConnectTelegramDesktopAction()
        {
            try
            {
                SyncConfigFromUi();
                LauncherService.SaveConfig(_config);
                if (!_proxy.IsRunning)
                {
                    _proxy.Start(_config);
                    RefreshLiveStatuses();
                }
                LauncherService.OpenTelegramSocksSetup(_proxy.ListenPort);
            }
            catch (Exception ex)
            {
                LoggerService.Error("Не удалось открыть Telegram: " + ex.Message);
            }
        }

        private bool EnabledServicesRespond(DpiProbeScore score)
        {
            // Do not restart the entire engine on a single inconclusive endpoint.
            return (!_config.EnableDiscord || score.DiscordApiOk || score.DiscordGatewayOk) &&
                   (!_config.EnableYouTube || score.YtWebOk || score.YtApiOk || score.YtVideoOk);
        }

        private async Task RunStartupDpiVerifyAndAutoSwitchAsync()
        {
            CancellationToken ct = _shutdownCts.Token;
            try
            {
                await Task.Delay(2500, ct).ConfigureAwait(false);
            }
            catch { return; }

            if (_forceRealExit || ct.IsCancellationRequested || _isSearchingPreset ||
                (_config.AutoPauseZapretForApex && EmbeddedZapretEngine.IsApexRunning()) ||
                !EmbeddedZapretEngine.IsRunning())
                return;

            try
            {
                DpiProbeScore sc = await EmbeddedZapretEngine.ProbeDiscordAndYouTubeDirectAsync(ct).ConfigureAwait(false);
                if (!EnabledServicesRespond(sc))
                {
                    await Task.Delay(600, ct).ConfigureAwait(false);
                    if (_forceRealExit || ct.IsCancellationRequested || _isSearchingPreset || !EmbeddedZapretEngine.IsRunning())
                        return;
                    sc = await EmbeddedZapretEngine.ProbeDiscordAndYouTubeDirectAsync(ct).ConfigureAwait(false);
                }
                if (!ct.IsCancellationRequested && !_forceRealExit && !EnabledServicesRespond(sc))
                {
                    LoggerService.Warn(string.Format(
                        "Автопроверка при старте: текущий обход Zapret не открыл все сервисы ({0}/3) — запускаю автоподбор стратегии...", sc.Score));
                    if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                        return;
                    bool discordAlreadyOpen = NetworkFixerService.IsProcessRunning("Discord");
                    Task autoTask = await Dispatcher.InvokeAsync(() => RunAutoSearchDpiAsync(discordAlreadyOpen));
                    if (autoTask != null)
                        await autoTask.ConfigureAwait(false);
                    sc = EmbeddedZapretEngine.LastProbeScore ?? sc;
                }

                if (!_config.EnableYouTube) return;
                if (_forceRealExit || ct.IsCancellationRequested || _isSearchingPreset ||
                    (_config.AutoPauseZapretForApex && EmbeddedZapretEngine.IsApexRunning()) ||
                    !EmbeddedZapretEngine.IsRunning())
                    return;

                const int minHealthyVideoKbps = 4096; // 4.0 MB/s (~32 Mbps) for smooth 1440p/4K60 playback
                const int criticalVideoKbps = 1536;   // < 1.5 MB/s or failed -> trigger automatic WS switch
                int kbps = await EmbeddedZapretEngine.MeasureGooglevideoThroughputAsync(ct).ConfigureAwait(false);
                if (kbps < minHealthyVideoKbps && !ct.IsCancellationRequested && !_forceRealExit)
                {
                    await Task.Delay(400, ct).ConfigureAwait(false);
                    if (_forceRealExit || ct.IsCancellationRequested || _isSearchingPreset || !EmbeddedZapretEngine.IsRunning())
                        return;
                    kbps = await EmbeddedZapretEngine.MeasureGooglevideoThroughputAsync(ct).ConfigureAwait(false);
                }

                if (!ct.IsCancellationRequested && !_forceRealExit && kbps < criticalVideoKbps)
                {
                    LoggerService.Warn(kbps > 0
                        ? string.Format("YouTube видеопоток слишком медленный ({0:0.0} МиБ/с) — автоматически подбираю рабочий режим WS...", kbps / 1024.0)
                        : "YouTube видеопоток не загружается — автоматически подбираю рабочий режим WS...");
                    if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    {
                        _lastAutoWsSwitchUtc = DateTime.UtcNow;
                        Task wsTask = await Dispatcher.InvokeAsync(() => RunAutoSearchYoutubeWsAsync(true));
                        if (wsTask != null)
                            await wsTask.ConfigureAwait(false);
                    }
                }
                else if (!ct.IsCancellationRequested && !_forceRealExit && kbps < minHealthyVideoKbps)
                {
                    LoggerService.Warn(string.Format("YouTube: {0:0.0} МиБ/с. Режим сохранён. При падении ниже 1.0 МиБ/с WS переключится автоматически.", kbps / 1024.0));
                }
                else if (!ct.IsCancellationRequested && !_forceRealExit && kbps >= minHealthyVideoKbps)
                {
                    LoggerService.Success(string.Format(
                        "Прямой замер '{0}' / '{1}' (YT {2} мс, видеопоток {3:0.0} МиБ/с, DS {4} мс).",
                        EmbeddedZapretEngine.ActivePresetName,
                        EmbeddedZapretEngine.YoutubeWsMode,
                        sc != null && sc.YouTubeLatencyMs > 0 ? sc.YouTubeLatencyMs.ToString() : "—",
                        kbps / 1024.0,
                        sc != null && sc.DiscordLatencyMs > 0 ? sc.DiscordLatencyMs.ToString() : "—"));
                }
            }
            catch { }
        }

        private async Task ReprobeBestTgRouteAsync()
        {
            if (_btnTgPingProbe == null) return;
            _btnTgPingProbe.IsEnabled = false;
            _btnTgPingProbe.Content = "Замер пинга...";
            if (_tgPingInfoText != null)
                _tgPingInfoText.Text = "Замеряю скорость 20 CF-узлов, прямого kws и резервных прокси...";
            try
            {
                SyncConfigFromUi();
                string summary = await Task.Run(() => _tgWs.ForceReprobeBestRoutesAsync(_config, CancellationToken.None));
                if (_tgPingInfoText != null)
                    _tgPingInfoText.Text = summary;
                RefreshLiveStatuses();
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Ошибка замера TG узлов: " + ex.Message);
            }
            finally
            {
                _btnTgPingProbe.IsEnabled = true;
                _btnTgPingProbe.Content = "Проверить скорость / пинг узлов";
            }
        }

        private async Task RunAutoSearchYoutubeWsAsync(bool earlyExitOnFast = false)
        {
            if (!_autoSearchLock.Wait(0)) return;
            if (_isSearchingPreset) { _autoSearchLock.Release(); return; }
            if (!NetworkFixerService.IsAdministrator())
            {
                _autoSearchLock.Release();
                RunAdminSync(() => { });
                return;
            }
            if (_config.AutoPauseZapretForApex && EmbeddedZapretEngine.IsApexRunning())
            {
                _autoSearchLock.Release();
                LoggerService.Warn("Apex Legends запущен — подбор YouTube WS отключён при активной автопаузе.");
                return;
            }

            _isSearchingPreset = true;
            if (_btnAutoFindDpi != null) _btnAutoFindDpi.IsEnabled = false;
            if (_btnAutoFindWs != null)
            {
                _btnAutoFindWs.IsEnabled = false;
                _btnAutoFindWs.Content = "Подбор WS...";
            }

            string initialMode = _config.YoutubeWsMode ?? EmbeddedZapretEngine.DefaultYoutubeWsMode;
            string preset = _config.BuiltInDpiPreset;
            bool completedNormally = false;
            try
            {
                try
                {
                    SyncConfigFromUi();
                preset = _config.BuiltInDpiPreset;
                initialMode = _config.YoutubeWsMode ?? EmbeddedZapretEngine.DefaultYoutubeWsMode;
                string bestMode = initialMode;
                int bestYtMs = int.MaxValue;
                int bestKbps = -1;
                int bestExtOk = -1;
                bool anyFull = false;
                bool anyFastWs = false;

                foreach (string mode in EmbeddedZapretEngine.YoutubeWsModes)
                {
                    // During fast background auto-recovery, skip the mode that just failed twice (if all others fail, initialMode is restored automatically)
                    if (earlyExitOnFast && string.Equals(mode, initialMode, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string reason;
                    if (!CanStartDpiNow(false, out reason))
                        break;

                    _dpiCardValueText.Text = "Подбор WS...";
                    _dpiEngineStatusText.Text = string.Format("Проверка YouTube WS ({0})...", mode);

                    int kbps = -1;
                    int extOk = 0;
                    DpiProbeScore sc = await Task.Run(async () =>
                    {
                        EmbeddedZapretEngine.SetYoutubeWsMode(mode);
                        EmbeddedZapretEngine.Start(preset);
                        await Task.Delay(1200, _shutdownCts.Token).ConfigureAwait(false);
                        DpiProbeScore s = await EmbeddedZapretEngine.ProbeDiscordAndYouTubeDirectAsync(_shutdownCts.Token).ConfigureAwait(false);
                        // Real playback test on rotating video pool + external foreign GGC reachability check in parallel
                        Task<int> speedTask = EmbeddedZapretEngine.MeasureGooglevideoThroughputAsync(_shutdownCts.Token);
                        Task<int> extTask = EmbeddedZapretEngine.ProbeExternalGgcNodesAsync(_shutdownCts.Token);
                        await Task.WhenAll(speedTask, extTask).ConfigureAwait(false);
                        kbps = speedTask.Result;
                        extOk = extTask.Result;
                        return s;
                    });

                    LoggerService.Info(string.Format(
                        "Тест YouTube WS [{0}]: YouTube={1} ({2} мс), видеопоток={3}, внешние GGC={4}/3, Discord={5} ({6}/3)",
                        mode,
                        sc.YouTubeOk ? "OK" : "FAIL (" + sc.YouTubeDetail + ")",
                        sc.YouTubeLatencyMs,
                        kbps > 0 ? (kbps / 1024.0).ToString("0.0") + " МБ/с" : "FAIL",
                        extOk,
                        sc.AllDiscordOk ? "OK" : "FAIL",
                        sc.Score));

                    int ytMs = sc.YouTubeLatencyMs > 0 ? sc.YouTubeLatencyMs : int.MaxValue;
                    bool full = sc.YouTubeOk && (!_config.EnableDiscord || sc.AllDiscordOk) && kbps > 0;
                    bool isDisabled = string.Equals(mode, "disabled", StringComparison.OrdinalIgnoreCase);
                    bool bestIsDisabled = string.Equals(bestMode, "disabled", StringComparison.OrdinalIgnoreCase);
                    if (full)
                    {
                        if (!isDisabled && kbps >= 4096)
                            anyFastWs = true;

                        // Never let 'disabled' override a working ws-* mode once any ws-* achieved >= 4 MiB/s (4K60-capable)
                        bool skipDisabled = isDisabled && anyFastWs;
                        if (!skipDisabled)
                        {
                            // External GGC (>= 2/3) breaks ties ONLY when the candidate achieves at least 75% of the best speed
                            // (or both are 4K60-capable >= 4096 KiB/s), so a slow mode never beats a fast one on GGC probe alone
                            bool currExtGood = extOk >= 2;
                            bool bestExtGood = bestExtOk >= 2;
                            bool comparableSpeed = bestKbps <= 0 || kbps >= bestKbps * 0.75 || (kbps >= 4096 && bestKbps >= 4096);
                            bool betterExtTier = currExtGood && !bestExtGood && comparableSpeed;
                            bool worseExtTier = !currExtGood && bestExtGood && (bestKbps >= kbps * 0.75 || (bestKbps >= 4096 && kbps >= 4096));

                            if (!worseExtTier)
                            {
                                bool betterThroughput = isDisabled && !bestIsDisabled
                                    ? kbps > bestKbps * 1.15
                                    : kbps > bestKbps * 1.05;
                                bool fasterLatencyTie = !isDisabled && (!anyFastWs || kbps >= 4096) && kbps >= bestKbps * 0.95 && ytMs < bestYtMs;
                                if (!anyFull || betterExtTier || (bestIsDisabled && !isDisabled && kbps >= bestKbps * 0.85) || betterThroughput || fasterLatencyTie)
                                {
                                    anyFull = true;
                                    bestMode = mode;
                                    bestKbps = kbps;
                                    bestYtMs = ytMs;
                                    bestExtOk = extOk;
                                }
                            }
                        }

                        // During automatic background recovery, stop immediately once a fast ws-* mode (>= 4.0 MiB/s) ALSO passes external GGC (>= 2/3)
                        if (earlyExitOnFast && !isDisabled && kbps >= 4096 && extOk >= 2 && sc.YouTubeOk)
                            break;
                    }
                }

                string wsEndBlock;
                if (!CanStartDpiNow(false, out wsEndBlock))
                    return;

                completedNormally = true;
                EmbeddedZapretEngine.SetYoutubeWsMode(bestMode);
                await Task.Run(() =>
                {
                    string innerBlock;
                    if (CanStartDpiNow(false, out innerBlock))
                        EmbeddedZapretEngine.Start(preset);
                });
                if (!anyFull)
                {
                    LoggerService.Warn("Автоподбор WS: нет успешного замера. Восстановлен прежний режим.");
                    return;
                }
                _config.YoutubeWsMode = bestMode;
                LauncherService.SaveConfig(_config);
                if (_cmbYoutubeWsMode != null)
                {
                    _isUpdatingWsCombo = true;
                    try
                    {
                        _cmbYoutubeWsMode.SelectedIndex = EmbeddedZapretEngine.YoutubeWsModeIndex(bestMode);
                    }
                    finally { _isUpdatingWsCombo = false; }
                }

                LoggerService.Success(string.Format("Автоподбор YouTube WS завершён: выбран '{0}' ({1} мс, видеопоток {2}).",
                    bestMode, bestYtMs < int.MaxValue ? bestYtMs.ToString() : "—",
                    bestKbps > 0 ? (bestKbps / 1024.0).ToString("0.0") + " МБ/с" : "—"));
                ShowTrayNotification(
                    "ApexConnect — YouTube WS обновлён",
                    string.Format("Выбран режим '{0}' ({1}). Если текущий ролик завис — обновите страницу (F5) один раз.",
                        bestMode, bestKbps > 0 ? (bestKbps / 1024.0).ToString("0.0") + " МБ/с" : "OK"),
                    System.Windows.Forms.ToolTipIcon.Info);
            }
                catch (Exception ex)
                {
                    LoggerService.Warn("Ошибка автоподбора YouTube WS: " + ex.Message);
                }

                string wsFinallyBlock;
                if (!completedNormally && !_forceRealExit && CanStartDpiNow(false, out wsFinallyBlock))
                {
                    string restoreMode = initialMode;
                    string restorePreset = preset;
                    await Task.Run(() =>
                    {
                        try
                        {
                            EmbeddedZapretEngine.SetYoutubeWsMode(restoreMode);
                            EmbeddedZapretEngine.Start(restorePreset);
                        }
                        catch { }
                    });
                }
            }
            finally
            {
                _isSearchingPreset = false;
                _autoSearchLock.Release();
                if (_btnAutoFindDpi != null) _btnAutoFindDpi.IsEnabled = true;
                if (_btnAutoFindWs != null)
                {
                    _btnAutoFindWs.IsEnabled = true;
                    _btnAutoFindWs.Content = "Автоподбор WS";
                }
                RefreshLiveStatuses();
            }
        }

        private async Task RunAutoSearchDpiAsync(bool restartDiscordAfter)
        {
            if (!_autoSearchLock.Wait(0)) return;
            if (_isSearchingPreset) { _autoSearchLock.Release(); return; }
            if (_config.AutoPauseZapretForApex && EmbeddedZapretEngine.IsApexRunning())
            {
                _autoSearchLock.Release();
                LoggerService.Warn("Apex Legends запущен — подбор WinDivert-стратегий отключён при активной автопаузе.");
                return;
            }

            string searchBlockReason;
            if (!CanStartDpiNow(false, out searchBlockReason))
            {
                _autoSearchLock.Release();
                LoggerService.Warn("Автоподбор отложен: " + searchBlockReason);
                return;
            }

            _isSearchingPreset = true;
            _btnAutoFindDpi.IsEnabled = false;
            _btnAutoFindDpi.Content = "Подбор...";
            if (_btnAutoFindWs != null) _btnAutoFindWs.IsEnabled = false;
            CancelActiveAutoSearch();
            var searchCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
            _autoSearchCts = searchCts;
            try
            {
                SyncConfigFromUi();
                string startPreset = _config.BuiltInDpiPreset;
                bool stopForApex = _config.AutoPauseZapretForApex;

                PresetAutoSearchResult res = await Task.Run(() =>
                    EmbeddedZapretEngine.AutoFindWorkingPresetAsync(
                        startPreset,
                        status => Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_isShuttingDown) return;
                            _dpiCardValueText.Text = "Подбор...";
                            _dpiEngineStatusText.Text = status;
                        })),
                        searchCts.Token,
                        stopForApex));

                if (res != null && !string.IsNullOrEmpty(res.SelectedPreset) && res.AppliedSuccessfully)
                {
                    _config.BuiltInDpiPreset = res.SelectedPreset;
                    if (!string.IsNullOrEmpty(res.SelectedYoutubeWsMode))
                    {
                        _config.YoutubeWsMode = res.SelectedYoutubeWsMode;
                        EmbeddedZapretEngine.SetYoutubeWsMode(res.SelectedYoutubeWsMode);
                        if (_cmbYoutubeWsMode != null)
                        {
                            _isUpdatingWsCombo = true;
                            try
                            {
                                _cmbYoutubeWsMode.SelectedIndex = EmbeddedZapretEngine.YoutubeWsModeIndex(res.SelectedYoutubeWsMode);
                            }
                            finally { _isUpdatingWsCombo = false; }
                        }
                    }
                    LauncherService.SaveConfig(_config);
                    SelectDpiPresetInCombo(res.SelectedPreset);

                    if (res.FoundFull)
                    {
                        LoggerService.Success(string.Format(
                            "Автоподбор завершён: выбрана рабочая стратегия '{0}' [YouTube WS: {1}] ({2}/3).",
                            res.SelectedPreset, _config.YoutubeWsMode ?? "ws-4k", res.BestScore != null ? res.BestScore.Score : 0));
                        ShowTrayNotification(
                            "ApexConnect — Стратегия обновлена",
                            string.Format("Активна '{0}' [WS: {1}]. Если ролик YouTube завис на новом сервере — нажмите F5 один раз.",
                                res.SelectedPreset, _config.YoutubeWsMode ?? "ws-4k"),
                            System.Windows.Forms.ToolTipIcon.Info);
                    }
                    else if (res.BestScore == null || res.BestScore.Score == 0)
                    {
                        LoggerService.Warn("Автоподбор: 0/3. Сохранена прежняя стратегия.");
                    }
                    else
                    {
                        LoggerService.Warn(string.Format(
                            "Автоподбор: лучший результат ({0}/3) у стратегии '{1}' [YouTube WS: {2}].",
                            res.BestScore != null ? res.BestScore.Score : 0, res.SelectedPreset, _config.YoutubeWsMode ?? "ws-4k"));
                    }
                }
                else if (res != null && !res.AppliedSuccessfully && !searchCts.IsCancellationRequested)
                {
                    LoggerService.Warn("Автоподбор завершён, но стратегия не была запущена — конфигурация не изменена.");
                }

                if (restartDiscordAfter && !searchCts.IsCancellationRequested)
                {
                    int port = ActiveProxyPort;
                    LauncherService.TryLaunchDiscord(true, port);
                }

                RefreshConflictsList();
                RefreshLiveStatuses();
            }
            catch (OperationCanceledException)
            {
                LoggerService.Info("Автоподбор стратегий отменён.");
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Ошибка автоподбора обхода: " + ex.Message);
            }
            finally
            {
                if (Interlocked.CompareExchange(ref _autoSearchCts, null, searchCts) == searchCts)
                {
                    try { searchCts.Dispose(); } catch { }
                }
                _isSearchingPreset = false;
                _autoSearchLock.Release();
                _btnAutoFindDpi.IsEnabled = true;
                _btnAutoFindDpi.Content = string.Format("Автоподбор ({0})", EmbeddedZapretEngine.BuiltInPresets.Length);
                if (_btnAutoFindWs != null) _btnAutoFindWs.IsEnabled = true;
            }
        }

        private async Task RestartDiscordAction(bool useBuiltInDpi)
        {
            if (Interlocked.CompareExchange(ref _discordRestartBusy, 1, 0) != 0)
                return;
            try
            {
                SyncConfigFromUi();
                LauncherService.SaveConfig(_config);

                bool effectiveBuiltIn = useBuiltInDpi;
                string blockReason;
                if (effectiveBuiltIn && !CanStartDpiNow(false, out blockReason))
                {
                    LoggerService.Warn(string.Format("{0} Запускаю Discord через User-Mode прокси {1}.", blockReason, ActiveProxyPort));
                    effectiveBuiltIn = false;
                }
                else if (effectiveBuiltIn && !EmbeddedZapretEngine.IsRunning())
                {
                    try
                    {
                        EmbeddedZapretEngine.Start(_config.BuiltInDpiPreset);
                    }
                    catch (Exception dex)
                    {
                        LoggerService.Warn(string.Format("Встроенный DPI-движок не запущен ({0}) — запускаю Discord через User-Mode прокси {1}.", dex.Message, ActiveProxyPort));
                        effectiveBuiltIn = false;
                    }
                }

                if (effectiveBuiltIn && _config.AutoSwitchDpiPreset && NetworkFixerService.IsAdministrator() && !_isSearchingPreset)
                {
                    DpiProbeScore quick = await EmbeddedZapretEngine.ProbeDiscordAndYouTubeDirectAsync(_shutdownCts.Token);
                    if (!quick.AllDiscordOk)
                    {
                        LoggerService.Warn("Discord не отвечает при текущем обходе — автоматически подбираю рабочий пресет Zapret...");
                        await RunAutoSearchDpiAsync(true);
                        return;
                    }
                }

                if (!effectiveBuiltIn && !_proxy.IsRunning)
                    _proxy.Start(_config);

                int port = ActiveProxyPort;
                if (!LauncherService.TryLaunchDiscord(effectiveBuiltIn, port))
                {
                    MessageBox.Show("Не удалось запустить Discord (не найден в %LocalAppData%\\Discord или не пройдена проверка подписи).", "Discord", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                RefreshConflictsList();
                RefreshLiveStatuses();
            }
            catch (Exception ex)
            {
                LoggerService.Error("Ошибка запуска Discord: " + ex.Message);
                MessageBox.Show(ex.Message, "Discord", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                Interlocked.Exchange(ref _discordRestartBusy, 0);
            }
        }

        private void LaunchApexAction()
        {
            try
            {
                SyncConfigFromUi();
                LauncherService.SaveConfig(_config);
                RefreshSteamAndApexInfo();
                if (_config.AutoPauseZapretForApex)
                {
                    CancelActiveAutoSearch();
                    ApexLaunchGraceUntilUtc = DateTime.UtcNow.AddSeconds(45);
                    if (EmbeddedZapretEngine.IsRunning())
                        IsDpiPausedByApex = true;
                }
                LauncherService.LaunchApexViaSteam(_steamInfo, _config, _proxy, _tgWs);
                RefreshConflictsList();
                RefreshLiveStatuses();
            }
            catch (Exception ex)
            {
                LoggerService.Error("Ошибка запуска: " + ex.Message);
                MessageBox.Show(ex.Message, "Ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RepairJavelinAction()
        {
            try
            {
                RefreshSteamAndApexInfo();
                NetworkFixerService.LaunchJavelinRepair(_steamInfo);
            }
            catch (Exception ex)
            {
                LoggerService.Warn(ex.Message);
                MessageBox.Show(ex.Message, "EA Javelin", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ApplyDns(string primary, string secondary)
        {
            var nic = _cmbAdapters.SelectedItem as NetworkAdapterInfo;
            if (nic == null)
            {
                MessageBox.Show("Выберите сетевой адаптер.", "DNS", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            RunAdminSync(() =>
            {
                NetworkFixerService.SetAdapterDns(nic.Name, primary, secondary);
                RefreshAdapters();
            });
        }

        private void RunAdminSync(Action action)
        {
            if (!NetworkFixerService.IsAdministrator())
            {
                var ans = MessageBox.Show(
                    "Эта операция требует прав администратора. Перезапустить ApexConnect с правами администратора?",
                    "Требуются права администратора",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (ans == MessageBoxResult.Yes)
                    RestartAsAdmin();
                return;
            }

            try
            {
                action();
            }
            catch (Exception ex)
            {
                LoggerService.Error(ex.Message);
                MessageBox.Show(ex.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task RunAdminTaskAsync(Func<Task> action)
        {
            if (!NetworkFixerService.IsAdministrator())
            {
                RunAdminSync(() => { });
                return;
            }

            try
            {
                await action();
            }
            catch (Exception ex)
            {
                LoggerService.Error(ex.Message);
                MessageBox.Show(ex.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ApplyAndSaveProxySettings()
        {
            try
            {
                int prevTgPort = _config.TgWsPort;
                SyncConfigFromUi();
                LauncherService.SaveConfig(_config);

                if (_config.EnableUserModeDpiProxy)
                {
                    if (!_proxy.IsRunning)
                        _proxy.Start(_config);
                    else
                        _proxy.RefreshPacIfRunning(_config);
                }
                else if (_proxy.IsRunning)
                {
                    _proxy.Stop();
                }

                if (_config.EnableTgWsProxy)
                {
                    TelegramWsProxy.ClearCachedDcRoutes();
                    if (!_tgWs.IsRunning || _tgWs.ListenPort != _config.TgWsPort || prevTgPort != _config.TgWsPort)
                        _tgWs.Start(_config);
                }
                else if (_tgWs.IsRunning)
                {
                    _tgWs.Stop();
                }

                RefreshLiveStatuses();
                LoggerService.Success("Все настройки сохранены и применены.");
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Применение настроек: " + ex.Message);
                MessageBox.Show(ex.Message, "Настройки", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ResetAllSettingsAction()
        {
            var ans = MessageBox.Show(
                "Сбросить все настройки ApexConnect на значения по умолчанию?",
                "Сброс настроек",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes)
                return;

            string savedLogs = _txtLogConsole != null ? _txtLogConsole.Text : "";
            _config = LauncherService.ResetConfigToDefaults();
            if (Assembly.GetExecutingAssembly().Location.IndexOf(@"\ApexConnect\build\", StringComparison.OrdinalIgnoreCase) < 0)
                Task.Run(() => LauncherService.ApplyWindowsAutostart(_config.AutoStartWithWindows));

            _isUpdatingThemeControls = true;
            try
            {
                ClearStaleThemeOverlays();
                _pages.Clear();
                _navButtons.Clear();
                _baseFontSizes.Clear();
                BuildLayout();
                _lastQuickDpiActive = null;
                _lastQuickPacActive = null;
                CaptureAndApplyInitialTypography();
                if (_txtLogConsole != null && !string.IsNullOrEmpty(savedLogs))
                {
                    _txtLogConsole.Text = savedLogs;
                    _txtLogConsole.ScrollToEnd();
                }
            }
            finally
            {
                _isUpdatingThemeControls = false;
            }

            if (_proxy.IsRunning)
                _proxy.Stop();
            if (_config.EnableUserModeDpiProxy)
                _proxy.Start(_config);

            if (_tgWs.IsRunning)
                _tgWs.Stop();
            if (_config.EnableTgWsProxy)
                _tgWs.Start(_config);
            EmbeddedZapretEngine.SetYoutubeWsMode(_config.YoutubeWsMode);
            NetworkFixerService.ApplyBrowserQuicPolicy(_config.DisableBrowserQuic);
            string resetDpiBlock;
            if (EmbeddedZapretEngine.IsRunning() && NetworkFixerService.IsAdministrator() && CanStartDpiNow(false, out resetDpiBlock))
            {
                string defaultPreset = _config.BuiltInDpiPreset;
                Task.Run(() =>
                {
                    try
                    {
                        string innerBlock;
                        if (CanStartDpiNow(false, out innerBlock))
                            EmbeddedZapretEngine.Start(defaultPreset);
                    }
                    catch { }
                });
            }
            RefreshSteamAndApexInfo();
            RefreshAdapters();
            RefreshConflictsList();
            RefreshLiveStatuses();
            UpdateWindowStateVisuals();
            LoggerService.Success("Настройки сброшены на значения по умолчанию.");
        }

        private void RestartAsAdmin()
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                using (Process p = Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--no-elevate",
                    UseShellExecute = true,
                    Verb = "runas"
                })) { }
                _forceRealExit = true;
                CleanupOnExit();
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Запуск от имени администратора отменён: " + ex.Message);
            }
        }

        private void SyncConfigFromUi()
        {
            if (_chkDpiProxy == null || _chkTgWs == null || _chkBuiltInDpi == null || _chkUpstream == null)
                return;

            _config.EnableUserModeDpiProxy = _chkDpiProxy.IsChecked == true;
            _config.UseSystemPac = _chkPac.IsChecked == true;
            _config.UseDohInProxy = _chkDoh.IsChecked == true;
            _config.AutoFailover = _chkAutoFailover.IsChecked == true;
            _config.AutoRefreshAlternativesHourly = _chkAutoRefreshHourly == null || _chkAutoRefreshHourly.IsChecked == true;
            _config.EnableApex = _chkSvcApex.IsChecked == true;
            _config.EnableYouTube = _chkSvcYouTube.IsChecked == true;
            _config.EnableDiscord = _chkSvcDiscord.IsChecked == true;
            _config.EnableTelegram = _chkSvcTelegram.IsChecked == true;
            _config.EnablePopularSites = _chkSvcPopular != null && _chkSvcPopular.IsChecked == true;
            _config.SkipIntroVideo = _chkNovid.IsChecked == true;
            _config.UseDx12 = _chkDx12.IsChecked == true;
            _config.ExtraLaunchArgs = _txtExtraArgs.Text ?? "";
            _config.TlsFragmentSize = _cmbFragSize.SelectedIndex == 0 ? 2 : (_cmbFragSize.SelectedIndex == 2 ? 5 : 3);

            _config.EnableTgWsProxy = _chkTgWs.IsChecked == true;
            int tgPort;
            if (int.TryParse(_txtTgPort.Text, out tgPort) && tgPort > 1024 && tgPort < 65536)
                _config.TgWsPort = tgPort;
            if (_tgSecretRevealed)
                _tgSecretBacking = (_txtTgSecret.Text ?? "").Trim();
            _config.TgWsSecret = _tgSecretBacking;
            _config.TgDcMappings = _txtTgDcMap.Text ?? "";

            _config.EnableBuiltInDpiEngine = _chkBuiltInDpi.IsChecked == true;
            _config.BuiltInDpiPreset = (_cmbDpiPreset.SelectedItem as string) ?? EmbeddedZapretEngine.BuiltInPresets[0];
            if (_cmbYoutubeWsMode != null && _cmbYoutubeWsMode.SelectedIndex >= 0)
            {
                _config.YoutubeWsMode = EmbeddedZapretEngine.YoutubeWsModes[Math.Min(_cmbYoutubeWsMode.SelectedIndex, EmbeddedZapretEngine.YoutubeWsModes.Length - 1)];
                EmbeddedZapretEngine.SetYoutubeWsMode(_config.YoutubeWsMode);
                EmbeddedZapretEngine.SetGameFilterUdp(_config.EnableGameFilterUdp);
            }
            _config.AutoSwitchDpiPreset = _chkAutoSwitchDpi.IsChecked == true;
            _config.AutoPauseZapretForApex = _chkAutoPauseDpi.IsChecked == true;
            _config.AutoResumeZapretAfterApex = _chkAutoResumeDpi.IsChecked == true;
            if (_chkDisableQuic != null)
                _config.DisableBrowserQuic = _chkDisableQuic.IsChecked == true;

            _config.UseUpstreamProxy = _chkUpstream.IsChecked == true;
            _config.UpstreamType = (_cmbUpstreamType.SelectedItem as string) ?? "SOCKS5";
            _config.UpstreamHost = (_txtUpstreamHost.Text ?? "").Trim();
            int upPort;
            if (int.TryParse(_txtUpstreamPort.Text, out upPort) && upPort > 0 && upPort < 65536)
                _config.UpstreamPort = upPort;
            _config.UpstreamUser = _txtUpstreamUser.Text ?? "";
            _config.UpstreamPass = _txtUpstreamPass.Text ?? "";
            _config.FailoverProxyList = _txtFailoverPool.Text ?? "";

            if (_fontSizeSlider != null)
                _config.UiFontSize = _fontSizeSlider.Value;
            if (_cmbUiFontFamily != null && _cmbUiFontFamily.SelectedItem is string)
                _config.UiFontFamily = _cmbUiFontFamily.SelectedItem as string;
            if (_chkAutoStart != null)
                _config.AutoStartWithWindows = _chkAutoStart.IsChecked == true;
            if (_chkMinimizeToTray != null)
                _config.MinimizeToTrayOnClose = _chkMinimizeToTray.IsChecked == true;
            if (_chkStartMinimized != null)
                _config.StartMinimizedToTray = _chkStartMinimized.IsChecked == true;
            if (WindowState == WindowState.Normal && ActualWidth >= MinWidth && ActualHeight >= MinHeight)
            {
                _config.WindowWidth = Math.Round(ActualWidth);
                _config.WindowHeight = Math.Round(ActualHeight);
            }
        }

        private void OnStatusTimerTick()
        {
            if ((DateTime.UtcNow - _lastProcPollUtc).TotalMilliseconds >= 2200 && Interlocked.CompareExchange(ref _procPollBusy, 1, 0) == 0)
            {
                _lastProcPollUtc = DateTime.UtcNow;
                Task.Run(() =>
                {
                    try
                    {
                        _cachedApexUp = EmbeddedZapretEngine.IsApexRunning();
                        _cachedSteamUp = NetworkFixerService.IsProcessRunning("steam");
                        _cachedDpiUp = EmbeddedZapretEngine.IsRunning();
                    }
                    catch { }
                    finally
                    {
                        Interlocked.Exchange(ref _procPollBusy, 0);
                    }
                });
            }

            bool apexUp = _cachedApexUp;
            bool dpiUp = _cachedDpiUp;
            if (apexUp)
                ApexLaunchGraceUntilUtc = DateTime.MinValue;

            if (apexUp && dpiUp && _config.AutoPauseZapretForApex && Interlocked.CompareExchange(ref _dpiToggleBusy, 1, 0) == 0)
            {
                CancelActiveAutoSearch();
                IsDpiPausedByApex = true;
                Task.Run(() =>
                {
                    try
                    {
                        EmbeddedZapretEngine.Stop(true);
                        LoggerService.Warn("Обнаружен запуск Apex Legends — встроенный WinDivert-движок выгружен для EA Javelin.");
                        if (!_isShuttingDown)
                            Dispatcher.BeginInvoke(new Action(() => { _proxy.RefreshPacIfRunning(_config); RefreshConflictsList(); RefreshLiveStatuses(); }));
                    }
                    catch { }
                    finally { Interlocked.Exchange(ref _dpiToggleBusy, 0); }
                });
            }
            else if (!apexUp && DateTime.UtcNow >= ApexLaunchGraceUntilUtc && IsDpiPausedByApex && _config.AutoResumeZapretAfterApex && !dpiUp && _config.EnableBuiltInDpiEngine && !_isShuttingDown && !_shutdownCts.IsCancellationRequested && Interlocked.CompareExchange(ref _dpiToggleBusy, 1, 0) == 0)
            {
                string presetToResume = _config.BuiltInDpiPreset;
                Task.Run(() =>
                {
                    try
                    {
                        string resumeBlock;
                        if (!CanStartDpiNow(true, out resumeBlock))
                            return;
                        EmbeddedZapretEngine.Start(presetToResume);
                        IsDpiPausedByApex = false;
                        LoggerService.Success("Apex Legends закрыт — встроенный DPI-движок для Discord/YouTube восстановлен.");
                        if (!_isShuttingDown)
                            Dispatcher.BeginInvoke(new Action(() => { _proxy.RefreshPacIfRunning(_config); RefreshConflictsList(); RefreshLiveStatuses(); }));
                    }
                    catch (Exception ex)
                    {
                        LoggerService.Warn("Не удалось восстановить DPI-движок после выхода из Apex: " + ex.Message);
                    }
                    finally { Interlocked.Exchange(ref _dpiToggleBusy, 0); }
                });
            }

            if ((!apexUp || !_config.AutoPauseZapretForApex) && dpiUp && _config.AutoSwitchDpiPreset && !_isSearchingPreset && !EmbeddedZapretEngine.IsRestarting && Volatile.Read(ref _dpiToggleBusy) == 0 && NetworkFixerService.IsAdministrator())
            {
                _watchdogTickCounter++;
                if (_watchdogTickCounter >= 50 && Interlocked.CompareExchange(ref _watchdogBusy, 1, 0) == 0) // ~60 seconds
                {
                    _watchdogTickCounter = 0;
                    Task.Run(async () =>
                    {
                        try
                        {
                            DpiProbeScore sc = await EmbeddedZapretEngine.ProbeDiscordAndYouTubeDirectAsync(_shutdownCts.Token).ConfigureAwait(false);
                            if (EnabledServicesRespond(sc))
                            {
                                _consecutiveDpiFails = 0;

                                // Every 3rd watchdog cycle (~3 min), detect real YouTube video stalls (< 256 KiB/s or timeout)
                                // without disrupting active playback on mild bandwidth dips (256..1024 KiB/s)
                                if (_config.EnableYouTube && !_forceRealExit && !_shutdownCts.IsCancellationRequested)
                                {
                                    _ytVideoCheckCycle++;
                                    if (_ytVideoCheckCycle >= 3)
                                    {
                                        _ytVideoCheckCycle = 0;
                                        int kbps = await EmbeddedZapretEngine.MeasureGooglevideoThroughputAsync(_shutdownCts.Token).ConfigureAwait(false);
                                        if (kbps == -2)
                                        {
                                            // YouTube player API did not return a media URL (HTTP 403/429/etc.) — not a DPI stall, do not restart engine
                                        }
                                        else if (kbps >= 256)
                                        {
                                            _consecutiveYtVideoFails = 0;
                                        }
                                        else
                                        {
                                            _consecutiveYtVideoFails++;
                                            bool cooldownOk = (DateTime.UtcNow - _lastAutoWsSwitchUtc).TotalMinutes >= 15;
                                            if (_consecutiveYtVideoFails >= 2 && cooldownOk && !_forceRealExit && !_shutdownCts.IsCancellationRequested)
                                            {
                                                _consecutiveYtVideoFails = 0;
                                                _lastAutoWsSwitchUtc = DateTime.UtcNow;
                                                LoggerService.Warn(kbps > 0
                                                    ? string.Format("Мониторинг YouTube: видеопоток завис ({0} КиБ/с) — быстро подбираю рабочий режим WS...", kbps)
                                                    : "Мониторинг YouTube: видеопоток не отвечает — быстро подбираю рабочий режим WS...");
                                                ShowTrayNotification(
                                                    "ApexConnect — Восстановление YouTube",
                                                    "Обнаружено зависание видеопотока — автоматически подбираю рабочий режим WS...",
                                                    System.Windows.Forms.ToolTipIcon.Warning);
                                                if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                                                {
                                                    Task wsTask = await Dispatcher.InvokeAsync(() => RunAutoSearchYoutubeWsAsync(true));
                                                    if (wsTask != null)
                                                        await wsTask.ConfigureAwait(false);
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            else
                            {
                                _consecutiveDpiFails++;
                                if (_consecutiveDpiFails >= 4 && !_forceRealExit && !_shutdownCts.IsCancellationRequested)
                                {
                                    _consecutiveDpiFails = 0;
                                    LoggerService.Warn("Мониторинг: устойчивый сбой Discord/YouTube — автоматически подбираю рабочий обход Zapret...");
                                    if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                                    {
                                        Task autoTask = await Dispatcher.InvokeAsync(() => RunAutoSearchDpiAsync(false));
                                        if (autoTask != null)
                                            await autoTask.ConfigureAwait(false);
                                    }
                                }
                            }
                        }
                        catch { }
                        finally
                        {
                            Interlocked.Exchange(ref _watchdogBusy, 0);
                        }
                    });
                }
            }

            // Lightweight live telemetry probe for home card (YouTube + Discord status & latency)
            DpiProbeScore prevLive = EmbeddedZapretEngine.LastProbeScore;
            bool probeDue = prevLive == null || (DateTime.UtcNow - prevLive.CheckedAtUtc).TotalSeconds >= 25;
            if (dpiUp && !_isSearchingPreset && !EmbeddedZapretEngine.IsRestarting && Volatile.Read(ref _dpiToggleBusy) == 0 && !_forceRealExit && probeDue &&
                (DateTime.UtcNow - _lastLiveProbeUtc).TotalSeconds >= 25 &&
                Interlocked.CompareExchange(ref _liveProbeBusy, 1, 0) == 0)
            {
                _lastLiveProbeUtc = DateTime.UtcNow;
                Task.Run(async () =>
                {
                    try
                    {
                        await EmbeddedZapretEngine.ProbeDiscordAndYouTubeDirectAsync(_shutdownCts.Token).ConfigureAwait(false);
                    }
                    catch { }
                    finally
                    {
                        Interlocked.Exchange(ref _liveProbeBusy, 0);
                    }
                });
            }

            RefreshLiveStatuses(dpiUp);
        }

        private static void SelectComboItemByText(ComboBox cmb, string text)
        {
            if (cmb == null || string.IsNullOrWhiteSpace(text)) return;
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                string item = cmb.Items[i] as string;
                if (item != null && item.Equals(text, StringComparison.OrdinalIgnoreCase))
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
            if (cmb.Items.Count > 0 && cmb.SelectedIndex < 0)
                cmb.SelectedIndex = 0;
        }

        private void ApplyManualHybridAction()
        {
            if (_cmbHybridDiscord == null || _cmbHybridYoutube == null) return;
            string dPreset = (_cmbHybridDiscord.SelectedItem as string) ?? EmbeddedZapretEngine.BuiltInPresets[0];
            string yPreset = (_cmbHybridYoutube.SelectedItem as string) ?? EmbeddedZapretEngine.BuiltInPresets[0];
            string hybrid = dPreset.Equals(yPreset, StringComparison.OrdinalIgnoreCase)
                ? dPreset
                : EmbeddedZapretEngine.FormatHybridPresetName(dPreset, yPreset);

            _config.BuiltInDpiPreset = hybrid;
            LauncherService.SaveConfig(_config);
            SelectDpiPresetInCombo(hybrid);

            if (!NetworkFixerService.IsAdministrator())
            {
                RunAdminSync(() => { });
                return;
            }
            string hybridBlock;
            if (!CanStartDpiNow(false, out hybridBlock))
            {
                LoggerService.Warn("Применение HYBRID отложено: " + hybridBlock);
                MessageBox.Show(hybridBlock, "Встроенный DPI-движок", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Task.Run(async () =>
            {
                try
                {
                    string innerBlock;
                    if (!CanStartDpiNow(false, out innerBlock))
                        return;
                    EmbeddedZapretEngine.Start(hybrid);
                    await Task.Delay(1000, _shutdownCts.Token).ConfigureAwait(false);
                    await EmbeddedZapretEngine.ProbeDiscordAndYouTubeDirectAsync(_shutdownCts.Token).ConfigureAwait(false);
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (_isShuttingDown) return;
                        _proxy.RefreshPacIfRunning(_config);
                        RefreshConflictsList();
                        RefreshLiveStatuses();
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    LoggerService.Error("Ошибка запуска HYBRID: " + ex.Message);
                }
            });
        }

        private void SelectDpiPresetInCombo(string presetName)
        {
            if (_cmbDpiPreset == null) return;
            if (!string.IsNullOrWhiteSpace(presetName))
            {
                string dP, yP;
                if (EmbeddedZapretEngine.TryParseHybridPreset(presetName, out dP, out yP))
                {
                    SelectComboItemByText(_cmbHybridDiscord, dP);
                    SelectComboItemByText(_cmbHybridYoutube, yP);
                }

                for (int i = _cmbDpiPreset.Items.Count - 1; i >= 0; i--)
                {
                    string item = _cmbDpiPreset.Items[i] as string;
                    if (item != null &&
                        item.StartsWith(EmbeddedZapretEngine.HybridPrefix, StringComparison.OrdinalIgnoreCase) &&
                        !item.Equals(presetName, StringComparison.OrdinalIgnoreCase))
                    {
                        _cmbDpiPreset.Items.RemoveAt(i);
                    }
                }

                int found = -1;
                for (int i = 0; i < _cmbDpiPreset.Items.Count; i++)
                {
                    string item = _cmbDpiPreset.Items[i] as string;
                    if (item != null && item.Equals(presetName, StringComparison.OrdinalIgnoreCase))
                    {
                        found = i;
                        break;
                    }
                }

                if (found < 0 && presetName.StartsWith(EmbeddedZapretEngine.HybridPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    _cmbDpiPreset.Items.Insert(0, presetName);
                    found = 0;
                }

                if (found >= 0)
                {
                    _cmbDpiPreset.SelectedIndex = found;
                    return;
                }
            }
            if (_cmbDpiPreset.Items.Count > 0 && _cmbDpiPreset.SelectedIndex < 0)
                _cmbDpiPreset.SelectedIndex = 0;
        }

        private void RefreshLiveStatuses()
        {
            bool dpiUp = EmbeddedZapretEngine.IsRunning();
            _cachedDpiUp = dpiUp;
            RefreshLiveStatuses(dpiUp);
        }

        private void RefreshLiveStatuses(bool dpiUp)
        {
            bool proxyUp = _proxy.IsRunning;
            bool tgUp = _tgWs.IsRunning;
            bool allCoreUp = proxyUp && tgUp && (!_config.EnableBuiltInDpiEngine || dpiUp);
            bool anyActive = proxyUp || tgUp || dpiUp;

            string desiredHero = allCoreUp ? "ПОДКЛЮЧЕНО" : (anyActive ? "РАБОТАЕТ ЧАСТИЧНО" : "ОТКЛЮЧЕНО");
            if (_heroStateText.Text != desiredHero)
            {
                if (allCoreUp)
                {
                    _heroStateText.Text = desiredHero;
                    _heroStateText.Foreground = Theme.TextPrimary;
                    _powerCircleBorder.Background = PowerOnGradient;
                    _powerGlow.Color = Color.FromRgb(0x34, 0xD3, 0x99);
                }
                else if (anyActive)
                {
                    _heroStateText.Text = desiredHero;
                    _heroStateText.Foreground = Theme.StatusAmber;
                    _powerCircleBorder.Background = PowerPartialGradient;
                    _powerGlow.Color = Color.FromRgb(0xF5, 0xB8, 0x4E);
                }
                else
                {
                    _heroStateText.Text = desiredHero;
                    _heroStateText.Foreground = Theme.TextPrimary;
                    _powerCircleBorder.Background = PowerOffGradient;
                    _powerGlow.Color = Color.FromRgb(0xE8, 0x8B, 0x8E);
                }
            }

            // Metrics card
            if (!_isSearchingPreset)
            {
                if (dpiUp)
                {
                    string rawPreset = EmbeddedZapretEngine.ActivePresetName ?? "";
                    string shortName = rawPreset.StartsWith(EmbeddedZapretEngine.HybridPrefix, StringComparison.OrdinalIgnoreCase)
                        ? "HYBRID"
                        : rawPreset.Split('(')[0].Trim();
                    string dpiLabel = string.IsNullOrEmpty(shortName) ? "ВКЛ" : shortName;
                    DpiProbeScore live = EmbeddedZapretEngine.LastProbeScore;
                    if (live != null)
                    {
                        string ytPart = live.YouTubeOk
                            ? (live.YouTubeLatencyMs > 0 ? string.Format("OK {0}мс", live.YouTubeLatencyMs) : "OK")
                            : "FAIL";
                        string dsPart = live.AllDiscordOk
                            ? (live.DiscordLatencyMs > 0 ? string.Format("OK {0}мс", live.DiscordLatencyMs) : "OK")
                            : "FAIL";
                        _dpiCardValueText.Text = string.Format("YT:{0} • DS:{1}", ytPart, dsPart);
                        _dpiCardValueText.Foreground = live.AllOk ? Theme.StatusGreen : (live.Score > 0 ? Theme.StatusAmber : Theme.StatusRed);
                        _dpiEngineStatusText.Text = string.Format("Состояние: работает ({0}) • YT: {1} • DS: {2}", dpiLabel, ytPart, dsPart);
                    }
                    else
                    {
                        _dpiCardValueText.Text = dpiLabel;
                        _dpiCardValueText.Foreground = Theme.TextPrimary;
                        _dpiEngineStatusText.Text = "Состояние: работает (" + dpiLabel + ")";
                    }
                }
                else if (_dpiPausedByApex)
                {
                    _dpiCardValueText.Text = "ПАУЗА";
                    _dpiCardValueText.Foreground = Theme.StatusAmber;
                    _dpiEngineStatusText.Text = "Состояние: пауза (Apex)";
                }
                else
                {
                    _dpiCardValueText.Text = "выкл";
                    _dpiCardValueText.Foreground = Theme.TextPrimary;
                    _dpiEngineStatusText.Text = "Состояние: остановлен";
                }
            }

            int bestPing = _tgWs.BestCfLatencyMs;
            _tgCardValueText.Text = tgUp
                ? (bestPing > 0
                    ? string.Format("CF {0}/20 • {1} мс", _tgWs.VerifiedCfCount, bestPing)
                    : string.Format("CF {0}/20 • т:{1}", _tgWs.VerifiedCfCount, _tgWs.ActiveWsTunnels))
                : "выкл";
            _tgWsStatusText.Text = tgUp
                ? string.Format("Статус: ВКЛ (127.0.0.1:{0}) • проверено CF: {1} • лучший пинг: {2} мс • туннелей: {3}",
                    _tgWs.ListenPort, _tgWs.VerifiedCfCount, bestPing > 0 ? bestPing.ToString() : "—", _tgWs.ActiveWsTunnels)
                : "Статус: выкл";
            if (_tgPingInfoText != null && tgUp && (_btnTgPingProbe == null || _btnTgPingProbe.IsEnabled) && _tgPingInfoText.Text.StartsWith("Маршрут:"))
            {
                string bestDom = _tgWs.BestCfDomain;
                if (!string.IsNullOrEmpty(bestDom) && bestPing > 0)
                    _tgPingInfoText.Text = string.Format("Текущий/лучший узел: {0} ({1} мс) • авто-переключение при >600 мс", bestDom, bestPing);
            }

            _proxyCardValueText.Text = proxyUp
                ? string.Format("ВКЛ • спл:{0}", _proxy.FragmentedHandshakes)
                : "выкл";

            _proxyRouteText.Text = proxyUp
                ? string.Format("Маршрут: {0} • TLS-сплитов: {1} • Фейловеров: {2}", _proxy.LastActiveRoute, _proxy.FragmentedHandshakes, _proxy.FailoverSwitches)
                : "Маршрут: ожидание";

            if (_alternativesInfoText != null)
                _alternativesInfoText.Text = "Альтернативные узлы (авто раз в 1 ч): " + TlsFragmentProxy.LastAlternativesSummary;

            bool steamUp = _cachedSteamUp;
            bool apexUp = _cachedApexUp;
            _processStatusText.Text = string.Format("Steam: {0} | Apex: {1}", steamUp ? "ВКЛ" : "выкл", apexUp ? "В ИГРЕ" : "выкл");

            if (_steamInfo != null)
            {
                string javelinTag = !string.IsNullOrEmpty(_steamInfo.JavelinInstallerPath) ? "EA Javelin готов" : "EA Javelin через Steam";
                _javelinSummaryText.Text = string.Format("Steam: {0}  •  Apex: {1}  •  {2}",
                    steamUp ? "ВКЛ" : "выкл",
                    apexUp ? "В ИГРЕ" : "выкл",
                    javelinTag);
            }

            // Sidebar quick toggle pills highlight (update icon/background only when state actually changes)
            UpdateQuickPillStyle(_quickDpiPillBtn, dpiUp, ref _lastQuickDpiActive);
            UpdateQuickPillStyle(_quickPacPillBtn, proxyUp, ref _lastQuickPacActive);

            if (_trayIcon != null)
            {
                string trayText;
                if (allCoreUp)
                    trayText = bestPing > 0
                        ? string.Format("ApexConnect: ВКЛ • TG {0} мс", bestPing)
                        : "ApexConnect: ВКЛ • Все модули активны";
                else if (_dpiPausedByApex)
                    trayText = "ApexConnect: Пауза WinDivert (Apex Legends)";
                else if (anyActive)
                    trayText = "ApexConnect: Работает частично";
                else
                    trayText = "ApexConnect: Остановлен";

                if (trayText.Length > 63) trayText = trayText.Substring(0, 63);
                if (!string.Equals(_trayIcon.Text, trayText, StringComparison.Ordinal))
                    _trayIcon.Text = trayText;
            }
        }

        private static void UpdateQuickPillStyle(Button btn, bool active, ref bool? cachedState)
        {
            if (btn == null || cachedState == active) return;
            cachedState = active;
            btn.Background = active ? Theme.StatusGreenSoft : Brushes.Transparent;
            string p = btn.Tag as string;
            if (!string.IsNullOrEmpty(p))
            {
                btn.Content = Theme.CreateIcon(p, 15, active ? Theme.StatusGreen : Theme.TextSecondary, false, active ? 1.9 : 1.7);
            }
        }

        private void SetupTrayIcon()
        {
            try
            {
                if (_startMinimizedArg && Assembly.GetExecutingAssembly().Location.IndexOf(@"\ApexConnect\build\", StringComparison.OrdinalIgnoreCase) >= 0)
                    return;

                System.Drawing.Icon trayIco = null;
                try
                {
                    using (Stream iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ApexConnect.ico"))
                    {
                        if (iconStream != null)
                            trayIco = new System.Drawing.Icon(iconStream);
                    }
                }
                catch { }
                if (trayIco == null)
                    trayIco = System.Drawing.SystemIcons.Application;

                var menu = new System.Windows.Forms.ContextMenuStrip();
                var itemOpen = new System.Windows.Forms.ToolStripMenuItem("Открыть ApexConnect");
                itemOpen.Font = new System.Drawing.Font(itemOpen.Font, System.Drawing.FontStyle.Bold);
                itemOpen.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() => ShowFromTray()));

                var itemToggle = new System.Windows.Forms.ToolStripMenuItem("Включить / Остановить все модули");
                itemToggle.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() => ToggleAllAction()));

                var itemApex = new System.Windows.Forms.ToolStripMenuItem("Запустить Apex Legends");
                itemApex.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() => LaunchApexAction()));

                var itemExit = new System.Windows.Forms.ToolStripMenuItem("Полный выход");
                itemExit.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() => ForceExit()));

                menu.Items.Add(itemOpen);
                menu.Items.Add(itemToggle);
                menu.Items.Add(itemApex);
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                menu.Items.Add(itemExit);

                _trayIcon = new System.Windows.Forms.NotifyIcon
                {
                    Icon = trayIco,
                    Text = "ApexConnect — Работает в фоне",
                    ContextMenuStrip = menu,
                    Visible = true
                };
                _trayIcon.DoubleClick += (s, e) => Dispatcher.BeginInvoke(new Action(() => ShowFromTray()));
            }
            catch { }
        }

        private void ShowTrayNotification(string title, string message, System.Windows.Forms.ToolTipIcon icon = System.Windows.Forms.ToolTipIcon.Info)
        {
            if (_isShuttingDown || string.IsNullOrWhiteSpace(message))
                return;
            try
            {
                if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (!_isShuttingDown && _trayIcon != null && _trayIcon.Visible)
                                _trayIcon.ShowBalloonTip(5000, title ?? "ApexConnect", message, icon);
                        }
                        catch { }
                    }));
                }
            }
            catch { }
        }

        private void SetupShowWindowListener()
        {
            try
            {
                bool createdNew;
                try
                {
                    _showWindowEvent = new EventWaitHandle(
                        false,
                        EventResetMode.AutoReset,
                        Program.ShowWindowEventName,
                        out createdNew,
                        Program.CreateEveryoneEventSecurity());
                }
                catch
                {
                    _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowWindowEventName);
                }
                _showWindowWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                    _showWindowEvent,
                    (state, timedOut) =>
                    {
                        if (timedOut || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                            return;
                        Dispatcher.BeginInvoke(new Action(() => ShowFromTray()));
                    },
                    null,
                    -1,
                    false);
            }
            catch { }
        }

        private void HideToTray()
        {
            ShowInTaskbar = false;
            Hide();
        }

        private void ShowFromTray()
        {
            ShowInTaskbar = true;
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            bool prevTop = Topmost;
            Topmost = true;
            Activate();
            Focus();
            Topmost = prevTop;
        }

        private void OnMainWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_forceRealExit && _config.MinimizeToTrayOnClose && _trayIcon != null)
            {
                e.Cancel = true;
                try
                {
                    SyncConfigFromUi();
                    LauncherService.SaveConfig(_config);
                }
                catch { }
                HideToTray();
                return;
            }
            CleanupOnExit();
        }

        private void ForceExit()
        {
            _forceRealExit = true;
            Close();
        }

        private void CleanupOnExit()
        {
            if (_cleanedUp) return;
            _cleanedUp = true;
            _isShuttingDown = true;

            try { EmbeddedZapretEngine.MarkShuttingDown(); } catch { }
            try { CancelActiveAutoSearch(); } catch { }
            try { _statusTimer.Stop(); } catch { }
            try { _shutdownCts.Cancel(); } catch { }
            try
            {
                if (_logHandler != null)
                {
                    LoggerService.OnLog -= _logHandler;
                    _logHandler = null;
                }
            }
            catch { }
            try { ClearStaleThemeOverlays(); } catch { }
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    var menu = _trayIcon.ContextMenuStrip;
                    var ico = _trayIcon.Icon;
                    _trayIcon.ContextMenuStrip = null;
                    _trayIcon.Icon = null;
                    _trayIcon.Dispose();
                    if (menu != null) { try { menu.Dispose(); } catch { } }
                    if (ico != null) { try { ico.Dispose(); } catch { } }
                    _trayIcon = null;
                }
            }
            catch { }
            try
            {
                SyncConfigFromUi();
                LauncherService.SaveConfig(_config);
            }
            catch { }
            try { _proxy.Dispose(); } catch { }
            try { _tgWs.Dispose(); } catch { }
            try { EmbeddedZapretEngine.Stop(); } catch { }
            try { _shutdownCts.Dispose(); } catch { }
            try
            {
                if (_showWindowWaitHandle != null)
                {
                    _showWindowWaitHandle.Unregister(null);
                    _showWindowWaitHandle = null;
                }
            }
            catch { }
            try
            {
                if (_showWindowEvent != null)
                {
                    _showWindowEvent.Dispose();
                    _showWindowEvent = null;
                }
            }
            catch { }
            try { Program.ReleaseSingleInstanceMutex(); } catch { }
        }
    }
}
