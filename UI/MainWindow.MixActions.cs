using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using System.IO;
using System.Text.Json;

namespace WinPod.UI;

public sealed partial class MainWindow
{
    readonly Dictionary<string,MixRule> mixDrafts=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,MixRule> queuedRules=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> failedRules=new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer routeReview=new(){Interval=TimeSpan.FromMilliseconds(1700)};
    Task mixWork=Task.CompletedTask;
    string? sendingApp;
    bool waitingToClose;

    static ToggleButton QuickChoice(Grid grid,string label,object tag,int row,int column,RoutedEventHandler click)
    {
        var button=new ToggleButton{Content=label,Tag=tag,HorizontalAlignment=HorizontalAlignment.Stretch,
            Padding=new Thickness(3,4,3,4),MinWidth=0};
        Grid.SetRow(button,row);Grid.SetColumn(button,column);button.Click+=click;grid.Children.Add(button);
        return button;
    }
    void BuildMixControls()
    {
        string[] outputs=["跟随系统","HomePod","电脑扬声器"],ids=["default","homepod","speaker"];
        for(int i=0;i<outputs.Length;i++)QuickChoice(OutputShortcuts,outputs[i],ids[i],0,i,(sender,_)=>{
            string id=(string)((ToggleButton)sender).Tag;
            RouteOutput.SelectedItem=RouteOutput.Items.OfType<Choice>().FirstOrDefault(c=>c.Id==id);UpdateQuickChoices();
        });
        for(int i=0;i<5;i++)QuickChoice(LevelShortcuts,i==0?"静音":$"{i*25}%",i*25,0,i,(sender,_)=>{
            AppLevel.Value=(int)((ToggleButton)sender).Tag;UpdateQuickChoices();
        });
        for(int i=0;i<curves.Length;i++)QuickChoice(TonePresets,presetNames[i],i,i/3,i%3,PresetClicked);
        UpdateMixActions();
        routeReview.Tick+=async (_,_)=>{
            routeReview.Stop();
            if(!closed && Navigation.SelectedIndex==3 && mixWork.IsCompleted)await LoadStudio();
        };
        AppWindow.Closing+=async (_,args)=>{
            if(mixWork.IsCompleted)return;
            args.Cancel=true;
            if(waitingToClose)return;
            waitingToClose=true;
            try{await mixWork;}finally{waitingToClose=false;if(!closed)Close();}
        };
        Closed+=(_,_)=>routeReview.Stop();
    }
    MixRule AppliedRule(MixerApp app){
        var saved=studio!.Settings.Apps.GetValueOrDefault(app.Key)??new MixRule(app.Policy,app.Volume,EqProfile.Flat);
        return saved with {Volume=app.Active?app.Volume:saved.Volume??app.Volume};
    }
    static bool SameMix(MixRule left,MixRule right)=>left.Output==right.Output && left.Volume==right.Volume &&
        left.Eq.Enabled==right.Eq.Enabled && left.Eq.Preamp==right.Eq.Preamp && left.Eq.Bands.SequenceEqual(right.Eq.Bands);
    void UpdateQuickChoices(){
        foreach(var b in OutputShortcuts.Children.OfType<ToggleButton>())b.IsChecked=(string)b.Tag==(RouteOutput.SelectedItem as Choice)?.Id;
        foreach(var b in LevelShortcuts.Children.OfType<ToggleButton>())b.IsChecked=(int)b.Tag==(int)AppLevel.Value;
    }
    void ShowRouteStatus(MixerApp app){
        var rule=AppliedRule(app);
        string actual=studio!.Outputs.FirstOrDefault(o=>o.Id==app.Actual)?.Name??"未知设备";
        string eq=!rule.Eq.Enabled?"均衡器已关闭":!rule.Eq.HasEffect?"均衡器平直":studio.Auxiliary==null?"缺少 Hi-Fi Cable":
            !app.Active?"均衡器已启用":app.Actual==studio.Auxiliary?"均衡器已接入处理端点":"等待程序切换到均衡器端点";
        EqHint.Text=$"{(app.Active?"正在输出到 "+actual:"程序暂时无声")}  ·  {eq}";
    }
    void UpdateMixActions(){
        var key=(AppList.SelectedItem as MixerApp)?.Key;
        bool pending=key!=null && mixDrafts.ContainsKey(key);
        bool live=preferences.LiveMixer,failed=key!=null&&failedRules.Contains(key);
        LiveMix.IsChecked=live;ManualMix.IsChecked=!live;
        bool busy=key!=null&&(sendingApp==key || queuedRules.ContainsKey(key));
        ApplyMix.Visibility=DiscardMix.Visibility=!live||failed?Visibility.Visible:Visibility.Collapsed;
        ApplyMix.IsEnabled=DiscardMix.IsEnabled=pending&&!busy;
        ApplyMix.Content=failed?"重试":"应用";
        RouteFeedback.Text=key==null?"选择程序后即可调整":busy?"正在应用…":failed?"应用失败，可重试或撤销修改":
            pending?"有未应用的修改":live?"修改会即时生效":"修改后点击「应用」";
    }
    void MixModeClick(object sender,RoutedEventArgs e){
        bool live=(string)((ToggleButton)sender).Tag=="live";
        if(live!=preferences.LiveMixer){
            var next=preferences with{LiveMixer=live};
            try{next.Save();preferences=next;}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){ShowError("无法保存生效方式。");UpdateMixActions();return;}
            if(live && AppList.SelectedItem is MixerApp a && mixDrafts.TryGetValue(a.Key,out var draft))QueueRule(a.Key,draft);
        }
        UpdateMixActions();
    }
    void OutputSelected(object sender,SelectionChangedEventArgs e)=>OnMixEdited();
    void EqualizerToggled(object sender,RoutedEventArgs e)=>OnMixEdited();
    void OnMixEdited(){
        if(painting||studio==null||AppList.SelectedItem is not MixerApp app||RouteOutput.SelectedItem is not Choice output)return;
        var next=new MixRule(output.Id,(int)AppLevel.Value,new(EqOn.IsOn,preamp,(double[])bands.Clone()));
        routeReview.Stop();
        failedRules.Remove(app.Key);
        if(sendingApp!=app.Key && !queuedRules.ContainsKey(app.Key) && SameMix(next,AppliedRule(app)))mixDrafts.Remove(app.Key);
        else{
            mixDrafts[app.Key]=next;
            if(preferences.LiveMixer)QueueRule(app.Key,next);
        }
        UpdateQuickChoices();UpdateMixActions();
    }
    void DiscardAppRule(object sender,RoutedEventArgs e){
        if(AppList.SelectedItem is MixerApp a){mixDrafts.Remove(a.Key);failedRules.Remove(a.Key);ReadApp();}
    }
    void ApplyAppRule(object sender,RoutedEventArgs e){
        if(AppList.SelectedItem is MixerApp a && mixDrafts.TryGetValue(a.Key,out var draft))QueueRule(a.Key,draft);
    }
    void QueueRule(string key,MixRule rule){
        queuedRules[key]=rule;routeReview.Stop();
        if(mixWork.IsCompleted)mixWork=SendMixChanges();
    }
    async Task SendMixChanges(){
        while(queuedRules.Count>0){
            var (key,rule)=queuedRules.First();queuedRules.Remove(key);
            sendingApp=key;UpdateMixActions();
            bool ok=await Act(new("app-rule",key,Text:JsonSerializer.Serialize(rule)),false);
            if(ok){
                failedRules.Remove(key);
                if(studio!=null){
                    studio.Settings.Apps[key]=rule;
                    int i=Array.FindIndex(studio.Apps,a=>a.Key==key);
                    if(i>=0 && rule.Volume is int vol)studio.Apps[i]=studio.Apps[i] with{Volume=vol};
                }
                if(mixDrafts.TryGetValue(key,out var latest)&&SameMix(rule,latest))mixDrafts.Remove(key);
            }else failedRules.Add(key);
            sendingApp=null;
            if(!closed)UpdateMixActions();
            if(queuedRules.Count>0)await Task.Delay(90);
        }
        if(!closed && !waitingToClose)routeReview.Start();
    }
}
