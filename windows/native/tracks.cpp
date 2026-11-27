#include "media.h"
#include <cstring>

struct Wave {
    std::fstream file;
    unsigned bytes{};
    Wave(fs::path path):file(path,std::ios::in|std::ios::out|std::ios::binary|std::ios::trunc) {
        file.exceptions(std::ios::badbit|std::ios::failbit);
        file.write("RIFF",4); number(36,4); file.write("WAVEfmt ",8); number(16,4);
        number(1,2); number(2,2); number(48000,4); number(192000,4); number(4,2); number(16,2);
        file.write("data",4); number(0,4);
    }
    void number(unsigned v,int n){ file.write(reinterpret_cast<char*>(&v),n); }
    void append(const char* data,unsigned frames) {
        static const char silence[16384]{};
        while(frames) {
            auto n=std::min(frames,4096u);
            if(bytes>0xffff0000u) throw std::runtime_error("WAV track size limit");
            file.write(data?data:silence,n*4);
            if(data) data+=n*4;
            bytes+=n*4; frames-=n;
        }
    }
    void header(){ file.seekp(4); number(bytes+36,4); file.seekp(40); number(bytes,4); file.seekp(0,std::ios::end); file.flush(); }
    ~Wave(){try{header();}catch(...){}}
};

void audioTrack(bool loopback,long long epoch) {
    std::string label=loopback?"system":"mic";
    try {
        winrt::init_apartment();
        auto devices=winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
        com_ptr<IMMDevice> dev; check_hresult(devices->GetDefaultAudioEndpoint(loopback?eRender:eCapture,eConsole,dev.put()));
        com_ptr<IAudioClient> client;
        check_hresult(dev->Activate(__uuidof(IAudioClient),CLSCTX_ALL,nullptr,client.put_void()));
        WAVEFORMATEX format{WAVE_FORMAT_PCM,2,48000,192000,4,16,0};
        DWORD flags=AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM|AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
        if(loopback) flags|=AUDCLNT_STREAMFLAGS_LOOPBACK;
        check_hresult(client->Initialize(AUDCLNT_SHAREMODE_SHARED,flags,1000000,0,&format,nullptr));
        com_ptr<IAudioCaptureClient> input;
        check_hresult(client->GetService(__uuidof(IAudioCaptureClient),input.put_void()));
        Wave wave(folder/(label+".wav"));
        check_hresult(client->Start());
        unsigned last=0;
        while(!stopping) {
            UINT32 size=0; check_hresult(input->GetNextPacketSize(&size));
            if(!size){Sleep(5);continue;}
            BYTE* data; UINT32 count; DWORD status; UINT64 device,qpc;
            check_hresult(input->GetBuffer(&data,&count,&status,&device,&qpc));
            if(paused.load()){check_hresult(input->ReleaseBuffer(count));continue;}
            long long delta=(static_cast<long long>(qpc)-epoch-pausedTotal100.load())*48000/10000000-wave.bytes/4;
            if((status&AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) || qpc>(UINT64)(clock100()+10000000)) delta=0;
            if(delta>48) wave.append(nullptr,static_cast<unsigned>(delta));
            UINT32 skip=delta < -48 ? static_cast<UINT32>(std::min<long long>(count,-delta)):0;
            wave.append((status&AUDCLNT_BUFFERFLAGS_SILENT)?nullptr:reinterpret_cast<char*>(data)+skip*4,count-skip);
            check_hresult(input->ReleaseBuffer(count));
            if(wave.bytes-last>=192000){wave.header();last=wave.bytes;}
        }
        client->Stop();
        long long tail=(clock100()-epoch-pausedTotal100.load())*48000/10000000-wave.bytes/4;
        if(tail>0) wave.append(nullptr,static_cast<unsigned>(tail));
    } catch(winrt::hresult_error const& e){report(label+": "+winrt::to_string(e.message()));} catch(std::exception const& e){report(label+": "+e.what());}
}

struct CameraCallback final : IMFSourceReaderCallback {
    std::atomic<ULONG> refs{1};
    std::mutex mtx;
    HANDLE readyEvent;
    HRESULT status{S_OK};
    DWORD flags{0};
    LONGLONG timestamp{0};
    com_ptr<IMFSample> sample;
    bool hasResult{false};

    CameraCallback() : readyEvent(CreateEventW(nullptr, FALSE, FALSE, nullptr)) {}
    ~CameraCallback() { if (readyEvent) CloseHandle(readyEvent); }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IMFSourceReaderCallback)) {
            *ppv = static_cast<IMFSourceReaderCallback*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++refs; }
    STDMETHODIMP_(ULONG) Release() override {
        ULONG n = --refs;
        if (n == 0) delete this;
        return n;
    }
    STDMETHODIMP OnReadSample(HRESULT hrStatus, DWORD, DWORD dwStreamFlags, LONGLONG llTimestamp, IMFSample* pSample) override {
        {
            std::lock_guard lock(mtx);
            status = hrStatus;
            flags = dwStreamFlags;
            timestamp = llTimestamp;
            sample.copy_from(pSample);
            hasResult = true;
        }
        if (readyEvent) SetEvent(readyEvent);
        return S_OK;
    }
    STDMETHODIMP OnFlush(DWORD) override { return S_OK; }
    STDMETHODIMP OnEvent(DWORD, IMFMediaEvent*) override { return S_OK; }
};

void cameraTrack(long long epoch) {
    com_ptr<IMFMediaSource> source;
    com_ptr<IMFSourceReader> reader;
    try {
        winrt::init_apartment();
        com_ptr<IMFAttributes> attr; check_hresult(MFCreateAttributes(attr.put(),2));
        attr->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE,MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);
        IMFActivate** list=nullptr; UINT32 n=0;
        check_hresult(MFEnumDeviceSources(attr.get(),&list,&n));
        com_ptr<IMFActivate> first;
        for(UINT32 i=0;i<n;i++){
            WCHAR name[512]{};
            list[i]->GetString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME,name,512,nullptr);
            std::wstring label(name);std::transform(label.begin(),label.end(),label.begin(),::towlower);
            if(!first)first.copy_from(list[i]);
            if(label.find(L"infrared")==std::wstring::npos && label.find(L" ir")==std::wstring::npos){first.copy_from(list[i]);break;}
        }
        for(UINT32 i=0;i<n;i++) list[i]->Release();
        CoTaskMemFree(list);
        if(!first) throw std::runtime_error("Camera unavailable");
        check_hresult(first->ActivateObject(__uuidof(IMFMediaSource),source.put_void()));

        com_ptr<CameraCallback> cb;
        cb.attach(new CameraCallback());
        if (!cb->readyEvent) throw std::runtime_error("Camera event unavailable");

        com_ptr<IMFAttributes> readerAttr; check_hresult(MFCreateAttributes(readerAttr.put(), 2));
        readerAttr->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
        readerAttr->SetUnknown(MF_SOURCE_READER_ASYNC_CALLBACK, cb.get());
        check_hresult(MFCreateSourceReaderFromMediaSource(source.get(), readerAttr.get(), reader.put()));

        com_ptr<IMFMediaType> type;
        check_hresult(MFCreateMediaType(type.put()));
        type->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Video);type->SetGUID(MF_MT_SUBTYPE,MFVideoFormat_NV12);
        const DWORD s=MF_SOURCE_READER_FIRST_VIDEO_STREAM;
        check_hresult(reader->SetCurrentMediaType(s,nullptr,type.get()));
        com_ptr<IMFMediaType> actual; check_hresult(reader->GetCurrentMediaType(s,actual.put()));
        UINT32 w,h;check_hresult(MFGetAttributeSize(actual.get(),MF_MT_FRAME_SIZE,&w,&h));

        auto tempPath = folder/L"camera-recording.mp4";
        Movie movie(tempPath,w,h,30,MFVideoFormat_NV12);
        long long start=-1,offset=0,camPaused=0,camPauseBegin=0,lastPts=-1;

        while(!stopping) {
            {
                std::lock_guard lock(cb->mtx);
                cb->hasResult = false;
                cb->sample = nullptr;
            }
            auto reqHr = reader->ReadSample(s, 0, nullptr, nullptr, nullptr, nullptr);
            if (FAILED(reqHr)) { if (!stopping) report("Camera read failed. Captured frames saved."); break; }

            bool got = false;
            while (!stopping) {
                if (WaitForSingleObject(cb->readyEvent, 20) == WAIT_OBJECT_0) { got = true; break; }
            }
            if (!got || stopping) break;

            HRESULT hr = S_OK; DWORD flags = 0; LONGLONG time = 0; com_ptr<IMFSample> sample;
            {
                std::lock_guard lock(cb->mtx);
                hr = cb->status; flags = cb->flags; time = cb->timestamp;
                sample = std::move(cb->sample);
            }
            if(FAILED(hr)){if(!stopping)report("Camera disconnected. Captured frames saved.");break;}
            if(flags&(MF_SOURCE_READERF_ENDOFSTREAM|MF_SOURCE_READERF_ERROR)){if(!stopping)report("Camera stream ended.");break;}
            if(!sample) continue;
            if(paused.load()){ if(camPauseBegin==0) camPauseBegin=time; continue; }
            if(camPauseBegin>0){ camPaused+=std::max(0LL,time-camPauseBegin); camPauseBegin=0; }

            // Copy camera frame into an independent memory buffer so IMFSinkWriter NEVER holds camera source buffers.
            com_ptr<IMFMediaBuffer> srcBuf;
            check_hresult(sample->ConvertToContiguousBuffer(srcBuf.put()));
            BYTE* srcPtr = nullptr; DWORD curLen = 0;
            check_hresult(srcBuf->Lock(&srcPtr, nullptr, &curLen));
            com_ptr<IMFMediaBuffer> dstBuf;
            HRESULT copyHr = MFCreateMemoryBuffer(curLen, dstBuf.put());
            if (SUCCEEDED(copyHr)) {
                BYTE* dstPtr = nullptr;
                copyHr = dstBuf->Lock(&dstPtr, nullptr, nullptr);
                if (SUCCEEDED(copyHr)) {
                    memcpy(dstPtr, srcPtr, curLen);
                    dstBuf->Unlock();
                    dstBuf->SetCurrentLength(curLen);
                }
            }
            srcBuf->Unlock();
            sample = nullptr;
            check_hresult(copyHr);

            com_ptr<IMFSample> copySample;
            check_hresult(MFCreateSample(copySample.put()));
            check_hresult(copySample->AddBuffer(dstBuf.get()));

            if(start<0){start=time;offset=clock100()-epoch-pausedTotal100.load();std::ofstream(folder/L"camera.offset")<<offset/1e7;}
            long long pts = std::max(0LL, time - start - camPaused);
            if (pts <= lastPts) pts = lastPts + 1;
            lastPts = pts;
            movie.write(copySample.get(), pts, 333333);
        }

        // Strict deadlock-free teardown: finalize MP4 first (independent buffers), drop any last sample, then release reader & shutdown source.
        movie.close(start >= 0);
        { std::lock_guard lock(cb->mtx); cb->sample = nullptr; }
        reader = nullptr;
        if (source) { source->Shutdown(); source = nullptr; }
        std::error_code ec;
        if (start >= 0) fs::rename(tempPath, folder/L"camera.mp4", ec);
        else fs::remove(tempPath, ec);
    } catch(winrt::hresult_error const& e){
        reader = nullptr; if (source) { source->Shutdown(); source = nullptr; }
        report("camera: "+winrt::to_string(e.message()));
    } catch(std::exception const& e){
        reader = nullptr; if (source) { source->Shutdown(); source = nullptr; }
        report(std::string("camera: ")+e.what());
    }
}