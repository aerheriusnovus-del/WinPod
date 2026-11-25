using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.IO;
using System.Text;
using System.Text.Json;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;
using Path = System.IO.Path;

namespace WinPod.UI;

public sealed partial class MainWindow : Microsoft.UI.Xaml.Window
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly Windows.UI.ViewManagement.UISettings uiSettings = new();
    static readonly int[] Presets = [120,180,240,300];
    readonly string placement = Path.Combine(Wire.Profile,"window-wide.json");
    Panel? panel;
    bool rendering, refreshing, volumeSending, pinDialog, closed;
    int? pendingVolume;
    long historyRevision = -1;
    string? optionsKey, speakerKey;
    int missedPolls;
    const string ContactWarning="暂时无法读取托盘状态，窗口将自动重试。";
    bool motionPaused;
    bool? compactLayout;
    DateTime lastTimelineEvent;
    WindowMotion? motion;
    public MainWindow()
    {
        var assets=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
        AppWindow.SetIcon(Path.Combine(assets,"WinPod.ico"));
        RestorePosition();
        if(Environment.GetCommandLineArgs().Contains("--warm")) { LoadMainView(assets); return; }
        Title="WinPod";
        string mode="system";
        try {mode=AppearancePreferences.Load().Mode;} catch(IOException){} catch(UnauthorizedAccessException){}
        bool dark=mode=="dark" || mode=="system" && uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground).G>128;
        var splash=new Grid { Background=new SolidColorBrush(dark?Color.FromArgb(255,32,32,32):Colors.White) };
        var logo=new Image { Width=112,Height=112,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            Source=new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(assets,"WinPod.png"))) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(logo,"StartupLogo");
        splash.Children.Add(logo);
        Content=splash;
        Closed+=(_,_)=>closed=true;
        splash.Loaded+=async (_,_)=>{await Task.Delay(160);if(!closed && Content==splash)LoadMainView(assets);};
    }
    void LoadMainView(string assets)
    {
        InitializeComponent();
        InitializeAppearance(AppearancePage);
        InitializePlayback();
        Brand.Source=new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(assets,"WinPod.png")));
        if(AppWindow.Presenter is OverlappedPresenter presenter) {presenter.PreferredMinimumWidth=590;presenter.PreferredMinimumHeight=380;}
        Navigation.SelectedIndex=Environment.GetCommandLineArgs().Contains("--settings") ? 5 : 0;
        BuildEqualizer();
        timer.Tick+=async (_,_)=>await Refresh();
        motion=new(WindowNative.GetWindowHandle(this),paused=>{
            motionPaused=paused;
            if(paused)timer.Stop();
            else if(!closed)timer.Start();
        },RememberPosition,()=>Navigation.SelectedIndex=5);
        Closed+=(_,_)=>{closed=true;timer.Stop();latencyTimer.Stop();_=CommitLatency();RememberPosition();motion?.Dispose();SavePosition();};
        Root.Loaded+=async (_,_)=>{timer.Start();await Refresh();};
    }
    void RestorePosition()
    {
        var work=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
        var w=Math.Min(1150,work.Width);var h=Math.Min(680,work.Height);
        var desired=new RectInt32(work.X+(work.Width-w)/2,work.Y+(work.Height-h)/2,w,h);
        bool maximize=false;
        try
        {
            if(File.Exists(placement) && JsonSerializer.Deserialize<int[]>(File.ReadAllText(placement)) is {Length:5} v && v[2]>=500 && v[3]>=320)
            {
                var candidate=new RectInt32(v[0],v[1],v[2],v[3]);
                var screen=DisplayArea.GetFromRect(candidate,DisplayAreaFallback.Nearest).WorkArea;
                if(candidate.X+100<=screen.X+screen.Width && candidate.X+candidate.Width-100>=screen.X && candidate.Y>=screen.Y && candidate.Y+64<=screen.Y+screen.Height)
                    desired=candidate;
                maximize=v[4]==1;
            }
        } catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){}
        AppWindow.MoveAndResize(desired); normal=desired;
        if(maximize && AppWindow.Presenter is OverlappedPresenter p)p.Maximize();
    }
    RectInt32 normal;
    void RememberPosition()
    {
        if(AppWindow.Presenter is not OverlappedPresenter {State:OverlappedPresenterState.Restored})return;
        var origin=AppWindow.Position;var size=AppWindow.Size;
        normal=new(origin.X,origin.Y,size.Width,size.Height);
    }
    void SavePosition()
    {
        try{Directory.CreateDirectory(Path.GetDirectoryName(placement)!);File.WriteAllText(placement,JsonSerializer.Serialize(new[]{normal.X,normal.Y,normal.Width,normal.Height,AppWindow.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Maximized}?1:0}));}catch(IOException){}
    }
    async Task Refresh()
    {
        if(refreshing||closed||motionPaused)return;
        refreshing=true;
        try
        {
            bool history=Navigation.SelectedIndex==2;
            var reply=await Wire.Send(new("state",Value:history?1:0));
            if(!closed && !motionPaused && reply.State is {} state)
            {
                if(recentHead!=state.Events.FirstOrDefault()){
                    recentHead=state.Events.FirstOrDefault();
                    expandedRecent=FormatRecent(state.Events);
                }
                if(Navigation.SelectedIndex==0)ShowRecent(state);
                missedPolls=0;ClearWarning(ContactWarning);
                if(panel?.Revision!=state.Revision || Navigation.SelectedIndex==2 && historyRevision!=state.Revision)Render(state);
            }
        }
        catch(Exception e) when(e is IOException or TimeoutException or OperationCanceledException){if(!closed&&++missedPolls>=2)ShowError(ContactWarning);}
        catch(Exception ex){if(!closed)ShowError(ex.Message);}
        finally{refreshing=false;}
    }
    async Task<bool> Act(Command cmd,bool refresh=true)
    {
        try
        {
            var reply=await Wire.Send(cmd);
            if(reply.Error!=null){ShowError(reply.Error);return false;}
            if(refresh)await Refresh();
            return true;
        }
        catch(Exception e) when(e is IOException or TimeoutException or OperationCanceledException){if(!closed)ShowError("托盘未能及时确认操作，请刷新查看当前设置。");return false;}
        catch(Exception e){if(!closed)ShowError(e.Message);return false;}
    }
    void ClearWarning(string text){if(ErrorBar.IsOpen&&ErrorBar.Message==text)ErrorBar.IsOpen=false;}
    void ShowError(string message){ErrorBar.Message=message;ErrorBar.Visibility=Visibility.Visible;ErrorBar.IsOpen=true;}
    void DismissError(InfoBar sender,InfoBarClosedEventArgs args)=>sender.Visibility=Visibility.Collapsed;
    Device? Selected=>Speakers.SelectedItem as Device;
    void Render(Panel state)
    {
        rendering=true;
        try
        {
            var prev=panel;panel=state;
            var key=string.Join("|",state.Devices.Select(d=>d.Id+"="+d.Name+"="+d.Model+"="+d.Latency));
            if(speakerKey!=key || prev?.Current!=state.Current)
            {
                var selected=Selected?.Id;
                speakerKey=key;Speakers.ItemsSource=state.Devices;
                Speakers.SelectedItem=state.Devices.FirstOrDefault(d=>d.Id==(state.Active?state.Current:selected))
                    ??state.Devices.FirstOrDefault(d=>d.Id==state.Last)??state.Devices.FirstOrDefault();
            }
            Speakers.IsEnabled=!state.Active;
            RenderPortrait(state);
            DeviceNote.Text=state.Active ? "音箱已连接。断开后可以切换播放设备。" :
                state.Devices.Length==0 ? "请确认音箱与电脑位于同一局域网，也可以手动添加地址。" : $"发现 {state.Devices.Length} 台设备，选定后即可连接。";
            Status.Text=state.Status;
            Light.Fill=new SolidColorBrush(state.Active ? Color.FromArgb(255,47,174,148) : Colors.Gray);
            ConnectButton.Content=state.Active?"断开":Selected!=null?"连接":"选择设备";
            DeviceConnect.Content=state.Active?"断开":"连接";
            DeviceConnect.IsEnabled=state.Active||Selected!=null;Pair.IsEnabled=!state.Active && Selected!=null;
            Forget.Visibility=Selected?.Id.StartsWith("manual:")==true && !state.Active ? Visibility.Visible : Visibility.Collapsed;
            Volume.IsEnabled=state.Volume.HasValue;
            if(!volumeSending && !pendingVolume.HasValue && state.Volume.HasValue) Volume.Value=state.Volume.Value;
            if(!volumeSending)VolumeValue.Text=state.Volume is int level?$"{level}%":"—";
            Mute.Content=state.Volume==0?"恢复":"静音";
            Mute.IsEnabled=state.CanMute;Mark.IsEnabled=LogMark.IsEnabled=state.Active;
            SyncLatency();
            var optionState=$"{state.Hotkey}/{state.WindowHotkey}/{state.HotkeyReady}/{state.WindowHotkeyReady}/{state.Reconnect}/{state.Standby}/{state.Rate}";
            if(optionState!=optionsKey)
            {
                optionsKey=optionState;ShowChords();
                Reconnect.IsOn=state.Reconnect;Standby.IsOn=state.Standby;Rate.SelectedIndex=state.Rate=="48000"?1:0;
                if(!state.HotkeyReady)ShowError("连接快捷键已被其他应用占用，可在设置中更换。");
            }
            if(Navigation.SelectedIndex==2 && historyRevision!=state.Revision)
            {
                historyRevision=state.Revision;
                if(state.Events.FirstOrDefault()?.Time is {} newest && newest!=lastTimelineEvent)
                {
                    Timeline.ItemsSource=state.Events.Select(x=>new LogLine($"{x.Time:HH:mm:ss}   {x.Kind} · {x.Summary}",x.Details)).ToArray();
                    lastTimelineEvent=newest;
                }
                DrawChart();
            }
            if(state.PinDevice!=null && !pinDialog) _=ShowPin(state.PinDevice);
        }
        finally{rendering=false;}
    }
    void SelectionChanged(object sender,SelectionChangedEventArgs e){if(!rendering && panel!=null)Render(panel);}
    async void ConnectClick(object sender,RoutedEventArgs e)
    {
        if(panel?.Active!=true && Selected==null){Navigation.SelectedIndex=1;return;}
        await Act(panel?.Active==true?new("stop"):new("connect",Selected?.Id));
    }
    async void PairClick(object sender,RoutedEventArgs e){await Act(new("pair",Selected?.Id));}
    async void ForgetClick(object sender,RoutedEventArgs e){await Act(new("forget",Selected?.Id));}
    async void MuteClick(object sender,RoutedEventArgs e){await Act(new("mute"));}
    async void MarkClick(object sender,RoutedEventArgs e){await Act(new("mark"));}
    async void VolumeChanged(object sender,RangeBaseValueChangedEventArgs e)
    {
        if(rendering || !Volume.IsEnabled || panel?.Volume==null)return;
        pendingVolume=(int)Math.Round(e.NewValue);
        VolumeValue.Text=$"{pendingVolume}%";
        if(volumeSending)return;
        volumeSending=true;
        try{while(pendingVolume is {} value){pendingVolume=null;if(!await Act(new("volume",Value:value),false))break;}}
        finally{volumeSending=false;}
    }
    async void SaveOptions(object sender,RoutedEventArgs e)
    {
        await Act(new("options",Value:(Reconnect.IsOn==true?1:0)|(Standby.IsOn==true?2:0),Text:Rate.SelectedIndex==1?"48000":"44100"));
    }
    async void AddSpeaker(object sender,RoutedEventArgs e)
    {
        var name=new TextBox{Header="显示名称",PlaceholderText="HomePod mini"};
        var ip=new TextBox{Header="音箱的局域网 IPv4 地址"};
        var port=new NumberBox{Header="端口",Minimum=1,Maximum=65535,Value=7000};
        var stack=new StackPanel{Spacing=8};stack.Children.Add(name);stack.Children.Add(ip);stack.Children.Add(port);
        var dialog=new ContentDialog{Title="手动添加音箱",Content=stack,PrimaryButtonText="添加",CloseButtonText="取消",XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme};
        if(await dialog.ShowAsync()==ContentDialogResult.Primary)await Act(new("manual",name.Text,(int)port.Value,ip.Text.Trim()));
    }
    async Task ShowPin(string device)
    {
        pinDialog=true;
        try
        {
            var pin=new TextBox{Header="输入音箱提供的配对码",MaxLength=16};
            var dialog=new ContentDialog{Title="与 "+device+" 配对",Content=pin,PrimaryButtonText="确认",CloseButtonText="取消",XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme};
            var result=await dialog.ShowAsync();await Act(new("pin",Text:result==ContentDialogResult.Primary?pin.Text:null),false);
        }catch(Exception e){ShowError(e.Message);}finally{pinDialog=false;}
    }
    async void Navigate(object sender,SelectionChangedEventArgs args)
    {
        if(SettingsPage==null)return;
        var pages=new[]{PlaybackPage,DevicesPage,LogPage,RoutingPage,AppearancePage,SettingsPage};
        int index=Navigation.SelectedIndex;
        if(index<0||index>=pages.Length)return;
        PageEntrance.Stop();
        for(int i=0;i<pages.Length;i++)pages[i].Visibility=i==index?Visibility.Visible:Visibility.Collapsed;
        RoutingBar.Visibility=index==3?Visibility.Visible:Visibility.Collapsed;
        PageTitle.Text=PageNames[index];
        CrumbParent.Visibility=CrumbChevron.Visibility=index==0?Visibility.Collapsed:Visibility.Visible;
        DetailScroll.ChangeView(null,0,null,true);
        if (Root.IsLoaded && args.RemovedItems.Count > 0 && uiSettings.AnimationsEnabled)
            PageEntrance.Begin();
        if(index==0 && panel!=null){ShowRecent(panel);await Refresh();}
        if(index==3)await LoadStudio();
        if(index==2 && panel!=null){historyRevision=-1;await Refresh();}
    }
    void OpenDevicesClick(object sender,RoutedEventArgs e)=>Navigation.SelectedIndex=1;
    void WindowSizeChanged(object sender,SizeChangedEventArgs e)
    {
        if(NavSettings==null)return;
        double width=e.NewSize.Width;
        bool compact=width<820;
        bool maximized=IsMaximized;
        SetPlaybackScale(maximized && width>=820 && e.NewSize.Height>=540);
        if(panel!=null && Navigation.SelectedIndex==0)ShowRecent(panel);
        double nav=compact?60:maximized?Math.Clamp(width*.19,202,286):Math.Clamp(width*.175,156,210);
        if(Math.Abs(NavWidth.Width.Value-nav)>=.5)NavWidth.Width=new GridLength(nav);
        if(compactLayout==compact)return;
        compactLayout=compact;
        foreach(var label in new[]{BrandName,Status,NavPlay,NavDevices,NavLogs,NavRouting,NavAppearance,NavSettings})
            label.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        FitContent(DetailScroll.ActualWidth);
    }
    void ViewportChanged(object sender,SizeChangedEventArgs e)=>FitContent(e.NewSize.Width);
    void FitContent(double width)
    {
        if(Layout==null||width<=0)return;
        bool narrow=compactLayout==true;
        double side=Math.Max(narrow?14:30,(width-1120)/2);
        Layout.Margin=new Thickness(side,narrow?14:22,side,narrow?20:28);
    }
    void ChartSizeChanged(object sender,SizeChangedEventArgs args)=>DrawChart();
    void DrawChart()
    {
        if(Chart==null || Navigation.SelectedIndex!=2 || panel==null)return;
        Chart.Children.Clear();
        var samples=panel.Samples.Where(x=>x.Time>=DateTime.Now.AddMinutes(-5)).ToArray();
        if(samples.Length==0){Legend.Text="播放后显示采集与网络反馈趋势。";return;}
        double max=Math.Max(10,samples.Select(s=>Math.Max(s.LocalMs??0,s.NetworkMs??0)).Max());
        double width=Math.Max(20,Chart.ActualWidth-4),height=85;
        var start=samples[0].Time;double range=Math.Max(1,(samples[^1].Time-start).TotalSeconds);
        double X(DateTime t)=>2+width*(t-start).TotalSeconds/range;
        foreach(var marker in panel.Events.Where(e=>e.Kind=="标记" && e.Time>=start && e.Time<=samples[^1].Time))
            Chart.Children.Add(new Line{X1=X(marker.Time),X2=X(marker.Time),Y1=0,Y2=height,Stroke=new SolidColorBrush(Colors.Orange),StrokeThickness=1});
        void Series(Func<Sample,double?> value,Color color)
        {
            Polyline? line=null;DateTime? previous=null;
            foreach(var s in samples)
            {
                if(value(s) is not {} ms){line=null;continue;}
                if(line==null || (s.Time-previous)?.TotalSeconds>4)
                {line=new Polyline{Stroke=new SolidColorBrush(color),StrokeThickness=2};Chart.Children.Add(line);}
                line.Points.Add(new Point(X(s.Time),height-Math.Clamp(ms/max,0,1)*(height-3)));previous=s.Time;
            }
        }
        Series(s=>s.LocalMs,Colors.MediumSeaGreen);Series(s=>s.NetworkMs,Colors.CornflowerBlue);
        string F(double? v)=>v is {} ms?$"{ms:F1} ms":"暂无";
        Legend.Text=$"绿色  采集到发送 {F(samples[^1].LocalMs)}     蓝色  网络反馈 {F(samples[^1].NetworkMs)}     橙线  卡顿标记\n纵轴 0–{max:F0} ms · {start:HH:mm:ss} 至 {samples[^1].Time:HH:mm:ss}";
    }
    async void ExportClick(object sender,RoutedEventArgs e)
    {
        try
        {
            var reply=await Wire.Send(new("state",Value:1));if(reply.State is not {} data)return;
            var picker=new FileSavePicker{SuggestedFileName="WinPod-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")};
            picker.FileTypeChoices.Add("文本日志",new List<string>{".txt"});InitializeWithWindow.Initialize(picker,WindowNative.GetWindowHandle(this));
            if(await picker.PickSaveFileAsync() is not {} file)return;
            var lines=new List<string>{"WinPod 运行记录",$"目标延迟 {data.Latency} ms · 采样率 {data.Rate} Hz"};
            lines.AddRange(data.Events.Reverse().Select(x=>$"{x.Time:HH:mm:ss}  {x.Kind}  {x.Summary}"));
            lines.Add("时间 / 本地采集至发送 p95(ms) / 网络反馈(ms) / 采集欠载累计 / 补发过期累计");
            lines.AddRange(data.Samples.Select(x=>$"{x.Time:HH:mm:ss}  {x.LocalMs:F1}  {x.NetworkMs:F1}  {x.Underruns}  {x.Expired}"));
            await File.WriteAllLinesAsync(file.Path,lines,Encoding.UTF8);
        }catch(Exception ex){ShowError(ex.Message);}
    }
}
public sealed record LogLine(string Heading,string Details);
