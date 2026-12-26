using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

internal static class Program
{
    [DllImport("AirToss.Audio",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int wp_eq_start(uint pid,string output,double[] gains,out nint h);
    [DllImport("AirToss.Audio",ExactSpelling=true)] static extern void wp_eq_set(nint h,double[] gains);
    [DllImport("AirToss.Audio",ExactSpelling=true)] static extern void wp_eq_stop(nint h);
    [DllImport("AirToss.Audio",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int wp_route(uint pid,string output);
    sealed class Tones(double amplitude) : WaveProvider32(48000,2)
    {
        long frame;
        public override int Read(float[] buffer,int offset,int count){
            for(int i=0;i<count;i+=2,frame++){
                float v=(float)(amplitude*(Math.Sin(2*Math.PI*997*frame/48000)+Math.Sin(2*Math.PI*4003*frame/48000)));
                buffer[offset+i]=buffer[offset+i+1]=v;
            }
            return count;
        }
    }
    static async Task<double[]> Measure(MMDevice output)
    {
        using var cap=new WasapiLoopbackCapture(output);
        var samples=new List<float>();var f=cap.WaveFormat;
        cap.DataAvailable+=(_,e)=>{for(int i=0;i<e.BytesRecorded;i+=f.BlockAlign)samples.Add(BitConverter.ToSingle(e.Buffer,i));};
        var end=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cap.RecordingStopped+=(_,e)=>end.TrySetResult();cap.StartRecording();await Task.Delay(1300);cap.StopRecording();await end.Task;
        var n=Math.Min(samples.Count,f.SampleRate);if(n<100)return [0,0];
        var result=new double[2];int[] freq=[997,4003];
        for(int k=0;k<2;k++){double re=0,im=0;
            for(int i=0;i<n;i++){double p=2*Math.PI*freq[k]*i/f.SampleRate;double v=samples[samples.Count-n+i]*(.5-.5*Math.Cos(2*Math.PI*i/n));re+=Math.Cos(p)*v;im+=Math.Sin(p)*v;}
            result[k]=4*Math.Sqrt(re*re+im*im)/n;
        }return result;
    }
    static void UnmuteOwnSession(MMDeviceEnumerator devices){
        foreach(var d in devices.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))using(d){
            var sessions=d.AudioSessionManager.Sessions;for(int i=0;i<sessions.Count;i++){using var s=sessions[i];if(s.GetProcessID==Environment.ProcessId)s.SimpleAudioVolume.Mute=false;}
        }
    }
    static async Task<int> Main(string[] args)
    {
        using var devices=new MMDeviceEnumerator();
        if(args.Length==2 && args[0]=="measure"){
            using var outDev=devices.GetDevice(args[1]);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(await Measure(outDev)));return 0;
        }
        if(args.Length==2 && args[0]=="generate"){
            using var output=devices.GetDevice(args[1]);using var player=new WasapiOut(output,AudioClientShareMode.Shared,true,30);
            player.Init(new Tones(.002));player.Play();UnmuteOwnSession(devices);Console.ReadLine();player.Stop();return 0;
        }
        if(args.Length==1 && args[0]=="media"){
            var file=Path.Combine(Path.GetTempPath(),"AirToss-probe-"+Environment.ProcessId+".wav");
            try{
                using(var writer=new WaveFileWriter(file,new WaveFormat(48000,16,2))){
                    var signal=new Tones(.002);var buffer=new float[48000*2];signal.Read(buffer,0,buffer.Length);
                    for(int i=0;i<5;i++)writer.WriteSamples(buffer,0,buffer.Length);
                }
                using var mediaSource=Windows.Media.Core.MediaSource.CreateFromUri(new Uri(file));
                using var player=new Windows.Media.Playback.MediaPlayer{Source=mediaSource,IsLoopingEnabled=true};
                player.Play();while(Console.ReadLine()=="reopen"){player.Pause();player.Play();}
            }finally{File.Delete(file);}
            return 0;
        }
        if(args.Length==1 && args[0]=="legacy"){
            string? command;
            do{using var player=new WaveOutEvent{DeviceNumber=-1};player.Init(new Tones(.002));player.Play();UnmuteOwnSession(devices);command=Console.ReadLine();}
            while(command=="reopen");return 0;
        }
        if(args.Length!=2){Console.Error.WriteLine("Supply the dedicated dry bus ID and an independent measurement output ID.");return 2;}
        using var destination=devices.GetDevice(args[1]);
        var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,RedirectStandardInput=true,CreateNoWindow=true};
        start.ArgumentList.Add("generate");start.ArgumentList.Add(args[0]);
        using var source=Process.Start(start)!;nint h=0;
        try{
            await Task.Delay(400);int hr=wp_route((uint)source.Id,args[0]);Console.WriteLine($"set route HRESULT {hr:X8}");Marshal.ThrowExceptionForHR(hr);
            using var sourceEndpoint=devices.GetDevice(args[0]);
            if(Environment.GetEnvironmentVariable("AIRTOSS_TEST_MUTED")=="1" || Environment.GetEnvironmentVariable("WINPOD_TEST_MUTED")=="1"){
                var sessions=sourceEndpoint.AudioSessionManager.Sessions;
                for(int i=0;i<sessions.Count;i++){using var s=sessions[i];if(s.GetProcessID==source.Id)s.SimpleAudioVolume.Mute=true;}
            }
            var dry=await Measure(destination);var gain=new double[11];hr=wp_eq_start((uint)source.Id,args[1],gain,out h);
            Console.WriteLine($"process loopback HRESULT {hr:X8}");Marshal.ThrowExceptionForHR(hr);
            await Task.Delay(300);var flat=await Measure(destination);
            gain[6]=-10;wp_eq_set(h,gain);await Task.Delay(200);var wet=await Measure(destination);
            Console.WriteLine($"dry {dry[0]:G3}, {dry[1]:G3}; flat {flat[0]:G3}, {flat[1]:G3}; filtered {wet[0]:G3}, {wet[1]:G3}");
            double db(int k)=>20*Math.Log10(wet[k]/flat[k]);
            Console.WriteLine($"997 Hz {db(0):F2} dB; 4003 Hz {db(1):F2} dB");
            return flat.Min()>0.00001&&dry[0]<flat[0]*.15&&db(0) is < -8 and > -12&&Math.Abs(db(1))<1.5?0:1;
        }finally{if(h!=0)wp_eq_stop(h);wp_route((uint)source.Id,"");if(!source.HasExited){source.StandardInput.WriteLine();await source.WaitForExitAsync();}}
    }
}
