#pragma once
#include "media.h"
#include <array>

// One instance per screen stream. The sink can retain an IMFMediaBuffer even
// after releasing its sample. Only the last buffer reference recycles the
// allocation. No reliance on WriteSample completing synchronously, queue age
// or a fixed number of pictures in flight.
class MediaBuffers {
    struct Storage {
        std::mutex mutex;
        std::array<com_ptr<IMFMediaBuffer>, 6> available;
        size_t count = 0;
        const size_t limit;
        const DWORD bytes;
        explicit Storage(DWORD size) : limit(std::min<size_t>(available.size(), 48u * 1024 * 1024 / size)), bytes(size) {}
    };
    struct Lease : winrt::implements<Lease, IMFMediaBuffer> {
        std::shared_ptr<Storage> owner;
        com_ptr<IMFMediaBuffer> buffer;
        Lease(std::shared_ptr<Storage> storage, com_ptr<IMFMediaBuffer> value) :
            owner(std::move(storage)), buffer(std::move(value)) {}
        ~Lease() {
            std::lock_guard lock(owner->mutex);
            if (owner->count < owner->limit) owner->available[owner->count++] = std::move(buffer);
        }
        HRESULT __stdcall Lock(BYTE** data, DWORD* capacity, DWORD* length) noexcept final {
            return buffer->Lock(data, capacity, length);
        }
        HRESULT __stdcall Unlock() noexcept final { return buffer->Unlock(); }
        HRESULT __stdcall GetCurrentLength(DWORD* value) noexcept final { return buffer->GetCurrentLength(value); }
        HRESULT __stdcall SetCurrentLength(DWORD value) noexcept final { return buffer->SetCurrentLength(value); }
        HRESULT __stdcall GetMaxLength(DWORD* value) noexcept final { return buffer->GetMaxLength(value); }
    };
    std::shared_ptr<Storage> pool;
public:
    long long allocated = 0, reused = 0; // updated on the capture thread only
    com_ptr<IMFMediaBuffer> acquire(DWORD bytes) {
        if (bytes == 0) throw std::invalid_argument("Empty media buffer");
        if (!pool || pool->bytes != bytes) pool = std::make_shared<Storage>(bytes);
        com_ptr<IMFMediaBuffer> buffer;
        {
            std::lock_guard lock(pool->mutex);
            if (pool->count) buffer = std::move(pool->available[--pool->count]);
        }
        if (buffer) {
            check_hresult(buffer->SetCurrentLength(0));
            ++reused;
        } else {
            check_hresult(MFCreateAlignedMemoryBuffer(bytes, MF_64_BYTE_ALIGNMENT, buffer.put()));
            ++allocated;
        }
        if (!pool->limit) return buffer;
        return winrt::make_self<Lease>(pool, std::move(buffer)).as<IMFMediaBuffer>();
    }
};
