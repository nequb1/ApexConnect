using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

[assembly: AssemblyTitle("ApexConnect Setup")]
[assembly: AssemblyDescription("Установщик и деинсталлятор ApexConnect")]
[assembly: AssemblyCompany("ApexConnect")]
[assembly: AssemblyProduct("ApexConnect")]
[assembly: AssemblyCopyright("Copyright © 2026 ApexConnect")]
[assembly: AssemblyVersion("6.0.2.0")]
[assembly: AssemblyFileVersion("6.0.2.0")]
[assembly: AssemblyInformationalVersion("6.0.2")]

namespace ApexConnectInstaller
{
    public enum InstallerTheme
    {
        Light,
        Dark
    }

    internal sealed class Win32WindowWrapper : WinForms.IWin32Window
    {
        public IntPtr Handle { get; private set; }
        public Win32WindowWrapper(IntPtr handle) { Handle = handle; }
    }

    internal sealed class InstallerPalette
    {
        public Color BgTop;
        public Color BgBottom;
        public Color Border;
        public Color Divider;
        public Color TextPrimary;
        public Color TextMuted;
        public Color CardBg;
        public Color CardBorder;
        public Color SelectedCardBg;
        public Color Accent;
        public Color InputBg;
        public Color InputBorder;
        public Color PillTrack;
        public Color PillDoneBg;
        public Color PillDoneFg;
        public Color ChipActiveBg;
        public Color ChipActiveFg;
        public Color InfoBg;
        public Color InfoBorder;
        public Color InfoText;

        public static InstallerPalette ForTheme(InstallerTheme theme)
        {
            if (theme == InstallerTheme.Dark)
            {
                return new InstallerPalette
                {
                    BgTop = Color.FromRgb(15, 23, 42),
                    BgBottom = Color.FromRgb(19, 28, 46),
                    Border = Color.FromRgb(45, 58, 82),
                    Divider = Color.FromRgb(36, 48, 68),
                    TextPrimary = Color.FromRgb(226, 232, 240),
                    TextMuted = Color.FromRgb(148, 163, 184),
                    CardBg = Color.FromRgb(26, 36, 56),
                    CardBorder = Color.FromRgb(46, 61, 86),
                    SelectedCardBg = Color.FromRgb(12, 46, 38),
                    Accent = Color.FromRgb(16, 185, 129),
                    InputBg = Color.FromRgb(15, 23, 42),
                    InputBorder = Color.FromRgb(63, 79, 107),
                    PillTrack = Color.FromRgb(30, 41, 59),
                    PillDoneBg = Color.FromRgb(6, 78, 59),
                    PillDoneFg = Color.FromRgb(167, 243, 208),
                    ChipActiveBg = Color.FromRgb(16, 185, 129),
                    ChipActiveFg = Colors.White,
                    InfoBg = Color.FromRgb(23, 37, 84),
                    InfoBorder = Color.FromRgb(59, 130, 246),
                    InfoText = Color.FromRgb(191, 219, 254)
                };
            }

            return new InstallerPalette
            {
                BgTop = Color.FromRgb(246, 248, 252),
                BgBottom = Color.FromRgb(237, 242, 250),
                Border = Color.FromRgb(216, 224, 236),
                Divider = Color.FromRgb(226, 233, 244),
                TextPrimary = Color.FromRgb(30, 41, 59),
                TextMuted = Color.FromRgb(100, 116, 139),
                CardBg = Colors.White,
                CardBorder = Color.FromRgb(221, 229, 240),
                SelectedCardBg = Color.FromRgb(236, 253, 245),
                Accent = Color.FromRgb(16, 185, 129),
                InputBg = Color.FromRgb(248, 250, 252),
                InputBorder = Color.FromRgb(203, 213, 225),
                PillTrack = Color.FromRgb(226, 232, 240),
                PillDoneBg = Color.FromRgb(209, 250, 229),
                PillDoneFg = Color.FromRgb(6, 95, 70),
                ChipActiveBg = Colors.White,
                ChipActiveFg = Color.FromRgb(30, 41, 59),
                InfoBg = Color.FromRgb(239, 246, 255),
                InfoBorder = Color.FromRgb(147, 197, 253),
                InfoText = Color.FromRgb(30, 64, 175)
            };
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            bool uninstallMode = false;
            bool startAtFolderStep = false;
            bool forceMachineScope = false;
            string customDirArg = null;
            InstallerTheme initialTheme = DetectSystemLightTheme() ? InstallerTheme.Light : InstallerTheme.Dark;
            bool verifyUiOnly = false;
            bool silentUpdate = false;

            if (args != null)
            {
                foreach (string raw in args)
                {
                    if (string.IsNullOrEmpty(raw)) continue;
                    if (string.Equals(raw, "--uninstall", StringComparison.OrdinalIgnoreCase))
                        uninstallMode = true;
                    else if (string.Equals(raw, "--step=2", StringComparison.OrdinalIgnoreCase))
                        startAtFolderStep = true;
                    else if (string.Equals(raw, "--scope=machine", StringComparison.OrdinalIgnoreCase))
                        forceMachineScope = true;
                    else if (string.Equals(raw, "--theme=dark", StringComparison.OrdinalIgnoreCase))
                        initialTheme = InstallerTheme.Dark;
                    else if (string.Equals(raw, "--theme=light", StringComparison.OrdinalIgnoreCase))
                        initialTheme = InstallerTheme.Light;
                    else if (raw.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                        customDirArg = raw.Substring(6).Trim('"', ' ');
                    else if (string.Equals(raw, "--verify-ui", StringComparison.OrdinalIgnoreCase))
                        verifyUiOnly = true;
                    else if (string.Equals(raw, "--silent-update", StringComparison.OrdinalIgnoreCase))
                        silentUpdate = true;
                }
            }

            if (silentUpdate && !string.IsNullOrWhiteSpace(customDirArg))
            {
                SetupWindow.RunSilentUpdate(customDirArg);
                return;
            }

            // If launched directly as Uninstall.exe from installation folder, enter uninstall mode automatically
            string selfExeName = System.IO.Path.GetFileName(Assembly.GetExecutingAssembly().Location);
            if (!uninstallMode && string.Equals(selfExeName, "Uninstall.exe", StringComparison.OrdinalIgnoreCase))
                uninstallMode = true;

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var window = new SetupWindow(uninstallMode, startAtFolderStep, forceMachineScope, initialTheme, verifyUiOnly, customDirArg);
            app.Run(window);
        }

        private static bool DetectSystemLightTheme()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val is int)
                            return ((int)val) == 1;
                    }
                }
            }
            catch { }
            return true;
        }
    }

    public class SetupWindow : Window
    {
        private const string AppName = "ApexConnect";
        private const string AppVersion = "6.0.2";
        private const string Publisher = "ApexConnect";
        private const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ApexConnect";
        private const string AppCompatLayersKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";

        private readonly bool _uninstallMode;
        private readonly bool _verifyUiOnly;

        private InstallerTheme _theme;
        private bool _installAllUsers;
        private int _currentStep; // 0 = Scope, 1 = Folder & Options, 2 = Progress, 3 = Finish; Uninstall: 0 = Confirm, 2 = Progress, 3 = Finish
        private bool _isBusy;

        // Palette references updated cleanly on theme switch
        private Border _rootCard;
        private Border _headerDivider;
        private Border _footerDivider;
        private Border _stepBarBorder;
        private TextBlock _headerTitle;
        private TextBlock _headerSub;
        private TextBlock _versionTag;
        private Button _btnThemeLight;
        private Button _btnThemeDark;
        private Button _btnMin;
        private Button _btnClose;

        private ContentControl _pageHost;
        private Button _btnBack;
        private Button _btnNext;
        private Button _btnCancel;
        private readonly List<Border> _stepPills = new List<Border>();
        private readonly List<TextBlock> _stepLabels = new List<TextBlock>();

        // Step 1 controls
        private Border _cardMachine;
        private Border _cardUser;
        private Ellipse _radioMachineOuter;
        private Ellipse _radioMachineInner;
        private Ellipse _radioUserOuter;
        private Ellipse _radioUserInner;
        private TextBlock _txtScopeHint;
        private Border _existingBanner;
        private TextBlock _txtExistingInfo;

        // Step 2 controls
        private TextBox _txtInstallPath;
        private Button _btnBrowse;
        private TextBlock _txtSpaceInfo;
        private CheckBox _chkRunAsAdmin;
        private CheckBox _chkDesktopShortcut;
        private CheckBox _chkStartMenuShortcut;
        private CheckBox _chkAutoStart;
        private CheckBox _chkDefenderExclusion;

        // Step 3 controls (Progress)
        private TextBlock _txtProgressTitle;
        private TextBlock _txtProgressPercent;
        private Border _progressTrack;
        private Border _progressFill;
        private TextBox _txtLog;

        // Step 4 controls (Finish)
        private Border _finishBadge;
        private TextBlock _txtFinishTitle;
        private TextBlock _txtFinishSummary;
        private CheckBox _chkLaunchAfter;
        private Button _btnOpenFolder;

        // Uninstall confirm controls
        private CheckBox _chkRemoveUserData;
        private string _uninstallTargetDir;
        private bool _uninstallMachineScope;

        private bool _optRunAsAdmin = true;
        private bool _optDesktopShortcut = true;
        private bool _optStartMenuShortcut = true;
        private bool _optAutoStart = true;
        private bool _optDefenderExclusion = false;
        private bool _optLaunchAfter = true;
        private bool _optRemoveUserData = false;
        private string _customPathMachine = @"C:\Program Files\ApexConnect";
        private string _customPathUser;

        public SetupWindow(bool uninstallMode, bool startAtFolderStep, bool forceMachineScope, InstallerTheme initialTheme, bool verifyUiOnly, string customDirArg = null)
        {
            _uninstallMode = uninstallMode;
            _verifyUiOnly = verifyUiOnly;
            _theme = initialTheme;
            _customPathUser = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", AppName);

            DetectUninstallContext();
            _installAllUsers = forceMachineScope || IsAdministrator() || HasMachineInstall();
            if (!string.IsNullOrWhiteSpace(customDirArg))
            {
                if (_installAllUsers) _customPathMachine = customDirArg;
                else _customPathUser = customDirArg;
            }
            _currentStep = uninstallMode ? 0 : (startAtFolderStep ? 1 : 0);

            Title = uninstallMode ? "Удаление ApexConnect" : "Установка ApexConnect";
            Width = 680;
            Height = 590;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            RenderOptions.SetClearTypeHint(this, ClearTypeHint.Enabled);

            try
            {
                Icon = LoadEmbeddedIcon();
            }
            catch { }

            RegisterModernControlStyles();
            BuildShell();
            RenderCurrentStep();
            ApplyTheme();

            if (_verifyUiOnly)
            {
                Loaded += delegate
                {
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                    timer.Tick += delegate
                    {
                        timer.Stop();
                        Close();
                    };
                    timer.Start();
                };
            }
        }

        private void DetectUninstallContext()
        {
            if (!_uninstallMode) return;
            string selfDir = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "";
            _uninstallTargetDir = selfDir;
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            _uninstallMachineScope = !string.IsNullOrEmpty(progFiles) &&
                selfDir.StartsWith(progFiles, StringComparison.OrdinalIgnoreCase);

            bool selfHasApp = !string.IsNullOrEmpty(selfDir) &&
                File.Exists(System.IO.Path.Combine(selfDir, "ApexConnect.exe"));

            string hklmLoc = null;
            try
            {
                using (var hklm = Registry.LocalMachine.OpenSubKey(UninstallSubKey))
                {
                    if (hklm != null) hklmLoc = hklm.GetValue("InstallLocation") as string;
                }
            }
            catch { }

            string hkcuLoc = null;
            try
            {
                using (var hkcu = Registry.CurrentUser.OpenSubKey(UninstallSubKey))
                {
                    if (hkcu != null) hkcuLoc = hkcu.GetValue("InstallLocation") as string;
                }
            }
            catch { }

            // Prioritize the directory where this Uninstall.exe actually lives to avoid removing a different installation
            if (selfHasApp)
            {
                _uninstallTargetDir = selfDir;
                if (!string.IsNullOrEmpty(hklmLoc) &&
                    string.Equals(selfDir.TrimEnd('\\'), hklmLoc.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    _uninstallMachineScope = true;
                }
                else if (!string.IsNullOrEmpty(hkcuLoc) &&
                    string.Equals(selfDir.TrimEnd('\\'), hkcuLoc.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    _uninstallMachineScope = false;
                }
                return;
            }

            if (!string.IsNullOrEmpty(hklmLoc))
            {
                _uninstallTargetDir = hklmLoc;
                _uninstallMachineScope = true;
                return;
            }

            if (!string.IsNullOrEmpty(hkcuLoc))
            {
                _uninstallTargetDir = hkcuLoc;
                _uninstallMachineScope = false;
            }
        }

        private void BuildShell()
        {
            var outerMargin = new Grid { Margin = new Thickness(16) };

            _rootCard = new Border
            {
                CornerRadius = new CornerRadius(20),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    Direction = 270,
                    ShadowDepth = 6,
                    BlurRadius = 22,
                    Opacity = 0.24
                }
            };

            var rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(68) });

            // Row 0: Draggable Header
            var headerGrid = new Grid { Background = Brushes.Transparent, Margin = new Thickness(22, 0, 16, 0) };
            headerGrid.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch { }
                }
            };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBox = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromRgb(16, 185, 129)),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            try
            {
                var img = new Image
                {
                    Source = LoadEmbeddedIcon(),
                    Width = 24,
                    Height = 24,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                iconBox.Child = img;
            }
            catch { }
            Grid.SetColumn(iconBox, 0);
            headerGrid.Children.Add(iconBox);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _headerTitle = new TextBlock
            {
                Text = _uninstallMode ? "Удаление ApexConnect" : "Установка ApexConnect",
                FontSize = 16,
                FontWeight = FontWeights.SemiBold
            };
            _headerSub = new TextBlock
            {
                Text = _uninstallMode
                    ? "Мастер корректного удаления компонентов"
                    : "DPI-обход + Telegram WS + PAC прокси • v" + AppVersion,
                FontSize = 11.5,
                Margin = new Thickness(0, 1, 0, 0)
            };
            titleStack.Children.Add(_headerTitle);
            titleStack.Children.Add(_headerSub);
            Grid.SetColumn(titleStack, 1);
            headerGrid.Children.Add(titleStack);

            // Theme toggle pill + Window controls
            var rightStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var themeWrap = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 12, 0)
            };
            var themeRow = new StackPanel { Orientation = Orientation.Horizontal };
            _btnThemeLight = CreateThemeChipButton("Светлая", () => { _theme = InstallerTheme.Light; ApplyTheme(); });
            _btnThemeDark = CreateThemeChipButton("Тёмная", () => { _theme = InstallerTheme.Dark; ApplyTheme(); });
            themeRow.Children.Add(_btnThemeLight);
            themeRow.Children.Add(_btnThemeDark);
            themeWrap.Child = themeRow;
            themeWrap.Tag = "ThemeWrap";
            rightStack.Children.Add(themeWrap);

            _btnMin = CreateChromeButton("—", () => WindowState = WindowState.Minimized);
            _btnClose = CreateChromeButton("✕", () =>
            {
                if (!_isBusy) Close();
            });
            _btnClose.Margin = new Thickness(4, 0, 0, 0);
            rightStack.Children.Add(_btnMin);
            rightStack.Children.Add(_btnClose);
            Grid.SetColumn(rightStack, 2);
            headerGrid.Children.Add(rightStack);

            _headerDivider = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerGrid };
            Grid.SetRow(_headerDivider, 0);
            rootGrid.Children.Add(_headerDivider);

            // Row 1: Step indicator bar
            _stepBarBorder = new Border { Padding = new Thickness(22, 10, 22, 10) };
            var stepPanel = new StackPanel { Orientation = Orientation.Horizontal };
            string[] stepTitles = _uninstallMode
                ? new[] { "1. Подтверждение", "2. Удаление", "3. Готово" }
                : new[] { "1. Опции", "2. Папка", "3. Установка", "4. Готово" };
            for (int i = 0; i < stepTitles.Length; i++)
            {
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 8, 0),
                    BorderThickness = new Thickness(1)
                };
                var lbl = new TextBlock { Text = stepTitles[i], FontSize = 11.5, FontWeight = FontWeights.Medium };
                pill.Child = lbl;
                _stepPills.Add(pill);
                _stepLabels.Add(lbl);
                stepPanel.Children.Add(pill);
            }
            _stepBarBorder.Child = stepPanel;
            Grid.SetRow(_stepBarBorder, 1);
            rootGrid.Children.Add(_stepBarBorder);

            // Row 2: Page content area (wrapped in ScrollViewer so options never clip on any DPI)
            _pageHost = new ContentControl();
            var pageScroll = new ScrollViewer
            {
                Margin = new Thickness(22, 6, 22, 10),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _pageHost
            };
            Grid.SetRow(pageScroll, 2);
            rootGrid.Children.Add(pageScroll);

            // Row 3: Footer navigation
            var footerGrid = new Grid { Margin = new Thickness(22, 0, 22, 0) };
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _versionTag = new TextBlock
            {
                Text = AppName + " v" + AppVersion,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_versionTag, 0);
            footerGrid.Children.Add(_versionTag);

            var navRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _btnBack = CreateActionButton("< Назад", false, OnBackClick);
            _btnBack.Margin = new Thickness(0, 0, 8, 0);
            _btnNext = CreateActionButton("Далее >", true, OnNextClick);
            _btnCancel = CreateActionButton("Отмена", false, () => { if (!_isBusy) Close(); });
            _btnCancel.Margin = new Thickness(8, 0, 0, 0);

            navRow.Children.Add(_btnBack);
            navRow.Children.Add(_btnNext);
            navRow.Children.Add(_btnCancel);
            Grid.SetColumn(navRow, 1);
            footerGrid.Children.Add(navRow);

            _footerDivider = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = footerGrid };
            Grid.SetRow(_footerDivider, 3);
            rootGrid.Children.Add(_footerDivider);

            _rootCard.Child = rootGrid;
            outerMargin.Children.Add(_rootCard);
            Content = outerMargin;
        }

        private void RenderCurrentStep()
        {
            if (_uninstallMode)
            {
                if (_currentStep == 0) _pageHost.Content = BuildUninstallConfirmPage();
                else if (_currentStep == 2) _pageHost.Content = BuildProgressPage(true);
                else _pageHost.Content = BuildFinishPage(true);
            }
            else
            {
                if (_currentStep == 0) _pageHost.Content = BuildScopePage();
                else if (_currentStep == 1) _pageHost.Content = BuildFolderPage();
                else if (_currentStep == 2) _pageHost.Content = BuildProgressPage(false);
                else _pageHost.Content = BuildFinishPage(false);
            }
            UpdateFooterAndSteps();
            ApplyTheme();
        }

        private UIElement BuildScopePage()
        {
            var stack = new StackPanel();
            stack.Children.Add(CreateSectionHeader(
                "Выберите опции установки",
                "Для кого следует установить приложение? Выберите, будет ли оно доступно всем пользователям компьютера или только вашей учётной записи."));

            _cardMachine = CreateRadioCard(
                "Для всех пользователей данного компьютера",
                @"Установка в C:\Program Files\ApexConnect (потребуются права администратора)",
                out _radioMachineOuter, out _radioMachineInner,
                () => { _installAllUsers = true; RefreshScopeCards(); UpdateFooterAndSteps(); });
            _cardMachine.Margin = new Thickness(0, 14, 0, 10);
            stack.Children.Add(_cardMachine);

            string userName = Environment.UserName ?? "текущего пользователя";
            _cardUser = CreateRadioCard(
                string.Format("Только для меня ({0})", userName),
                string.Format("Установка в {0} (без изменения Program Files)", _customPathUser),
                out _radioUserOuter, out _radioUserInner,
                () => { _installAllUsers = false; RefreshScopeCards(); UpdateFooterAndSteps(); });
            stack.Children.Add(_cardUser);

            _txtScopeHint = new TextBlock
            {
                FontSize = 11.5,
                Margin = new Thickness(2, 12, 2, 0),
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(_txtScopeHint);

            _existingBanner = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 14, 0, 0)
            };
            _txtExistingInfo = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
            _existingBanner.Child = _txtExistingInfo;
            stack.Children.Add(_existingBanner);

            RefreshScopeCards();
            return stack;
        }

        private UIElement BuildFolderPage()
        {
            var stack = new StackPanel();
            stack.Children.Add(CreateSectionHeader(
                "Папка установки и параметры",
                "Выберите папку назначения и отметьте нужные ярлыки и режим запуска."));

            string currentPath = _installAllUsers ? _customPathMachine : _customPathUser;

            var folderCard = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 12, 0, 10),
                Tag = "SubCard"
            };
            var folderStack = new StackPanel();
            folderStack.Children.Add(new TextBlock
            {
                Text = "Папка назначения",
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var pathRow = new Grid();
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _txtInstallPath = new TextBox
            {
                Text = currentPath,
                Height = 36,
                Padding = new Thickness(10, 0, 10, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 12.5
            };
            _txtInstallPath.TextChanged += (s, e) =>
            {
                if (_installAllUsers) _customPathMachine = _txtInstallPath.Text;
                else _customPathUser = _txtInstallPath.Text;
                UpdateSpaceReadout();
            };
            Grid.SetColumn(_txtInstallPath, 0);
            pathRow.Children.Add(_txtInstallPath);

            _btnBrowse = CreateActionButton("Обзор…", false, OnBrowseFolderClick);
            _btnBrowse.Height = 36;
            _btnBrowse.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(_btnBrowse, 1);
            pathRow.Children.Add(_btnBrowse);
            folderStack.Children.Add(pathRow);

            _txtSpaceInfo = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0) };
            folderStack.Children.Add(_txtSpaceInfo);
            folderCard.Child = folderStack;
            stack.Children.Add(folderCard);

            var optCard = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Tag = "SubCard"
            };
            var optStack = new StackPanel();
            optStack.Children.Add(new TextBlock
            {
                Text = "Дополнительные параметры",
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, 0, 0, 6)
            });

            _chkRunAsAdmin = CreateOptionCheckBox("Запускать ApexConnect от имени администратора (для WinDivert / Zapret)", _optRunAsAdmin, v => _optRunAsAdmin = v);
            _chkDesktopShortcut = CreateOptionCheckBox("Создать ярлык на Рабочем столе", _optDesktopShortcut, v => _optDesktopShortcut = v);
            _chkStartMenuShortcut = CreateOptionCheckBox("Добавить в меню «Пуск» и список программ Windows", _optStartMenuShortcut, v => _optStartMenuShortcut = v);
            _chkAutoStart = CreateOptionCheckBox("Включить автозапуск при входе в Windows", _optAutoStart, v => _optAutoStart = v);
            _chkDefenderExclusion = CreateOptionCheckBox("Добавить папку ApexConnect в исключения Защитника Windows", _optDefenderExclusion, v => _optDefenderExclusion = v);

            optStack.Children.Add(_chkRunAsAdmin);
            optStack.Children.Add(_chkDesktopShortcut);
            optStack.Children.Add(_chkStartMenuShortcut);
            optStack.Children.Add(_chkAutoStart);
            optStack.Children.Add(_chkDefenderExclusion);
            optCard.Child = optStack;
            stack.Children.Add(optCard);

            UpdateSpaceReadout();
            return stack;
        }

        private UIElement BuildUninstallConfirmPage()
        {
            var stack = new StackPanel();
            stack.Children.Add(CreateSectionHeader(
                "Удаление ApexConnect",
                "Мастер остановит работающие службы, удалит файлы программы, ярлыки и записи реестра."));

            var infoCard = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 14, 0, 12),
                Tag = "SubCard"
            };
            var infoStack = new StackPanel();
            infoStack.Children.Add(new TextBlock { Text = "Папка удаления:", FontSize = 12, FontWeight = FontWeights.SemiBold });
            infoStack.Children.Add(new TextBlock { Text = _uninstallTargetDir, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
            infoCard.Child = infoStack;
            stack.Children.Add(infoCard);

            _chkRemoveUserData = CreateOptionCheckBox(
                "Также удалить настройки (config.json) и распакованный движок из AppData",
                _optRemoveUserData,
                v => _optRemoveUserData = v);
            stack.Children.Add(_chkRemoveUserData);
            return stack;
        }

        private UIElement BuildProgressPage(bool isUninstall)
        {
            var stack = new StackPanel();
            stack.Children.Add(CreateSectionHeader(
                isUninstall ? "Идёт удаление..." : "Идёт установка...",
                isUninstall ? "Удаление компонентов ApexConnect и очистка ярлыков." : "Копирование файлов и настройка параметров запуска."));

            var row = new Grid { Margin = new Thickness(0, 14, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _txtProgressTitle = new TextBlock { Text = "Подготовка...", FontSize = 12.5, FontWeight = FontWeights.Medium };
            _txtProgressPercent = new TextBlock { Text = "0%", FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            Grid.SetColumn(_txtProgressTitle, 0);
            Grid.SetColumn(_txtProgressPercent, 1);
            row.Children.Add(_txtProgressTitle);
            row.Children.Add(_txtProgressPercent);
            stack.Children.Add(row);

            _progressTrack = new Border
            {
                Height = 12,
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 0, 14)
            };
            _progressFill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromRgb(16, 185, 129))
            };
            _progressTrack.Child = _progressFill;
            stack.Children.Add(_progressTrack);

            _txtLog = new TextBox
            {
                Height = 180,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas, Segoe UI"),
                FontSize = 11.5,
                Padding = new Thickness(10)
            };
            stack.Children.Add(_txtLog);
            return stack;
        }

        private UIElement BuildFinishPage(bool isUninstall)
        {
            var stack = new StackPanel();
            var hero = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 8, 0, 14)
            };
            _finishBadge = new Border
            {
                Width = 46,
                Height = 46,
                CornerRadius = new CornerRadius(23),
                Background = new SolidColorBrush(Color.FromRgb(16, 185, 129)),
                Margin = new Thickness(0, 0, 14, 0),
                Child = new TextBlock
                {
                    Text = "✓",
                    Foreground = Brushes.White,
                    FontSize = 22,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            hero.Children.Add(_finishBadge);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _txtFinishTitle = new TextBlock
            {
                Text = isUninstall ? "ApexConnect полностью удалён" : "Установка ApexConnect завершена!",
                FontSize = 18,
                FontWeight = FontWeights.SemiBold
            };
            titleStack.Children.Add(_txtFinishTitle);
            hero.Children.Add(titleStack);
            stack.Children.Add(hero);

            var summaryCard = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 14),
                Tag = "SubCard"
            };
            _txtFinishSummary = new TextBlock
            {
                Text = isUninstall
                    ? "Все файлы программы, ярлыки и системные записи успешно удалены с компьютера."
                    : BuildInstallSummaryText(),
                FontSize = 12.5,
                LineHeight = 20,
                TextWrapping = TextWrapping.Wrap
            };
            summaryCard.Child = _txtFinishSummary;
            stack.Children.Add(summaryCard);

            if (!isUninstall)
            {
                _chkLaunchAfter = CreateOptionCheckBox("Запустить ApexConnect сразу после закрытия установщика", _optLaunchAfter, v => _optLaunchAfter = v);
                stack.Children.Add(_chkLaunchAfter);

                _btnOpenFolder = CreateActionButton("Открыть папку установки", false, () =>
                {
                    try
                    {
                        string dir = GetTargetInstallDir();
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            string explorerExe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                            using (Process p = Process.Start(new ProcessStartInfo
                            {
                                FileName = explorerExe,
                                Arguments = "\"" + dir + "\"",
                                UseShellExecute = false
                            })) { }
                        }
                    }
                    catch { }
                });
                _btnOpenFolder.HorizontalAlignment = HorizontalAlignment.Left;
                _btnOpenFolder.Margin = new Thickness(0, 10, 0, 0);
                stack.Children.Add(_btnOpenFolder);
            }

            return stack;
        }

        private string BuildInstallSummaryText()
        {
            string dir = GetTargetInstallDir();
            var lines = new List<string>();
            lines.Add(string.Format("Папка установки: {0}", dir));
            lines.Add(string.Format("Режим: {0}", _installAllUsers ? "Для всех пользователей" : "Только для текущего пользователя"));
            lines.Add(string.Format("Запуск от имени администратора: {0}", _optRunAsAdmin ? "Включён (~ RUNASADMIN)" : "Стандартный"));
            lines.Add(string.Format("Ярлыки: {0}",
                (_optDesktopShortcut ? "Рабочий стол" : "") +
                (_optDesktopShortcut && _optStartMenuShortcut ? " + " : "") +
                (_optStartMenuShortcut ? "Меню «Пуск»" : (!_optDesktopShortcut ? "Нет" : ""))));
            return string.Join("\n", lines.ToArray());
        }

        private Border CreateRadioCard(string title, string subtitle, out Ellipse outerRing, out Ellipse innerDot, Action onSelect)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1.5),
                Padding = new Thickness(14, 12, 14, 12),
                Cursor = Cursors.Hand
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var ringGrid = new Grid
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(0, 2, 12, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            outerRing = new Ellipse { Width = 20, Height = 20, StrokeThickness = 2 };
            innerDot = new Ellipse { Width = 10, Height = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            ringGrid.Children.Add(outerRing);
            ringGrid.Children.Add(innerDot);
            Grid.SetColumn(ringGrid, 0);
            grid.Children.Add(ringGrid);

            var txtStack = new StackPanel();
            txtStack.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            txtStack.Children.Add(new TextBlock { Text = subtitle, FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap, Tag = "Muted" });
            Grid.SetColumn(txtStack, 1);
            grid.Children.Add(txtStack);

            card.Child = grid;
            card.MouseLeftButtonUp += (s, e) => onSelect();
            return card;
        }

        private StackPanel CreateSectionHeader(string title, string subtitle)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 16.5,
                FontWeight = FontWeights.Medium
            });
            sp.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 12.5,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Tag = "Muted"
            });
            return sp;
        }

        private CheckBox CreateOptionCheckBox(string text, bool initial, Action<bool> onChanged)
        {
            var cb = new CheckBox
            {
                Content = text,
                IsChecked = initial,
                FontSize = 12.5,
                Margin = new Thickness(0, 5, 0, 5),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            cb.Checked += (s, e) => onChanged(true);
            cb.Unchecked += (s, e) => onChanged(false);
            return cb;
        }

        private Button CreateThemeChipButton(string text, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                FontSize = 11.5,
                Padding = new Thickness(10, 4, 10, 4),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Tag = "ThemeChip"
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private Button CreateChromeButton(string text, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                Width = 30,
                Height = 30,
                FontSize = 12,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Tag = "ChromeBtn"
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private Button CreateActionButton(string text, bool isPrimary, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                Height = 36,
                MinWidth = 96,
                Padding = new Thickness(16, 0, 16, 0),
                FontSize = 12.5,
                FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Medium,
                BorderThickness = new Thickness(isPrimary ? 0 : 1),
                Cursor = Cursors.Hand,
                Tag = isPrimary ? "PrimaryBtn" : "SecondaryBtn"
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private void RefreshScopeCards()
        {
            if (_cardMachine == null || _cardUser == null) return;

            var pal = InstallerPalette.ForTheme(_theme);
            Color idleBg = _theme == InstallerTheme.Dark ? pal.PillTrack : pal.CardBg;

            _cardMachine.Background = new SolidColorBrush(_installAllUsers ? pal.SelectedCardBg : idleBg);
            _cardMachine.BorderBrush = new SolidColorBrush(_installAllUsers ? pal.Accent : pal.CardBorder);
            _radioMachineOuter.Stroke = new SolidColorBrush(_installAllUsers ? pal.Accent : pal.CardBorder);
            _radioMachineInner.Fill = new SolidColorBrush(_installAllUsers ? pal.Accent : Colors.Transparent);

            _cardUser.Background = new SolidColorBrush(!_installAllUsers ? pal.SelectedCardBg : idleBg);
            _cardUser.BorderBrush = new SolidColorBrush(!_installAllUsers ? pal.Accent : pal.CardBorder);
            _radioUserOuter.Stroke = new SolidColorBrush(!_installAllUsers ? pal.Accent : pal.CardBorder);
            _radioUserInner.Fill = new SolidColorBrush(!_installAllUsers ? pal.Accent : Colors.Transparent);

            if (_txtScopeHint != null)
            {
                _txtScopeHint.Text = _installAllUsers && !IsAdministrator()
                    ? "При нажатии «Далее >» Windows запросит права администратора (UAC) для записи в Program Files."
                    : "Установщик готов к переходу на выбор папки и параметров.";
            }

            if (_existingBanner != null && _txtExistingInfo != null)
            {
                string existingPath = FindExistingInstallLocation();
                if (!string.IsNullOrEmpty(existingPath))
                {
                    _existingBanner.Visibility = Visibility.Visible;
                    _txtExistingInfo.Text = string.Format("Уже найдена копия ApexConnect ({0}). При установке она будет аккуратно обновлена с сохранением настроек.", existingPath);
                }
                else
                {
                    _existingBanner.Visibility = Visibility.Collapsed;
                }
            }
        }

        private string FindExistingInstallLocation()
        {
            string[] candidates =
            {
                @"C:\Program Files\ApexConnect\ApexConnect.exe",
                System.IO.Path.Combine(_customPathUser, "ApexConnect.exe"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ApexConnect.exe")
            };
            foreach (string exe in candidates)
            {
                if (File.Exists(exe))
                    return System.IO.Path.GetDirectoryName(exe);
            }
            return null;
        }

        private bool HasMachineInstall()
        {
            return File.Exists(@"C:\Program Files\ApexConnect\ApexConnect.exe");
        }

        private void UpdateSpaceReadout()
        {
            if (_txtSpaceInfo == null) return;
            try
            {
                string root = System.IO.Path.GetPathRoot(GetTargetInstallDir());
                if (!string.IsNullOrEmpty(root))
                {
                    var drive = new DriveInfo(root);
                    double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    _txtSpaceInfo.Text = string.Format("Требуется места: ~3.5 МБ   |   Доступно на диске {0}: {1:0.0} ГБ", root.TrimEnd('\\'), freeGb);
                    return;
                }
            }
            catch { }
            _txtSpaceInfo.Text = "Требуется места: ~3.5 МБ";
        }

        private void OnBrowseFolderClick()
        {
            using (var dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "Выберите папку для установки ApexConnect";
                dlg.SelectedPath = GetTargetInstallDir();
                var owner = new Win32WindowWrapper(new WindowInteropHelper(this).Handle);
                if (dlg.ShowDialog(owner) == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                {
                    string chosen = dlg.SelectedPath.TrimEnd('\\');
                    if (!chosen.EndsWith(AppName, StringComparison.OrdinalIgnoreCase))
                        chosen = System.IO.Path.Combine(chosen, AppName);
                    _txtInstallPath.Text = chosen;
                }
            }
        }

        private void UpdateFooterAndSteps()
        {
            int activeIdx = _uninstallMode
                ? (_currentStep == 0 ? 0 : (_currentStep == 2 ? 1 : 2))
                : _currentStep;

            var pal = InstallerPalette.ForTheme(_theme);
            Color pillIdleBg = _theme == InstallerTheme.Dark ? pal.PillTrack : Color.FromRgb(241, 245, 249);

            for (int i = 0; i < _stepPills.Count; i++)
            {
                if (i == activeIdx)
                {
                    _stepPills[i].Background = new SolidColorBrush(pal.Accent);
                    _stepPills[i].BorderBrush = new SolidColorBrush(pal.Accent);
                    _stepLabels[i].Foreground = Brushes.White;
                }
                else if (i < activeIdx)
                {
                    _stepPills[i].Background = new SolidColorBrush(pal.PillDoneBg);
                    _stepPills[i].BorderBrush = new SolidColorBrush(pal.Accent);
                    _stepLabels[i].Foreground = new SolidColorBrush(pal.PillDoneFg);
                }
                else
                {
                    _stepPills[i].Background = new SolidColorBrush(pillIdleBg);
                    _stepPills[i].BorderBrush = new SolidColorBrush(pal.CardBorder);
                    _stepLabels[i].Foreground = new SolidColorBrush(pal.TextMuted);
                }
            }

            if (_uninstallMode)
            {
                _btnBack.Visibility = Visibility.Collapsed;
                _btnCancel.Visibility = _currentStep == 3 ? Visibility.Collapsed : Visibility.Visible;
                _btnCancel.IsEnabled = !_isBusy;
                if (_currentStep == 0)
                {
                    _btnNext.Content = CreateButtonTextWithShield("Удалить", _uninstallMachineScope && !IsAdministrator());
                    _btnNext.IsEnabled = true;
                }
                else if (_currentStep == 2)
                {
                    _btnNext.Content = "Удаление...";
                    _btnNext.IsEnabled = false;
                }
                else
                {
                    _btnNext.Content = "Готово";
                    _btnNext.IsEnabled = true;
                }
                return;
            }

            _btnBack.Visibility = (_currentStep == 1) ? Visibility.Visible : Visibility.Collapsed;
            _btnBack.IsEnabled = !_isBusy;
            _btnCancel.Visibility = (_currentStep == 3) ? Visibility.Collapsed : Visibility.Visible;
            _btnCancel.IsEnabled = !_isBusy;

            if (_currentStep == 0)
            {
                _btnNext.Content = CreateButtonTextWithShield("Далее >", _installAllUsers && !IsAdministrator());
                _btnNext.IsEnabled = true;
            }
            else if (_currentStep == 1)
            {
                _btnNext.Content = CreateButtonTextWithShield("Установить", _installAllUsers && !IsAdministrator());
                _btnNext.IsEnabled = true;
            }
            else if (_currentStep == 2)
            {
                _btnNext.Content = "Установка...";
                _btnNext.IsEnabled = false;
            }
            else
            {
                _btnNext.Content = "Готово";
                _btnNext.IsEnabled = true;
            }
        }

        private object CreateButtonTextWithShield(string text, bool showShield)
        {
            if (!showShield) return text;

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var shield = new Grid { Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            shield.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M7,1 L12.5,3 V7.2 C12.5,10.2 10.1,12.4 7,13.4 C3.9,12.4 1.5,10.2 1.5,7.2 V3 Z"),
                Fill = new SolidColorBrush(Color.FromRgb(251, 191, 36)),
                Stroke = Brushes.White,
                StrokeThickness = 1
            });
            row.Children.Add(shield);
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Tag = "OnPrimary", Foreground = Brushes.White });
            return row;
        }

        private void OnBackClick()
        {
            if (_isBusy) return;
            if (_currentStep == 1)
            {
                _currentStep = 0;
                RenderCurrentStep();
            }
        }

        private async void OnNextClick()
        {
            if (_isBusy) return;

            if (_uninstallMode)
            {
                if (_currentStep == 0)
                {
                    if (_uninstallMachineScope && !IsAdministrator())
                    {
                        RelaunchElevated("--uninstall", true);
                        return;
                    }
                    _currentStep = 2;
                    RenderCurrentStep();
                    await RunUninstallAsync();
                }
                else if (_currentStep == 3)
                {
                    Close();
                }
                return;
            }

            if (_currentStep == 0)
            {
                if (_installAllUsers && !IsAdministrator())
                {
                    string extra = BuildElevatedArgs(true, null);
                    RelaunchElevated(extra, false);
                    return;
                }
                _currentStep = 1;
                RenderCurrentStep();
            }
            else if (_currentStep == 1)
            {
                string targetDir = GetTargetInstallDir();
                string pathError;
                if (!ValidateInstallPath(targetDir, out pathError))
                {
                    MessageBox.Show(this, pathError, AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (RequiresElevationForDir(targetDir) && !IsAdministrator())
                {
                    string extra = BuildElevatedArgs(true, targetDir);
                    RelaunchElevated(extra, false);
                    return;
                }
                _currentStep = 2;
                RenderCurrentStep();
                await RunInstallAsync(targetDir);
            }
            else if (_currentStep == 3)
            {
                if (_optLaunchAfter)
                {
                    string exePath = System.IO.Path.Combine(GetTargetInstallDir(), "ApexConnect.exe");
                    if (File.Exists(exePath))
                    {
                        try
                        {
                            using (Process p = Process.Start(new ProcessStartInfo
                            {
                                FileName = exePath,
                                WorkingDirectory = GetTargetInstallDir(),
                                UseShellExecute = true,
                                Verb = _optRunAsAdmin ? "runas" : ""
                            })) { }
                        }
                        catch { }
                    }
                }
                Close();
            }
        }

        private string BuildElevatedArgs(bool machineScope, string customDir)
        {
            string args = string.Format("--step=2 --theme={0}", _theme == InstallerTheme.Dark ? "dark" : "light");
            if (machineScope) args += " --scope=machine";
            if (!string.IsNullOrWhiteSpace(customDir))
                args += string.Format(" --dir=\"{0}\"", customDir);
            return args;
        }

        private static string NormalizeDirWithTrailingSep(string dir)
        {
            string full = System.IO.Path.GetFullPath(dir);
            return full.EndsWith("\\", StringComparison.Ordinal) ? full : full + "\\";
        }

        private static bool IsPathInsideDirectory(string candidateDir, string baseDir)
        {
            if (string.IsNullOrWhiteSpace(candidateDir) || string.IsNullOrWhiteSpace(baseDir))
                return false;
            try
            {
                string cand = NormalizeDirWithTrailingSep(candidateDir);
                string root = NormalizeDirWithTrailingSep(baseDir);
                return cand.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool ValidateInstallPath(string dir, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(dir))
            {
                error = "Укажите папку установки.";
                return false;
            }
            string trimmed = dir.Trim();
            if (trimmed.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0 ||
                trimmed.StartsWith("\\\\", StringComparison.Ordinal) ||
                trimmed.Length < 3 || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/'))
            {
                error = "Укажите полный локальный путь (например, C:\\Program Files\\ApexConnect).";
                return false;
            }
            try
            {
                string full = System.IO.Path.GetFullPath(trimmed);
                string root = System.IO.Path.GetPathRoot(full);
                if (string.Equals(full.TrimEnd('\\'), (root ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    error = "Нельзя устанавливать в корень диска. Укажите подпапку (например, C:\\ApexConnect).";
                    return false;
                }
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (IsPathInsideDirectory(full, win))
                {
                    error = "Нельзя устанавливать в системную папку Windows.";
                    return false;
                }
                if (Directory.Exists(full))
                {
                    var di = new DirectoryInfo(full);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        error = "Папка установки не может быть символической ссылкой или точкой соединения.";
                        return false;
                    }
                }
            }
            catch
            {
                error = "Укажите корректный путь установки.";
                return false;
            }
            return true;
        }

        private void RelaunchElevated(string extraArgs, bool isUninstall)
        {
            try
            {
                using (Process p = Process.Start(new ProcessStartInfo
                {
                    FileName = Assembly.GetExecutingAssembly().Location,
                    Arguments = extraArgs,
                    UseShellExecute = true,
                    Verb = "runas"
                })) { }
                Close();
            }
            catch
            {
                string msg = isUninstall
                    ? "Не удалось получить права администратора. Запустите удаление от имени администратора."
                    : "Не удалось получить права администратора. Выберите установку «Только для меня».";
                MessageBox.Show(this, msg, AppName, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private static bool IsProtectedDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            if (dir.Length < 3 || dir[1] != ':' || (dir[2] != '\\' && dir[2] != '/')) return false;
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return IsPathInsideDirectory(dir, pf) ||
                   IsPathInsideDirectory(dir, pf86) ||
                   IsPathInsideDirectory(dir, win);
        }

        private static bool IsDirectoryAdminProtected(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
                return false;
            try
            {
                string full = System.IO.Path.GetFullPath(dirPath);
                if (!IsProtectedDirectory(full))
                    return false;

                DirectoryInfo cur = new DirectoryInfo(full);
                while (cur != null)
                {
                    if ((cur.Attributes & FileAttributes.ReparsePoint) != 0)
                        return false;
                    cur = cur.Parent;
                }

                var acl = Directory.GetAccessControl(full);
                var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier));
                var nonAdminSids = new[]
                {
                    new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null)
                };
                const FileSystemRights unsafeRights =
                    FileSystemRights.WriteData |
                    FileSystemRights.AppendData |
                    FileSystemRights.WriteExtendedAttributes |
                    FileSystemRights.WriteAttributes |
                    FileSystemRights.DeleteSubdirectoriesAndFiles |
                    FileSystemRights.Delete |
                    FileSystemRights.ChangePermissions |
                    FileSystemRights.TakeOwnership;

                foreach (FileSystemAccessRule rule in rules)
                {
                    if (rule.AccessControlType != AccessControlType.Allow) continue;
                    var sid = rule.IdentityReference as SecurityIdentifier;
                    if (sid == null) continue;
                    foreach (var badSid in nonAdminSids)
                    {
                        if (sid.Equals(badSid) && (rule.FileSystemRights & unsafeRights) != 0)
                            return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool RequiresElevationForDir(string dir)
        {
            return IsProtectedDirectory(dir);
        }

        private string GetTargetInstallDir()
        {
            string val = (_installAllUsers ? _customPathMachine : _customPathUser) ?? "";
            val = val.Trim();
            if (val.Length > 3)
                val = val.TrimEnd('\\');
            return val;
        }

        private static void ReplaceAppFilesTransactionally(string targetDir, bool copyUninstallExe)
        {
            string targetExe = System.IO.Path.Combine(targetDir, "ApexConnect.exe");
            string targetCfg = System.IO.Path.Combine(targetDir, "ApexConnect.exe.config");
            string targetUninst = System.IO.Path.Combine(targetDir, "Uninstall.exe");

            string runId = Guid.NewGuid().ToString("N");
            string tmpExe = targetExe + "." + runId + ".tmp";
            string tmpCfg = targetCfg + "." + runId + ".tmp";
            string tmpUninst = targetUninst + "." + runId + ".tmp";
            string bakExe = targetExe + "." + runId + ".bak";
            string bakCfg = targetCfg + "." + runId + ".bak";
            string bakUninst = targetUninst + "." + runId + ".bak";

            bool hadExe = File.Exists(targetExe);
            bool hadCfg = File.Exists(targetCfg);
            bool hadUninst = File.Exists(targetUninst);
            string selfPath = System.IO.Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
            bool updateUninst = (copyUninstallExe || hadUninst) &&
                                !string.Equals(selfPath, System.IO.Path.GetFullPath(targetUninst), StringComparison.OrdinalIgnoreCase);

            bool exeCommitted = false;
            bool cfgCommitted = false;
            bool uninstCommitted = false;

            try
            {
                // Stage all files completely before mutating live installation
                ExtractResourceToFile("ApexConnect.exe", tmpExe);
                ExtractResourceToFile("ApexConnect.exe.config", tmpCfg);
                if (updateUninst)
                    File.Copy(selfPath, tmpUninst, true);

                if (hadExe)
                    File.Replace(tmpExe, targetExe, bakExe, false);
                else
                    File.Move(tmpExe, targetExe);
                exeCommitted = true;

                if (hadCfg)
                    File.Replace(tmpCfg, targetCfg, bakCfg, false);
                else
                    File.Move(tmpCfg, targetCfg);
                cfgCommitted = true;

                if (updateUninst)
                {
                    if (hadUninst)
                        File.Replace(tmpUninst, targetUninst, bakUninst, false);
                    else
                        File.Move(tmpUninst, targetUninst);
                    uninstCommitted = true;
                }

                try { if (File.Exists(bakExe)) File.Delete(bakExe); } catch { }
                try { if (File.Exists(bakCfg)) File.Delete(bakCfg); } catch { }
                try { if (File.Exists(bakUninst)) File.Delete(bakUninst); } catch { }
            }
            catch
            {
                // Full transactional rollback of EXE, config, and Uninstall.exe
                if (uninstCommitted)
                {
                    try
                    {
                        if (hadUninst && File.Exists(bakUninst))
                            File.Replace(bakUninst, targetUninst, null, true);
                        else if (!hadUninst && File.Exists(targetUninst))
                            File.Delete(targetUninst);
                    }
                    catch { }
                }
                if (cfgCommitted)
                {
                    try
                    {
                        if (hadCfg && File.Exists(bakCfg))
                            File.Replace(bakCfg, targetCfg, null, true);
                        else if (!hadCfg && File.Exists(targetCfg))
                            File.Delete(targetCfg);
                    }
                    catch { }
                }
                if (exeCommitted)
                {
                    try
                    {
                        if (hadExe && File.Exists(bakExe))
                            File.Replace(bakExe, targetExe, null, true);
                        else if (!hadExe && File.Exists(targetExe))
                            File.Delete(targetExe);
                    }
                    catch { }
                }
                try { if (File.Exists(tmpExe)) File.Delete(tmpExe); } catch { }
                try { if (File.Exists(tmpCfg)) File.Delete(tmpCfg); } catch { }
                try { if (File.Exists(tmpUninst)) File.Delete(tmpUninst); } catch { }
                throw;
            }
        }

        private void SetProgress(int pct, string status, string logLine)
        {
            Dispatcher.Invoke(new Action(() =>
            {
                if (_txtProgressTitle != null) _txtProgressTitle.Text = status;
                if (_txtProgressPercent != null) _txtProgressPercent.Text = pct + "%";
                if (_progressTrack != null && _progressFill != null)
                {
                    double w = _progressTrack.ActualWidth > 0 ? _progressTrack.ActualWidth : 580;
                    _progressFill.Width = (w * Math.Max(0, Math.Min(100, pct))) / 100.0;
                }
                if (_txtLog != null && !string.IsNullOrEmpty(logLine))
                {
                    _txtLog.AppendText(logLine + Environment.NewLine);
                    _txtLog.ScrollToEnd();
                }
            }));
        }

        private async Task RunInstallAsync(string targetDir)
        {
            _isBusy = true;
            UpdateFooterAndSteps();
            try
            {
                await Task.Run(() =>
                {
                    SetProgress(10, "Поиск и удаление старых копий...", "→ Проверка активных процессов и установленных копий ApexConnect...");
                    CleanupPreviousInstallations(targetDir, _installAllUsers);
                    Thread.Sleep(250);

                    SetProgress(30, "Подготовка папки установки...", "→ Создание каталога: " + targetDir);
                    if (!Directory.Exists(targetDir))
                        Directory.CreateDirectory(targetDir);

                    SetProgress(50, "Распаковка файлов программы...", "→ Извлечение ApexConnect.exe и ApexConnect.exe.config...");
                    string targetExe = System.IO.Path.Combine(targetDir, "ApexConnect.exe");
                    string targetUninst = System.IO.Path.Combine(targetDir, "Uninstall.exe");

                    ReplaceAppFilesTransactionally(targetDir, true);
                    SetProgress(65, "Файлы распакованы.", "✓ Скопированы ApexConnect.exe, .config и Uninstall.exe");

                    SetProgress(75, "Настройка прав администратора...", "→ Запись флага RUNASADMIN...");
                    ApplyRunAsAdminFlag(targetExe, _optRunAsAdmin, _installAllUsers);
                    SetProgress(80, "Права настроены.", _optRunAsAdmin ? "✓ Галочка «Запускать от имени администратора» включена" : "• Стандартные права запуска");

                    SetProgress(88, "Создание ярлыков...", "→ Создание ярлыков Windows...");
                    if (_optDesktopShortcut)
                    {
                        string deskDir = _installAllUsers
                            ? Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                            : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                        if (!string.IsNullOrEmpty(deskDir))
                            CreateShortcut(System.IO.Path.Combine(deskDir, AppName + ".lnk"), targetExe, targetDir);
                        SetProgress(90, "Ярлык на Рабочем столе создан.", "✓ Ярлык на Рабочем столе создан");
                    }

                    if (_optStartMenuShortcut)
                    {
                        string programsDir = _installAllUsers
                            ? Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
                            : Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                        if (!string.IsNullOrEmpty(programsDir))
                        {
                            string menuFolder = System.IO.Path.Combine(programsDir, AppName);
                            if (!Directory.Exists(menuFolder)) Directory.CreateDirectory(menuFolder);
                            CreateShortcut(System.IO.Path.Combine(menuFolder, AppName + ".lnk"), targetExe, targetDir);
                            CreateShortcut(System.IO.Path.Combine(menuFolder, "Удалить " + AppName + ".lnk"), targetUninst, targetDir, "--uninstall");
                        }
                        SetProgress(92, "Ярлыки в меню «Пуск» созданы.", "✓ Созданы ярлыки в меню «Пуск»");
                    }

                    RegisterUninstallEntry(targetDir, targetExe, targetUninst, _installAllUsers);
                    SetProgress(94, "Регистрация в системе завершена.", "✓ Зарегистрировано в «Программы и компоненты»");

                    SetProgress(97, "Настройка автозапуска...", "→ Конфигурация автозапуска Windows...");
                    ConfigureAutostart(targetExe, _optAutoStart);
                    if (_optDefenderExclusion && IsAdministrator())
                    {
                        bool defOk = TryAddDefenderExclusions(targetDir);
                        SetProgress(99, "Исключения Защитника Windows...",
                            defOk ? "✓ Каталог движка добавлен в исключения Защитника Windows" : "• Не удалось добавить исключения Защитника Windows (можно настроить вручную)");
                    }
                    SetProgress(100, "Установка завершена!", "✓ Готово к работе!");
                });

                _isBusy = false;
                _currentStep = 3;
                RenderCurrentStep();
            }
            catch (Exception ex)
            {
                _isBusy = false;
                SetProgress(0, "Ошибка установки", "✗ Ошибка: " + ex.Message);
                MessageBox.Show(this, "Ошибка при установке:\n" + ex.Message, AppName, MessageBoxButton.OK, MessageBoxImage.Error);
                _currentStep = 1;
                RenderCurrentStep();
            }
        }

        private async Task RunUninstallAsync()
        {
            _isBusy = true;
            UpdateFooterAndSteps();
            string dir = _uninstallTargetDir;
            try
            {
                await Task.Run(() =>
                {
                    SetProgress(15, "Остановка процессов и драйвера...", "→ Завершение ApexConnect.exe, winws2.exe и WinDivert...");
                    StopRunningProcesses(dir);
                    StopWinDivertServices();
                    Thread.Sleep(300);

                    string exePath = System.IO.Path.Combine(dir, "ApexConnect.exe");
                    string cfgPath = System.IO.Path.Combine(dir, "ApexConnect.exe.config");

                    SetProgress(35, "Очистка автозапуска, PAC и политик...", "→ Удаление RUNASADMIN, PAC, политик браузера и автозапуска...");
                    ApplyRunAsAdminFlag(exePath, false, _uninstallMachineScope);
                    ConfigureAutostart(exePath, false);
                    CleanupSystemPacAndBrowserPolicies();

                    SetProgress(55, "Удаление ярлыков...", "→ Очистка Рабочего стола и меню «Пуск»...");
                    if (_uninstallMachineScope)
                    {
                        DeleteIfExists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), AppName + ".lnk"));
                        DeleteDirIfExists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppName));
                    }
                    else
                    {
                        DeleteIfExists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"));
                        DeleteDirIfExists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName));
                    }

                    SetProgress(75, "Удаление файлов программы...", "→ Удаление ApexConnect.exe и конфигурации...");
                    DeleteIfExists(exePath);
                    DeleteIfExists(cfgPath);

                    if (_optRemoveUserData)
                    {
                        string localApp = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
                        DeleteDirIfExists(localApp);
                        SetProgress(85, "Удаление пользовательских данных...", "✓ Удалены данные из LocalAppData\\ApexConnect");
                    }

                    SetProgress(92, "Удаление записи Uninstall...", "→ Очистка реестра Uninstall...");
                    DeleteMatchingUninstallKey(Registry.CurrentUser, dir);
                    if (_uninstallMachineScope && IsAdministrator())
                        DeleteMatchingUninstallKey(Registry.LocalMachine, dir);

                    ScheduleSelfDelete(dir);
                    SetProgress(100, "Удаление завершено!", "✓ Программа полностью удалена");
                });

                _isBusy = false;
                _currentStep = 3;
                RenderCurrentStep();
            }
            catch (Exception ex)
            {
                _isBusy = false;
                SetProgress(0, "Ошибка удаления", "✗ Ошибка: " + ex.Message);
                MessageBox.Show(this, "Ошибка при удалении:\n" + ex.Message, AppName, MessageBoxButton.OK, MessageBoxImage.Error);
                _currentStep = 0;
                RenderCurrentStep();
            }
        }

        private static void DeleteMatchingUninstallKey(RegistryKey hive, string targetDir)
        {
            try
            {
                using (var key = hive.OpenSubKey(UninstallSubKey, false))
                {
                    if (key == null) return;
                    string loc = key.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrEmpty(loc) &&
                        !string.Equals(NormalizeDirWithTrailingSep(loc), NormalizeDirWithTrailingSep(targetDir), StringComparison.OrdinalIgnoreCase))
                        return;
                }
                hive.DeleteSubKeyTree(UninstallSubKey, false);
            }
            catch { }
        }

        private static bool IsRegisteredInstallDir(string fullDir, bool machineOnly)
        {
            RegistryKey[] hives = machineOnly
                ? new[] { Registry.LocalMachine }
                : new[] { Registry.LocalMachine, Registry.CurrentUser };
            foreach (RegistryKey hive in hives)
            {
                try
                {
                    using (var key = hive.OpenSubKey(UninstallSubKey, false))
                    {
                        string loc = key != null ? key.GetValue("InstallLocation") as string : null;
                        if (!string.IsNullOrWhiteSpace(loc) &&
                            string.Equals(NormalizeDirWithTrailingSep(loc), NormalizeDirWithTrailingSep(fullDir), StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
                catch { }
            }
            return false;
        }

        internal static void RunSilentUpdate(string targetDir)
        {
            try
            {
                string pathErr;
                if (!ValidateInstallPath(targetDir, out pathErr))
                    throw new InvalidOperationException("Недопустимый каталог обновления: " + pathErr);

                string fullTargetDir = System.IO.Path.GetFullPath(targetDir.Trim());
                string targetExe = System.IO.Path.Combine(fullTargetDir, "ApexConnect.exe");
                if (!Directory.Exists(fullTargetDir) || !File.Exists(targetExe))
                    throw new InvalidOperationException("В указанном каталоге не найдена существующая установка ApexConnect.");

                if (IsProtectedDirectory(fullTargetDir))
                {
                    if (!IsAdministrator())
                        throw new InvalidOperationException("Для обновления в защищённой папке требуются права администратора.");
                    if (!IsDirectoryAdminProtected(fullTargetDir))
                        throw new InvalidOperationException("Права доступа папки установки не соответствуют требованиям безопасности.");
                    if (!IsRegisteredInstallDir(fullTargetDir, true))
                        throw new InvalidOperationException("Каталог обновления не совпадает с зарегистрированной установкой ApexConnect.");
                }
                else
                {
                    if (!IsRegisteredInstallDir(fullTargetDir, false))
                        throw new InvalidOperationException("Каталог обновления не совпадает с зарегистрированной установкой ApexConnect.");
                    if (IsAdministrator())
                        throw new InvalidOperationException("Повышенное тихое обновление запрещено для пользовательского каталога.");
                }

                // Give the old ApexConnect instance in targetDir a moment to exit gracefully before force-killing
                for (int i = 0; i < 12; i++)
                {
                    if (!HasRunningApexInDir(fullTargetDir))
                        break;
                    Thread.Sleep(250);
                }

                StopRunningProcesses(fullTargetDir);
                Thread.Sleep(200);

                ReplaceAppFilesTransactionally(fullTargetDir, false);

                UpdateUninstallDisplayVersion(fullTargetDir);

                if (File.Exists(targetExe))
                {
                    using (Process p = Process.Start(new ProcessStartInfo
                    {
                        FileName = targetExe,
                        WorkingDirectory = fullTargetDir,
                        UseShellExecute = true
                    })) { }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось автоматически обновить ApexConnect:\n" + ex.Message, AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static bool HasRunningApexInDir(string targetDir)
        {
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName("ApexConnect");
                foreach (var p in procs)
                {
                    try
                    {
                        string path = p.MainModule != null ? p.MainModule.FileName : null;
                        if (!string.IsNullOrEmpty(path) && IsPathInsideDirectory(System.IO.Path.GetDirectoryName(path), targetDir))
                            return true;
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                if (procs != null) foreach (var p in procs) { try { p.Dispose(); } catch { } }
            }
            return false;
        }

        private static void UpdateUninstallDisplayVersion(string installDir)
        {
            foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using (RegistryKey key = hive.OpenSubKey(UninstallSubKey, true))
                    {
                        if (key == null) continue;
                        string loc = key.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc) &&
                            string.Equals(NormalizeDirWithTrailingSep(loc), NormalizeDirWithTrailingSep(installDir), StringComparison.OrdinalIgnoreCase))
                        {
                            key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
                        }
                    }
                }
                catch { }
            }
        }

        private void CleanupPreviousInstallations(string targetDir, bool installAllUsers)
        {
            string normTarget = NormalizeDirWithTrailingSep(targetDir);
            string selfExe = "";
            try { selfExe = System.IO.Path.GetFullPath(Assembly.GetExecutingAssembly().Location); } catch { }
            string selfDir = !string.IsNullOrEmpty(selfExe) ? NormalizeDirWithTrailingSep(System.IO.Path.GetDirectoryName(selfExe) ?? "") : "";

            var oldDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> addCandidate = dir =>
            {
                if (string.IsNullOrWhiteSpace(dir)) return;
                try
                {
                    string full = System.IO.Path.GetFullPath(dir.Trim().Trim('"'));
                    if (!Directory.Exists(full)) return;
                    if (!File.Exists(System.IO.Path.Combine(full, "ApexConnect.exe")) &&
                        !File.Exists(System.IO.Path.Combine(full, "Uninstall.exe")))
                        return;
                    string norm = NormalizeDirWithTrailingSep(full);
                    if (!string.Equals(norm, normTarget, StringComparison.OrdinalIgnoreCase))
                        oldDirs.Add(full);
                }
                catch { }
            };

            // 1. Registered Uninstall locations (HKLM + HKCU)
            foreach (RegistryKey hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                try
                {
                    using (var key = hive.OpenSubKey(UninstallSubKey, false))
                    {
                        if (key != null)
                        {
                            string loc = key.GetValue("InstallLocation") as string;
                            if (!string.IsNullOrWhiteSpace(loc)) addCandidate(loc);
                        }
                    }
                }
                catch { }
            }

            // 2. HKCU Run autostart target
            try
            {
                using (var runKey = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    string val = runKey != null ? runKey.GetValue(AppName) as string : null;
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        string cleaned = val.Trim();
                        if (cleaned.StartsWith("\""))
                        {
                            int endQ = cleaned.IndexOf('"', 1);
                            if (endQ > 1) cleaned = cleaned.Substring(1, endQ - 1);
                        }
                        else
                        {
                            int sp = cleaned.IndexOf(' ');
                            if (sp > 0) cleaned = cleaned.Substring(0, sp);
                        }
                        if (!string.IsNullOrWhiteSpace(cleaned))
                            addCandidate(System.IO.Path.GetDirectoryName(cleaned));
                    }
                }
            }
            catch { }

            // 3. Running ApexConnect processes (catches portable copies too)
            Process[] runningApex = null;
            try
            {
                runningApex = Process.GetProcessesByName("ApexConnect");
                foreach (Process p in runningApex)
                {
                    try
                    {
                        if (!p.HasExited && p.MainModule != null && !string.IsNullOrEmpty(p.MainModule.FileName))
                            addCandidate(System.IO.Path.GetDirectoryName(p.MainModule.FileName));
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                if (runningApex != null)
                    foreach (Process p in runningApex) { try { p.Dispose(); } catch { } }
            }

            // 4. Standard installation / common portable locations
            addCandidate(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName));
            addCandidate(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName));
            addCandidate(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "apeconnect"));
            addCandidate(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), AppName));

            // Stop all running ApexConnect / winws processes in targetDir and every discovered oldDir
            StopRunningProcesses(targetDir);
            foreach (string oldDir in oldDirs)
                StopRunningProcesses(oldDir);
            StopWinDivertServices();
            Thread.Sleep(250);

            // Clean orphaned PAC from previous sessions
            CleanupSystemPacAndBrowserPolicies();

            // Clean old engine binaries & staged updates while preserving user lists & config.json
            try
            {
                string localApp = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
                DeleteDirIfExists(System.IO.Path.Combine(localApp, "update"));
                string engineDir = System.IO.Path.Combine(localApp, "engine");
                if (Directory.Exists(engineDir))
                {
                    DeleteDirIfExists(System.IO.Path.Combine(engineDir, "bin"));
                    DeleteDirIfExists(System.IO.Path.Combine(engineDir, "lua"));
                    DeleteIfExists(System.IO.Path.Combine(engineDir, "presets.tsv"));
                    DeleteIfExists(System.IO.Path.Combine(engineDir, ".bundle_version"));
                }
            }
            catch { }

            // Remove old shortcuts in both scopes so stale links do not remain after scope change
            try
            {
                DeleteIfExists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"));
                DeleteDirIfExists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName));
                if (IsAdministrator())
                {
                    DeleteIfExists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), AppName + ".lnk"));
                    DeleteDirIfExists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppName));
                }
            }
            catch { }

            // Remove each previous installation copy (only ApexConnect files + empty dir)
            int removedCount = 0;
            foreach (string oldDir in oldDirs)
            {
                try
                {
                    string oldExe = System.IO.Path.Combine(oldDir, "ApexConnect.exe");
                    string oldCfg = System.IO.Path.Combine(oldDir, "ApexConnect.exe.config");
                    string oldUninst = System.IO.Path.Combine(oldDir, "Uninstall.exe");

                    ApplyRunAsAdminFlag(oldExe, false, IsAdministrator());
                    ConfigureAutostart(oldExe, false);
                    DeleteMatchingUninstallKey(Registry.CurrentUser, oldDir);
                    if (IsAdministrator())
                        DeleteMatchingUninstallKey(Registry.LocalMachine, oldDir);

                    DeleteIfExists(oldExe);
                    DeleteIfExists(oldCfg);
                    DeleteIfExists(oldExe + ".bak");
                    DeleteIfExists(oldCfg + ".bak");
                    if (!string.Equals(oldUninst, selfExe, StringComparison.OrdinalIgnoreCase))
                    {
                        DeleteIfExists(oldUninst);
                        DeleteIfExists(oldUninst + ".bak");
                    }

                    string normOld = NormalizeDirWithTrailingSep(oldDir);
                    if (!string.Equals(normOld, selfDir, StringComparison.OrdinalIgnoreCase) && Directory.Exists(oldDir))
                    {
                        try
                        {
                            if (Directory.GetFileSystemEntries(oldDir).Length == 0)
                                Directory.Delete(oldDir, false);
                        }
                        catch { }
                    }
                    removedCount++;
                }
                catch { }
            }

            // Also clear opposite-scope Uninstall key so no duplicate entry remains in Apps & Features
            if (installAllUsers)
                DeleteMatchingUninstallKey(Registry.CurrentUser, targetDir);
            else if (IsAdministrator())
                DeleteMatchingUninstallKey(Registry.LocalMachine, targetDir);

            SetProgress(24, "Очистка завершена.",
                removedCount > 0
                    ? string.Format("✓ Удалены старые копии ({0}) и очищен кэш движка", removedCount)
                    : "✓ Предыдущие копии не найдены, кэш движка подготовлен");
        }

        private static void StopRunningProcesses(string targetDir = null)
        {
            int selfPid = 0;
            try { using (var cur = Process.GetCurrentProcess()) { selfPid = cur.Id; } } catch { }
            string engineBinDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppName, "engine", "bin");

            foreach (string name in new[] { "ApexConnect", "winws2", "winws" })
            {
                Process[] procs = null;
                try
                {
                    procs = Process.GetProcessesByName(name);
                    foreach (Process p in procs)
                    {
                        try
                        {
                            if (p.Id == selfPid || p.HasExited) continue;
                            string procFile = p.MainModule != null ? p.MainModule.FileName : null;
                            if (string.IsNullOrEmpty(procFile)) continue;
                            string procDir = System.IO.Path.GetDirectoryName(procFile) ?? "";

                            bool owned = false;
                            if (string.Equals(name, "ApexConnect", StringComparison.OrdinalIgnoreCase))
                            {
                                owned = !string.IsNullOrEmpty(targetDir) && IsPathInsideDirectory(procDir, targetDir);
                            }
                            else
                            {
                                owned = IsPathInsideDirectory(procDir, engineBinDir) ||
                                        (!string.IsNullOrEmpty(targetDir) && IsPathInsideDirectory(procDir, targetDir));
                            }

                            if (owned)
                            {
                                p.Kill();
                                p.WaitForExit(3000);
                            }
                        }
                        catch { }
                    }
                }
                catch { }
                finally
                {
                    if (procs != null)
                    {
                        foreach (Process p in procs) { try { p.Dispose(); } catch { } }
                    }
                }
            }
        }

        private static void ExtractResourceToFile(string resourceSuffix, string outPath)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string match = null;
            foreach (string n in asm.GetManifestResourceNames())
            {
                if (n.EndsWith(resourceSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    match = n;
                    break;
                }
            }
            if (match == null)
                throw new FileNotFoundException("Встроенный ресурс не найден: " + resourceSuffix);

            using (Stream s = asm.GetManifestResourceStream(match))
            using (FileStream fs = File.Create(outPath))
            {
                s.CopyTo(fs);
            }
        }

        private static void ApplyRunAsAdminFlag(string exePath, bool enable, bool allUsers = false)
        {
            RegistryKey[] hives = allUsers && IsAdministrator()
                ? new[] { Registry.LocalMachine, Registry.CurrentUser }
                : new[] { Registry.CurrentUser };
            foreach (RegistryKey hive in hives)
            {
                try
                {
                    using (RegistryKey key = hive.CreateSubKey(AppCompatLayersKey))
                    {
                        if (key == null) continue;
                        if (enable)
                            key.SetValue(exePath, "~ RUNASADMIN", RegistryValueKind.String);
                        else
                            key.DeleteValue(exePath, false);
                    }
                }
                catch { }
            }
        }

        private static void StopWinDivertServices()
        {
            string scExe = System.IO.Path.Combine(Environment.SystemDirectory, "sc.exe");
            string[] names = { "WinDivert", "WinDivert1.4", "WinDivert64" };
            foreach (string name in names)
            {
                try
                {
                    using (var p = Process.Start(new ProcessStartInfo
                    {
                        FileName = scExe,
                        Arguments = string.Format("stop \"{0}\"", name),
                        WorkingDirectory = Environment.SystemDirectory,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }))
                    {
                        if (p != null && !p.WaitForExit(2000))
                        {
                            try { p.Kill(); } catch { }
                        }
                    }
                }
                catch { }
            }
        }

        private static void CleanupSystemPacAndBrowserPolicies()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true))
                {
                    if (key != null)
                    {
                        string pac = key.GetValue("AutoConfigURL") as string;
                        Uri uri;
                        if (Uri.TryCreate(pac, UriKind.Absolute, out uri) && uri.Scheme == "http" &&
                            uri.Host == "127.0.0.1" && uri.UserInfo.Length == 0 &&
                            uri.PathAndQuery == "/apex.pac" && uri.Fragment.Length == 0)
                        {
                            key.DeleteValue("AutoConfigURL", false);
                        }
                    }
                }
            }
            catch { }

            RegistryKey[] hives = IsAdministrator()
                ? new[] { Registry.LocalMachine, Registry.CurrentUser }
                : new[] { Registry.CurrentUser };
            string[] policyPaths = { @"SOFTWARE\Policies\Google\Chrome", @"SOFTWARE\Policies\Microsoft\Edge" };
            foreach (RegistryKey hive in hives)
            {
                foreach (string path in policyPaths)
                {
                    try
                    {
                        using (RegistryKey key = hive.OpenSubKey(path, true))
                        {
                            if (key != null)
                            {
                                if (object.Equals(key.GetValue("ApexConnectOwnsQuic"), 1))
                                {
                                    if (object.Equals(key.GetValue("QuicAllowed"), 0))
                                        key.DeleteValue("QuicAllowed", false);
                                    key.DeleteValue("ApexConnectOwnsQuic", false);
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        private static void CreateShortcut(string lnkPath, string targetExe, string workDir, string args = "")
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic shortcut = shell.CreateShortcut(lnkPath);
                shortcut.TargetPath = targetExe;
                shortcut.WorkingDirectory = workDir;
                if (!string.IsNullOrEmpty(args))
                    shortcut.Arguments = args;
                shortcut.IconLocation = targetExe + ",0";
                shortcut.Save();
            }
            catch { }
        }

        private static void RegisterUninstallEntry(string installDir, string exePath, string uninstallExe, bool allUsers)
        {
            try
            {
                RegistryKey hive = allUsers ? Registry.LocalMachine : Registry.CurrentUser;
                using (RegistryKey key = hive.CreateSubKey(UninstallSubKey))
                {
                    if (key == null) return;
                    key.SetValue("DisplayName", AppName, RegistryValueKind.String);
                    key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
                    key.SetValue("Publisher", Publisher, RegistryValueKind.String);
                    key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                    key.SetValue("DisplayIcon", exePath + ",0", RegistryValueKind.String);
                    key.SetValue("UninstallString", "\"" + uninstallExe + "\" --uninstall", RegistryValueKind.String);
                    key.SetValue("EstimatedSize", 3500, RegistryValueKind.DWord);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        private static void ConfigureAutostart(string exePath, bool enable)
        {
            const string taskName = "ApexConnect_AutoStart";
            const string runRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
            string schtasksExe = System.IO.Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            try
            {
                string fullExe = System.IO.Path.GetFullPath(exePath);
                string exeDir = System.IO.Path.GetDirectoryName(fullExe) ?? "";
                if (enable)
                {
                    bool taskCreated = false;
                    if (IsAdministrator() && IsDirectoryAdminProtected(exeDir))
                    {
                        try
                        {
                            using (var p = Process.Start(new ProcessStartInfo
                            {
                                FileName = schtasksExe,
                                Arguments = string.Format("/Create /TN \"{0}\" /TR \"\\\"{1}\\\" --minimized\" /SC ONLOGON /RL HIGHEST /F", taskName, fullExe),
                                WorkingDirectory = Environment.SystemDirectory,
                                UseShellExecute = false,
                                CreateNoWindow = true
                            }))
                            {
                                if (p != null)
                                {
                                    if (!p.WaitForExit(3000)) { try { p.Kill(); p.WaitForExit(1000); } catch { } }
                                    taskCreated = p.HasExited && p.ExitCode == 0;
                                }
                            }
                        }
                        catch { }
                    }
                    using (RegistryKey runKey = Registry.CurrentUser.OpenSubKey(runRegPath, true))
                    {
                        if (runKey != null)
                        {
                            if (taskCreated)
                                runKey.DeleteValue(AppName, false);
                            else
                                runKey.SetValue(AppName, string.Format("\"{0}\" --minimized", fullExe), RegistryValueKind.String);
                        }
                    }
                }
                else
                {
                    bool taskMatches = false;
                    try
                    {
                        using (var q = Process.Start(new ProcessStartInfo
                        {
                            FileName = schtasksExe,
                            Arguments = string.Format("/Query /TN \"{0}\" /FO LIST /V", taskName),
                            WorkingDirectory = Environment.SystemDirectory,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true
                        }))
                        {
                            if (q != null)
                            {
                                string output = q.StandardOutput.ReadToEnd();
                                if (!q.WaitForExit(2000)) { try { q.Kill(); } catch { } }
                                taskMatches = q.HasExited && q.ExitCode == 0 &&
                                              output.IndexOf(fullExe, StringComparison.OrdinalIgnoreCase) >= 0;
                            }
                        }
                    }
                    catch { }

                    if (taskMatches)
                    {
                        try
                        {
                            using (var p = Process.Start(new ProcessStartInfo
                            {
                                FileName = schtasksExe,
                                Arguments = string.Format("/Delete /TN \"{0}\" /F", taskName),
                                WorkingDirectory = Environment.SystemDirectory,
                                UseShellExecute = false,
                                CreateNoWindow = true
                            }))
                            {
                                if (p != null && !p.WaitForExit(2000)) { try { p.Kill(); } catch { } }
                            }
                        }
                        catch { }
                    }
                    using (RegistryKey runKey = Registry.CurrentUser.OpenSubKey(runRegPath, true))
                    {
                        if (runKey != null)
                        {
                            string existing = runKey.GetValue(AppName) as string;
                            if (!string.IsNullOrEmpty(existing) && existing.IndexOf(fullExe, StringComparison.OrdinalIgnoreCase) >= 0)
                                runKey.DeleteValue(AppName, false);
                        }
                    }
                }
            }
            catch { }
        }

        private static bool TryAddDefenderExclusions(string installDir)
        {
            try
            {
                // Narrow opt-in exclusion strictly to engine\bin (winws2.exe / WinDivert64.sys), NEVER %LocalAppData%\ApexConnect root or update/
                string engineBinDir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    AppName, "engine", "bin");
                try { if (!Directory.Exists(engineBinDir)) Directory.CreateDirectory(engineBinDir); } catch { }
                var paths = new List<string>();
                if (Directory.Exists(engineBinDir))
                    paths.Add(System.IO.Path.GetFullPath(engineBinDir));
                if (paths.Count == 0) return false;

                string psExe = System.IO.Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                const string script = "foreach ($p in ($env:APEX_DEFENDER_PATHS -split '\\|')) { if ($p -and (Test-Path -LiteralPath $p)) { Add-MpPreference -ExclusionPath $p -ErrorAction Stop } }";
                var psi = new ProcessStartInfo
                {
                    FileName = psExe,
                    Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script + "\"",
                    WorkingDirectory = Environment.SystemDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.EnvironmentVariables["APEX_DEFENDER_PATHS"] = string.Join("|", paths);

                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;
                    if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return false; }
                    return p.ExitCode == 0;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void ScheduleSelfDelete(string dir)
        {
            try
            {
                string selfExe = System.IO.Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
                string fullDir = System.IO.Path.GetFullPath(dir);
                if (!IsPathInsideDirectory(System.IO.Path.GetDirectoryName(selfExe), fullDir))
                    return;

                int pid = Process.GetCurrentProcess().Id;
                string safeSelf = selfExe.Replace("%", "%%");
                string safeDir = fullDir.Replace("%", "%%");
                string cmdExe = System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe");
                string cmd = string.Format(
                    "/c for /L %i in (1,1,120) do (\"{0}\\tasklist.exe\" /FI \"PID eq {1}\" 2>nul | \"{0}\\find.exe\" \"{1}\" >nul && \"{0}\\ping.exe\" 127.0.0.1 -n 2 >nul || (del /f /q \"{2}\" & rmdir \"{3}\" & exit))",
                    Environment.SystemDirectory.Replace("%", "%%"), pid, safeSelf, safeDir);
                using (Process p = Process.Start(new ProcessStartInfo
                {
                    FileName = cmdExe,
                    Arguments = cmd,
                    WorkingDirectory = Environment.SystemDirectory,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true,
                    UseShellExecute = false
                })) { }
            }
            catch { }
        }

        private static void DeleteIfExists(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void DeleteDirIfExists(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }

        private static bool IsAdministrator()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        private static ImageSource LoadEmbeddedIcon()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string name in asm.GetManifestResourceNames())
            {
                if (name.EndsWith("ApexConnect.ico", StringComparison.OrdinalIgnoreCase))
                {
                    using (Stream s = asm.GetManifestResourceStream(name))
                    {
                        var frame = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                        frame.Freeze();
                        return frame;
                    }
                }
            }
            return null;
        }

        private void RegisterModernControlStyles()
        {
            // Rounded TextBox style
            var tbStyle = new Style(typeof(TextBox));
            tbStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            var tbTpl = new ControlTemplate(typeof(TextBox));
            var tbBd = new FrameworkElementFactory(typeof(Border));
            tbBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            tbBd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            tbBd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            tbBd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            var sv = new FrameworkElementFactory(typeof(ScrollViewer));
            sv.Name = "PART_ContentHost";
            sv.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tbBd.AppendChild(sv);
            tbTpl.VisualTree = tbBd;
            tbStyle.Setters.Add(new Setter(Control.TemplateProperty, tbTpl));
            Resources[typeof(TextBox)] = tbStyle;

            // Rounded Button style
            var btnStyle = new Style(typeof(Button));
            var btnTpl = new ControlTemplate(typeof(Button));
            var btnBd = new FrameworkElementFactory(typeof(Border));
            btnBd.Name = "BtnBorder";
            btnBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            btnBd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            btnBd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            btnBd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            btnBd.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            btnBd.AppendChild(cp);
            btnTpl.VisualTree = btnBd;
            var btnHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            btnHover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88, "BtnBorder"));
            btnTpl.Triggers.Add(btnHover);
            btnStyle.Setters.Add(new Setter(Control.TemplateProperty, btnTpl));
            Resources[typeof(Button)] = btnStyle;

            // Modern Rounded CheckBox style
            var cbStyle = new Style(typeof(CheckBox));
            cbStyle.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            var cbTpl = new ControlTemplate(typeof(CheckBox));
            var cbGrid = new FrameworkElementFactory(typeof(Grid));
            var col1 = new FrameworkElementFactory(typeof(ColumnDefinition));
            col1.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
            var col2 = new FrameworkElementFactory(typeof(ColumnDefinition));
            col2.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
            cbGrid.AppendChild(col1);
            cbGrid.AppendChild(col2);

            var boxBd = new FrameworkElementFactory(typeof(Border));
            boxBd.Name = "CheckBoxBorder";
            boxBd.SetValue(FrameworkElement.WidthProperty, 18.0);
            boxBd.SetValue(FrameworkElement.HeightProperty, 18.0);
            boxBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            boxBd.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
            boxBd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            boxBd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            boxBd.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 10, 0));
            boxBd.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var tick = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            tick.Name = "CheckMark";
            tick.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M3.5,8.5 L7,12 L13.5,4.5"));
            tick.SetValue(System.Windows.Shapes.Path.StrokeProperty, Brushes.White);
            tick.SetValue(System.Windows.Shapes.Path.StrokeThicknessProperty, 2.0);
            tick.SetValue(System.Windows.Shapes.Path.StrokeStartLineCapProperty, PenLineCap.Round);
            tick.SetValue(System.Windows.Shapes.Path.StrokeEndLineCapProperty, PenLineCap.Round);
            tick.SetValue(System.Windows.Shapes.Path.StrokeLineJoinProperty, PenLineJoin.Round);
            tick.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            boxBd.AppendChild(tick);

            var cbCp = new FrameworkElementFactory(typeof(ContentPresenter));
            cbCp.SetValue(Grid.ColumnProperty, 1);
            cbCp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            cbCp.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);

            cbGrid.AppendChild(boxBd);
            cbGrid.AppendChild(cbCp);
            cbTpl.VisualTree = cbGrid;

            var checkedTrigger = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
            checkedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(16, 185, 129)), "CheckBoxBorder"));
            checkedTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(16, 185, 129)), "CheckBoxBorder"));
            checkedTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "CheckMark"));
            cbTpl.Triggers.Add(checkedTrigger);

            cbStyle.Setters.Add(new Setter(Control.TemplateProperty, cbTpl));
            Resources[typeof(CheckBox)] = cbStyle;
        }

        private void ApplyTheme()
        {
            bool dark = _theme == InstallerTheme.Dark;
            var pal = InstallerPalette.ForTheme(_theme);

            _rootCard.Background = new LinearGradientBrush(pal.BgTop, pal.BgBottom, 45);
            _rootCard.BorderBrush = new SolidColorBrush(pal.Border);
            _headerDivider.BorderBrush = new SolidColorBrush(pal.Divider);
            _footerDivider.BorderBrush = new SolidColorBrush(pal.Divider);

            _headerTitle.Foreground = new SolidColorBrush(pal.TextPrimary);
            _headerSub.Foreground = new SolidColorBrush(pal.TextMuted);
            _versionTag.Foreground = new SolidColorBrush(pal.TextMuted);

            _btnThemeLight.Background = new SolidColorBrush(!dark ? pal.ChipActiveBg : Colors.Transparent);
            _btnThemeLight.Foreground = new SolidColorBrush(!dark ? pal.ChipActiveFg : pal.TextMuted);
            _btnThemeDark.Background = new SolidColorBrush(dark ? pal.ChipActiveBg : Colors.Transparent);
            _btnThemeDark.Foreground = new SolidColorBrush(dark ? pal.ChipActiveFg : pal.TextMuted);

            _btnMin.Background = new SolidColorBrush(pal.PillTrack);
            _btnMin.Foreground = new SolidColorBrush(pal.TextPrimary);
            _btnClose.Background = new SolidColorBrush(pal.PillTrack);
            _btnClose.Foreground = new SolidColorBrush(pal.TextPrimary);

            if (_existingBanner != null)
            {
                _existingBanner.Background = new SolidColorBrush(pal.InfoBg);
                _existingBanner.BorderBrush = new SolidColorBrush(pal.InfoBorder);
                if (_txtExistingInfo != null)
                    _txtExistingInfo.Foreground = new SolidColorBrush(pal.InfoText);
            }
            if (_txtScopeHint != null) _txtScopeHint.Foreground = new SolidColorBrush(pal.TextMuted);
            if (_txtSpaceInfo != null) _txtSpaceInfo.Foreground = new SolidColorBrush(pal.TextMuted);
            if (_progressTrack != null) _progressTrack.Background = new SolidColorBrush(pal.PillTrack);

            var visited = new HashSet<DependencyObject>();
            ApplyThemeRecursive(_rootCard, visited, pal);
            RefreshScopeCards();
            UpdateFooterAndSteps();
        }

        private void ApplyThemeRecursive(DependencyObject node, HashSet<DependencyObject> visited, InstallerPalette pal)
        {
            if (node == null || !visited.Add(node))
                return;

            if (node is Border)
            {
                var bd = (Border)node;
                string tag = bd.Tag as string;
                if (tag == "ThemeWrap")
                    bd.Background = new SolidColorBrush(pal.PillTrack);
                else if (tag == "SubCard")
                {
                    bd.Background = new SolidColorBrush(pal.CardBg);
                    bd.BorderBrush = new SolidColorBrush(pal.CardBorder);
                }
            }
            else if (node is TextBlock)
            {
                var tb = (TextBlock)node;
                string tag = tb.Tag as string;
                if (tag == "OnPrimary")
                    tb.Foreground = Brushes.White;
                else if (!_stepLabels.Contains(tb) && tb != _txtExistingInfo)
                {
                    if (tag == "Muted")
                        tb.Foreground = new SolidColorBrush(pal.TextMuted);
                    else if (tb.Parent != _finishBadge)
                        tb.Foreground = new SolidColorBrush(pal.TextPrimary);
                }
            }
            else if (node is CheckBox)
            {
                var cb = (CheckBox)node;
                cb.Foreground = new SolidColorBrush(pal.TextPrimary);
                cb.BorderBrush = new SolidColorBrush(pal.InputBorder);
            }
            else if (node is TextBox)
            {
                var box = (TextBox)node;
                box.Background = new SolidColorBrush(pal.InputBg);
                box.BorderBrush = new SolidColorBrush(pal.InputBorder);
                box.Foreground = new SolidColorBrush(pal.TextPrimary);
                box.CaretBrush = new SolidColorBrush(pal.TextPrimary);
            }
            else if (node is Button)
            {
                var b = (Button)node;
                string tag = b.Tag as string;
                if (tag == "PrimaryBtn")
                {
                    b.Background = new SolidColorBrush(pal.Accent);
                    b.Foreground = Brushes.White;
                }
                else if (tag == "SecondaryBtn")
                {
                    b.Background = new SolidColorBrush(pal.CardBg);
                    b.BorderBrush = new SolidColorBrush(pal.InputBorder);
                    b.Foreground = new SolidColorBrush(pal.TextPrimary);
                }
            }

            // Walk Logical Tree (catches unrealized Panels, Grids, StackPanels, ScrollViewers, CheckBox contents!)
            foreach (object childObj in LogicalTreeHelper.GetChildren(node))
            {
                var dep = childObj as DependencyObject;
                if (dep != null)
                    ApplyThemeRecursive(dep, visited, pal);
            }

            // Also walk Visual Tree for anything added visually
            if (node is Visual)
            {
                int vCount = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < vCount; i++)
                {
                    ApplyThemeRecursive(VisualTreeHelper.GetChild(node, i), visited, pal);
                }
            }
        }
    }
}
