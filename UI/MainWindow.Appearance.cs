using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace AirToss.UI;

public sealed partial class MainWindow
{
    static readonly (string Hex, string Label)[] Swatches =
    [
        ("#0071EC", "苹果蓝"),
        ("#2B5B84", "午夜靛"),
        ("#1F7A5C", "森林绿"),
        ("#C85A17", "暖陶橙"),
        ("#BF3B6A", "玫瑰红"),
        ("#6E44B8", "薰衣草紫")
    ];

    AppearancePreferences preferences = new();
    readonly AccentPalette lightPalette = new(), darkPalette = new();
    readonly ComboBox themeMenu = new(), accentMenu = new();
    readonly Border accentSample = new() { Width = 20, Height = 20, CornerRadius = new(4) };
    readonly TextBlock accentValue = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly SolidColorBrush secondaryIconBrush = new();
    readonly List<(string Hex, Button Button, FontIcon Check)> swatchButtons = [];
    Border? customColorCard;
    bool updatingAppearance;
    string? lastTheme;

    void InitializeAppearance(StackPanel host)
    {
        try { preferences = AppearancePreferences.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowError("外观设置暂时无法读取"); }

        var palette = new ResourceDictionary();
        palette.ThemeDictionaries["Light"] = lightPalette.Brushes;
        palette.ThemeDictionaries["Dark"] = darkPalette.Brushes;
        palette.ThemeDictionaries["HighContrast"] = new ResourceDictionary();
        Root.Resources.MergedDictionaries.Add(palette);
        if (MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        else if (DesktopAcrylicController.IsSupported()) SystemBackdrop = new DesktopAcrylicBackdrop();

        host.Spacing = 6;
        host.Children.Add(SectionTitle("主题与色彩"));

        themeMenu.ItemsSource = new[] { "跟随系统", "浅色", "深色" };
        themeMenu.MinWidth = 128;
        themeMenu.CornerRadius = new CornerRadius(4);
        AutomationProperties.SetName(themeMenu, "应用模式");
        AutomationProperties.SetAutomationId(themeMenu, "AppearanceMode");

        accentMenu.ItemsSource = new[] { "Windows 主题色", "自定义" };
        accentMenu.MinWidth = 128;
        accentMenu.CornerRadius = new CornerRadius(4);
        AutomationProperties.SetName(accentMenu, "主题色来源");
        AutomationProperties.SetAutomationId(accentMenu, "AppearanceAccent");

        var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        chip.Children.Add(accentSample);
        chip.Children.Add(accentValue);
        var pick = new Button { Content = chip, MinWidth = 128, CornerRadius = new(4) };
        AutomationProperties.SetName(pick, "选择自定义主题色");
        AutomationProperties.SetAutomationId(pick, "PickAccent");
        pick.Click += async (_, _) => await ChooseAccent();

        var settingsCardStyle = (Style)Root.Resources["SettingsCard"];
        customColorCard = new Border
        {
            Style = settingsCardStyle,
            Child = PreferenceGroupRow("\uE2B1", "自定义颜色", "从调色盘或预设色板选择颜色", pick)
        };
        var groupStack = new StackPanel { Spacing = 4 };
        groupStack.Children.Add(new Border
        {
            Style = settingsCardStyle,
            Child = PreferenceGroupRow("\uE793", "应用模式", "切换浅色、深色或跟随 Windows 外观", themeMenu)
        });
        groupStack.Children.Add(new Border
        {
            Style = settingsCardStyle,
            Child = PreferenceGroupRow("\uE790", "主题色来源", "使用系统强调色或自定义强调色", accentMenu)
        });
        groupStack.Children.Add(customColorCard);
        host.Children.Add(groupStack);

        host.Children.Add(SectionTitle("主题色板"));
        var swatchPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var (hex, label) in Swatches)
        {
            var check = new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 14,
                Foreground = new SolidColorBrush(Colors.White),
                Visibility = Visibility.Collapsed
            };
            var button = new Button
            {
                Width = 36,
                Height = 36,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(18),
                Background = new SolidColorBrush(ReadAccent(hex)),
                BorderThickness = new Thickness(2),
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                Content = check
            };
            ToolTipService.SetToolTip(button, label);
            AutomationProperties.SetName(button, $"主题色：{label}");
            string pickedHex = hex;
            button.Click += (_, _) => CommitAppearance(preferences with { Accent = pickedHex, CustomAccent = true });
            swatchPanel.Children.Add(button);
            swatchButtons.Add((hex, button, check));
        }

        var swatchRow = new StackPanel { Spacing = 12 };
        swatchRow.Children.Add(new TextBlock
        {
            Text = "点击色块切换自定义主题色",
            Style = (Style)Root.Resources["Subtle"]
        });
        swatchRow.Children.Add(swatchPanel);
        host.Children.Add(new Border
        {
            Style = settingsCardStyle,
            Child = swatchRow
        });

        themeMenu.SelectionChanged += (_, _) =>
        {
            if (!updatingAppearance && themeMenu.SelectedIndex >= 0)
            {
                CommitAppearance(preferences with { Mode = themeMenu.SelectedIndex switch { 1 => "light", 2 => "dark", _ => "system" } });
            }
        };
        accentMenu.SelectionChanged += (_, _) =>
        {
            if (!updatingAppearance && accentMenu.SelectedIndex >= 0)
            {
                CommitAppearance(preferences with { CustomAccent = accentMenu.SelectedIndex == 1 });
            }
        };

        uiSettings.ColorValuesChanged += SystemColorsChanged;
        Closed += (_, _) => uiSettings.ColorValuesChanged -= SystemColorsChanged;
        ApplyAppearance();
    }

    TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        Style = (Style)Root.Resources["SectionLabel"]
    };

    Grid PreferenceGroupRow(string glyph, string label, string subtitle, FrameworkElement control)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 16,
            Width = 20,
            IsTextScaleFactorEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = secondaryIconBrush
        };
        var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = label, Style = (Style)Root.Resources["CardHeading"] });
        labels.Children.Add(new TextBlock { Text = subtitle, Style = (Style)Root.Resources["Subtle"] });
        Grid.SetColumn(labels, 1);

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 2);

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(icon);
        row.Children.Add(labels);
        row.Children.Add(control);
        return row;
    }

    void SystemColorsChanged(UISettings sender, object args) => RefreshSystemAppearance();

    int appearanceQueued;
    void RefreshSystemAppearance()
    {
        if (System.Threading.Interlocked.Exchange(ref appearanceQueued, 1) != 0) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            System.Threading.Interlocked.Exchange(ref appearanceQueued, 0);
            if (!closed) ApplyAppearance();
        });
    }

    void ApplyAppearance()
    {
        bool dark = preferences.Mode switch
        {
            "light" => false,
            "dark" => true,
            _ => uiSettings.GetColorValue(UIColorType.Foreground).G > 128
        };
        var selected = ReadAccent(preferences.Accent);
        Color? custom = preferences.CustomAccent ? selected : null;
        secondaryIconBrush.Color = dark ? Color.FromArgb(175, 224, 224, 224) : Color.FromArgb(186, 60, 60, 67);
        lightPalette.Update(false, custom, uiSettings);
        darkPalette.Update(true, custom, uiSettings);
        var theme = dark ? ElementTheme.Dark : ElementTheme.Light;
        if (Root.RequestedTheme != theme) Root.RequestedTheme = theme;
        var contrast = new ContrastInfo { Size = (uint)Marshal.SizeOf<ContrastInfo>() };
        bool highContrast = SystemParametersInfo(0x42, contrast.Size, ref contrast, 0) && (contrast.Flags & 1) != 0;
        if (highContrast)
        {
            Root.Background = new SolidColorBrush(uiSettings.GetColorValue(UIColorType.Background));
        }
        else if (dark)
        {
            Root.Background = new SolidColorBrush(Color.FromArgb(255, 32, 32, 32));
        }
        else if (SystemBackdrop == null)
        {
            Root.Background = new SolidColorBrush(Color.FromArgb(255, 243, 243, 243));
        }
        else
        {
            Root.Background = null;
        }
        string effective = highContrast ? "contrast" : dark ? "dark" : "light";
        if (lastTheme != effective)
        {
            int immersive = dark && !highContrast ? 1 : 0;
            DwmSetWindowAttribute(WindowNative.GetWindowHandle(this), 20, ref immersive, sizeof(int));
            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var tb = AppWindow.TitleBar;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;
                tb.ButtonForegroundColor = dark ? Color.FromArgb(255, 240, 240, 240) : Color.FromArgb(255, 32, 32, 32);
                tb.ButtonInactiveForegroundColor = dark ? Color.FromArgb(255, 145, 145, 145) : Color.FromArgb(255, 115, 115, 115);
                tb.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
                tb.ButtonHoverBackgroundColor = dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0);
                tb.ButtonPressedBackgroundColor = dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(32, 0, 0, 0);
            }
            lastTheme = effective;
        }
        updatingAppearance = true;
        try
        {
            themeMenu.SelectedIndex = preferences.Mode switch { "dark" => 2, "light" => 1, _ => 0 };
            accentMenu.SelectedIndex = preferences.CustomAccent ? 1 : 0;
            var customVisibility = preferences.CustomAccent ? Visibility.Visible : Visibility.Collapsed;
            if (customColorCard != null) customColorCard.Visibility = customVisibility;
            accentSample.Background = new SolidColorBrush(selected);
            accentValue.Text = ColorHex(selected);
            foreach (var (hex, button, check) in swatchButtons)
            {
                bool active = preferences.CustomAccent && string.Equals(hex, ColorHex(selected), StringComparison.OrdinalIgnoreCase);
                check.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                button.BorderBrush = new SolidColorBrush(active ? (dark ? Colors.White : Colors.Black) : Color.FromArgb(40, 128, 128, 128));
            }
        }
        finally
        {
            updatingAppearance = false;
        }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd, uint attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    struct ContrastInfo { public uint Size, Flags; public nint Scheme; }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern bool SystemParametersInfo(uint action, uint size, ref ContrastInfo contrast, uint flags);

    static Color ReadAccent(string? hex)
    {
        if (hex is { Length: 7 } && hex[0] == '#' &&
            uint.TryParse(hex[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
        {
            return Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        }
        return Color.FromArgb(255, 0, 120, 212);
    }

    static string ColorHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    bool CommitAppearance(AppearancePreferences next)
    {
        try
        {
            if (next != preferences)
            {
                next.Save();
                preferences = next;
                RefreshSystemAppearance();
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            RefreshSystemAppearance();
            ShowError("无法保存 AirToss 外观设置。");
            return false;
        }
    }

    async Task ChooseAccent()
    {
        var picker = new ColorPicker
        {
            Color = ReadAccent(preferences.Accent),
            IsAlphaEnabled = false,
            IsHexInputVisible = true,
            IsColorSliderVisible = true,
            IsColorChannelTextInputVisible = true
        };
        var dialog = new ContentDialog
        {
            Title = "选择主题色",
            Content = picker,
            PrimaryButtonText = "应用",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            CommitAppearance(preferences with { Accent = ColorHex(picker.Color), CustomAccent = true });
        }
    }

    string DisplayName(Device? device)
    {
        if (device == null) return "选择音箱";
        return preferences.Devices.GetValueOrDefault(device.Id)?.Name is { Length: > 0 } name ? name : device.Name;
    }

    string? DisplayFinish(Device? device) =>
        device == null ? null : preferences.Devices.GetValueOrDefault(device.Id)?.Finish;

    async Task<bool> EditDeviceAppearance(Device device)
    {
        var product = HomePodCatalog.Resolve(device.Model);
        var saved = preferences.Devices.GetValueOrDefault(device.Id);
        var form = new StackPanel { Spacing = 12, MinWidth = 225 };
        var name = new TextBox { Header = "AirToss 显示名称", PlaceholderText = device.Name, Text = saved?.Name ?? "", MaxLength = 64 };
        form.Children.Add(name);

        var finishes = new ComboBox { Header = "机身展示颜色", HorizontalAlignment = HorizontalAlignment.Stretch };
        int index = Array.FindIndex(product.Colors, c => c.Key == saved?.Finish);
        if (product.Colors.Length > 0)
        {
            finishes.ItemsSource = product.Colors.Select(c => c.Name).ToArray();
            finishes.SelectedIndex = Math.Max(index, 0);
            var image = new Image { Height = 104, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
            int previewRequestId = 0;
            async void Preview()
            {
                if (finishes.SelectedIndex >= 0 && product.ImageUri(product.Colors[finishes.SelectedIndex].Key) is { } uri)
                {
                    int id = ++previewRequestId;
                    double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
                    var source = await SpeakerImageHelper.LoadAsync(uri, 104, scale);
                    if (id == previewRequestId) image.Source = source;
                }
            }
            finishes.SelectionChanged += (_, _) => Preview();
            Preview();
            form.Children.Add(finishes);
            form.Children.Add(image);
        }

        var dialog = new ContentDialog
        {
            Title = "编辑音箱外观",
            Content = form,
            PrimaryButtonText = "保存",
            SecondaryButtonText = "恢复默认",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.None) return false;
        string? alias = name.Text.Trim();
        if (string.IsNullOrEmpty(alias) || alias == device.Name) alias = null;
        string? color = finishes.SelectedIndex > 0 ? product.Colors[finishes.SelectedIndex].Key : null;
        var devices = new Dictionary<string, DeviceAppearance>(preferences.Devices);
        if (result == ContentDialogResult.Secondary || (alias == null && color == null)) devices.Remove(device.Id);
        else devices[device.Id] = new(alias, color);
        return CommitAppearance(preferences with { Devices = devices });
    }
}
