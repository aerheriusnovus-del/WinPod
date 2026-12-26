using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace AirToss.UI;

internal sealed record CalibrationOutcome(bool Save, bool Clear, int OffsetMs);

internal static class SyncCalibratorDialog
{
    private const int MaxOffsetMs = 2000;

    public static async Task<CalibrationOutcome> ShowAsync(
        XamlRoot xamlRoot,
        ElementTheme theme,
        int initialOffsetMs,
        int? savedOffsetMs,
        int targetLatencyMs,
        bool isActive)
    {
        int offsetMs = Math.Clamp(initialOffsetMs, 0, MaxOffsetMs);
        bool running = true;
        using var player = new WaveBeatPlayer();

        var root = new StackPanel { Spacing = 12, MinWidth = 420 };
        if (player.ErrorMessage != null)
        {
            root.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Message = $"无法启动校准音频流：{player.ErrorMessage}"
            });
        }
        else if (!isActive)
        {
            root.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Informational,
                Message = "当前未连接 HomePod，可先预演；连接音箱后再试才能测出真实的无线延迟。"
            });
        }

        bool dark = theme == ElementTheme.Dark;
        Color greenSemantic = dark ? Color.FromArgb(255, 48, 209, 88) : Color.FromArgb(255, 36, 138, 61);
        Color blueSemantic = dark ? Color.FromArgb(255, 10, 132, 255) : Color.FromArgb(255, 0, 113, 236);

        var dimDotBrush = new SolidColorBrush(Color.FromArgb(38, 128, 128, 140));
        var litDotBrush = new SolidColorBrush(greenSemantic);
        var pauseDotBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 140));

        var canvas = new Canvas { Height = 72 };
        var trackBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8),
            Background = new SolidColorBrush(Color.FromArgb(24, 128, 128, 140)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(48, 128, 128, 140)),
            BorderThickness = new Thickness(1),
            Child = canvas
        };
        var rail = new Rectangle { Height = 4, Fill = new SolidColorBrush(Color.FromArgb(70, 128, 128, 140)), RadiusX = 2, RadiusY = 2 };
        var centerLine = new Line { X1 = 200, X2 = 200, Y1 = 8, Y2 = 64, StrokeThickness = 2, Stroke = new SolidColorBrush(Color.FromArgb(140, greenSemantic.R, greenSemantic.G, greenSemantic.B)) };
        var flashDot = new Ellipse { Width = 28, Height = 28, Fill = dimDotBrush };
        var marker = new Rectangle { Width = 6, Height = 44, RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(blueSemantic) };
        canvas.Children.Add(rail);
        canvas.Children.Add(centerLine);
        canvas.Children.Add(flashDot);
        canvas.Children.Add(marker);
        root.Children.Add(trackBorder);

        var readout = new TextBlock { FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(readout, FontNumeralAlignment.Tabular);
        var toggleBeat = new Button { Content = "暂停节拍", CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 4, 12, 4) };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(readout, 0);
        Grid.SetColumn(toggleBeat, 1);
        headerGrid.Children.Add(readout);
        headerGrid.Children.Add(toggleBeat);
        root.Children.Add(headerGrid);

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = MaxOffsetMs,
            StepFrequency = 1,
            Value = offsetMs
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, "音画校准偏移毫秒");
        SliderWheelHelper.Attach(slider, 1);
        root.Children.Add(slider);

        var stepsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (int delta in new[] { -20, -5, 5, 20 })
        {
            var btn = new Button { Content = delta > 0 ? $"+{delta} ms" : $"{delta} ms", CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 4, 12, 4) };
            btn.Click += (_, _) => slider.Value = Math.Clamp(offsetMs + delta, 0, MaxOffsetMs);
            stepsRow.Children.Add(btn);
        }
        var followTarget = new Button { Content = $"设为目标 {targetLatencyMs} ms", CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 4, 12, 4) };
        followTarget.Click += (_, _) => slider.Value = Math.Clamp(targetLatencyMs, 0, MaxOffsetMs);
        stepsRow.Children.Add(followTarget);
        root.Children.Add(stepsRow);

        root.Children.Add(new TextBlock
        {
            Text = "听到「滴」声比中心闪光晚 → 调大数值；声音比闪光早 → 调小数值。",
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        });

        var playerLine = new TextBlock
        {
            FontSize = 12,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(playerLine, FontNumeralAlignment.Tabular);
        var copyBtn = new Button { Content = "复制播放器偏移", CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 4, 12, 4) };
        var exportGrid = new Grid { ColumnSpacing = 8 };
        exportGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        exportGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(playerLine, 0);
        Grid.SetColumn(copyBtn, 1);
        playerLine.VerticalAlignment = VerticalAlignment.Center;
        exportGrid.Children.Add(playerLine);
        exportGrid.Children.Add(copyBtn);
        root.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Background = new SolidColorBrush(Color.FromArgb(18, 128, 128, 140)),
            Child = exportGrid
        });

        void RefreshReadout()
        {
            readout.Text = $"当前测得偏移：{offsetMs} ms";
            playerLine.Text = $"PotPlayer: -{offsetMs} ms  |  mpv: --audio-delay=-{offsetMs / 1000.0:F3}";
        }

        RefreshReadout();
        slider.ValueChanged += (_, args) =>
        {
            offsetMs = Math.Clamp((int)Math.Round(args.NewValue), 0, MaxOffsetMs);
            RefreshReadout();
        };
        toggleBeat.Click += (_, _) =>
        {
            running = !running;
            toggleBeat.Content = running ? "暂停节拍" : "继续节拍";
            player.SetPaused(!running);
        };
        copyBtn.Click += (_, _) =>
        {
            var pkg = new DataPackage();
            pkg.SetText($"AirToss 音画校准偏移 {offsetMs} ms | PotPlayer 同步: -{offsetMs} ms | mpv: --audio-delay=-{offsetMs / 1000.0:F3}");
            Clipboard.SetContent(pkg);
            copyBtn.Content = "已复制";
        };

        void OnRendering(object? _, object __)
        {
            double w = canvas.ActualWidth > 40 ? canvas.ActualWidth : 400;
            double h = canvas.ActualHeight > 20 ? canvas.ActualHeight : 72;
            double cx = w / 2.0;
            rail.Width = Math.Max(40, w - 28);
            Canvas.SetLeft(rail, 14);
            Canvas.SetTop(rail, h / 2.0 - 1.5);
            centerLine.X1 = centerLine.X2 = cx;
            Canvas.SetLeft(flashDot, cx - flashDot.Width / 2.0);
            Canvas.SetTop(flashDot, h / 2.0 - flashDot.Height / 2.0);

            if (!running)
            {
                Canvas.SetLeft(marker, cx - marker.Width / 2.0);
                Canvas.SetTop(marker, h / 2.0 - marker.Height / 2.0);
                flashDot.Fill = pauseDotBrush;
                return;
            }

            double audioMs = player.GetPlaybackMs();
            double visualElapsed = audioMs - WaveBeatPlayer.BeatOffsetMs - offsetMs;
            double phase = ((visualElapsed % 1000.0) + 1000.0) % 1000.0;
            double signedMs = phase <= 500.0 ? phase : phase - 1000.0;
            double x = w * (0.5 + (signedMs / 1000.0) * 0.86);
            Canvas.SetLeft(marker, x - marker.Width / 2.0);
            Canvas.SetTop(marker, h / 2.0 - marker.Height / 2.0);

            flashDot.Fill = Math.Abs(signedMs) <= 45.0 ? litDotBrush : dimDotBrush;
        }

        var dialog = new ContentDialog
        {
            Title = "音画同步校准",
            Content = root,
            PrimaryButtonText = "保存校准值",
            SecondaryButtonText = savedOffsetMs.HasValue ? "清除校准" : "",
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot,
            RequestedTheme = theme
        };

        CompositionTarget.Rendering += OnRendering;
        try
        {
            var result = await dialog.ShowAsync();
            return result switch
            {
                ContentDialogResult.Primary => new(true, false, offsetMs),
                ContentDialogResult.Secondary => new(false, true, offsetMs),
                _ => new(false, false, offsetMs)
            };
        }
        finally
        {
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    private sealed class WaveBeatPlayer : IDisposable
    {
        public const int SampleRate = 44100;
        public const int Channels = 2;
        public const int BitsPerSample = 16;
        public const int BytesPerFrame = Channels * (BitsPerSample / 8);
        public const int BytesPerSec = SampleRate * BytesPerFrame;
        public const double BeatOffsetMs = 500.0;

        private const uint WAVE_MAPPER = 0xFFFFFFFF;
        private const uint CALLBACK_EVENT = 0x00050000;
        private const uint WHDR_DONE = 0x00000001;
        private const uint WHDR_INQUEUE = 0x00000010;
        private const uint TIME_MS = 0x0001;
        private const uint TIME_SAMPLES = 0x0002;
        private const uint TIME_BYTES = 0x0004;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct MMTIME
        {
            public uint wType;
            public uint u1;
            public uint u2;
        }

        [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hWaveOut, uint uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
        [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveOutPause(IntPtr hWaveOut);
        [DllImport("winmm.dll")] private static extern int waveOutRestart(IntPtr hWaveOut);
        [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hWaveOut);
        [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hWaveOut);
        [DllImport("winmm.dll")] private static extern int waveOutGetPosition(IntPtr hWaveOut, ref MMTIME pmmt, int cbmmt);

        private readonly byte[][] buffers = new byte[2][];
        private readonly GCHandle[] pins = new GCHandle[2];
        private readonly IntPtr[] headers = new IntPtr[2];
        private readonly bool[] prepared = new bool[2];
        private readonly AutoResetEvent doneEvent = new(false);
        private readonly ManualResetEvent stopEvent = new(false);
        private readonly Stopwatch fallbackClock = Stopwatch.StartNew();
        private readonly object posLock = new();
        private readonly Thread? worker;
        private readonly int headerSize = Marshal.SizeOf<WAVEHDR>();
        private readonly int mmtimeSize = Marshal.SizeOf<MMTIME>();
        private IntPtr hWaveOut;
        private int disposed;
        private volatile bool closing;
        private volatile bool paused;
        private double lastHwMs;
        private long lastHwTick;

        public string? ErrorMessage { get; }

        public WaveBeatPlayer()
        {
            var template = CreateBeatLoopPcm();
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = Channels,
                nSamplesPerSec = SampleRate,
                nBlockAlign = BytesPerFrame,
                nAvgBytesPerSec = BytesPerSec,
                wBitsPerSample = BitsPerSample,
                cbSize = 0
            };

            int rc = waveOutOpen(
                out hWaveOut,
                WAVE_MAPPER,
                ref fmt,
                doneEvent.SafeWaitHandle.DangerousGetHandle(),
                IntPtr.Zero,
                CALLBACK_EVENT);
            if (rc != 0 || hWaveOut == IntPtr.Zero)
            {
                ErrorMessage = $"waveOutOpen 错误码 {rc}";
                hWaveOut = IntPtr.Zero;
                return;
            }

            for (int i = 0; i < 2; i++)
            {
                buffers[i] = (byte[])template.Clone();
                pins[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                headers[i] = Marshal.AllocHGlobal(headerSize);
                var hdr = new WAVEHDR
                {
                    lpData = pins[i].AddrOfPinnedObject(),
                    dwBufferLength = (uint)buffers[i].Length
                };
                Marshal.StructureToPtr(hdr, headers[i], false);

                rc = waveOutPrepareHeader(hWaveOut, headers[i], headerSize);
                if (rc != 0)
                {
                    ErrorMessage = $"waveOutPrepareHeader 错误码 {rc}";
                    Dispose();
                    return;
                }
                prepared[i] = true;
            }

            for (int i = 0; i < 2; i++)
            {
                rc = waveOutWrite(hWaveOut, headers[i], headerSize);
                if (rc != 0)
                {
                    ErrorMessage = $"waveOutWrite 错误码 {rc}";
                    Dispose();
                    return;
                }
            }

            lastHwTick = Stopwatch.GetTimestamp();
            worker = new Thread(RefillLoop) { IsBackground = true, Name = "AirToss.CalibratorAudio" };
            worker.Start();
        }

        private void RefillLoop()
        {
            WaitHandle[] waits = [stopEvent, doneEvent];
            while (!closing)
            {
                int signaled = WaitHandle.WaitAny(waits, 250);
                if (closing || signaled == 0) break;

                for (int i = 0; i < 2; i++)
                {
                    if (closing || headers[i] == IntPtr.Zero) break;
                    var hdr = Marshal.PtrToStructure<WAVEHDR>(headers[i]);
                    if ((hdr.dwFlags & WHDR_DONE) != 0 && (hdr.dwFlags & WHDR_INQUEUE) == 0)
                    {
                        waveOutWrite(hWaveOut, headers[i], headerSize);
                    }
                }
            }
        }

        public double GetPlaybackMs()
        {
            if (hWaveOut == IntPtr.Zero)
            {
                return fallbackClock.Elapsed.TotalMilliseconds;
            }

            var time = new MMTIME { wType = TIME_SAMPLES };
            int rc = waveOutGetPosition(hWaveOut, ref time, mmtimeSize);
            if (rc != 0)
            {
                return fallbackClock.Elapsed.TotalMilliseconds;
            }

            double currentHwMs = time.wType switch
            {
                TIME_SAMPLES => time.u1 * 1000.0 / SampleRate,
                TIME_BYTES => time.u1 * 1000.0 / BytesPerSec,
                TIME_MS => time.u1,
                _ => fallbackClock.Elapsed.TotalMilliseconds
            };

            lock (posLock)
            {
                if (paused) return lastHwMs;
                if (Math.Abs(currentHwMs - lastHwMs) > 0.01 || lastHwTick == 0)
                {
                    lastHwMs = currentHwMs;
                    lastHwTick = Stopwatch.GetTimestamp();
                }
                double interp = Math.Min(15.0, Stopwatch.GetElapsedTime(lastHwTick).TotalMilliseconds);
                return lastHwMs + interp;
            }
        }

        public void SetPaused(bool shouldPause)
        {
            if (hWaveOut == IntPtr.Zero) return;
            lock (posLock)
            {
                if (paused == shouldPause) return;
                paused = shouldPause;
                if (shouldPause) waveOutPause(hWaveOut);
                else
                {
                    lastHwTick = Stopwatch.GetTimestamp();
                    waveOutRestart(hWaveOut);
                }
            }
        }

        private static byte[] CreateBeatLoopPcm()
        {
            var pcm = new byte[BytesPerSec];
            const int beatStartFrame = SampleRate / 2; // 500 ms offset warms up stream cleanly before beat 1.
            const int pipFrames = SampleRate * 35 / 1000;

            for (int f = 0; f < pipFrames; f++)
            {
                double t = f / (double)SampleRate;
                double env = Math.Min(1.0, f / 66.0) * Math.Exp(-f / 260.0);
                double wave = 0.8 * Math.Sin(2.0 * Math.PI * 1000.0 * t)
                            + 0.2 * Math.Sin(2.0 * Math.PI * 2000.0 * t);
                short sample = (short)Math.Clamp(Math.Round(wave * env * short.MaxValue * 0.68), short.MinValue, short.MaxValue);
                int byteOffset = (beatStartFrame + f) * BytesPerFrame;
                BitConverter.GetBytes(sample).CopyTo(pcm, byteOffset);
                BitConverter.GetBytes(sample).CopyTo(pcm, byteOffset + 2);
            }
            return pcm;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }
            closing = true;
            stopEvent.Set();
            if (worker is { IsAlive: true })
            {
                worker.Join(1000);
            }

            if (hWaveOut != IntPtr.Zero)
            {
                waveOutReset(hWaveOut);
                for (int i = 0; i < 2; i++)
                {
                    if (prepared[i] && headers[i] != IntPtr.Zero)
                    {
                        waveOutUnprepareHeader(hWaveOut, headers[i], headerSize);
                        prepared[i] = false;
                    }
                }
                waveOutClose(hWaveOut);
                hWaveOut = IntPtr.Zero;
            }

            for (int i = 0; i < 2; i++)
            {
                if (headers[i] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(headers[i]);
                    headers[i] = IntPtr.Zero;
                }
                if (pins[i].IsAllocated)
                {
                    pins[i].Free();
                }
            }

            doneEvent.Dispose();
            stopEvent.Dispose();
        }
    }
}
