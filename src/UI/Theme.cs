using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace ApexConnect.UI
{
    public static class Theme
    {
        public static bool IsDarkTheme { get; private set; }

        // Dynamic palette (Light Glass / Dark Glass)
        public static SolidColorBrush BgWindow;
        public static SolidColorBrush BgWindowTop;
        public static SolidColorBrush BgWindowBottom;
        public static SolidColorBrush BgSidebar;
        public static SolidColorBrush BgCard;
        public static SolidColorBrush BgCardSolid;
        public static SolidColorBrush BgCardHover;
        public static SolidColorBrush BgInput;
        public static SolidColorBrush BorderSubtle;
        public static SolidColorBrush BorderGlass;
        public static SolidColorBrush BorderHover;

        public static SolidColorBrush BgRailQuickGroup;
        public static SolidColorBrush BgNavActive;
        public static SolidColorBrush BgGridRow;
        public static SolidColorBrush BgGridAltRow;
        public static SolidColorBrush BgGridHeader;
        public static SolidColorBrush ComboHover;
        public static SolidColorBrush ComboSelected;
        public static SolidColorBrush ToggleOffTrack;
        public static SolidColorBrush HexDotBrush;

        public static SolidColorBrush AccentDark;
        public static SolidColorBrush AccentDarkHover;
        public static SolidColorBrush AccentRed;
        public static SolidColorBrush AccentRedHover;
        public static SolidColorBrush AccentBlue;
        public static SolidColorBrush AccentBlueHover;
        public static SolidColorBrush StatusGreen;
        public static SolidColorBrush StatusGreenSoft;
        public static SolidColorBrush StatusAmber;
        public static SolidColorBrush StatusRed;
        public static SolidColorBrush StatusRedSoft;

        public static SolidColorBrush TextPrimary;
        public static SolidColorBrush TextSecondary;
        public static SolidColorBrush TextMuted;

        static Theme()
        {
            ApplyDarkTheme(false);
        }

        public static void ApplyDarkTheme(bool dark)
        {
            IsDarkTheme = dark;
            if (dark)
            {
                BgWindow = BrushFromHex("#0B1120");
                BgWindowTop = BrushFromHex("#0F172A");
                BgWindowBottom = BrushFromHex("#070B14");
                BgSidebar = BrushFromHex("#111827");
                BgCard = BrushFromHex("#DC162033");
                BgCardSolid = BrushFromHex("#162033");
                BgCardHover = BrushFromHex("#24324A");
                BgInput = BrushFromHex("#0F172A");
                BorderSubtle = BrushFromHex("#2A374E");
                BorderGlass = BrushFromHex("#384764");
                BorderHover = BrushFromHex("#4B638C");

                BgRailQuickGroup = BrushFromHex("#1B263B");
                BgNavActive = BrushFromHex("#1E293B");
                BgGridRow = BrushFromHex("#131C2E");
                BgGridAltRow = BrushFromHex("#182236");
                BgGridHeader = BrushFromHex("#1B263B");
                ComboHover = BrushFromHex("#223047");
                ComboSelected = BrushFromHex("#1E3A5F");
                ToggleOffTrack = BrushFromHex("#334155");
                HexDotBrush = BrushFromHex("#2860A5FA");

                AccentDark = BrushFromHex("#2563EB");
                AccentDarkHover = BrushFromHex("#1D4ED8");
                AccentRed = BrushFromHex("#2563EB");
                AccentRedHover = BrushFromHex("#1D4ED8");
                AccentBlue = BrushFromHex("#3B82F6");
                AccentBlueHover = BrushFromHex("#2563EB");
                StatusGreen = BrushFromHex("#10B981");
                StatusGreenSoft = BrushFromHex("#12352C");
                StatusAmber = BrushFromHex("#F59E0B");
                StatusRed = BrushFromHex("#F87171");
                StatusRedSoft = BrushFromHex("#3B1820");

                TextPrimary = BrushFromHex("#F1F5F9");
                TextSecondary = BrushFromHex("#94A3B8");
                TextMuted = BrushFromHex("#64748B");
            }
            else
            {
                BgWindow = BrushFromHex("#DCE6FC");
                BgWindowTop = BrushFromHex("#E6EEFE");
                BgWindowBottom = BrushFromHex("#C5D5FA");
                BgSidebar = BrushFromHex("#F5F8FF");
                BgCard = BrushFromHex("#CCFFFFFF");
                BgCardSolid = BrushFromHex("#F5F8FF");
                BgCardHover = BrushFromHex("#E6EEFD");
                BgInput = BrushFromHex("#FFFFFFFF");
                BorderSubtle = BrushFromHex("#D8E3F6");
                BorderGlass = BrushFromHex("#EFFFFFFF");
                BorderHover = BrushFromHex("#A5BFFA");

                BgRailQuickGroup = BrushFromHex("#EFF3FC");
                BgNavActive = BrushFromHex("#E6EEFF");
                BgGridRow = BrushFromHex("#FFFFFFFF");
                BgGridAltRow = BrushFromHex("#F5F8FF");
                BgGridHeader = BrushFromHex("#EFF3FC");
                ComboHover = BrushFromHex("#EEF3FE");
                ComboSelected = BrushFromHex("#DCE8FD");
                ToggleOffTrack = BrushFromHex("#CBD5E1");
                HexDotBrush = BrushFromHex("#91FFFFFF");

                AccentDark = BrushFromHex("#111827");
                AccentDarkHover = BrushFromHex("#1F2937");
                AccentRed = BrushFromHex("#111827");
                AccentRedHover = BrushFromHex("#1F2937");
                AccentBlue = BrushFromHex("#3B82F6");
                AccentBlueHover = BrushFromHex("#2563EB");
                StatusGreen = BrushFromHex("#10D16B");
                StatusGreenSoft = BrushFromHex("#CCF5DF");
                StatusAmber = BrushFromHex("#D97706");
                StatusRed = BrushFromHex("#EF4444");
                StatusRedSoft = BrushFromHex("#FEE2E2");

                TextPrimary = BrushFromHex("#111827");
                TextSecondary = BrushFromHex("#64748B");
                TextMuted = BrushFromHex("#94A3B8");
            }
        }

        public static SolidColorBrush BrushFromHex(string hex)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            brush.Freeze();
            return brush;
        }

        public static LinearGradientBrush CreateWindowBackgroundBrush()
        {
            var g = new LinearGradientBrush
            {
                StartPoint = new Point(0.2, 0),
                EndPoint = new Point(0.8, 1)
            };
            if (IsDarkTheme)
            {
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0x0F, 0x17, 0x2A), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0x0B, 0x11, 0x20), 0.5));
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0x07, 0x0B, 0x14), 1.0));
            }
            else
            {
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0xE6, 0xEE, 0xFE), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0xD8, 0xE3, 0xFC), 0.5));
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0xC3, 0xD4, 0xFA), 1.0));
            }
            g.Freeze();
            return g;
        }

        public static DropShadowEffect CreateSoftShadow(double blur = 18, double opacity = 0.07, double depth = 4, Color? color = null)
        {
            var eff = new DropShadowEffect
            {
                BlurRadius = blur,
                ShadowDepth = depth,
                Direction = 270,
                Opacity = opacity,
                Color = color ?? (IsDarkTheme ? Colors.Black : Color.FromRgb(0x1E, 0x3A, 0x8A))
            };
            eff.Freeze();
            return eff;
        }

        /// <summary>
        /// Renders a soft shadow on a sibling background Border so child text avoids Effect rasterization
        /// and retains native DirectWrite ClearType clarity.
        /// </summary>
        public static Border CreateShadowSurface(
            UIElement child,
            Brush background,
            Brush borderBrush,
            CornerRadius cornerRadius,
            Thickness padding,
            Thickness margin,
            double shadowBlur,
            double shadowOpacity,
            double shadowDepth)
        {
            var shadowLayer = new Border
            {
                Background = background,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = cornerRadius,
                IsHitTestVisible = false,
                Effect = CreateSoftShadow(shadowBlur, shadowOpacity, shadowDepth)
            };

            var contentLayer = new Border
            {
                Padding = padding,
                Background = Brushes.Transparent,
                Child = child
            };

            var surfaceGrid = new Grid();
            surfaceGrid.Children.Add(shadowLayer);
            surfaceGrid.Children.Add(contentLayer);

            return new Border
            {
                Margin = margin,
                Background = Brushes.Transparent,
                Child = surfaceGrid
            };
        }

        public static Border CreateCard(UIElement child, Thickness? margin = null, Thickness? padding = null)
        {
            return CreateShadowSurface(
                child,
                BgCard,
                BorderGlass,
                new CornerRadius(16),
                padding ?? new Thickness(18, 16, 18, 16),
                margin ?? new Thickness(0, 0, 0, 12),
                IsDarkTheme ? 24 : 20,
                IsDarkTheme ? 0.32 : 0.06,
                4);
        }

        public static TextBlock CreateTitle(string text, double size = 16)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = size,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(0, 0, 0, 6)
            };
        }

        public static TextBlock CreateSubtitle(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap
            };
        }

        public static Path CreateIcon(string pathData, double size, Brush strokeOrFill, bool isFill = false, double strokeThickness = 1.8)
        {
            var p = new Path
            {
                Data = Geometry.Parse(pathData),
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform
            };
            if (isFill)
            {
                p.Fill = strokeOrFill;
            }
            else
            {
                p.Stroke = strokeOrFill;
                p.StrokeThickness = strokeThickness;
                p.StrokeStartLineCap = PenLineCap.Round;
                p.StrokeEndLineCap = PenLineCap.Round;
                p.StrokeLineJoin = PenLineJoin.Round;
            }
            return p;
        }

        public static Button CreateButton(string text, SolidColorBrush bg, SolidColorBrush hoverBg, double height = 38, double fontSize = 13, bool isLightText = true)
        {
            var btn = new Button
            {
                Content = text,
                Height = height,
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = isLightText ? Brushes.White : TextPrimary,
                Background = bg,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(18, 0, 18, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border), "bd");
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(Math.Min(18, height / 2)));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            cpFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cpFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(cpFactory);
            template.VisualTree = borderFactory;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "bd"));
            template.Triggers.Add(hoverTrigger);

            var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5));
            template.Triggers.Add(disabledTrigger);

            btn.Template = template;
            return btn;
        }

        public static ControlTemplate CreateRoundedIconButtonTemplate(double cornerRadius, Brush hoverBg, Brush hoverFg = null)
        {
            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(cornerRadius));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;

            if (hoverBg != null || hoverFg != null)
            {
                var hv = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                if (hoverBg != null)
                    hv.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "bd"));
                if (hoverFg != null)
                    hv.Setters.Add(new Setter(Control.ForegroundProperty, hoverFg));
                tpl.Triggers.Add(hv);
            }
            return tpl;
        }

        public static Button CreateSecondaryButton(string text, double height = 34)
        {
            var btn = new Button
            {
                Content = text,
                Height = height,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = TextPrimary,
                Background = BgInput,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 0, 16, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border), "bd");
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(Math.Min(16, height / 2)));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            cpFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cpFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(cpFactory);
            template.VisualTree = borderFactory;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, BgCardHover, "bd"));
            template.Triggers.Add(hoverTrigger);

            var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5));
            template.Triggers.Add(disabledTrigger);

            btn.Template = template;
            return btn;
        }

        public static TextBox CreateTextBox(string text = "", double width = double.NaN)
        {
            var tb = new TextBox
            {
                Text = text ?? "",
                Height = 34,
                Background = BgInput,
                Foreground = TextPrimary,
                CaretBrush = TextPrimary,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            if (!double.IsNaN(width))
                tb.Width = width;
            return tb;
        }

        public static CheckBox CreateCheckBox(string text, bool isChecked)
        {
            var cb = new CheckBox
            {
                Content = new TextBlock
                {
                    Text = text,
                    Foreground = TextPrimary,
                    FontSize = 13.5,
                    FontWeight = FontWeights.Normal,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                },
                IsChecked = isChecked,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 6, 0, 6),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            // KoalaClash pill toggle switch template: label on the left, green/gray pill on the right
            var tpl = new ControlTemplate(typeof(CheckBox));
            var root = new FrameworkElementFactory(typeof(Grid));
            var col1 = new FrameworkElementFactory(typeof(ColumnDefinition));
            col1.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
            var col2 = new FrameworkElementFactory(typeof(ColumnDefinition));
            col2.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
            root.AppendChild(col1);
            root.AppendChild(col2);

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(Grid.ColumnProperty, 0);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            cp.SetValue(ContentPresenter.MarginProperty, new Thickness(0, 0, 14, 0));
            root.AppendChild(cp);

            var track = new FrameworkElementFactory(typeof(Border), "track");
            track.SetValue(Grid.ColumnProperty, 1);
            track.SetValue(Border.WidthProperty, 42.0);
            track.SetValue(Border.HeightProperty, 22.0);
            track.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            track.SetValue(Border.BackgroundProperty, ToggleOffTrack);
            track.SetValue(Border.VerticalAlignmentProperty, VerticalAlignment.Center);
            track.SetValue(Border.PaddingProperty, new Thickness(2));

            var thumb = new FrameworkElementFactory(typeof(Border), "thumb");
            thumb.SetValue(Border.WidthProperty, 18.0);
            thumb.SetValue(Border.HeightProperty, 18.0);
            thumb.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            thumb.SetValue(Border.BackgroundProperty, Brushes.White);
            thumb.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            thumb.SetValue(Border.EffectProperty, CreateSoftShadow(4, 0.18, 1, Colors.Black));
            track.AppendChild(thumb);
            root.AppendChild(track);

            tpl.VisualTree = root;

            var checkedTrigger = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
            checkedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, StatusGreen, "track"));
            checkedTrigger.Setters.Add(new Setter(Border.HorizontalAlignmentProperty, HorizontalAlignment.Right, "thumb"));
            tpl.Triggers.Add(checkedTrigger);

            var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5));
            tpl.Triggers.Add(disabledTrigger);

            cb.Template = tpl;
            return cb;
        }

        /// <summary>
        /// Renders a soft translucent dotted-hex world map inspired by KoalaClash background.
        /// </summary>
        public static UIElement CreateHexWorldMapBackground()
        {
            // 46 cols x 22 rows coarse continent silhouette mask
            string[] mask =
            {
                "..............................................",
                ".......######......###............######......",
                "...#############..#####.....################..",
                "..###############..###.....##################.",
                "...############.........#####################.",
                "....#########..........#####################..",
                ".....#######..........####################....",
                "......#####...........###################.....",
                "........###............###########..####......",
                ".........###...........##########....##.......",
                "..........####........###########.............",
                "...........#####......##########..............",
                "...........#######.....########.......###.....",
                "............######......######.......#####....",
                "............#####.......######........###.....",
                ".............####........####...........###...",
                ".............###.........###...........#####..",
                ".............##...........##...........#####..",
                ".............#..........................###...",
                ".............................................."
            };

            var canvas = new Canvas
            {
                Width = 960,
                Height = 460,
                IsHitTestVisible = false
            };

            Brush dotBrush = HexDotBrush;

            double stepX = 20.5;
            double stepY = 21.0;

            for (int r = 0; r < mask.Length; r++)
            {
                string row = mask[r];
                double offsetX = (r % 2 == 1) ? stepX * 0.5 : 0;
                for (int c = 0; c < row.Length; c++)
                {
                    if (row[c] != '#') continue;

                    double cx = c * stepX + offsetX + 12;
                    double cy = r * stepY + 20;

                    var hex = new Polygon
                    {
                        Fill = dotBrush,
                        Points = CreateHexPoints(cx, cy, 8.2)
                    };
                    canvas.Children.Add(hex);
                }
            }

            return new Viewbox
            {
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false,
                Opacity = 0.85,
                Child = canvas
            };
        }

        private static bool _smoothScrollRegistered;
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, SmoothScrollState> _smoothStates =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, SmoothScrollState>();

        private sealed class SmoothScrollState
        {
            public double TargetV;
            public double CurrentV;
            public double LastSetV;
            public long LastTicks;
            public bool Animating;
            public EventHandler RenderHandler;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Ansi)]
        private struct DEVMODE_REFRESH
        {
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Ansi)]
        private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE_REFRESH lpDevMode);

        private static int GetMaxMonitorRefreshRateHz()
        {
            int maxHz = 60;
            try
            {
                const int ENUM_CURRENT_SETTINGS = -1;
                foreach (var scr in System.Windows.Forms.Screen.AllScreens)
                {
                    var dm = new DEVMODE_REFRESH();
                    dm.dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf(typeof(DEVMODE_REFRESH));
                    if (EnumDisplaySettings(scr.DeviceName, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > maxHz)
                        maxHz = dm.dmDisplayFrequency;
                }
            }
            catch { }
            return Math.Max(60, Math.Min(360, maxHz));
        }

        public static void EnableGlobalSmoothScrolling()
        {
            if (_smoothScrollRegistered) return;
            _smoothScrollRegistered = true;

            try
            {
                int targetFps = GetMaxMonitorRefreshRateHz();
                System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(
                    typeof(System.Windows.Media.Animation.Timeline),
                    new FrameworkPropertyMetadata { DefaultValue = targetFps });
            }
            catch { }

            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                UIElement.PreviewMouseWheelEvent,
                new System.Windows.Input.MouseWheelEventHandler(OnScrollViewerPreviewMouseWheel),
                false);
        }

        private static void OnScrollViewerPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (e.Handled || e.Delta == 0) return;
            if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0) return;

            var sv = sender as ScrollViewer;
            if (sv == null || sv.ScrollableHeight <= 0.5) return;

            // Skip small single-line TextBoxes
            if (sv.TemplatedParent is TextBox && !((TextBox)sv.TemplatedParent).AcceptsReturn)
                return;

            e.Handled = true;

            SmoothScrollState st;
            if (!_smoothStates.TryGetValue(sv, out st))
            {
                st = new SmoothScrollState
                {
                    CurrentV = sv.VerticalOffset,
                    TargetV = sv.VerticalOffset,
                    LastSetV = sv.VerticalOffset,
                    LastTicks = System.Diagnostics.Stopwatch.GetTimestamp()
                };
                _smoothStates.Add(sv, st);
            }
            else if (!st.Animating || Math.Abs(sv.VerticalOffset - st.LastSetV) > 2.0)
            {
                st.CurrentV = sv.VerticalOffset;
                st.TargetV = sv.VerticalOffset;
            }

            // Smooth feed-like step (scales naturally with wheel delta)
            double step = e.Delta * 1.05;
            st.TargetV = Math.Max(0.0, Math.Min(sv.ScrollableHeight, st.TargetV - step));

            if (!st.Animating)
            {
                st.Animating = true;
                st.LastTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                st.RenderHandler = (s, args) =>
                {
                    if (!sv.IsVisible || sv.ScrollableHeight <= 0.5)
                    {
                        StopSmoothScroll(sv, st);
                        return;
                    }

                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    double dt = (double)(now - st.LastTicks) / System.Diagnostics.Stopwatch.Frequency;
                    st.LastTicks = now;
                    if (dt < 0.001) dt = 0.001;
                    if (dt > 0.05) dt = 0.05;

                    // Frame-rate independent exponential easing for silky 165Hz feed glide
                    double alpha = 1.0 - Math.Exp(-10.0 * dt);
                    st.CurrentV += (st.TargetV - st.CurrentV) * alpha;

                    if (Math.Abs(st.TargetV - st.CurrentV) < 0.15)
                    {
                        st.CurrentV = st.TargetV;
                        st.LastSetV = st.CurrentV;
                        sv.ScrollToVerticalOffset(st.CurrentV);
                        StopSmoothScroll(sv, st);
                        return;
                    }

                    st.LastSetV = st.CurrentV;
                    sv.ScrollToVerticalOffset(st.CurrentV);
                };
                CompositionTarget.Rendering += st.RenderHandler;
            }
        }

        private static void StopSmoothScroll(ScrollViewer sv, SmoothScrollState st)
        {
            st.Animating = false;
            if (st.RenderHandler != null)
            {
                CompositionTarget.Rendering -= st.RenderHandler;
                st.RenderHandler = null;
            }
        }

        public static void RegisterModernInputStyles(ResourceDictionary resources)
        {
            if (resources == null) return;
            EnableGlobalSmoothScrolling();

            // Modern rounded TextBox style (no ancient Win7 square borders)
            var tbStyle = new Style(typeof(TextBox));
            tbStyle.Setters.Add(new Setter(Control.BackgroundProperty, BgInput));
            tbStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            tbStyle.Setters.Add(new Setter(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, TextPrimary));
            tbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, BorderSubtle));
            tbStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            tbStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 5, 10, 5)));

            var tbTpl = new ControlTemplate(typeof(TextBox));
            var tbBd = new FrameworkElementFactory(typeof(Border), "bd");
            tbBd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            tbBd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            tbBd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            tbBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            tbBd.SetValue(Border.SnapsToDevicePixelsProperty, true);

            var tbHost = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            tbHost.SetValue(FrameworkElement.MarginProperty, new Thickness(0));
            tbBd.AppendChild(tbHost);
            tbTpl.VisualTree = tbBd;

            var tbHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            tbHover.Setters.Add(new Setter(Border.BorderBrushProperty, BorderHover, "bd"));
            tbTpl.Triggers.Add(tbHover);

            var tbFocus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
            tbFocus.Setters.Add(new Setter(Border.BorderBrushProperty, AccentBlue, "bd"));
            tbTpl.Triggers.Add(tbFocus);

            tbStyle.Setters.Add(new Setter(Control.TemplateProperty, tbTpl));
            resources[typeof(TextBox)] = tbStyle;

            // Modern rounded ComboBoxItem style
            var cbiStyle = new Style(typeof(ComboBoxItem));
            cbiStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            cbiStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 7, 10, 7)));
            cbiStyle.Setters.Add(new Setter(Control.MarginProperty, new Thickness(3, 1, 3, 1)));
            cbiStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));

            var cbiTpl = new ControlTemplate(typeof(ComboBoxItem));
            var cbiBd = new FrameworkElementFactory(typeof(Border), "bd");
            cbiBd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            cbiBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            cbiBd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var cbiCp = new FrameworkElementFactory(typeof(ContentPresenter));
            cbiCp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            cbiBd.AppendChild(cbiCp);
            cbiTpl.VisualTree = cbiBd;

            var cbiHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            cbiHover.Setters.Add(new Setter(Border.BackgroundProperty, ComboHover, "bd"));
            cbiTpl.Triggers.Add(cbiHover);

            var cbiSel = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
            cbiSel.Setters.Add(new Setter(Border.BackgroundProperty, ComboSelected, "bd"));
            cbiSel.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            cbiTpl.Triggers.Add(cbiSel);

            cbiStyle.Setters.Add(new Setter(Control.TemplateProperty, cbiTpl));
            resources[typeof(ComboBoxItem)] = cbiStyle;

            // Modern rounded ComboBox style (pill card + smooth popup)
            var cbStyle = new Style(typeof(ComboBox));
            cbStyle.Setters.Add(new Setter(Control.BackgroundProperty, BgInput));
            cbStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            cbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, BorderSubtle));
            cbStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            cbStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 0, 28, 0)));
            cbStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));

            var cbTpl = new ControlTemplate(typeof(ComboBox));
            var cbRoot = new FrameworkElementFactory(typeof(Grid));

            // ToggleButton covering whole ComboBox surface
            var toggleTpl = new ControlTemplate(typeof(System.Windows.Controls.Primitives.ToggleButton));
            var tBd = new FrameworkElementFactory(typeof(Border), "tbd");
            tBd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            tBd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            tBd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            tBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            var tGrid = new FrameworkElementFactory(typeof(Grid));
            var arrowPath = new FrameworkElementFactory(typeof(Path));
            arrowPath.SetValue(Path.DataProperty, Geometry.Parse("M6 9l6 6 6-6"));
            arrowPath.SetValue(FrameworkElement.WidthProperty, 12.0);
            arrowPath.SetValue(FrameworkElement.HeightProperty, 12.0);
            arrowPath.SetValue(Path.StretchProperty, Stretch.Uniform);
            arrowPath.SetValue(Shape.StrokeProperty, TextSecondary);
            arrowPath.SetValue(Shape.StrokeThicknessProperty, 1.8);
            arrowPath.SetValue(Shape.StrokeStartLineCapProperty, PenLineCap.Round);
            arrowPath.SetValue(Shape.StrokeEndLineCapProperty, PenLineCap.Round);
            arrowPath.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            arrowPath.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            arrowPath.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 11, 0));
            tGrid.AppendChild(arrowPath);
            tBd.AppendChild(tGrid);
            toggleTpl.VisualTree = tBd;

            var tHv = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            tHv.Setters.Add(new Setter(Border.BorderBrushProperty, BorderHover, "tbd"));
            toggleTpl.Triggers.Add(tHv);

            var toggleBtn = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.ToggleButton));
            toggleBtn.SetValue(Control.TemplateProperty, toggleTpl);
            toggleBtn.SetValue(Control.FocusableProperty, false);
            toggleBtn.SetValue(System.Windows.Controls.Primitives.ButtonBase.ClickModeProperty, ClickMode.Press);
            toggleBtn.SetValue(Control.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            toggleBtn.SetValue(Control.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            toggleBtn.SetValue(Control.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            toggleBtn.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding("IsDropDownOpen")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent),
                Mode = System.Windows.Data.BindingMode.TwoWay
            });
            cbRoot.AppendChild(toggleBtn);

            var cbCp = new FrameworkElementFactory(typeof(ContentPresenter), "ContentSite");
            cbCp.SetValue(UIElement.IsHitTestVisibleProperty, false);
            cbCp.SetValue(UIElement.ClipToBoundsProperty, true);
            cbCp.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemProperty));
            cbCp.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemTemplateProperty));
            cbCp.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 30, 0));
            cbCp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            cbCp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            cbCp.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            cbRoot.AppendChild(cbCp);

            var popup = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.Popup), "Popup");
            popup.SetValue(System.Windows.Controls.Primitives.Popup.PlacementProperty, System.Windows.Controls.Primitives.PlacementMode.Bottom);
            popup.SetValue(System.Windows.Controls.Primitives.Popup.AllowsTransparencyProperty, true);
            popup.SetValue(System.Windows.Controls.Primitives.Popup.FocusableProperty, false);
            popup.SetValue(System.Windows.Controls.Primitives.Popup.PopupAnimationProperty, System.Windows.Controls.Primitives.PopupAnimation.Fade);
            popup.SetValue(System.Windows.Controls.Primitives.Popup.VerticalOffsetProperty, 4.0);
            popup.SetBinding(System.Windows.Controls.Primitives.Popup.IsOpenProperty, new System.Windows.Data.Binding("IsDropDownOpen")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });

            var dropBorder = new FrameworkElementFactory(typeof(Border));
            dropBorder.SetValue(Border.BackgroundProperty, IsDarkTheme ? BgCardSolid : BgInput);
            dropBorder.SetValue(Border.BorderBrushProperty, BorderSubtle);
            dropBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            dropBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            dropBorder.SetValue(Border.PaddingProperty, new Thickness(2, 4, 2, 4));
            dropBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 2, 4, 10));
            dropBorder.SetValue(FrameworkElement.MaxHeightProperty, 320.0);
            dropBorder.SetValue(UIElement.EffectProperty, CreateSoftShadow(16, IsDarkTheme ? 0.35 : 0.12, 4));
            dropBorder.SetBinding(FrameworkElement.MinWidthProperty, new System.Windows.Data.Binding("ActualWidth")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });

            var dropScroll = new FrameworkElementFactory(typeof(ScrollViewer));
            dropScroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            var itemsPres = new FrameworkElementFactory(typeof(ItemsPresenter));
            dropScroll.AppendChild(itemsPres);
            dropBorder.AppendChild(dropScroll);
            popup.AppendChild(dropBorder);
            cbRoot.AppendChild(popup);

            cbTpl.VisualTree = cbRoot;
            cbStyle.Setters.Add(new Setter(Control.TemplateProperty, cbTpl));
            resources[typeof(ComboBox)] = cbStyle;

            // Sleek Fluent-style thin rounded ScrollBar (replaces chunky classic Windows grey scrollbar)
            string thumbHex = IsDarkTheme ? "#4D94A3B8" : "#5564748B";
            string thumbHoverHex = IsDarkTheme ? "#85CBD5E1" : "#88475569";
            string thumbDragHex = IsDarkTheme ? "#B5E2E8F0" : "#B0334155";
            string scrollBarXaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                "<Setter Property='SnapsToDevicePixels' Value='True'/>" +
                "<Setter Property='OverridesDefaultStyle' Value='True'/>" +
                "<Setter Property='Background' Value='Transparent'/>" +
                "<Style.Triggers>" +
                "<Trigger Property='Orientation' Value='Vertical'>" +
                "<Setter Property='Width' Value='9'/>" +
                "<Setter Property='MinWidth' Value='9'/>" +
                "<Setter Property='Height' Value='Auto'/>" +
                "<Setter Property='Template'>" +
                "<Setter.Value>" +
                "<ControlTemplate TargetType='ScrollBar'>" +
                "<Grid Background='Transparent'>" +
                "<Track x:Name='PART_Track' IsDirectionReversed='True' Focusable='False'>" +
                "<Track.DecreaseRepeatButton>" +
                "<RepeatButton Command='ScrollBar.PageUpCommand' Focusable='False'>" +
                "<RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>" +
                "</RepeatButton>" +
                "</Track.DecreaseRepeatButton>" +
                "<Track.Thumb>" +
                "<Thumb Focusable='False'>" +
                "<Thumb.Template>" +
                "<ControlTemplate TargetType='Thumb'>" +
                "<Border x:Name='tb' Margin='2,2,1,2' CornerRadius='3' Background='" + thumbHex + "'/>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='tb' Property='Background' Value='" + thumbHoverHex + "'/></Trigger>" +
                "<Trigger Property='IsDragging' Value='True'><Setter TargetName='tb' Property='Background' Value='" + thumbDragHex + "'/></Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>" +
                "</Thumb.Template>" +
                "</Thumb>" +
                "</Track.Thumb>" +
                "<Track.IncreaseRepeatButton>" +
                "<RepeatButton Command='ScrollBar.PageDownCommand' Focusable='False'>" +
                "<RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>" +
                "</RepeatButton>" +
                "</Track.IncreaseRepeatButton>" +
                "</Track>" +
                "</Grid>" +
                "</ControlTemplate>" +
                "</Setter.Value>" +
                "</Setter>" +
                "</Trigger>" +
                "<Trigger Property='Orientation' Value='Horizontal'>" +
                "<Setter Property='Height' Value='9'/>" +
                "<Setter Property='MinHeight' Value='9'/>" +
                "<Setter Property='Width' Value='Auto'/>" +
                "<Setter Property='Template'>" +
                "<Setter.Value>" +
                "<ControlTemplate TargetType='ScrollBar'>" +
                "<Grid Background='Transparent'>" +
                "<Track x:Name='PART_Track' IsDirectionReversed='False' Focusable='False'>" +
                "<Track.DecreaseRepeatButton>" +
                "<RepeatButton Command='ScrollBar.PageLeftCommand' Focusable='False'>" +
                "<RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>" +
                "</RepeatButton>" +
                "</Track.DecreaseRepeatButton>" +
                "<Track.Thumb>" +
                "<Thumb Focusable='False'>" +
                "<Thumb.Template>" +
                "<ControlTemplate TargetType='Thumb'>" +
                "<Border x:Name='tb' Margin='2,2,2,1' CornerRadius='3' Background='" + thumbHex + "'/>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='tb' Property='Background' Value='" + thumbHoverHex + "'/></Trigger>" +
                "<Trigger Property='IsDragging' Value='True'><Setter TargetName='tb' Property='Background' Value='" + thumbDragHex + "'/></Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>" +
                "</Thumb.Template>" +
                "</Thumb>" +
                "</Track.Thumb>" +
                "<Track.IncreaseRepeatButton>" +
                "<RepeatButton Command='ScrollBar.PageRightCommand' Focusable='False'>" +
                "<RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>" +
                "</RepeatButton>" +
                "</Track.IncreaseRepeatButton>" +
                "</Track>" +
                "</Grid>" +
                "</ControlTemplate>" +
                "</Setter.Value>" +
                "</Setter>" +
                "</Trigger>" +
                "</Style.Triggers>" +
                "</Style>";
            resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = (Style)System.Windows.Markup.XamlReader.Parse(scrollBarXaml);
        }

        private static PointCollection CreateHexPoints(double cx, double cy, double r)
        {
            var pts = new PointCollection(6);
            for (int i = 0; i < 6; i++)
            {
                double angle = (Math.PI / 3.0) * i + Math.PI / 6.0;
                pts.Add(new Point(cx + r * Math.Cos(angle), cy + r * Math.Sin(angle)));
            }
            return pts;
        }
    }
}
