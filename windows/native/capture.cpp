#include "media.h"
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <iomanip>
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

struct Target {
    HWND window{}; HMONITOR monitor{};
    int x{},y{},width{},height{};
    RECT bounds() const {
        RECT r{};
        if(window) {
            if(FAILED(DwmGetWindowAttribute(window,DWMWA_EXTENDED_FRAME_BOUNDS,&r,sizeof(r)))) GetWindowRect(window,&r);
        } else {MONITORINFO m{sizeof(m)};GetMonitorInfoW(monitor,&m);r=m.rcMonitor;}
        return r;
    }
};
std::string cursorName(HCURSOR c){
    static auto hand=LoadCursorW(nullptr,IDC_HAND),ibeam=LoadCursorW(nullptr,IDC_IBEAM),cross=LoadCursorW(nullptr,IDC_CROSS);
    return c==hand?"hand":c==ibeam?"text":c==cross?"cross":"arrow";
}
void record(Target t,int fps,int mask,HANDLE parent){
    DWORD originalPID=0;
    if(t.window) GetWindowThreadProcessId(t.window,&originalPID);
    auto api=winrt::get_activation_factory<GraphicsCaptureItem,IGraphicsCaptureItemInterop>();
    GraphicsCaptureItem item{nullptr};
    if(t.window) check_hresult(api->CreateForWindow(t.window,winrt::guid_of<GraphicsCaptureItem>(),winrt::put_abi(item)));
    else check_hresult(api->CreateForMonitor(t.monitor,winrt::guid_of<GraphicsCaptureItem>(),winrt::put_abi(item)));
    com_ptr<ID3D11Device> gpu; com_ptr<ID3D11DeviceContext> context;
    check_hresult(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,D3D11_SDK_VERSION,gpu.put(),nullptr,context.put()));
    winrt::com_ptr<::IInspectable> inspect;
    check_hresult(CreateDirect3D11DeviceFromDXGIDevice(gpu.as<IDXGIDevice>().get(),inspect.put()));
    auto device=inspect.as<IDirect3DDevice>();
    auto size=item.Size();
    int w=(t.width>0?t.width:size.Width)&~1,h=(t.height>0?t.height:size.Height)&~1;
    if(w<2 || h<2 || t.x<0 || t.y<0 || t.x+w>size.Width || t.y+h>size.Height) throw std::runtime_error("Invalid source rectangle");
    auto pool=Direct3D11CaptureFramePool::CreateFreeThreaded(device,DirectXPixelFormat::B8G8R8A8UIntNormalized,3,size);
    auto session=pool.CreateCaptureSession(item);
    session.IsCursorCaptureEnabled(false);
    std::atomic_bool closed=false;
    auto closedHandler=item.Closed(winrt::auto_revoke,[&](auto&&,auto&&){closed=true;});
    D3D11_TEXTURE2D_DESC desc{}; desc.Width=w;desc.Height=h;desc.MipLevels=1;desc.ArraySize=1;
    desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;desc.SampleDesc.Count=1;desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    com_ptr<ID3D11Texture2D> staging;check_hresult(gpu->CreateTexture2D(&desc,nullptr,staging.put()));
    Movie movie(folder/L"screen.mp4",w,h,fps);
    session.StartCapture();
    std::ofstream csv(folder/L"pointer.csv");csv<<"time,x,y,buttons,visible,shape\n"<<std::fixed<<std::setprecision(6);
    long long epoch=clock100(),pts=0;
    std::vector<std::thread> tracks;
    if(mask&1) tracks.emplace_back(audioTrack,true,epoch);
    if(mask&2) tracks.emplace_back(audioTrack,false,epoch);
    if(mask&4) tracks.emplace_back(cameraTrack,epoch);
    std::exception_ptr failure;
    long long frames=0,received=0;
    try {
        std::ofstream(folder/L"epoch.txt")<<epoch;
        std::vector<BYTE> pixels(static_cast<size_t>(w)*h*4);
        long long pauseStart=0;
        std::error_code fsEc;
        while(!closed&&!fs::exists(folder/L".stop",fsEc)){
            if(parent && WaitForSingleObject(parent,0)==WAIT_OBJECT_0){report("Editor closed. Recording saved.");break;}
            DWORD pid=0;
            if(t.window && (!IsWindow(t.window) || !GetWindowThreadProcessId(t.window,&pid) || pid!=originalPID)){closed=true;break;}
            bool wantPause=fs::exists(folder/L".pause",fsEc);
            if(wantPause){
                if(!paused.load()){pauseStart=clock100();paused.store(true);}
                while(auto drop=pool.TryGetNextFrame()){}
                Sleep(15);continue;
            } else if(paused.load()){
                pausedTotal100.fetch_add(clock100()-pauseStart);
                paused.store(false);
            }
            auto now=clock100(); auto elapsed=now-epoch-pausedTotal100.load();
            if(elapsed<pts){Sleep(1);continue;}
            auto latest=pool.TryGetNextFrame();
            if(latest){
                for(int i=0;i<2;i++){
                    auto next=pool.TryGetNextFrame();
                    if(!next) break;
                    latest=std::move(next);
                }
                com_ptr<ID3D11Texture2D> tex;check_hresult(latest.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>()->GetInterface(__uuidof(ID3D11Texture2D),tex.put_void()));
                auto content=latest.ContentSize();
                if(t.window && (content.Width!=size.Width || content.Height!=size.Height)){
                    report("Window resized. Recording saved at its original dimensions.");break;
                }
                D3D11_BOX box{(UINT)t.x,(UINT)t.y,0,(UINT)(t.x+w),(UINT)(t.y+h),1};
                context->CopySubresourceRegion(staging.get(),0,0,0,0,tex.get(),0,&box);
                D3D11_MAPPED_SUBRESOURCE map{};
                check_hresult(context->Map(staging.get(),0,D3D11_MAP_READ,0,&map));
                for(int y=0;y<h;y++) memcpy(pixels.data()+static_cast<size_t>(y)*w*4,(BYTE*)map.pData+y*map.RowPitch,w*4);
                context->Unmap(staging.get(),0);received++;
            }
            if(!received && elapsed>30000000) throw std::runtime_error("No frames from Windows Graphics Capture");
            com_ptr<IMFMediaBuffer> buffer;check_hresult(MFCreateMemoryBuffer((DWORD)pixels.size(),buffer.put()));
            BYTE* dest;check_hresult(buffer->Lock(&dest,nullptr,nullptr));memcpy(dest,pixels.data(),pixels.size()); buffer->Unlock(); buffer->SetCurrentLength((DWORD)pixels.size());
            com_ptr<IMFSample> sample;check_hresult(MFCreateSample(sample.put()));sample->AddBuffer(buffer.get());
            auto frame=std::max(frames,elapsed*fps/10000000);
            pts=frame*10000000/fps;
            movie.write(sample.get(),pts,10000000/fps);
            CURSORINFO ci{sizeof(ci)};GetCursorInfo(&ci);
            RECT r=t.bounds();
            double px=(ci.ptScreenPos.x-r.left-t.x)/(double)w,py=(ci.ptScreenPos.y-r.top-t.y)/(double)h;
            int buttons=((GetAsyncKeyState(VK_LBUTTON)&0x8000)?1:0)|((GetAsyncKeyState(VK_RBUTTON)&0x8000)?2:0);
            bool visible=(ci.flags&CURSOR_SHOWING)&&px>=0&&px<1&&py>=0&&py<1;
            if(!visible){px=0;py=0;buttons=0;}
            csv<<elapsed/1e7<<','<<px<<','<<py<<','<<buttons<<','<<visible<<','<<cursorName(ci.hCursor)<<'\n';
            frames=frame+1;pts=frames*10000000/fps;
            if(received==1&&!fs::exists(folder/L".ready",fsEc))std::ofstream(folder/L".ready")<<w<<" "<<h;
        }
        if(paused.load()){
            pausedTotal100.fetch_add(clock100()-pauseStart);
            paused.store(false);
        }
        if(closed) report("Source window closed. Recording saved.");
    }catch(...){failure=std::current_exception();}
    stopping=true;
    session.Close();pool.Close();
    csv.flush();csv.close();
    try{ movie.close(frames>0); }catch(...){ if(!failure) failure=std::current_exception(); }
    for(auto& thread:tracks)thread.join();
    if(failure)std::rethrow_exception(failure);
}
int wmain(int argc,wchar_t** argv){
    if(argc!=10&&argc!=11)return 2;
    folder=argv[1];
    try {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        winrt::init_apartment();check_hresult(MFStartup(MF_VERSION));
        Target t;auto handle=std::stoull(argv[3]);
        if(std::wstring(argv[2])==L"window")t.window=(HWND)handle;else t.monitor=(HMONITOR)handle;
        t.x=_wtoi(argv[4]);t.y=_wtoi(argv[5]);t.width=_wtoi(argv[6]);t.height=_wtoi(argv[7]);
        auto rate=_wtoi(argv[8]);if(rate!=30 && rate!=60)throw std::runtime_error("Unsupported capture rate");
        winrt::handle parent;
        if(argc==11){parent.attach(OpenProcess(SYNCHRONIZE,FALSE,std::stoul(argv[10])));if(!parent) return 1;}
        record(t,rate,_wtoi(argv[9]),parent.get());
        MFShutdown();return 0;
    } catch(winrt::hresult_error const& e){report(winrt::to_string(e.message())+" HRESULT "+std::to_string(e.code().value));}
      catch(std::exception const& e){report(e.what());}
    return 1;
}