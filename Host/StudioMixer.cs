using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace WinPod;

// The host serializes mixer work on MTA workers. The dry EQ bus must be a
// different render endpoint from the HomePod loopback and the audible output.
internal sealed class StudioMixer
{
    record Live(int Pid,string Key,string Name,string Endpoint,int Volume,bool Active);
    record Defaults(string Virtual,Dictionary<int,string> Previous);
    record Relay(string App,string Destination,nint Handle);
    readonly string data=Wire.Profile;
    readonly Dictionary<int,Relay> relays=[];
    readonly Dictionary<(int Pid,string App),string> assigned=[];
    readonly Dictionary<(int Pid,string Key,string Endpoint),int> appliedVolumes=[];
    public volatile string? CaptureOutput;
    public string? LoadWarning {get;private set;}
    StudioSettings settings;
    bool connected;
    bool shuttingDown;
    string Config => Path.Combine(data,"audio-studio.json");
    string Recovery => Path.Combine(data,"output-recovery.json");
    public bool NeedsTracking => settings.Apps.Count!=0;
    public StudioMixer()
    {
        try{settings=File.Exists(Config)?JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(Config))??new():new();}
        catch(JsonException){
            File.Copy(Config,Config+".invalid-"+DateTime.Now.ToString("yyyyMMddHHmmss"),true);
            settings=new();LoadWarning="已保留无法读取的混音配置，当前使用默认值。";
        }
    }
    static void Write<T>(string path,T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+".new";
        File.WriteAllText(temp,JsonSerializer.Serialize(value));File.Move(temp,path,true);
    }
    static void Check(int hr)=>Marshal.ThrowExceptionForHR(hr);
    [DllImport("WinPod.Audio",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int wp_default(string id,int role);
    [DllImport("WinPod.Audio",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int wp_route(uint pid,string? id);
    [DllImport("WinPod.Audio",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int wp_eq_start(uint pid,string id,double[] gains,out nint handle);
    [DllImport("WinPod.Audio",ExactSpelling=true)] static extern void wp_eq_set(nint h,double[] gains);
    [DllImport("WinPod.Audio",ExactSpelling=true)] static extern int wp_eq_status(nint h);
    [DllImport("WinPod.Audio",ExactSpelling=true)] static extern void wp_eq_stop(nint h);

    [DllImport("WinPod.Audio",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int wp_readroute(uint pid,StringBuilder output,uint length);
    static string Policy(int pid){
        var id=new StringBuilder(512);
        return wp_readroute((uint)pid,id,512)>=0 && id.Length>0?id.ToString():"default";
    }
    static OutputDevice[] Outputs()
    {
        using var devices=new MMDeviceEnumerator();var list=new List<OutputDevice>();
        foreach(var d in devices.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))using(d){
            string name=d.FriendlyName;
            bool cable=d.DeviceFriendlyName.Contains("VB-Audio Virtual Cable",StringComparison.OrdinalIgnoreCase);
            if(cable&&name.Contains("16ch",StringComparison.OrdinalIgnoreCase))continue;
            bool aux=d.DeviceFriendlyName.Contains("VB-Audio Hi-Fi Cable",StringComparison.OrdinalIgnoreCase);
            cable|=aux;
            list.Add(new(d.ID,name,cable,aux,!cable && (name.Contains("扬声器")||name.Contains("Speaker",StringComparison.OrdinalIgnoreCase))));
        }return list.ToArray();
    }
    (string Cable,string Speaker,string? Aux) Endpoints(OutputDevice[] list)
    {
        string Find(string selected,Func<OutputDevice,bool> match)=>list.FirstOrDefault(d=>d.Id==selected)?.Id??list.FirstOrDefault(match)?.Id??"";
        string cable=Find(settings.Cable,d=>d.Cable&&!d.Auxiliary);
        string speaker=Find(settings.Speaker,d=>d.Speaker);
        if(speaker=="")speaker=list.FirstOrDefault(d=>!d.Cable)?.Id??"";
        return(cable,speaker,list.FirstOrDefault(d=>d.Auxiliary && d.Id!=cable && d.Id!=speaker)?.Id);
    }
    static string Default(int role=0){using var e=new MMDeviceEnumerator();using var d=e.GetDefaultAudioEndpoint(DataFlow.Render,(Role)role);return d.ID;}
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="QueryFullProcessImageNameW",ExactSpelling=true)]
    static extern bool QueryImage(SafeProcessHandle process,uint flags,StringBuilder path,ref int length);
    static string? ImagePath(int pid){
        using var process=OpenProcess(0x1000,false,pid);
        if(process.IsInvalid)return null;
        var path=new StringBuilder(1024);int size=path.Capacity;
        return QueryImage(process,0,path,ref size)?path.ToString():null;
    }
    static List<Live> Sessions(Action<Live,AudioSessionControl>? visit=null)
    {
        using var devices=new MMDeviceEnumerator();var rows=new List<Live>();
        var names=new Dictionary<int,(string Key,string Name)>();
        foreach(var d in devices.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))using(d){
            var sessions=d.AudioSessionManager.Sessions;
            for(int i=0;i<sessions.Count;i++){
                using var s=sessions[i];
                Live row;
                try{
                    int pid=(int)s.GetProcessID;
                    if(pid<=0||pid==Environment.ProcessId||s.IsSystemSoundsSession||s.State==AudioSessionState.AudioSessionStateExpired)continue;
                    if(!names.TryGetValue(pid,out var app)){
                        var path=ImagePath(pid);
                        if(path==null)continue;
                        var name=Path.GetFileNameWithoutExtension(path);
                        if(name is "winpod-engine" or "WinPod.Window")continue;
                        app=(path,name);names[pid]=app;
                    }
                    row=new(pid,app.Key,app.Name,d.ID,(int)Math.Round(s.SimpleAudioVolume.Volume*100),s.State==AudioSessionState.AudioSessionStateActive);
                }catch(Exception ex)when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or COMException){continue;}
                rows.Add(row);visit?.Invoke(row,s);
            }
        }return rows;
    }
    public StudioView View()
    {
        var outputs=Outputs();var e=Endpoints(outputs);
        var apps=Sessions().GroupBy(a=>a.Key,StringComparer.OrdinalIgnoreCase).Select(g=>{
            var a=g.OrderByDescending(r=>r.Active).First();return new MixerApp(a.Key,a.Name,a.Volume,a.Endpoint,g.Any(r=>r.Active),Policy(a.Pid));}).ToList();
        foreach(var (key,r) in settings.Apps)if(!apps.Any(a=>a.Key.Equals(key,StringComparison.OrdinalIgnoreCase)))
            apps.Add(new(key,Path.GetFileNameWithoutExtension(key),r.Volume??100,"",false));
        var copy=new StudioSettings{Cable=settings.Cable,Speaker=settings.Speaker,Apps=new(settings.Apps)};
        return new(outputs,apps.OrderByDescending(a=>a.Active).ThenBy(a=>a.Name).ToArray(),copy,Default(),e.Cable,e.Speaker,e.Aux);
    }
    public void Configure(string cable,string speaker){
        var o=Outputs();
        if(!o.Any(d=>d.Id==cable&&d.Cable&&!d.Auxiliary)||!o.Any(d=>d.Id==speaker&&!d.Cable))throw new ArgumentException("请选择在线的虚拟声卡和本地输出。");
        if(connected)throw new InvalidOperationException("请先断开 HomePod，再更换自动切换的设备。");
        settings.Cable=cable;settings.Speaker=speaker;Write(Config,settings);
    }
    public void Recover(){if(File.Exists(Recovery))RestoreDefault();}
    public void Connect()
    {
        if(connected)return;
        var e=Endpoints(Outputs());
        if(e.Cable==""||e.Speaker=="")throw new InvalidOperationException("在声音路由中选择在线的虚拟声卡和电脑扬声器后再连接。");
        var previous=new Dictionary<int,string>{{0,Default(0)},{1,Default(1)}};
        Write(Recovery,new Defaults(e.Cable,previous.ToDictionary(p=>p.Key,p=>e.Speaker)));
        try{foreach(var role in previous.Keys)Check(wp_default(e.Cable,role));connected=true;CaptureOutput=e.Cable;assigned.Clear();if(NeedsTracking)Track();}
        catch{connected=false;CaptureOutput=null;foreach(var (role,id) in previous)Check(wp_default(id,role));File.Delete(Recovery);throw;}
    }
    void RestoreDefault()
    {
        if(!File.Exists(Recovery))return;
        var saved=JsonSerializer.Deserialize<Defaults>(File.ReadAllText(Recovery))!;
        foreach(var (role,id) in saved.Previous)
            if(Default(role)==saved.Virtual)Check(wp_default(id,role));
        File.Delete(Recovery);
    }
    public void Disconnect()
    {
        connected=false;CaptureOutput=null;RestoreDefault();assigned.Clear();
        if(NeedsTracking)Track();
    }
    public void Shutdown()
    {
        shuttingDown=true;
        try{Disconnect();}finally{foreach(var r in relays.Values)wp_eq_stop(r.Handle);relays.Clear();}
    }
    string Resolve(string output,(string Cable,string Speaker,string? Aux) e)
        =>output switch{"homepod"=>connected?e.Cable:e.Speaker,"speaker"=>e.Speaker,"default"=>Default(),_=>output};
    void StopRelay(int pid){if(relays.Remove(pid,out var r))wp_eq_stop(r.Handle);}
    public void Track()
    {
        var seen=new HashSet<(int,string,string)>();
        var rows=Sessions((a,session)=>{
            var key=(a.Pid,a.Key,a.Endpoint);seen.Add(key);
            if(settings.Apps.TryGetValue(a.Key,out var rule)&&rule.Volume is int v&&
                (!appliedVolumes.TryGetValue(key,out var applied)||v!=applied)){
                session.SimpleAudioVolume.Volume=v/100f;appliedVolumes[key]=v;
            }
        });var outputs=Outputs();var e=Endpoints(outputs);
        foreach(var key in appliedVolumes.Keys.Where(k=>!seen.Contains(k)).ToArray())appliedVolumes.Remove(key);
        foreach(var pid in relays.Keys.ToArray())if(!rows.Any(a=>a.Pid==pid&&a.Active))StopRelay(pid);
        foreach(var key in assigned.Keys.ToArray())if(!rows.Any(a=>a.Pid==key.Pid&&a.Key==key.App))assigned.Remove(key);
        foreach(var app in rows.GroupBy(a=>(a.Pid,a.Key))){
            if(!settings.Apps.TryGetValue(app.Key.Key,out var rule))continue;
            var dest=Resolve(rule.Output,e);
            if(!outputs.Any(d=>d.Id==dest))dest=Default();
            bool onEqBus=e.Aux!=null && assigned.TryGetValue(app.Key,out var current) && current==e.Aux;
            bool effect=rule.Eq.Enabled && (rule.Eq.HasEffect || onEqBus) && !shuttingDown && e.Aux!=null && dest!=e.Aux;
            var route=effect?e.Aux!:rule.Output=="default"?"":dest;
            var (pid,key)=app.Key;
            if(!assigned.TryGetValue(app.Key,out var old)||old!=route){
                if(Policy(pid)!=(route==""?"default":route))Check(wp_route((uint)pid,route));
                assigned[app.Key]=route;
            }
            if(relays.TryGetValue(pid,out var running)&&(!effect||running.App!=key||running.Destination!=dest||wp_eq_status(running.Handle)<0))StopRelay(pid);
            if(effect&&!relays.ContainsKey(pid)&&app.Any(a=>a.Active&&a.Endpoint==e.Aux)&&!app.Any(a=>a.Active&&a.Endpoint!=e.Aux)){
                var gains=new[]{rule.Eq.Preamp}.Concat(rule.Eq.Bands).ToArray();
                int hr=wp_eq_start((uint)pid,dest,gains,out var h);
                if(hr<0){Check(wp_route((uint)pid,rule.Output=="default"?"":dest));assigned.Remove(app.Key);Check(hr);}
                relays[pid]=new(key,dest,h);
            }
        }
    }
    public void SetRule(string key,MixRule rule)
    {
        rule.Eq.Validate();
        var o=Outputs();var e=Endpoints(o);
        if(rule.Volume is <0 or >100 || (rule.Output is not ("default" or "speaker" or "homepod")&&!o.Any(d=>d.Id==rule.Output&&!d.Auxiliary)))
            throw new ArgumentException("所选输出已不可用。");
        if(rule.Eq.HasEffect&&e.Aux==null)throw new InvalidOperationException("逐程序均衡需要独立的 VB-Audio Hi-Fi Cable 播放端点。");
        if(!Path.IsPathFullyQualified(key)||!File.Exists(key))throw new ArgumentException("应用文件不可用。");
        var prior=settings.Apps.GetValueOrDefault(key);
        var previous=prior;
        if(previous==null){
            var live=Sessions().FirstOrDefault(a=>a.Key.Equals(key,StringComparison.OrdinalIgnoreCase));
            previous=live==null?MixRule.Default:new MixRule(Policy(live.Pid),live.Volume,EqProfile.Flat);
        }
        foreach(var entry in appliedVolumes.Keys.Where(k=>k.Key.Equals(key,StringComparison.OrdinalIgnoreCase)).ToArray())appliedVolumes.Remove(entry);
        settings.Apps[key]=rule;
        try{
            Track();
            double[] gains=[rule.Eq.Preamp,..rule.Eq.Bands];
            foreach(var r in relays.Values.Where(r=>r.App==key))wp_eq_set(r.Handle,gains);
            Write(Config,settings);
        }catch{
            settings.Apps[key]=previous;assigned.Clear();
            try{Track();}finally{if(prior==null)settings.Apps.Remove(key);}
            throw;
        }
    }
}
