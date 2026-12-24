#pragma once
#include "media.h"
#if __has_include(<audioclientactivationparams.h>)
#include <audioclientactivationparams.h>
#endif

// Include the selected window's process tree only. This interface is
// independent of playback endpoints and must never fall back to a device
// loopback, which would pick up audio from unrelated applications.
namespace application_audio {
#ifdef VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK
using Parameters = AUDIOCLIENT_ACTIVATION_PARAMS;
constexpr auto device = VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK;
inline Parameters include(DWORD pid) noexcept {
    Parameters parameters{};
    parameters.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
    parameters.ProcessLoopbackParams.TargetProcessId = pid;
    parameters.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
    return parameters;
}
#else
// MinGW SDKs that predate audioclientactivationparams.h. Windows 11 ABI.
struct Parameters { DWORD activation, target, mode; };
constexpr auto device = L"VAD\\Process_Loopback";
inline Parameters include(DWORD pid) noexcept { return {1, pid, 0}; }
#endif
static_assert(sizeof(Parameters) == 12);

struct Completion : winrt::implements<Completion, IActivateAudioInterfaceCompletionHandler> {
    winrt::handle ready{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    Parameters parameters{};
    PROPVARIANT activation{};
    com_ptr<IAudioClient> client;
    HRESULT result = E_PENDING;
    explicit Completion(DWORD pid) : parameters(include(pid)) {
        activation.vt = VT_BLOB;
        activation.blob.cbSize = sizeof(parameters);
        activation.blob.pBlobData = reinterpret_cast<BYTE*>(&parameters);
    }
    HRESULT __stdcall ActivateCompleted(IActivateAudioInterfaceAsyncOperation* operation) noexcept final {
        com_ptr<IUnknown> object;
        HRESULT status = E_FAIL;
        result = operation->GetActivateResult(&status, object.put());
        if (SUCCEEDED(result)) result = status;
        if (SUCCEEDED(result)) result = object ? object->QueryInterface(__uuidof(IAudioClient), client.put_void()) : E_POINTER;
        SetEvent(ready.get());
        return S_OK;
    }
};

inline com_ptr<IAudioClient> activate(DWORD pid) {
    // Keep the module loaded for outstanding COM callbacks, including one
    // that completes after a user cancels the start of a recording.
    static auto module = LoadLibraryExW(L"mmdevapi.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    static auto begin = module ? reinterpret_cast<decltype(&ActivateAudioInterfaceAsync)>(
        GetProcAddress(module, "ActivateAudioInterfaceAsync")) : nullptr;
    if (!begin || !pid) winrt::throw_hresult(E_NOTIMPL);
    auto completion = winrt::make_self<Completion>(pid);
    if (!completion->ready) winrt::throw_last_error();
    com_ptr<IActivateAudioInterfaceAsyncOperation> operation;
    check_hresult(begin(device, __uuidof(IAudioClient), &completion->activation, completion.get(), operation.put()));
    if (WaitForSingleObject(completion->ready.get(), 2800) != WAIT_OBJECT_0)
        winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_TIMEOUT));
    check_hresult(completion->result);
    return std::move(completion->client);
}
}
