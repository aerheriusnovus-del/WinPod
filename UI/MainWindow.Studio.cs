using System.IO;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace AirToss.UI;

public sealed partial class MainWindow
{
    sealed record Choice(string Id, string Name);

    StudioView? studio;
    bool painting;
    int loadSerial, drag = -1;
    double preamp;
    double[] bands = new double[10];
    readonly Slider[] simple = new Slider[3], detail = new Slider[11];
    readonly TextBlock[] detailValues = new TextBlock[11];
    static readonly string[] groups = ["低音", "人声", "高音"];
    static readonly int[][] indexes = [[0, 1, 2], [3, 4, 5, 6], [7, 8, 9]];
    static readonly string[] presetNames = ["平直", "低音增强", "人声突出", "明亮高音", "柔和高音", "低音收敛"];
    static readonly double[][] curves =
    [
        new double[10],
        [4, 4, 3, 1, 0, 0, 0, 0, 0, 0],
        [-2, -2, -1, 1, 2, 3, 2, 1, 0, 0],
        [0, 0, 0, 0, 0, 0, 1, 3, 4, 3],
        [0, 0, 0, 0, 0, 0, -1, -2, -3, -3],
        [-4, -3, -2, -1, 0, 0, 0, 0, 0, 0]
    ];

    readonly Dictionary<string, MixRule> mixDrafts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, MixRule> queuedRules = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> failedRules = new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer routeReview = new() { Interval = TimeSpan.FromMilliseconds(1700) };
    Task mixWork = Task.CompletedTask;
    string? sendingApp;
    bool waitingToClose;
    Button? recording;
    double lastNonZeroAppVolume = 100;

    static SolidColorBrush Ink(Color c) => new(c);
    static string Db(double gain) => gain.ToString("+0.#;-0.#;0") + " dB";

    void BuildEqualizer()
    {
        BuildMixControls();
        SliderWheelHelper.Attach(AppLevel, 2);
        for (int i = 0; i < 3; i++)
        {
            int k = i;
            var slider = new Slider { Minimum = -12, Maximum = 12, StepFrequency = .5, Header = groups[i] };
            SliderWheelHelper.Attach(slider, .5);
            slider.ValueChanged += (_, e) => { if (!painting) SetGroup(k, e.NewValue); };
            Grid.SetColumn(slider, i);
            SimpleBands.Children.Add(slider);
            simple[i] = slider;
        }

        string[] labels = ["前置", "32", "64", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"];
        for (int i = 0; i < labels.Length; i++)
        {
            int k = i;
            DetailBands.ColumnDefinitions.Add(new());
            var stack = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Height = 148,
                Minimum = -12,
                Maximum = 12,
                StepFrequency = .5,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            SliderWheelHelper.Attach(slider, .5);
            AutomationProperties.SetName(slider, i == 0 ? "前置增益" : labels[i] + " Hz");
            var name = new TextBlock { Text = labels[i], FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
            detailValues[i] = new TextBlock
            {
                Style = (Style)Root.Resources["Subtle"],
                TextWrapping = TextWrapping.NoWrap,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(detailValues[i], FontNumeralAlignment.Tabular);
            stack.Children.Add(detailValues[i]);
            stack.Children.Add(slider);
            stack.Children.Add(name);
            detail[i] = slider;
            Grid.SetColumn(stack, i);
            DetailBands.Children.Add(stack);
            slider.ValueChanged += (_, e) =>
            {
                if (painting) return;
                if (k == 0) preamp = e.NewValue;
                else bands[k - 1] = e.NewValue;
                ToneEdited();
            };
        }
    }

    static ToggleButton QuickChoice(Grid grid, string label, object tag, int row, int column, RoutedEventHandler click)
    {
        var button = new ToggleButton
        {
            Content = label,
            Tag = tag,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 12,
            MinWidth = 0
        };
        Grid.SetRow(button, row);
        Grid.SetColumn(button, column);
        button.Click += click;
        grid.Children.Add(button);
        return button;
    }

    void MixVolumeHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (MixVolumeControlRow == null || AppLevel == null || e.NewSize.Width < 1) return;
        bool narrow = e.NewSize.Width < 520;
        Grid.SetRow(MixVolumeControlRow, narrow ? 1 : 0);
        Grid.SetColumn(MixVolumeControlRow, narrow ? 0 : 1);
        Grid.SetColumnSpan(MixVolumeControlRow, narrow ? 2 : 1);
        MixVolumeControlRow.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        AppLevel.Width = narrow ? 160 : 220;
    }

    void ToggleAppMuteClick(object sender, RoutedEventArgs e)
    {
        if (AppLevel.Value > 0)
        {
            lastNonZeroAppVolume = AppLevel.Value;
            AppLevel.Value = 0;
        }
        else
        {
            AppLevel.Value = lastNonZeroAppVolume > 0 ? lastNonZeroAppVolume : 100;
        }
    }

    void RouteOutputHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (RouteOutput == null || e.NewSize.Width < 1) return;
        bool narrow = e.NewSize.Width < 560;
        Grid.SetRow(RouteOutput, narrow ? 1 : 0);
        Grid.SetColumn(RouteOutput, narrow ? 0 : 1);
        Grid.SetColumnSpan(RouteOutput, narrow ? 2 : 1);
        RouteOutput.MinWidth = narrow ? 0 : 200;
        RouteOutput.MaxWidth = narrow ? double.PositiveInfinity : 320;
        RouteOutput.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
    }

    void TonePresetsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (TonePresets == null || e.NewSize.Width < 1) return;
        int cols = e.NewSize.Width >= 600 ? 6 : 3;
        if (TonePresets.ColumnDefinitions.Count != cols)
        {
            TonePresets.ColumnDefinitions.Clear();
            for (int c = 0; c < cols; c++)
            {
                TonePresets.ColumnDefinitions.Add(new ColumnDefinition());
            }
        }
        for (int i = 0; i < TonePresets.Children.Count; i++)
        {
            if (TonePresets.Children[i] is FrameworkElement el)
            {
                Grid.SetRow(el, i / cols);
                Grid.SetColumn(el, i % cols);
            }
        }
    }

    void BuildMixControls()
    {
        string[] outputs = ["跟随系统", "HomePod", "电脑扬声器"];
        string[] ids = ["default", "homepod", "speaker"];
        for (int i = 0; i < outputs.Length; i++)
        {
            QuickChoice(OutputShortcuts, outputs[i], ids[i], 0, i, (sender, _) =>
            {
                string id = (string)((ToggleButton)sender).Tag;
                RouteOutput.SelectedItem = RouteOutput.Items.OfType<Choice>().FirstOrDefault(c => c.Id == id);
                UpdateQuickChoices();
            });
        }
        for (int i = 0; i < 5; i++)
        {
            QuickChoice(LevelShortcuts, i == 0 ? "静音" : $"{i * 25}%", i * 25, 0, i, (sender, _) =>
            {
                AppLevel.Value = (int)((ToggleButton)sender).Tag;
                UpdateQuickChoices();
            });
        }
        for (int i = 0; i < curves.Length; i++)
        {
            QuickChoice(TonePresets, presetNames[i], i, i / 3, i % 3, PresetClicked);
        }
        UpdateMixActions();

        routeReview.Tick += async (_, _) =>
        {
            routeReview.Stop();
            if (!closed && currentPage == AppPage.Mixer && mixWork.IsCompleted)
            {
                await LoadStudio();
            }
        };
        AppWindow.Closing += async (_, args) =>
        {
            if (mixWork.IsCompleted) return;
            args.Cancel = true;
            if (waitingToClose) return;
            waitingToClose = true;
            try
            {
                await mixWork;
            }
            finally
            {
                waitingToClose = false;
                if (!closed) Close();
            }
        };
        Closed += (_, _) => routeReview.Stop();
    }

    MixRule AppliedRule(MixerApp app)
    {
        var saved = studio!.Settings.Apps.GetValueOrDefault(app.Key) ?? new MixRule(app.Policy, app.Volume, EqProfile.Flat);
        return saved with { Volume = app.Active ? app.Volume : saved.Volume ?? app.Volume };
    }

    static bool SameMix(MixRule left, MixRule right) =>
        left.Output == right.Output &&
        left.Volume == right.Volume &&
        left.Eq.Enabled == right.Eq.Enabled &&
        left.Eq.Preamp == right.Eq.Preamp &&
        left.Eq.Bands.SequenceEqual(right.Eq.Bands);

    void UpdateQuickChoices()
    {
        foreach (var b in OutputShortcuts.Children.OfType<ToggleButton>())
        {
            b.IsChecked = (string)b.Tag == (RouteOutput.SelectedItem as Choice)?.Id;
        }
        foreach (var b in LevelShortcuts.Children.OfType<ToggleButton>())
        {
            b.IsChecked = (int)b.Tag == (int)AppLevel.Value;
        }
    }

    void ShowRouteStatus(MixerApp app)
    {
        var rule = AppliedRule(app);
        string actual = studio!.Outputs.FirstOrDefault(o => o.Id == app.Actual)?.Name ?? "未知设备";
        string eq = !rule.Eq.Enabled
            ? "均衡器已关闭"
            : !rule.Eq.HasEffect
                ? "均衡器平直"
                : studio.Auxiliary == null
                    ? "缺少独立虚拟均衡通道（需安装第二套虚拟声卡如 Hi-Fi Cable，或在设置中改用免虚拟声卡直连）"
                    : !app.Active
                        ? "均衡器已启用"
                        : app.Actual == studio.Auxiliary
                            ? "均衡器已接入处理端点"
                            : "等待程序切换到均衡器端点";
        EqHint.Text = $"{(app.Active ? "正在输出到 " + actual : "程序暂时无声")}  ·  {eq}";
    }

    void UpdateMixActions()
    {
        var key = (AppList.SelectedItem as MixerApp)?.Key;
        bool pending = key != null && mixDrafts.ContainsKey(key);
        bool live = preferences.LiveMixer;
        bool failed = key != null && failedRules.Contains(key);
        LiveMix.IsChecked = live;
        ManualMix.IsChecked = !live;
        bool busy = key != null && (sendingApp == key || queuedRules.ContainsKey(key));
        ApplyMix.Visibility = DiscardMix.Visibility = !live || failed ? Visibility.Visible : Visibility.Collapsed;
        ApplyMix.IsEnabled = DiscardMix.IsEnabled = pending && !busy;
        ApplyMix.Content = failed ? "重试" : "应用";
        RouteFeedback.Text = key == null
            ? "选择程序后即可调整"
            : busy
                ? "正在应用…"
                : failed
                    ? "应用失败，可重试或撤销修改"
                    : pending
                        ? "有未应用的修改"
                        : live
                            ? "修改会即时生效"
                            : "修改后点击「应用」";
    }

    void MixModeClick(object sender, RoutedEventArgs e)
    {
        bool live = (string)((ToggleButton)sender).Tag == "live";
        if (live != preferences.LiveMixer)
        {
            var next = preferences with { LiveMixer = live };
            try
            {
                next.Save();
                preferences = next;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowError("无法保存生效方式。");
                UpdateMixActions();
                return;
            }
            if (live && AppList.SelectedItem is MixerApp a && mixDrafts.TryGetValue(a.Key, out var draft))
            {
                QueueRule(a.Key, draft);
            }
        }
        UpdateMixActions();
    }

    void OutputSelected(object sender, SelectionChangedEventArgs e) => OnMixEdited();
    void EqualizerToggled(object sender, RoutedEventArgs e) => OnMixEdited();

    void OnMixEdited()
    {
        if (painting || studio == null || AppList.SelectedItem is not MixerApp app || RouteOutput.SelectedItem is not Choice output)
        {
            return;
        }
        var next = new MixRule(output.Id, (int)AppLevel.Value, new(EqOn.IsOn, preamp, (double[])bands.Clone()));
        routeReview.Stop();
        failedRules.Remove(app.Key);
        if (sendingApp != app.Key && !queuedRules.ContainsKey(app.Key) && SameMix(next, AppliedRule(app)))
        {
            mixDrafts.Remove(app.Key);
        }
        else
        {
            mixDrafts[app.Key] = next;
            if (preferences.LiveMixer) QueueRule(app.Key, next);
        }
        UpdateQuickChoices();
        UpdateMixActions();
    }

    void DiscardAppRule(object sender, RoutedEventArgs e)
    {
        if (AppList.SelectedItem is MixerApp a)
        {
            mixDrafts.Remove(a.Key);
            failedRules.Remove(a.Key);
            ReadApp();
        }
    }

    void ApplyAppRule(object sender, RoutedEventArgs e)
    {
        if (AppList.SelectedItem is MixerApp a && mixDrafts.TryGetValue(a.Key, out var draft))
        {
            QueueRule(a.Key, draft);
        }
    }

    void QueueRule(string key, MixRule rule)
    {
        queuedRules[key] = rule;
        routeReview.Stop();
        if (mixWork.IsCompleted) mixWork = SendMixChanges();
    }

    async Task SendMixChanges()
    {
        while (queuedRules.Count > 0)
        {
            var (key, rule) = queuedRules.First();
            queuedRules.Remove(key);
            sendingApp = key;
            UpdateMixActions();
            bool ok = await Act(new("app-rule", key, Text: JsonSerializer.Serialize(rule)), false);
            if (ok)
            {
                failedRules.Remove(key);
                if (studio != null)
                {
                    studio.Settings.Apps[key] = rule;
                    int i = Array.FindIndex(studio.Apps, a => a.Key == key);
                    if (i >= 0 && rule.Volume is int vol)
                    {
                        studio.Apps[i] = studio.Apps[i] with { Volume = vol };
                    }
                }
                if (mixDrafts.TryGetValue(key, out var latest) && SameMix(rule, latest))
                {
                    mixDrafts.Remove(key);
                }
            }
            else
            {
                failedRules.Add(key);
            }
            sendingApp = null;
            if (!closed) UpdateMixActions();
            if (queuedRules.Count > 0) await Task.Delay(90);
        }
        if (!closed && !waitingToClose) routeReview.Start();
    }

    Task<Reply>? readingStudio;
    const string MixerWarning = "音频设备暂时没有响应，点击刷新可重新读取。";

    async Task LoadStudio()
    {
        int ticket = ++loadSerial;
        try
        {
            if (readingStudio is not { IsCompleted: false }) readingStudio = Wire.Send(new("studio"));
            var reply = await readingStudio;
            if (closed || ticket != loadSerial) return;
            if (reply.Studio is not { } data)
            {
                ShowError(reply.Error ?? "暂时无法读取音频设备。");
                return;
            }
            ClearWarning(MixerWarning);
            ClearWarning("托盘未能及时确认操作，请刷新查看当前设置。");
            studio = data;
            var old = (AppList.SelectedItem as MixerApp)?.Key;
            painting = true;
            var cableChoices = new List<OutputDevice>
            {
                new(StudioSettings.DirectCableMode, "免虚拟声卡直连（静音本地扬声器）", true, false, false)
            };
            cableChoices.AddRange(data.Outputs.Where(x => x.Cable && !x.Auxiliary));
            CableList.ItemsSource = cableChoices;
            CableList.SelectedItem = cableChoices.FirstOrDefault(x => x.Id == data.Cable) ?? cableChoices[0];
            SpeakerList.ItemsSource = data.Outputs.Where(x => !x.Cable).ToArray();
            SpeakerList.SelectedItem = data.Outputs.FirstOrDefault(x => x.Id == data.Speaker);
            AppList.ItemsSource = data.Apps;
            AppList.SelectedItem = data.Apps.FirstOrDefault(x => x.Key == old) ?? data.Apps.FirstOrDefault();
            painting = false;
            ReadApp();
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or IOException)
        {
            if (!closed && ticket == loadSerial) ShowError(MixerWarning);
        }
        catch (Exception e)
        {
            if (!closed && ticket == loadSerial) ShowError(e.Message);
        }
        finally
        {
            if (ticket == loadSerial) painting = false;
        }
    }

    async void RefreshStudioClick(object sender, RoutedEventArgs e) => await LoadStudio();

    void AppSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!painting) ReadApp();
    }

    void ReadApp()
    {
        if (studio == null) return;
        var app = AppList.SelectedItem as MixerApp;
        MixerEmptyCard.Visibility = app == null ? Visibility.Visible : Visibility.Collapsed;
        RuleEditor.Visibility = app == null ? Visibility.Collapsed : Visibility.Visible;
        if (app == null)
        {
            EqHint.Text = "让程序播放声音后刷新。";
            UpdateMixActions();
            return;
        }
        var rule = mixDrafts.GetValueOrDefault(app.Key) ?? AppliedRule(app);
        var choices = new List<Choice>
        {
            new("default", "跟随 Windows 默认输出"),
            new("homepod", "HomePod · 断开时使用扬声器"),
            new("speaker", "电脑扬声器")
        };
        choices.AddRange(studio.Outputs.Where(d => !d.Auxiliary).Select(d => new Choice(d.Id, d.Name)));
        painting = true;
        RouteOutput.ItemsSource = choices;
        RouteOutput.SelectedItem = choices.Find(x => x.Id == rule.Output) ?? choices[0];
        AppLevel.Value = rule.Volume ?? app.Volume;
        if (AppLevel.Value > 0) lastNonZeroAppVolume = AppLevel.Value;
        AppVolumeValue.Text = $"{AppLevel.Value:0}";
        AppMuteIcon.Glyph = AppLevel.Value <= 0 ? "\uE74F" : "\uE767";
        EqOn.IsOn = rule.Eq.Enabled;
        EqOn.IsEnabled = studio.Auxiliary != null;
        preamp = rule.Eq.Preamp;
        bands = (double[])rule.Eq.Bands.Clone();
        painting = false;
        PaintEq();
        UpdateQuickChoices();
        UpdateMixActions();
        ShowRouteStatus(app);
    }

    void AppVolumeLabel(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (e.NewValue > 0) lastNonZeroAppVolume = e.NewValue;
        AppVolumeValue.Text = $"{e.NewValue:0}";
        AppMuteIcon.Glyph = e.NewValue <= 0 ? "\uE74F" : "\uE767";
        OnMixEdited();
    }

    async void OutputDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (painting || studio == null || CableList.SelectedItem is not OutputDevice c || SpeakerList.SelectedItem is not OutputDevice s)
        {
            return;
        }
        if (string.Equals(c.Id, studio.Cable, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(s.Id, studio.Speaker, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        await Act(new("route-options", c.Id, Text: s.Id));
        await LoadStudio();
    }

    void SetGroup(int k, double value)
    {
        double delta = value - indexes[k].Average(i => bands[i]);
        foreach (int i in indexes[k])
        {
            bands[i] = Math.Clamp(Math.Round((bands[i] + delta) * 2) / 2, -12, 12);
        }
        ToneEdited();
    }

    void PaintEq()
    {
        if (simple[0] == null) return;
        painting = true;
        try
        {
            for (int i = 0; i < 3; i++)
            {
                double v = indexes[i].Average(j => bands[j]);
                simple[i].Value = v;
                simple[i].Header = groups[i] + "   " + Db(v);
            }
            for (int i = 0; i < 11; i++)
            {
                double v = i == 0 ? preamp : bands[i - 1];
                detail[i].Value = v;
                detailValues[i].Text = Db(v);
            }
            int index = Array.FindIndex(curves, c => bands.SequenceEqual(c));
            foreach (var button in TonePresets.Children.OfType<ToggleButton>())
            {
                button.IsChecked = (int)button.Tag == index;
            }
            EqPresetLabel.Text = index < 0 ? "自定义曲线" : "音色预设";
            HeadroomNote.Text = $"前置增益 {Db(preamp)}" + (preamp + bands.Max() > 0 ? " · 频段提升较大时可能失真" : "");
        }
        finally
        {
            painting = false;
        }
        DrawTone();
    }

    void ToneEdited()
    {
        painting = true;
        if (EqOn.IsEnabled) EqOn.IsOn = true;
        painting = false;
        PaintEq();
        OnMixEdited();
    }

    void PresetClicked(object sender, RoutedEventArgs e)
    {
        bands = (double[])curves[(int)((ToggleButton)sender).Tag].Clone();
        preamp = -Math.Max(0, bands.Max());
        ToneEdited();
    }

    void ResetEq(object sender, RoutedEventArgs e)
    {
        bands = new double[10];
        preamp = 0;
        PaintEq();
        OnMixEdited();
    }

    void ReduceEqGain(object sender, RoutedEventArgs e)
    {
        preamp = Math.Min(preamp, -Math.Min(12, Math.Max(0, bands.Max()) + 1));
        ToneEdited();
    }

    void EqModeButtonClick(object sender, RoutedEventArgs e)
    {
        if (SimpleEditor == null) return;
        bool advanced = (sender as FrameworkElement)?.Tag as string == "detail";
        EqModeSimple.IsChecked = !advanced;
        EqModeDetail.IsChecked = advanced;
        SimpleEditor.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        DetailEditor.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
    }

    void ToneSizeChanged(object sender, SizeChangedEventArgs e) => DrawTone();

    bool toneDrawQueued;
    void ToneThemeChanged(FrameworkElement sender, object args)
    {
        if (toneDrawQueued) return;
        toneDrawQueued = DispatcherQueue.TryEnqueue(() =>
        {
            toneDrawQueued = false;
            if (!closed && ToneGraph.IsLoaded && currentPage == AppPage.Mixer) DrawTone();
        });
    }

    void DrawTone()
    {
        if (ToneGraph == null || ToneGraph.ActualWidth < 2) return;
        double w = ToneGraph.ActualWidth;
        double h = ToneGraph.Height;
        ToneGraph.Children.Clear();
        bool dark = ToneGraph.ActualTheme == ElementTheme.Dark;
        Color accent = dark ? Color.FromArgb(255, 10, 132, 255) : Color.FromArgb(255, 0, 113, 236);
        var centerGuide = Ink(dark ? Color.FromArgb(72, 235, 235, 245) : Color.FromArgb(72, 60, 60, 67));
        var colGuide = Ink(dark ? Color.FromArgb(42, 235, 235, 245) : Color.FromArgb(42, 60, 60, 67));

        void Line(double x1, double y1, double x2, double y2, Brush brush, double dash) =>
            ToneGraph.Children.Add(new Line
            {
                X1 = x1,
                X2 = x2,
                Y1 = y1,
                Y2 = y2,
                Stroke = brush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { dash, 4 }
            });

        double bandHalf = h / 2 - 14;
        Line(0, h / 2 - bandHalf / 2, w, h / 2 - bandHalf / 2, colGuide, 3);
        Line(0, h / 2, w, h / 2, centerGuide, 3);
        Line(0, h / 2 + bandHalf / 2, w, h / 2 + bandHalf / 2, colGuide, 3);
        var points = new Point[3];
        var ring = Ink(dark ? Color.FromArgb(255, 44, 44, 46) : Colors.White);
        for (int i = 0; i < 3; i++)
        {
            double x = w * (1 + 2 * i) / 6;
            Line(x, 6, x, h - 6, colGuide, 3);
            points[i] = new(x, h / 2 - indexes[i].Average(j => bands[j]) * bandHalf / 12);
        }

        var axisBrush = Ink(dark ? Color.FromArgb(140, 235, 235, 245) : Color.FromArgb(140, 60, 60, 67));
        void DbLabel(string text, double top)
        {
            var lbl = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = axisBrush,
                IsHitTestVisible = false
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(lbl, FontNumeralAlignment.Tabular);
            lbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(lbl, Math.Max(4, w - lbl.DesiredSize.Width - 4));
            Canvas.SetTop(lbl, top);
            ToneGraph.Children.Add(lbl);
        }
        DbLabel("+12 dB", 2);
        DbLabel("0 dB", h / 2 - 14);
        DbLabel("-12 dB", h - 16);

        // Translucent fill silhouette under the acoustic response curve.
        var fillFigure = new PathFigure { StartPoint = new(0, h), IsClosed = true };
        fillFigure.Segments.Add(new LineSegment { Point = new(0, points[0].Y) });
        fillFigure.Segments.Add(new LineSegment { Point = points[0] });
        for (int i = 1; i < 3; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            double mid = (a.X + b.X) / 2;
            fillFigure.Segments.Add(new BezierSegment { Point1 = new(mid, a.Y), Point2 = new(mid, b.Y), Point3 = b });
        }
        fillFigure.Segments.Add(new LineSegment { Point = new(w, points[2].Y) });
        fillFigure.Segments.Add(new LineSegment { Point = new(w, h) });
        var fillGeometry = new PathGeometry();
        fillGeometry.Figures.Add(fillFigure);
        ToneGraph.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = fillGeometry,
            Fill = Ink(Color.FromArgb(dark ? (byte)28 : (byte)24, accent.R, accent.G, accent.B))
        });

        var figure = new PathFigure { StartPoint = new(0, points[0].Y) };
        figure.Segments.Add(new LineSegment { Point = points[0] });
        for (int i = 1; i < 3; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            double mid = (a.X + b.X) / 2;
            figure.Segments.Add(new BezierSegment { Point1 = new(mid, a.Y), Point2 = new(mid, b.Y), Point3 = b });
        }
        figure.Segments.Add(new LineSegment { Point = new(w, points[2].Y) });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        ToneGraph.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = Ink(accent), StrokeThickness = 3 });
        for (int i = 0; i < 3; i++)
        {
            var knob = new Ellipse { Width = 16, Height = 16, Fill = Ink(accent), Stroke = ring, StrokeThickness = 2 };
            Canvas.SetLeft(knob, points[i].X - 8);
            Canvas.SetTop(knob, points[i].Y - 8);
            ToneGraph.Children.Add(knob);
        }
    }

    void GraphPressed(object sender, PointerRoutedEventArgs e)
    {
        if (ToneGraph.ActualWidth <= 0) return;
        var point = e.GetCurrentPoint(ToneGraph);
        drag = Math.Clamp((int)(point.Position.X / ToneGraph.ActualWidth * 3), 0, 2);
        ToneGraph.CapturePointer(e.Pointer);
        GraphMoved(sender, e);
        e.Handled = true;
    }

    void GraphMoved(object sender, PointerRoutedEventArgs e)
    {
        if (drag < 0) return;
        var y = e.GetCurrentPoint(ToneGraph).Position.Y;
        SetGroup(drag, Math.Clamp(Math.Round((ToneGraph.Height / 2 - y) * 24 / (ToneGraph.Height / 2 - 13)) / 2, -12, 12));
        e.Handled = true;
    }

    void GraphReleased(object sender, PointerRoutedEventArgs e)
    {
        drag = -1;
        ToneGraph.ReleasePointerCapture(e.Pointer);
    }

    void GraphLost(object sender, PointerRoutedEventArgs e) => drag = -1;

    void ShowChords()
    {
        if (panel == null) return;
        if (recording != Shortcut) Shortcut.Content = Chord.Label(panel.Hotkey);
        if (recording != OpenShortcut) OpenShortcut.Content = Chord.Label(panel.WindowHotkey);
    }

    void RecordShortcut(object sender, RoutedEventArgs e)
    {
        recording = (Button)sender;
        recording.Content = "按下组合键…";
        recording.Focus(FocusState.Programmatic);
    }

    void ShortcutLost(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(recording, sender))
        {
            recording = null;
            ShowChords();
        }
    }

    async void ClearShortcut(object sender, RoutedEventArgs e)
    {
        recording = null;
        await Act(new("hotkey", (string)((Button)sender).Tag, Text: ""));
        ShowChords();
    }

    async void ShortcutKey(object sender, KeyRoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, recording) || recording == null) return;
        e.Handled = true;
        int vk = (int)e.Key;
        if (vk is 16 or 17 or 18 or 91 or 92 or >= 160 and <= 165) return;
        static bool Down(VirtualKey k) => (InputKeyboardSource.GetKeyStateForCurrentThread(k) & CoreVirtualKeyStates.Down) != 0;
        int mask = (Down(VirtualKey.Menu) ? 1 : 0) |
                   (Down(VirtualKey.Control) ? 2 : 0) |
                   (Down(VirtualKey.Shift) ? 4 : 0) |
                   (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows) ? 8 : 0);
        var target = (string)recording.Tag;
        recording = null;
        if (vk != 27 || mask != 0)
        {
            await Act(new("hotkey", target, Text: $"{mask}:{vk}"));
        }
        ShowChords();
    }
}
