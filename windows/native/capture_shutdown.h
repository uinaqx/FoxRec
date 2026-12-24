#pragma once
#include <exception>
#include <memory>
#include <thread>
#include <utility>
#include <windows.h>
#include <winrt/base.h>

// Only for final graphics teardown in the single-take helper. All writers,
// owned files, sound threads and desktop visibility have been settled before
// entry. The callable must own its resources and never capture stack references.
// A remote Close can block after the source HWND has already disappeared.
// In that case let the helper return normally without holding up the editor.
template<class Release> bool releaseAfterSave(Release cleanup, DWORD timeoutMs = 4000) {
    struct Completion {
        winrt::handle ready{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
        std::exception_ptr failure;
    };
    auto state = std::make_shared<Completion>();
    if (!state->ready) { cleanup(); return true; }
    auto task = std::make_shared<Release>(std::move(cleanup));
    std::thread closer;
    try {
        closer = std::thread([state, own = task]() mutable {
            bool initialized = false;
            try {
                winrt::init_apartment(winrt::apartment_type::multi_threaded);
                initialized = true;
                auto release = std::move(*own);
                release();
            } catch (...) { state->failure = std::current_exception(); }
            // Release all apartment-owned references before signalling.
            own.reset();
            if (initialized) winrt::uninit_apartment();
            SetEvent(state->ready.get());
        });
    } catch (const std::system_error&) {
        (*task)();
        return true;
    }
    task.reset();
    if (WaitForSingleObject(state->ready.get(), timeoutMs) != WAIT_OBJECT_0) {
        closer.detach();
        return false;
    }
    closer.join();
    if (state->failure) std::rethrow_exception(state->failure);
    return true;
}

template<class Resource> void closeCaptureObject(Resource& resource) {
    if (!resource) return;
    try { resource.Close(); }
    catch (const winrt::hresult_error& error) {
        constexpr uint32_t alreadyClosed = 0x80000013u; // RO_E_CLOSED
        if (static_cast<uint32_t>(error.code().value) != alreadyClosed) throw;
    }
    resource = nullptr;
}
