using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace WinPod.UI;

public sealed partial class MainWindow
{
    sealed record Choice(string Id,string Name);
    StudioView? studio;
    bool painting;
    int loadSerial,drag=-1;
    double preamp;
    double[] bands=new double[10];
    readonly Slider[] simple=new Slider[3],detail=new Slider[11];
    readonly TextBlock[] detailValues=new TextBlock[11];
    static readonly string[] groups=["低音","人声","高音"];
    static readonly int[][] indexes=[[0,1,2],[3,4,5,6],[7,8,9]];
    static readonly string[] presetNames=["平直","低音增强","人声突出","明亮高音","柔和高音","低音收敛"];
    static readonly double[][] curves=[new double[10],[4,4,3,1,0,0,0,0,0,0],[-2,-2,-1,1,2,3,2,1,0,0],[0,0,0,0,0,0,1,3,4,3],[0,0,0,0,0,0,-1,-2,-3,-3],[-4,-3,-2,-1,0,0,0,0,0,0]];
    Button? recording;
    static SolidColorBrush Ink(Color c)=>new(c);
    static string Db(double gain)=>gain.ToString("+0.#;-0.#;0")+" dB";
    void BuildEqualizer()
    {
        BuildMixControls();
        for(int i=0;i<3;i++){
            int k=i;var slider=new Slider{Minimum=-12,Maximum=12,StepFrequency=.5,Header=groups[i]};
            slider.ValueChanged+=(_,e)=>{if(!painting)SetGroup(k,e.NewValue);};
            Grid.SetColumn(slider,i);SimpleBands.Children.Add(slider);simple[i]=slider;
        }
        string[] labels=["前置","32","64","125","250","500","1k","2k","4k","8k","16k"];
        for(int i=0;i<labels.Length;i++){
            int k=i;DetailBands.ColumnDefinitions.Add(new());
            var stack=new StackPanel{Spacing=4,HorizontalAlignment=HorizontalAlignment.Center};
            var slider=new Slider{Orientation=Orientation.Vertical,Height=135,Minimum=-12,Maximum=12,StepFrequency=.5,HorizontalAlignment=HorizontalAlignment.Center};
            AutomationProperties.SetName(slider,i==0?"前置增益":labels[i]+" Hz");
            var name=new TextBlock{Text=labels[i],HorizontalAlignment=HorizontalAlignment.Center};
            detailValues[i]=new TextBlock{FontSize=11,HorizontalAlignment=HorizontalAlignment.Center};
            stack.Children.Add(detailValues[i]);stack.Children.Add(slider);stack.Children.Add(name);
            detail[i]=slider;Grid.SetColumn(stack,i);DetailBands.Children.Add(stack);
            slider.ValueChanged+=(_,e)=>{if(painting)return;if(k==0)preamp=e.NewValue;else bands[k-1]=e.NewValue;ToneEdited();};
        }
    }
    Task<Reply>? readingStudio;
    const string MixerWarning="音频设备暂时没有响应，点击刷新可重新读取。";
    async Task LoadStudio()
    {
        int ticket=++loadSerial;
        try{
            if(readingStudio is not {IsCompleted:false})readingStudio=Wire.Send(new("studio"));
            var reply=await readingStudio;
            if(closed||ticket!=loadSerial)return;
            if(reply.Studio is not {} data){ShowError(reply.Error??"暂时无法读取音频设备。");return;}
            ClearWarning(MixerWarning);ClearWarning("托盘未能及时确认操作，请刷新查看当前设置。");
            studio=data;
            var old=(AppList.SelectedItem as MixerApp)?.Key;
            painting=true;
            CableList.ItemsSource=data.Outputs.Where(x=>x.Cable&&!x.Auxiliary).ToArray();
            CableList.SelectedItem=data.Outputs.FirstOrDefault(x=>x.Id==data.Cable);
            SpeakerList.ItemsSource=data.Outputs.Where(x=>!x.Cable).ToArray();
            SpeakerList.SelectedItem=data.Outputs.FirstOrDefault(x=>x.Id==data.Speaker);
            AppList.ItemsSource=data.Apps;
            AppList.SelectedItem=data.Apps.FirstOrDefault(x=>x.Key==old)??data.Apps.FirstOrDefault();
            painting=false;ReadApp();
        }catch(Exception e) when(e is TimeoutException or OperationCanceledException or IOException){if(!closed&&ticket==loadSerial)ShowError(MixerWarning);}
        catch(Exception e){if(!closed&&ticket==loadSerial)ShowError(e.Message);}finally{if(ticket==loadSerial)painting=false;}
    }
    async void RefreshStudioClick(object sender,RoutedEventArgs e)=>await LoadStudio();
    void AppSelected(object sender,SelectionChangedEventArgs e){if(!painting)ReadApp();}
    void ReadApp()
    {
        if(studio==null)return;
        var app=AppList.SelectedItem as MixerApp;
        RuleEditor.Visibility=app==null?Visibility.Collapsed:Visibility.Visible;
        if(app==null){EqHint.Text="让程序播放声音后刷新。";UpdateMixActions();return;}
        var rule=mixDrafts.GetValueOrDefault(app.Key)??AppliedRule(app);
        var choices=new List<Choice>{new("default","跟随 Windows 默认输出"),new("homepod","HomePod · 断开时使用扬声器"),new("speaker","电脑扬声器")};
        choices.AddRange(studio.Outputs.Where(d=>!d.Auxiliary).Select(d=>new Choice(d.Id,d.Name)));
        painting=true;
        RouteOutput.ItemsSource=choices;RouteOutput.SelectedItem=choices.Find(x=>x.Id==rule.Output)??choices[0];
        AppLevel.Value=rule.Volume??app.Volume;AppLevel.Header=$"{AppLevel.Value:0}%";
        EqOn.IsOn=rule.Eq.Enabled;EqOn.IsEnabled=studio.Auxiliary!=null;
        preamp=rule.Eq.Preamp;bands=(double[])rule.Eq.Bands.Clone();painting=false;
        PaintEq();UpdateQuickChoices();UpdateMixActions();ShowRouteStatus(app);
    }
    void AppVolumeLabel(object sender,RangeBaseValueChangedEventArgs e){
        ((Slider)sender).Header=$"{e.NewValue:0}%";
        OnMixEdited();
    }
    async void SaveOutputs(object sender,RoutedEventArgs e){
        if(CableList.SelectedItem is OutputDevice c&&SpeakerList.SelectedItem is OutputDevice s&&await Act(new("route-options",c.Id,Text:s.Id)))await LoadStudio();
    }
    void SetGroup(int k,double value)
    {
        double delta=value-indexes[k].Average(i=>bands[i]);
        foreach(int i in indexes[k])bands[i]=Math.Clamp(Math.Round((bands[i]+delta)*2)/2,-12,12);
        ToneEdited();
    }
    void PaintEq()
    {
        if(simple[0]==null)return;
        painting=true;
        try{
            for(int i=0;i<3;i++){double v=indexes[i].Average(j=>bands[j]);simple[i].Value=v;simple[i].Header=groups[i]+"   "+Db(v);}
            for(int i=0;i<11;i++){double v=i==0?preamp:bands[i-1];detail[i].Value=v;detailValues[i].Text=Db(v);}
            int index=Array.FindIndex(curves,c=>bands.SequenceEqual(c));
            foreach(var button in TonePresets.Children.OfType<ToggleButton>())button.IsChecked=(int)button.Tag==index;
            EqPresetLabel.Text=index<0?"自定义曲线":"音色预设";
            HeadroomNote.Text=$"前置增益 {Db(preamp)}"+(preamp+bands.Max()>0?" · 频段提升较大时可能失真":"");
        }finally{painting=false;}
        DrawTone();
    }
    void ToneEdited()
    {
        painting=true;
        if(EqOn.IsEnabled)EqOn.IsOn=true;
        painting=false;
        PaintEq();OnMixEdited();
    }
    void PresetClicked(object sender,RoutedEventArgs e){
        bands=(double[])curves[(int)((ToggleButton)sender).Tag].Clone();
        preamp=-Math.Max(0,bands.Max());ToneEdited();
    }
    void ResetEq(object sender,RoutedEventArgs e){bands=new double[10];preamp=0;PaintEq();OnMixEdited();}
    void ReduceEqGain(object sender,RoutedEventArgs e){
        preamp=Math.Min(preamp,-Math.Min(12,Math.Max(0,bands.Max())+1));ToneEdited();
    }
    void EqModeChanged(object sender,SelectionChangedEventArgs e){
        if(SimpleEditor==null)return;
        bool advanced=EqMode.SelectedIndex==1;
        SimpleEditor.Visibility=advanced?Visibility.Collapsed:Visibility.Visible;
        DetailEditor.Visibility=advanced?Visibility.Visible:Visibility.Collapsed;
    }
    void ToneSizeChanged(object sender,SizeChangedEventArgs e)=>DrawTone();
    bool toneDrawQueued;
    void ToneThemeChanged(FrameworkElement sender,object args)
    {
        if(toneDrawQueued)return;
        toneDrawQueued=DispatcherQueue.TryEnqueue(() => {
            toneDrawQueued=false;
            if(!closed && ToneGraph.IsLoaded && Navigation.SelectedIndex==3)DrawTone();
        });
    }
    void DrawTone()
    {
        if(ToneGraph==null||ToneGraph.ActualWidth<2)return;
        double w=ToneGraph.ActualWidth,h=ToneGraph.Height;ToneGraph.Children.Clear();
        bool dark=ToneGraph.ActualTheme==ElementTheme.Dark;
        var neutral=Ink(dark?Color.FromArgb(175,161,190,211):Color.FromArgb(160,67,112,151));
        var guide=Ink(dark?Color.FromArgb(100,173,185,195):Color.FromArgb(105,111,125,141));
        void Line(double x1,double y1,double x2,double y2,Brush brush,double dash){
            ToneGraph.Children.Add(new Line{X1=x1,X2=x2,Y1=y1,Y2=y2,Stroke=brush,StrokeThickness=1.2,StrokeDashArray=new DoubleCollection{dash,4}});
        }
        Line(0,h/2,w,h/2,neutral,2);
        var points=new Point[3];
        Color[] colors=dark
            ? [Color.FromArgb(255,255,183,76),Color.FromArgb(255,86,212,220),Color.FromArgb(255,245,208,85)]
            : [Color.FromArgb(255,198,121,21),Color.FromArgb(255,15,145,155),Color.FromArgb(255,183,139,24)];
        var ring=Ink(dark?Color.FromArgb(255,40,41,43):Colors.White);
        var gradient=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,0)};
        for(int i=0;i<3;i++){
            double x=w*(1+2*i)/6;Line(x,5,x,h-5,guide,4);
            points[i]=new(x,h/2-indexes[i].Average(j=>bands[j])*(h/2-13)/12);
            gradient.GradientStops.Add(new GradientStop{Color=colors[i],Offset=(1+2*i)/6.0});
        }
        var figure=new PathFigure{StartPoint=new(0,points[0].Y)};
        figure.Segments.Add(new LineSegment{Point=points[0]});
        for(int i=1;i<3;i++){var a=points[i-1];var b=points[i];double mid=(a.X+b.X)/2;
            figure.Segments.Add(new BezierSegment{Point1=new(mid,a.Y),Point2=new(mid,b.Y),Point3=b});}
        figure.Segments.Add(new LineSegment{Point=new(w,points[2].Y)});
        var geometry=new PathGeometry();geometry.Figures.Add(figure);
        ToneGraph.Children.Add(new Microsoft.UI.Xaml.Shapes.Path{Data=geometry,Stroke=gradient,StrokeThickness=4});
        for(int i=0;i<3;i++){var knob=new Ellipse{Width=18,Height=18,Fill=Ink(colors[i]),Stroke=ring,StrokeThickness=2};
            Canvas.SetLeft(knob,points[i].X-9);Canvas.SetTop(knob,points[i].Y-9);ToneGraph.Children.Add(knob);}
    }
    void GraphPressed(object sender,PointerRoutedEventArgs e){
        if(ToneGraph.ActualWidth<=0)return;
        var point=e.GetCurrentPoint(ToneGraph);drag=Math.Clamp((int)(point.Position.X/ToneGraph.ActualWidth*3),0,2);
        ToneGraph.CapturePointer(e.Pointer);GraphMoved(sender,e);e.Handled=true;
    }
    void GraphMoved(object sender,PointerRoutedEventArgs e){
        if(drag<0)return;
        var y=e.GetCurrentPoint(ToneGraph).Position.Y;
        SetGroup(drag,Math.Clamp(Math.Round((ToneGraph.Height/2-y)*24/(ToneGraph.Height/2-13))/2,-12,12));e.Handled=true;
    }
    void GraphReleased(object sender,PointerRoutedEventArgs e){drag=-1;ToneGraph.ReleasePointerCapture(e.Pointer);}
    void GraphLost(object sender,PointerRoutedEventArgs e)=>drag=-1;
    void ShowChords(){
        if(panel==null)return;
        if(recording!=Shortcut)Shortcut.Content=Chord.Label(panel.Hotkey);
        if(recording!=OpenShortcut)OpenShortcut.Content=Chord.Label(panel.WindowHotkey);
    }
    void RecordShortcut(object sender,RoutedEventArgs e){recording=(Button)sender;recording.Content="按下组合键…";recording.Focus(FocusState.Programmatic);}
    void ShortcutLost(object sender,RoutedEventArgs e){if(ReferenceEquals(recording,sender)){recording=null;ShowChords();}}
    async void ClearShortcut(object sender,RoutedEventArgs e){recording=null;await Act(new("hotkey",(string)((Button)sender).Tag,Text:""));ShowChords();}
    async void ShortcutKey(object sender,KeyRoutedEventArgs e){
        if(!ReferenceEquals(sender,recording)||recording==null)return;
        e.Handled=true;int vk=(int)e.Key;
        if(vk is 16 or 17 or 18 or 91 or 92 or >=160 and <=165)return;
        static bool Down(VirtualKey k)=>(InputKeyboardSource.GetKeyStateForCurrentThread(k)&CoreVirtualKeyStates.Down)!=0;
        int mask=(Down(VirtualKey.Menu)?1:0)|(Down(VirtualKey.Control)?2:0)|(Down(VirtualKey.Shift)?4:0)|(Down(VirtualKey.LeftWindows)||Down(VirtualKey.RightWindows)?8:0);
        var target=(string)recording.Tag;recording=null;
        if(vk!=27||mask!=0)await Act(new("hotkey",target,Text:$"{mask}:{vk}"));
        ShowChords();
    }
}
