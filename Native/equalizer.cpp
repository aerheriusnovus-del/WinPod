#include "equalizer_dsp.h"
#include <windows.h>
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <mmdeviceapi.h>
#include <wrl.h>
#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

using namespace Microsoft::WRL;
static void check(HRESULT hr) { if(FAILED(hr)) throw hr; }
struct Event {
    HANDLE h=CreateEventW(nullptr,FALSE,FALSE,nullptr);
    ~Event(){if(h) CloseHandle(h);}
};
struct Activate final : RuntimeClass<RuntimeClassFlags<ClassicCom>,IActivateAudioInterfaceCompletionHandler,FtmBase> {
    Event done; ComPtr<IAudioClient> client; HRESULT result=E_PENDING;
    STDMETHOD(ActivateCompleted)(IActivateAudioInterfaceAsyncOperation* op) override {
        ComPtr<IUnknown> obj; HRESULT activation=E_FAIL;
        result=op->GetActivateResult(&activation,&obj);
        if(SUCCEEDED(result)) result=activation;
        if(SUCCEEDED(result)) result=obj.As(&client);
        SetEvent(done.h);return S_OK;
    }
};
struct Relay {
    Event stop,ready;std::thread worker;std::atomic<HRESULT> status{E_PENDING};
    std::mutex gate;std::array<double,11> gains{};std::atomic<bool> changed{true};
    void update(const double* values){std::lock_guard lock(gate);std::copy_n(values,11,gains.begin());changed=true;}
    ~Relay(){SetEvent(stop.h);if(worker.joinable())worker.join();}
    void stream(DWORD pid,const std::wstring& dest) {
        AUDIOCLIENT_ACTIVATION_PARAMS params{}; params.ActivationType=AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
        params.ProcessLoopbackParams.TargetProcessId=pid;
        params.ProcessLoopbackParams.ProcessLoopbackMode=PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
        PROPVARIANT prop{};prop.vt=VT_BLOB;prop.blob.cbSize=sizeof(params);prop.blob.pBlobData=reinterpret_cast<BYTE*>(&params);
        auto cb=Make<Activate>();ComPtr<IActivateAudioInterfaceAsyncOperation> op;
        check(ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,__uuidof(IAudioClient),&prop,cb.Get(),&op));
        HANDLE initWait[]={stop.h,cb->done.h};if(WaitForMultipleObjects(2,initWait,FALSE,5000)!=WAIT_OBJECT_0+1) throw HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        check(cb->result);
        ComPtr<IMMDeviceEnumerator> devices;check(CoCreateInstance(__uuidof(MMDeviceEnumerator),nullptr,CLSCTX_ALL,IID_PPV_ARGS(&devices)));
        ComPtr<IMMDevice> dev;check(devices->GetDevice(dest.c_str(),&dev));
        ComPtr<IAudioClient> render;check(dev->Activate(__uuidof(IAudioClient),CLSCTX_ALL,nullptr,reinterpret_cast<void**>(render.GetAddressOf())));
        WAVEFORMATEX fmt{WAVE_FORMAT_IEEE_FLOAT,2,48000,48000*8,8,32,0};
        DWORD flags=AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM;
        check(cb->client->Initialize(AUDCLNT_SHAREMODE_SHARED,flags|AUDCLNT_STREAMFLAGS_LOOPBACK,0,0,&fmt,nullptr));
        check(render->Initialize(AUDCLNT_SHAREMODE_SHARED,flags|AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,300000,0,&fmt,nullptr));
        Event capEvent,outEvent;check(cb->client->SetEventHandle(capEvent.h));check(render->SetEventHandle(outEvent.h));
        ComPtr<IAudioCaptureClient> cap;ComPtr<IAudioRenderClient> out;
        check(cb->client->GetService(IID_PPV_ARGS(&cap)));check(render->GetService(IID_PPV_ARGS(&out)));
        UINT32 maxFrames;check(render->GetBufferSize(&maxFrames));
        BYTE* lead;
        UINT32 prime=std::min<UINT32>(maxFrames,480);
        check(out->GetBuffer(prime,&lead));check(out->ReleaseBuffer(prime,AUDCLNT_BUFFERFLAGS_SILENT));
        check(cb->client->Start());check(render->Start());status=S_OK;SetEvent(ready.h);
        winpod::Equalizer eq;
        // A bounded stereo queue bridges the process capture and render clocks.
        constexpr unsigned N=8192;std::vector<float> ring(N*2);unsigned head=0,tail=0;
        HANDLE waits[]={stop.h,capEvent.h,outEvent.h};
        for(;;){
            auto reason=WaitForMultipleObjects(3,waits,FALSE,INFINITE);
            if(reason==WAIT_OBJECT_0)break;
            if(reason==WAIT_FAILED)throw HRESULT_FROM_WIN32(GetLastError());
            if(changed.exchange(false)){
                std::array<double,11> snapshot;
                {std::lock_guard lock(gate);snapshot=gains;}
                eq.set(snapshot);
            }
            UINT32 frames=0;check(cap->GetNextPacketSize(&frames));
            while(frames){
                BYTE* data;DWORD packetFlags;check(cap->GetBuffer(&data,&frames,&packetFlags,nullptr,nullptr));
                auto input=reinterpret_cast<float*>(data);
                for(unsigned i=0;i<frames;i++){
                    if(head-tail>=N)tail++;
                    bool silent=(packetFlags&AUDCLNT_BUFFERFLAGS_SILENT)!=0;
                    auto frame=eq.process(silent?0:input[2*i],silent?0:input[2*i+1]);
                    ring[2*(head%N)]=static_cast<float>(frame.left);
                    ring[2*(head%N)+1]=static_cast<float>(frame.right);
                    head++;
                }
                check(cap->ReleaseBuffer(frames));check(cap->GetNextPacketSize(&frames));
            }
            UINT32 padding;check(render->GetCurrentPadding(&padding));
            UINT32 n=std::min(maxFrames-padding,head-tail);
            if(n){BYTE* buf;check(out->GetBuffer(n,&buf));auto dst=reinterpret_cast<float*>(buf);
                for(unsigned i=0;i<n;i++,tail++){dst[2*i]=ring[2*(tail%N)];dst[2*i+1]=ring[2*(tail%N)+1];}
                check(out->ReleaseBuffer(n,0));}
        }
        render->Stop();cb->client->Stop();
    }
};
extern "C" __declspec(dllexport) HRESULT wp_eq_start(DWORD pid,const wchar_t* dest,const double* gains,Relay** handle) {
    if(!pid||!dest||!gains||!handle)return E_INVALIDARG;
    *handle=nullptr;
    try{
        auto r=std::make_unique<Relay>();r->update(gains);
        r->worker=std::thread([p=r.get(),pid,id=std::wstring(dest)]{
            HRESULT init=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
            try{check(init);p->stream(pid,id);}catch(HRESULT hr){p->status=hr;}catch(...){p->status=E_FAIL;}
            if(SUCCEEDED(init))CoUninitialize();SetEvent(p->ready.h);
        });
        if(WaitForSingleObject(r->ready.h,7000)!=WAIT_OBJECT_0)return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        HRESULT hr=r->status;if(SUCCEEDED(hr))*handle=r.release();return hr;
    }catch(...){return E_FAIL;}
}
extern "C" __declspec(dllexport) void wp_eq_set(Relay* relay,const double* gains){relay->update(gains);}
extern "C" __declspec(dllexport) HRESULT wp_eq_status(Relay* relay){return relay->status;}
extern "C" __declspec(dllexport) void wp_eq_stop(Relay* relay){delete relay;}

