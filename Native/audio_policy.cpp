#include <windows.h>
#include <mmdeviceapi.h>
#include <roapi.h>
#include <wrl/client.h>
#include <winstring.h>
#include <string>

using Microsoft::WRL::ComPtr;

// The Windows mixer uses this versioned WinRT factory for persistent per-app
// assignments. Keep it isolated from the documented WASAPI session APIs.
using SetApp = HRESULT(STDMETHODCALLTYPE*)(IInspectable*, UINT32, EDataFlow, ERole, HSTRING);
using GetApp = HRESULT(STDMETHODCALLTYPE*)(IInspectable*, UINT32, EDataFlow, ERole, HSTRING*);
using SetDefault = HRESULT(STDMETHODCALLTYPE*)(IUnknown*, LPCWSTR, ERole);

template <class T, class U>
static T method(U* p, int index) {
    return reinterpret_cast<T>((*reinterpret_cast<void***>(p))[index]);
}

extern "C" __declspec(dllexport) HRESULT wp_default(const wchar_t* id, int role) {
    if (!id || !*id || role < eConsole || role > eCommunications) {
        return E_INVALIDARG;
    }

    CLSID cls{};
    IID iid{};
    HRESULT hr = CLSIDFromString(L"{870af99c-171d-4f9e-af0d-e63df40c2bc9}", &cls);
    if (FAILED(hr)) {
        return hr;
    }
    hr = IIDFromString(L"{f8679f50-850a-41cf-9c72-430f290290c8}", &iid);
    if (FAILED(hr)) {
        return hr;
    }

    ComPtr<IUnknown> p;
    hr = CoCreateInstance(cls, nullptr, CLSCTX_ALL, iid, reinterpret_cast<void**>(p.GetAddressOf()));
    if (FAILED(hr)) {
        return hr;
    }
    return method<SetDefault>(p.Get(), 13)(p.Get(), id, static_cast<ERole>(role));
}

static HRESULT factory(ComPtr<IInspectable>& p) {
    constexpr wchar_t name[] = L"Windows.Media.Internal.AudioPolicyConfig";
    HSTRING_HEADER header{};
    HSTRING cls = nullptr;
    HRESULT hr = WindowsCreateStringReference(name, ARRAYSIZE(name) - 1, &header, &cls);
    if (FAILED(hr)) {
        return hr;
    }

    for (auto version : { L"{ab3d4648-e242-459f-b02f-541c70306324}", L"{2a59116d-6c4f-45e0-a74f-707e3fef9258}" }) {
        IID iid{};
        hr = IIDFromString(version, &iid);
        if (FAILED(hr)) {
            continue;
        }
        hr = RoGetActivationFactory(cls, iid, reinterpret_cast<void**>(p.ReleaseAndGetAddressOf()));
        if (SUCCEEDED(hr)) {
            break;
        }
    }
    return hr;
}

extern "C" __declspec(dllexport) HRESULT wp_route(UINT32 pid, const wchar_t* id) {
    ComPtr<IInspectable> p;
    HRESULT hr = factory(p);
    if (FAILED(hr)) {
        return hr;
    }

    HSTRING next = nullptr;
    HSTRING previous = nullptr;
    if (id && *id) {
        std::wstring path = std::wstring(L"\\\\?\\SWD#MMDEVAPI#") + id + L"#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
        hr = WindowsCreateString(path.c_str(), static_cast<UINT32>(path.size()), &next);
        if (FAILED(hr)) {
            return hr;
        }
    }

    auto set = method<SetApp>(p.Get(), 25);
    hr = method<GetApp>(p.Get(), 26)(p.Get(), pid, eRender, eConsole, &previous);
    if (SUCCEEDED(hr)) {
        hr = set(p.Get(), pid, eRender, eConsole, next);
        if (SUCCEEDED(hr)) {
            hr = set(p.Get(), pid, eRender, eMultimedia, next);
            if (FAILED(hr)) {
                set(p.Get(), pid, eRender, eConsole, previous);
            }
        }
    }

    WindowsDeleteString(previous);
    WindowsDeleteString(next);
    return hr;
}

extern "C" __declspec(dllexport) HRESULT wp_readroute(UINT32 pid, wchar_t* out, UINT32 length) {
    if (!out || !length) {
        return E_INVALIDARG;
    }
    *out = 0;

    ComPtr<IInspectable> p;
    HRESULT hr = factory(p);
    if (FAILED(hr)) {
        return hr;
    }

    HSTRING path = nullptr;
    hr = method<GetApp>(p.Get(), 26)(p.Get(), pid, eRender, eConsole, &path);
    if (SUCCEEDED(hr) && path) {
        UINT32 count = 0;
        const auto raw = WindowsGetStringRawBuffer(path, &count);
        std::wstring value(raw, count);
        auto begin = value.find(L"{0.0.");
        auto end = value.rfind(L"#{");
        if (begin != value.npos && end != value.npos && end > begin) {
            auto id = value.substr(begin, end - begin);
            if (id.size() >= length) {
                hr = HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
            } else {
                wcscpy_s(out, length, id.c_str());
            }
        }
    }

    WindowsDeleteString(path);
    return hr;
}
