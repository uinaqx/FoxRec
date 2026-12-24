#pragma once
#define NOMINMAX
#include <windows.h>
#include <dwmapi.h>
#include <d3d11.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <icodecapi.h>
#include <codecapi.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <winrt/base.h>
#include <filesystem>
#include <fstream>
#include <chrono>
#include <atomic>
#include <thread>
#include <mutex>
#include <vector>
#include <iostream>
#include <algorithm>
#include <memory>
#include "frame.h"

namespace fs = std::filesystem;
using winrt::com_ptr;
using winrt::check_hresult;
using namespace std::chrono_literals;
inline long long clock100() {
    LARGE_INTEGER now, freq;
    QueryPerformanceCounter(&now); QueryPerformanceFrequency(&freq);
    return now.QuadPart / freq.QuadPart * 10000000 + (now.QuadPart % freq.QuadPart) * 10000000 / freq.QuadPart;
}
inline std::atomic_bool stopping{false};
inline std::atomic_bool paused{false};
inline std::atomic<long long> pausedTotal100{0};
inline std::atomic<long long> endTime100{0};
inline std::atomic<long long> audioEpoch{0};
inline std::atomic<int> audioReady{0};
inline std::atomic<long long> cameraEpoch{0};
inline std::atomic_bool cameraDone{false};
inline std::wstring renderId, micId, cameraId, previewMap;
inline DWORD audioApplication = 0;
inline std::atomic_bool applicationReady{false};
inline bool useHevc{}, compactWindow{}, cameraOnly{};
inline int cameraFps = 30, cameraHeight{};
inline bool previewOnly{}, demoPreview{};
inline std::atomic_bool previewDelivered{false};
inline fs::path folder;
inline std::mutex logMutex;
inline void report(std::string line) {
    if (previewOnly) {
        // Only the bundled example writes diagnostics to the test console.
        if (demoPreview) fprintf(stderr, "%s\n", line.c_str());
        return;
    }
    std::lock_guard guard(logMutex);
    std::ofstream(folder / L"capture.log",std::ios::app) << line << "\n";
}
inline wchar_t experiment() {
    wchar_t c[2]{};
    return GetEnvironmentVariableW(L"FOXREC_TRIAL",c,2)==1 ? c[0] : L'A';
}
struct Movie {
    com_ptr<IMFSinkWriter> sink;
    DWORD stream{};
    int width,height,rate;
    Movie(fs::path path,int w,int h,int fps,GUID input,bool hevc,bool compact,bool bt709=false):width(w),height(h),rate(fps) {
        com_ptr<IMFAttributes> attr;
        check_hresult(MFCreateAttributes(attr.put(),3));
        check_hresult(attr->SetGUID(MF_TRANSCODE_CONTAINERTYPE, MFTranscodeContainerType_FMPEG4));
        attr->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS,TRUE);
        attr->SetUINT32(MF_SINK_WRITER_DISABLE_THROTTLING,TRUE);
        check_hresult(MFCreateSinkWriterFromURL(path.c_str(),nullptr,attr.get(),sink.put()));
        com_ptr<IMFMediaType> type;
        check_hresult(MFCreateMediaType(type.put()));
        type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        type->SetGUID(MF_MT_SUBTYPE, hevc ? MFVideoFormat_HEVC : MFVideoFormat_H264);
        MFSetAttributeSize(type.get(),MF_MT_FRAME_SIZE,w,h);
        MFSetAttributeRatio(type.get(),MF_MT_FRAME_RATE,fps,1);
        MFSetAttributeRatio(type.get(),MF_MT_PIXEL_ASPECT_RATIO,1,1);
        type->SetUINT32(MF_MT_INTERLACE_MODE,MFVideoInterlace_Progressive);
        type->SetUINT32(MF_MT_AVG_BITRATE,videoBitrate(w,h,fps,hevc,compact));
        if (bt709) {
            type->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
            type->SetUINT32(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);
            type->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
            type->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
        }
        check_hresult(sink->AddStream(type.get(),&stream));
        com_ptr<IMFMediaType> sourceType;
        check_hresult(MFCreateMediaType(sourceType.put()));
        check_hresult(type->CopyAllItems(sourceType.get()));
        type=std::move(sourceType);
        type->SetGUID(MF_MT_SUBTYPE,input);
        if(input==MFVideoFormat_RGB32) type->SetUINT32(MF_MT_DEFAULT_STRIDE,w*4);
        com_ptr<IMFAttributes> parameters;
        auto variant = experiment();
        if (variant == L'B' || variant == L'C' || variant == L'D') {
            check_hresult(MFCreateAttributes(parameters.put(), 2));
            if (variant != L'B') check_hresult(parameters->SetUINT32(CODECAPI_AVEncCommonQualityVsSpeed, 30));
            if (variant != L'C') check_hresult(parameters->SetUINT32(CODECAPI_AVEncNumWorkerThreads, 2));
        }
        check_hresult(sink->SetInputMediaType(stream,type.get(),parameters.get()));
        if (auto ex = sink.try_as<IMFSinkWriterEx>()) {
            for (DWORD index = 0; index < 5; ++index) {
                GUID category{};
                com_ptr<IMFTransform> tr;
                if(FAILED(ex->GetTransformForStream(stream,index,&category,tr.put()))) break;
                if(auto codec = tr.try_as<ICodecAPI>()) {
                    for (auto guid : { CODECAPI_AVEncNumWorkerThreads, CODECAPI_AVEncCommonQualityVsSpeed }) {
                        VARIANT v{};
                        HRESULT hr = codec->GetValue(&guid,&v);
                        report("Property " + std::to_string(guid.Data1) + " result " + std::to_string(hr) + " vt " + std::to_string(v.vt) + " value " + std::to_string(v.ulVal));
                        VariantClear(&v);
                    }
                }
            }
        }
        check_hresult(sink->BeginWriting());
    }
    void write(IMFSample* sample,long long pts,long long duration) {
        sample->SetSampleTime(pts); sample->SetSampleDuration(duration);
        check_hresult(sink->WriteSample(stream,sample));
    }
    void close(bool finalize = true){ if(sink){ auto s=std::move(sink); if(finalize) check_hresult(s->Finalize()); } }
    ~Movie(){ if(sink) sink->Finalize(); }
};

inline std::unique_ptr<Movie> openMovie(const fs::path& path, int w, int h, int fps, GUID input, bool primary, bool bt709=false) {
    if (primary && useHevc) {
        try { return std::make_unique<Movie>(path, w, h, fps, input, true, compactWindow, bt709); }
        catch (const winrt::hresult_error&) {
            report("HEVC encoder unavailable. Using H.264 for this recording.");
            std::error_code ec;
            fs::remove(path, ec);
        }
    }
    return std::make_unique<Movie>(path, w, h, fps, input, false, false, bt709);
}

inline void signalReady(long long epoch, int width, int height) {
    std::ofstream(folder / L"epoch.txt") << epoch;
    std::ofstream(folder / L".ready") << width << " " << height;
}
void listDevices();
void audioTrack(bool loopback);
void cameraTrack(long long epoch);
