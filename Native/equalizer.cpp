#include "equalizer_dsp.h"
#include <windows.h>
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <avrt.h>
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

static void check(HRESULT hr) {
    if (FAILED(hr)) {
        throw hr;
    }
}

struct Event {
    HANDLE h = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    ~Event() {
        if (h) {
            CloseHandle(h);
        }
    }
};

struct MmcssGuard {
    HANDLE handle = nullptr;
    MmcssGuard() {
        DWORD taskIndex = 0;
        handle = AvSetMmThreadCharacteristicsW(L"Pro Audio", &taskIndex);
    }
    ~MmcssGuard() {
        if (handle) {
            AvRevertMmThreadCharacteristics(handle);
        }
    }
};

struct Activate final : RuntimeClass<RuntimeClassFlags<ClassicCom>, IActivateAudioInterfaceCompletionHandler, FtmBase> {
    Event done;
    ComPtr<IAudioClient> client;
    HRESULT result = E_PENDING;

    STDMETHOD(ActivateCompleted)(IActivateAudioInterfaceAsyncOperation* op) override {
        ComPtr<IUnknown> obj;
        HRESULT activation = E_FAIL;
        result = op->GetActivateResult(&activation, &obj);
        if (SUCCEEDED(result)) {
            result = activation;
        }
        if (SUCCEEDED(result)) {
            result = obj.As(&client);
        }
        SetEvent(done.h);
        return S_OK;
    }
};

struct Relay {
    Event stop, ready;
    std::thread worker;
    std::atomic<HRESULT> status{E_PENDING};
    std::mutex gate;
    std::array<double, 11> gains{};
    std::atomic<bool> changed{true};

    void update(const double* values) {
        std::lock_guard lock(gate);
        std::copy_n(values, 11, gains.begin());
        changed = true;
    }

    ~Relay() {
        SetEvent(stop.h);
        if (worker.joinable()) {
            worker.join();
        }
    }

    void stream(DWORD pid, const std::wstring& dest) {
        MmcssGuard mmcss;
        AUDIOCLIENT_ACTIVATION_PARAMS params{};
        params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
        params.ProcessLoopbackParams.TargetProcessId = pid;
        params.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;

        PROPVARIANT prop{};
        prop.vt = VT_BLOB;
        prop.blob.cbSize = sizeof(params);
        prop.blob.pBlobData = reinterpret_cast<BYTE*>(&params);

        auto cb = Make<Activate>();
        ComPtr<IActivateAudioInterfaceAsyncOperation> op;
        check(ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, __uuidof(IAudioClient), &prop, cb.Get(), &op));

        HANDLE initWait[] = { stop.h, cb->done.h };
        if (WaitForMultipleObjects(2, initWait, FALSE, 5000) != WAIT_OBJECT_0 + 1) {
            throw HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        }
        check(cb->result);

        ComPtr<IMMDeviceEnumerator> devices;
        check(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&devices)));
        ComPtr<IMMDevice> dev;
        check(devices->GetDevice(dest.c_str(), &dev));
        ComPtr<IAudioClient> render;
        check(dev->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(render.GetAddressOf())));

        WAVEFORMATEX fmt{ WAVE_FORMAT_IEEE_FLOAT, 2, 48000, 48000 * 8, 8, 32, 0 };
        DWORD flags = AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM;
        check(cb->client->Initialize(AUDCLNT_SHAREMODE_SHARED, flags | AUDCLNT_STREAMFLAGS_LOOPBACK, 0, 0, &fmt, nullptr));
        check(render->Initialize(AUDCLNT_SHAREMODE_SHARED, flags | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 300000, 0, &fmt, nullptr));

        Event capEvent, outEvent;
        check(cb->client->SetEventHandle(capEvent.h));
        check(render->SetEventHandle(outEvent.h));

        ComPtr<IAudioCaptureClient> cap;
        ComPtr<IAudioRenderClient> out;
        check(cb->client->GetService(IID_PPV_ARGS(&cap)));
        check(render->GetService(IID_PPV_ARGS(&out)));

        UINT32 maxFrames = 0;
        check(render->GetBufferSize(&maxFrames));
        UINT32 renderTarget = std::clamp<UINT32>(maxFrames / 2, std::min<UINT32>(maxFrames, 480), 720);

        BYTE* lead = nullptr;
        check(out->GetBuffer(renderTarget, &lead));
        check(out->ReleaseBuffer(renderTarget, AUDCLNT_BUFFERFLAGS_SILENT));

        check(cb->client->Start());
        check(render->Start());
        status = S_OK;
        SetEvent(ready.h);

        airtoss::Equalizer eq;
        airtoss::DriftBuffer drift;
        HANDLE waits[] = { stop.h, capEvent.h, outEvent.h };

        for (;;) {
            auto reason = WaitForMultipleObjects(3, waits, FALSE, 2000);
            if (reason == WAIT_OBJECT_0) {
                break;
            }
            if (reason == WAIT_FAILED) {
                throw HRESULT_FROM_WIN32(GetLastError());
            }
            if (reason == WAIT_TIMEOUT) {
                UINT32 probeFrames = 0;
                check(cap->GetNextPacketSize(&probeFrames));
                UINT32 probePadding = 0;
                check(render->GetCurrentPadding(&probePadding));
                continue;
            }

            if (changed.exchange(false)) {
                std::array<double, 11> snapshot;
                {
                    std::lock_guard lock(gate);
                    snapshot = gains;
                }
                eq.set(snapshot);
            }

            UINT32 frames = 0;
            check(cap->GetNextPacketSize(&frames));
            while (frames) {
                BYTE* data = nullptr;
                DWORD packetFlags = 0;
                check(cap->GetBuffer(&data, &frames, &packetFlags, nullptr, nullptr));
                auto input = reinterpret_cast<const float*>(data);
                bool silent = !data || (packetFlags & AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                for (unsigned i = 0; i < frames; ++i) {
                    auto frame = eq.process(silent ? 0.0 : input[2 * i], silent ? 0.0 : input[2 * i + 1]);
                    drift.push(frame);
                }
                check(cap->ReleaseBuffer(frames));
                check(cap->GetNextPacketSize(&frames));
            }

            UINT32 padding = 0;
            check(render->GetCurrentPadding(&padding));
            if (padding < renderTarget) {
                UINT32 need = std::min<UINT32>(maxFrames - padding, renderTarget - padding);
                if (need > 0) {
                    BYTE* buf = nullptr;
                    check(out->GetBuffer(need, &buf));
                    auto dst = reinterpret_cast<float*>(buf);
                    if (drift.primed()) {
                        drift.pull(dst, need);
                        check(out->ReleaseBuffer(need, 0));
                    } else {
                        check(out->ReleaseBuffer(need, AUDCLNT_BUFFERFLAGS_SILENT));
                    }
                }
            }
        }

        render->Stop();
        cb->client->Stop();
    }
};

extern "C" __declspec(dllexport) HRESULT wp_eq_start(DWORD pid, const wchar_t* dest, const double* gains, Relay** handle) {
    if (!pid || !dest || !gains || !handle) {
        return E_INVALIDARG;
    }
    *handle = nullptr;
    try {
        auto r = std::make_unique<Relay>();
        r->update(gains);
        r->worker = std::thread([p = r.get(), pid, id = std::wstring(dest)] {
            HRESULT init = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
            try {
                check(init);
                p->stream(pid, id);
            } catch (HRESULT hr) {
                p->status = hr;
            } catch (...) {
                p->status = E_FAIL;
            }
            if (SUCCEEDED(init)) {
                CoUninitialize();
            }
            SetEvent(p->ready.h);
        });
        if (WaitForSingleObject(r->ready.h, 7000) != WAIT_OBJECT_0) {
            return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        }
        HRESULT hr = r->status;
        if (SUCCEEDED(hr)) {
            *handle = r.release();
        }
        return hr;
    } catch (...) {
        return E_FAIL;
    }
}

extern "C" __declspec(dllexport) void wp_eq_set(Relay* relay, const double* gains) {
    if (!relay || !gains) {
        return;
    }
    relay->update(gains);
}

extern "C" __declspec(dllexport) HRESULT wp_eq_status(Relay* relay) {
    if (!relay) {
        return E_INVALIDARG;
    }
    return relay->status;
}

extern "C" __declspec(dllexport) void wp_eq_stop(Relay* relay) {
    delete relay;
}
