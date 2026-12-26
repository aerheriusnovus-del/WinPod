using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AirToss.UI;

public sealed partial class MainWindow
{
    private enum AppPage { Playback, Mixer, Logs, Settings }
    private enum SettingsTab { General, Audio, Automation, Appearance }

    static readonly string[] PageNames = ["播放", "混音台", "运行记录", "设置"];
    static readonly string[] PresetScenes = ["游戏", "观影", "听歌", "稳妥"];
    static readonly string[] PresetGlyphs = ["\uE7FC", "\uE714", "\uE8D6", "\uE81C"];
    readonly DispatcherTimer latencyTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    (string? Id, int Value)? pendingLatency, sendingLatency;
    bool paintingLatency, draggingLatency;
    bool? stackedPlayback;
    bool? compactLatencyRow;
    Uri? portraitUri;
    int portraitSize;
    int portraitRequestId;
    bool xamlScaleHooked;
    bool? largePlayback;
    Entry? recentHead;
    string expandedRecent = "";
    bool IsMaximized => AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };

    static string ActivityLine(Entry e) => $"{e.Time:HH:mm:ss}   {e.Summary}";

    static string FormatRecent(Entry[] newestFirst)
    {
        var lines = new List<string>(3);
        bool includedVolume = false;
        foreach (var entry in newestFirst)
        {
            if (entry.Kind == "音量")
            {
                if (includedVolume) continue;
                includedVolume = true;
            }
            lines.Add(ActivityLine(entry));
            if (lines.Count == 3) break;
        }
        return string.Join(Environment.NewLine, lines);
    }

    void ShowRecent(Panel state)
    {
        var latest = state.Events.FirstOrDefault();
        string text = latest == null
            ? "等待连接记录"
            : IsMaximized && latest == recentHead
                ? expandedRecent
                : ActivityLine(latest);
        if (Recent.Text != text) Recent.Text = text;
    }

    void SetPlaybackScale(bool large)
    {
        if (ControlConsole == null || largePlayback == large) return;
        largePlayback = large;
        double photoSize = stackedPlayback == true ? 64 : large ? 148 : 124;
        PhotoArea.Width = PhotoArea.Height = photoSize;
        if (portraitUri != null) _ = UpdateSpeakerPhotoAsync(portraitUri, photoSize);
        PlayingName.FontSize = stackedPlayback == true ? 20 : large ? 26 : 24;
        VolumeValue.FontSize = 13;
        SyncSliderWidths();
        foreach (var button in LatencyPresets.Children.OfType<ToggleButton>())
        {
            button.Padding = large ? new Thickness(8, 6, 8, 6) : new Thickness(4, 6, 4, 6);
            if (button.Content is StackPanel row && row.Children.OfType<TextBlock>().FirstOrDefault() is { } label)
            {
                label.FontSize = large ? 13 : 12;
            }
        }
    }

    void InitializePlayback()
    {
        for (int i = 0; i < Presets.Length; i++)
        {
            int value = Presets[i];
            string scene = PresetScenes[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(new FontIcon { Glyph = PresetGlyphs[i], FontSize = 13, IsTextScaleFactorEnabled = false, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = $"{scene} {value}", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var button = new ToggleButton
            {
                Content = row,
                Tag = value,
                MinWidth = 0,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4, 6, 4, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(button, $"{value} ms");
            ToolTipService.SetToolTip(button, $"{scene}模式（{value} ms）");
            button.Click += ChoosePreset;
            Grid.SetColumn(button, i);
            LatencyPresets.Children.Add(button);
        }

        latencyTimer.Tick += async (_, _) =>
        {
            latencyTimer.Stop();
            await CommitLatency();
        };
        LatencySlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            draggingLatency = true;
            latencyTimer.Stop();
        }), true);
        PointerEventHandler release = (_, _) =>
        {
            draggingLatency = false;
            if (pendingLatency.HasValue)
            {
                latencyTimer.Stop();
                latencyTimer.Start();
            }
        };
        LatencySlider.AddHandler(UIElement.PointerReleasedEvent, release, true);
        LatencySlider.AddHandler(UIElement.PointerCaptureLostEvent, release, true);
        LatencySlider.AddHandler(UIElement.PointerCanceledEvent, release, true);
        LatencyNumber.Loaded += (_, _) => StyleLatencyInputBox();
        StyleLatencyInputBox();
        LatencyNumber.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (panel == null || paintingLatency || rendering) return;
            int delta = e.GetCurrentPoint(LatencyNumber).Properties.MouseWheelDelta;
            if (delta == 0) return;
            int next = SliderWheelMath.StepInt(CurrentLatency, 0, 2000, 1, delta);
            EditLatency(next, false);
            e.Handled = true;
        }), true);
        SliderWheelHelper.Attach(Volume, 2);
        SliderWheelHelper.Attach(LatencySlider, 1);
        if (Root.XamlRoot != null && !xamlScaleHooked)
        {
            xamlScaleHooked = true;
            Root.XamlRoot.Changed += XamlRootScaleChanged;
        }
        else
        {
            Root.Loaded += (_, _) =>
            {
                if (Root.XamlRoot != null && !xamlScaleHooked)
                {
                    xamlScaleHooked = true;
                    Root.XamlRoot.Changed += XamlRootScaleChanged;
                }
            };
        }
    }

    void XamlRootScaleChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (portraitUri != null)
        {
            _ = UpdateSpeakerPhotoAsync(portraitUri, PhotoArea.Width > 0 ? PhotoArea.Width : 124);
        }
    }

    void StyleLatencyInputBox()
    {
        var input = FindVisualDescendant<TextBox>(LatencyNumber);
        if (input == null) return;
        input.TextAlignment = TextAlignment.Center;
        input.HorizontalContentAlignment = HorizontalAlignment.Center;
        input.VerticalContentAlignment = VerticalAlignment.Center;
        input.Height = 32;
        input.MinHeight = 32;
        input.Padding = new Thickness(4, 0, 4, 0);
        input.BorderThickness = new Thickness(1);
        input.CornerRadius = new CornerRadius(4);
        void CenterContent()
        {
            if (FindVisualDescendantByName<ScrollViewer>(input, "ContentElement") is { } content)
            {
                content.VerticalAlignment = VerticalAlignment.Center;
                content.HorizontalAlignment = HorizontalAlignment.Stretch;
                content.Margin = new Thickness(0);
                content.Padding = new Thickness(0);
            }
            if (FindVisualDescendantByName<FrameworkElement>(input, "PlaceholderTextContentPresenter") is { } placeholder)
            {
                placeholder.VerticalAlignment = VerticalAlignment.Center;
                placeholder.Margin = new Thickness(0);
                if (placeholder is TextBlock pt) pt.Padding = new Thickness(0);
            }
        }
        CenterContent();
        input.Loaded += (_, _) => CenterContent();
    }

    static T? FindVisualDescendantByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name == name) return match;
            var nested = FindVisualDescendantByName<T>(child, name);
            if (nested != null) return nested;
        }
        return null;
    }

    static T? FindVisualDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindVisualDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    Device? PortraitDevice => panel?.Devices.FirstOrDefault(d => panel.Active && d.Id == panel.Current) ?? Selected ?? panel?.LastDevice;

    void RenderPortrait(Panel state)
    {
        var device = PortraitDevice;
        var product = HomePodCatalog.Resolve(device?.Model);
        var saved = DisplayFinish(device);
        var finish = product.Colors.FirstOrDefault(x => x.Key == saved) ?? product.Colors.FirstOrDefault();
        var uri = product.ImageUri(finish?.Key);
        double photoSize = stackedPlayback == true ? 64 : largePlayback == true ? 148 : 124;
        if (uri == null)
        {
            portraitUri = null;
            portraitSize = 0;
            portraitRequestId++;
            SpeakerPhoto.Source = null;
        }
        else
        {
            _ = UpdateSpeakerPhotoAsync(uri, photoSize);
        }
        PhotoFallback.Visibility = uri == null ? Visibility.Visible : Visibility.Collapsed;
        var name = device == null ? "选择音箱" : DisplayName(device);
        PlayingName.Text = name;
        EditSpeaker.IsEnabled = EditSpeakerMenuItem.IsEnabled = device != null;
        AutomationProperties.SetName(SpeakerPhoto, product.Name + " " + finish?.Name);
        if (device == null)
        {
            OutputLabel.Text = "请先添加局域网音箱";
        }
        else
        {
            OutputLabel.Text = string.Join(" · ", new[]
            {
                device.Busy && !state.Active ? "正被其他设备占用" : state.Status,
                product.Name,
                device.IsStereo ? "立体声对" : null,
                finish?.Name
            }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        UpdateHeroSpecs(CurrentLatency);
    }

    void UpdateHeroSpecs(int latency)
    {
        string rateLabel = panel?.Rate == "48000" ? "48 kHz" : "44.1 kHz";
        HeroSpecsLine.Text = $"AirPlay 2  ·  {rateLabel}  ·  目标延迟 {latency} ms";
    }

    async Task UpdateSpeakerPhotoAsync(Uri uri, double logicalSize)
    {
        double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        int targetPixels = Math.Max(48, (int)Math.Round(logicalSize * (scale > 0 ? scale : 1.0)));
        if (uri == portraitUri && targetPixels == portraitSize && SpeakerPhoto.Source != null) return;
        portraitUri = uri;
        portraitSize = targetPixels;
        int requestId = ++portraitRequestId;
        var source = await SpeakerImageHelper.LoadAsync(uri, logicalSize, scale);
        if (requestId == portraitRequestId && !closed)
        {
            SpeakerPhoto.Source = source;
        }
    }

    async void EditPortrait(object sender, RoutedEventArgs e)
    {
        if (PortraitDevice is not { } device) return;
        try
        {
            if (await EditDeviceAppearance(device) && panel != null)
            {
                RenderPortrait(panel);
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    void DetailSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ControlConsole == null || e.NewSize.Width < 1) return;
        bool stack = e.NewSize.Width < 640;
        if (stackedPlayback == stack) return;
        stackedPlayback = stack;

        PlaybackPage.Spacing = stack ? 12 : 16;
        HeroBanner.Padding = stack ? new Thickness(16, 10, 16, 10) : new Thickness(24, 18, 24, 18);
        HeroGrid.RowSpacing = stack ? 8 : 10;
        double photoSize = stack ? 64 : largePlayback == true ? 148 : 124;
        PhotoArea.Width = PhotoArea.Height = photoSize;
        if (portraitUri != null) _ = UpdateSpeakerPhotoAsync(portraitUri, photoSize);
        HeroSpecsLine.Visibility = stack ? Visibility.Collapsed : Visibility.Visible;

        Grid.SetRow(HeroActionBlock, stack ? 1 : 0);
        Grid.SetColumn(HeroActionBlock, stack ? 0 : 2);
        Grid.SetColumnSpan(HeroActionBlock, stack ? 3 : 1);
        HeroActionBlock.Orientation = stack ? Orientation.Horizontal : Orientation.Vertical;
        HeroActionBlock.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ConnectButton.MinWidth = stack ? 128 : 136;
        ConnectButton.Height = stack ? 34 : 40;
        HotkeyPill.Height = stack ? 34 : double.NaN;
        HotkeyPill.Padding = stack ? new Thickness(10, 0, 10, 0) : new Thickness(10, 4, 10, 4);
        HotkeyPill.VerticalAlignment = VerticalAlignment.Center;
        PlayingName.FontSize = stack ? 20 : largePlayback == true ? 26 : 24;

        VolumeCard.Padding = LatencyCard.Padding = stack ? new Thickness(14, 10, 14, 10) : new Thickness(18, 14, 18, 14);
        SyncSliderWidths();
        LatencyControls.Spacing = stack ? 8 : 10;
        VolumeSubhead.Visibility = LatencySubhead.Visibility = stack ? Visibility.Collapsed : Visibility.Visible;

        Grid.SetRow(RecentCard, 0);
        Grid.SetColumn(RecentCard, 0);
        Grid.SetColumnSpan(RecentCard, stack ? 2 : 1);
        Grid.SetRow(LinkStatusCard, stack ? 1 : 0);
        Grid.SetColumn(LinkStatusCard, stack ? 0 : 1);
        Grid.SetColumnSpan(LinkStatusCard, stack ? 2 : 1);
        RecentCard.Padding = LinkStatusCard.Padding = stack ? new Thickness(14, 10, 14, 10) : new Thickness(18, 14, 18, 14);
        RecentControls.Spacing = stack ? 6 : 10;
    }

    void SyncSliderWidths()
    {
        double sliderWidth = stackedPlayback == true ? 148 : largePlayback == true ? 260 : 220;
        Volume.Width = sliderWidth;
        LatencySlider.Width = compactLatencyRow == true ? double.NaN : sliderWidth;
        LatencyNumber.Width = largePlayback == true ? 74 : 68;
    }

    void LatencyHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (LatencyInlineControls == null || LatencySlider == null || CalibrateButton == null || e.NewSize.Width < 1)
        {
            return;
        }
        bool narrow = e.NewSize.Width < 620;
        if (compactLatencyRow == narrow)
        {
            return;
        }
        compactLatencyRow = narrow;
        Grid.SetRow(LatencyInlineControls, narrow ? 1 : 0);
        Grid.SetColumn(LatencyInlineControls, narrow ? 0 : 1);
        Grid.SetColumnSpan(LatencyInlineControls, narrow ? 2 : 1);
        LatencyInlineControls.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        LatencyInlineControls.ColumnDefinitions[2].Width = narrow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        SyncSliderWidths();
    }

    string? LatencyId => Selected?.Id ?? panel?.Current ?? panel?.Last;
    int CurrentLatency => Selected?.Latency ?? panel?.Latency ?? 240;

    void SyncLatency()
    {
        var pending = pendingLatency ?? sendingLatency;
        SetLatencyControls(pending is { } edit && edit.Id == LatencyId ? edit.Value : CurrentLatency);
    }

    void SetLatencyControls(int value)
    {
        paintingLatency = true;
        try
        {
            if (LatencySlider.Value != value) LatencySlider.Value = value;
            if (LatencyNumber.Value != value) LatencyNumber.Value = value;
            foreach (var button in LatencyPresets.Children.OfType<ToggleButton>())
            {
                button.IsChecked = (int)button.Tag == value;
            }
            UpdateHeroSpecs(value);
        }
        finally
        {
            paintingLatency = false;
        }
    }

    void EditLatency(int value, bool immediate)
    {
        if (paintingLatency || rendering || panel == null) return;
        SetLatencyControls(value);
        pendingLatency = (LatencyId, value);
        latencyTimer.Stop();
        if (immediate) _ = CommitLatency();
        else if (!draggingLatency) latencyTimer.Start();
    }

    void ChoosePreset(object sender, RoutedEventArgs e) => EditLatency((int)((ToggleButton)sender).Tag, true);

    void LatencySliderChanged(object sender, RangeBaseValueChangedEventArgs e) => EditLatency((int)Math.Round(e.NewValue), false);

    void LatencyNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (panel == null || paintingLatency || rendering) return;
        if (!double.IsFinite(e.NewValue))
        {
            SyncLatency();
            return;
        }
        EditLatency((int)Math.Clamp(Math.Round(e.NewValue), 0, 2000), true);
    }

    async Task CommitLatency()
    {
        if (sendingLatency.HasValue) return;
        while (pendingLatency is { } edit)
        {
            sendingLatency = edit;
            pendingLatency = null;
            try
            {
                if (edit.Id != LatencyId || edit.Value != CurrentLatency)
                {
                    await Act(new("latency", edit.Id, edit.Value), false);
                }
                if (!closed) await Refresh();
            }
            finally
            {
                sendingLatency = null;
            }
            if (draggingLatency) break;
        }
        if (!closed && !pendingLatency.HasValue && !refreshing) SyncLatency();
    }

    Task FlushLatencyOnCloseAsync()
    {
        if (pendingLatency is not { } edit)
        {
            return Task.CompletedTask;
        }
        pendingLatency = null;
        return Task.Run(async () =>
        {
            try
            {
                await Wire.Send(new Command("latency", edit.Id, edit.Value)).ConfigureAwait(false);
            }
            catch
            {
            }
        });
    }

    void OpenLogsClick(object sender, RoutedEventArgs e) => SelectPage(AppPage.Logs);
    void BackToPlayback(object sender, RoutedEventArgs e) => SelectPage(AppPage.Playback);
}
