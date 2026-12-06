#include <windows.h>
#include <dwmapi.h>
#include <d3d11.h>
#include <roapi.h>
#include <mfapi.h>
#include <mferror.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <memory>
#include <mutex>
#include <cstring>

using namespace winrt;
using namespace winrt::Windows::Graphics;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

namespace {
struct Apartment {
    HRESULT hr = RoInitialize(RO_INIT_MULTITHREADED);
    ~Apartment() { if (SUCCEEDED(hr)) RoUninitialize(); }
    void check() const { if (hr != RPC_E_CHANGED_MODE) check_hresult(hr); }
};

struct WindowStream {
    HWND hwnd;
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    IDirect3DDevice graphicsDevice{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession session{nullptr};
    com_ptr<ID3D11Texture2D> staging;
    int stagingWidth = 0;
    int stagingHeight = 0;
    SizeInt32 poolSize;

    explicit WindowStream(HWND handle) : hwnd(handle) {
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
            device.put(), nullptr, context.put()));
        auto dxgi = device.as<IDXGIDevice>();
        com_ptr<IInspectable> inspectable;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.get(), inspectable.put()));
        graphicsDevice = inspectable.as<IDirect3DDevice>();
        GraphicsCaptureItem item{nullptr};
        auto factory = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        check_hresult(factory->CreateForWindow(hwnd, guid_of<GraphicsCaptureItem>(), put_abi(item)));
        poolSize = item.Size();
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(
            graphicsDevice, DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, poolSize);
        session = pool.CreateCaptureSession(item);
        try { session.IsCursorCaptureEnabled(false); } catch (...) {}
        session.StartCapture();
    }
    ~WindowStream() {
        try { if (session) session.Close(); } catch (...) {}
        try { if (pool) pool.Close(); } catch (...) {}
    }

    HRESULT getFrame(unsigned char* pixels, int width, int height) {
        auto frame = pool.TryGetNextFrame();
        if (!frame) return S_FALSE;
        if (auto latest = pool.TryGetNextFrame()) frame = std::move(latest);
        LARGE_INTEGER counter{}, frequency{};
        if (QueryPerformanceCounter(&counter) && QueryPerformanceFrequency(&frequency) && frequency.QuadPart) {
            const LONGLONG now = counter.QuadPart / frequency.QuadPart * 10000000
                + counter.QuadPart % frequency.QuadPart * 10000000 / frequency.QuadPart;
            if (now - frame.SystemRelativeTime().count() > 9000000) return S_FALSE;
        }
        auto size = frame.ContentSize();
        if (size.Width < 1 || size.Height < 1) return S_FALSE;
        if (size.Width != poolSize.Width || size.Height != poolSize.Height) {
            frame.Close();
            pool.Recreate(graphicsDevice, DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, size);
            poolSize = size;
            return S_FALSE;
        }
        RECT client{};
        POINT origin{};
        if (!GetClientRect(hwnd, &client) || !ClientToScreen(hwnd, &origin)
            || client.right != width || client.bottom != height) return S_FALSE;
        RECT bounds{};
        int x = 0;
        int y = 0;
        if (size.Width != width || size.Height != height) {
            HRESULT hr = DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, &bounds, sizeof(bounds));
            if (FAILED(hr) || bounds.right - bounds.left != size.Width || bounds.bottom - bounds.top != size.Height) {
                if (!GetWindowRect(hwnd, &bounds) || bounds.right - bounds.left != size.Width
                    || bounds.bottom - bounds.top != size.Height) return E_BOUNDS;
            }
            x = origin.x - bounds.left;
            y = origin.y - bounds.top;
        }
        if (x < 0 || y < 0 || x + width > size.Width || y + height > size.Height) return E_BOUNDS;
        auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> source;
        check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D), source.put_void()));
        if (!staging || stagingWidth != width || stagingHeight != height) {
            D3D11_TEXTURE2D_DESC description{};
            description.Width = width;
            description.Height = height;
            description.MipLevels = 1;
            description.ArraySize = 1;
            description.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            description.SampleDesc.Count = 1;
            description.Usage = D3D11_USAGE_STAGING;
            description.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            staging = nullptr;
            check_hresult(device->CreateTexture2D(&description, nullptr, staging.put()));
            stagingWidth = width;
            stagingHeight = height;
        }
        D3D11_BOX region{UINT(x), UINT(y), 0, UINT(x + width), UINT(y + height), 1};
        context->CopySubresourceRegion(staging.get(), 0, 0, 0, 0, source.get(), 0, &region);
        D3D11_MAPPED_SUBRESOURCE view{};
        check_hresult(context->Map(staging.get(), 0, D3D11_MAP_READ, 0, &view));
        auto row = static_cast<unsigned char*>(view.pData);
        for (int line = 0; line < height; ++line) {
            std::memcpy(pixels + (size_t)line * width * 4, row + (size_t)line * view.RowPitch, (size_t)width * 4);
        }
        context->Unmap(staging.get(), 0);
        return S_OK;
    }
};

std::mutex captureLock;
// Explicitly closed by the managed app. Avoid WinRT calls in DLL unload.
WindowStream* active = nullptr;

struct MediaRuntime {
    MediaRuntime() { check_hresult(MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET)); }
    ~MediaRuntime() { MFShutdown(); }
};

struct VideoStream {
    MediaRuntime runtime;
    com_ptr<IMFSourceReader> reader;
    com_ptr<IMFSample> current;
    UINT32 width = 0, height = 0, sourceHeight = 0;
    LONGLONG duration = 0;
    LONGLONG currentTime = -1;
    LONGLONG lastRequest = -1;
    LONG fallbackStride = 0;

    explicit VideoStream(const wchar_t* path) {
        com_ptr<IMFAttributes> attributes;
        check_hresult(MFCreateAttributes(attributes.put(), 1));
        check_hresult(attributes->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE));
        check_hresult(MFCreateSourceReaderFromURL(path, attributes.get(), reader.put()));
        check_hresult(reader->SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, FALSE));
        check_hresult(reader->SetStreamSelection(MF_SOURCE_READER_FIRST_VIDEO_STREAM, TRUE));
        com_ptr<IMFMediaType> type;
        check_hresult(MFCreateMediaType(type.put()));
        check_hresult(type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
        check_hresult(type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32));
        check_hresult(reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, type.get()));
        loadFormat();
        PROPVARIANT property{};
        HRESULT result = reader->GetPresentationAttribute(MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &property);
        if (SUCCEEDED(result) && property.vt == VT_UI8) duration = property.uhVal.QuadPart;
        PropVariantClear(&property);
        if (duration <= 0) throw_hresult(E_INVALIDARG);
    }

    void loadFormat() {
        com_ptr<IMFMediaType> type;
        check_hresult(reader->GetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, type.put()));
        UINT32 newWidth = 0, newHeight = 0;
        check_hresult(MFGetAttributeSize(type.get(), MF_MT_FRAME_SIZE, &newWidth, &newHeight));
        if (!newWidth || !newHeight || newWidth > 8000 || newHeight > 8000) throw_hresult(MF_E_INVALIDMEDIATYPE);
        if (!width) { width = newWidth; height = newHeight; }
        // Some H.264 decoders report the padded surface after the first sample.
        if (newWidth < width || newWidth > width + 32 || newHeight < height || newHeight > height + 32)
            throw_hresult(MF_E_INVALIDMEDIATYPE);
        sourceHeight = newHeight;
        UINT32 stride = 0;
        if (SUCCEEDED(type->GetUINT32(MF_MT_DEFAULT_STRIDE, &stride))) fallbackStride = static_cast<LONG>(stride);
        else check_hresult(MFGetStrideForBitmapInfoHeader(MFVideoFormat_RGB32.Data1, newWidth, &fallbackStride));
    }

    HRESULT read(LONGLONG requestedTime, BYTE* pixels) {
        if (requestedTime < 0 || requestedTime >= duration) return S_FALSE;
        if (requestedTime < lastRequest || requestedTime - lastRequest > 10000000) {
            PROPVARIANT position{};
            position.vt = VT_I8;
            position.hVal.QuadPart = requestedTime;
            check_hresult(reader->SetCurrentPosition(GUID_NULL, position));
            current = nullptr;
            currentTime = -1;
        }
        lastRequest = requestedTime;
        // Bound work for malformed files or videos that do not decode.
        for (int scanned = 0; (!current || currentTime < requestedTime) && scanned < 240; ++scanned) {
            DWORD flags = 0;
            LONGLONG timestamp = 0;
            com_ptr<IMFSample> next;
            check_hresult(reader->ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, nullptr, &flags, &timestamp, next.put()));
            if (flags & MF_SOURCE_READERF_ERROR) return E_FAIL;
            if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) loadFormat();
            if (next) { current = std::move(next); currentTime = timestamp; }
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM) break;
        }
        if (!current || currentTime < requestedTime - 1000000) return S_FALSE;
        com_ptr<IMFMediaBuffer> buffer;
        check_hresult(current->ConvertToContiguousBuffer(buffer.put()));
        if (auto twoD = buffer.try_as<IMF2DBuffer>()) {
            BYTE* start = nullptr;
            LONG pitch = 0;
            check_hresult(twoD->Lock2D(&start, &pitch));
            const HRESULT copied = copyRows(pixels, start, pitch);
            twoD->Unlock2D();
            return copied;
        }
        BYTE* storage = nullptr;
        DWORD length = 0;
        check_hresult(buffer->Lock(&storage, nullptr, &length));
        const size_t absStride = fallbackStride < 0 ? -(long long)fallbackStride : fallbackStride;
        HRESULT copied = E_BOUNDS;
        if (absStride >= width * 4 && length >= absStride * sourceHeight)
            copied = copyRows(pixels, storage + (fallbackStride < 0 ? absStride * (sourceHeight - 1) : 0), fallbackStride);
        buffer->Unlock();
        return copied;
    }

    HRESULT copyRows(BYTE* destination, const BYTE* topRow, LONG pitch) const noexcept {
        if (!topRow || std::abs(pitch) < static_cast<LONG>(width * 4)) return E_BOUNDS;
        for (UINT32 line = 0; line < height; ++line)
            std::memcpy(destination + (size_t)line * width * 4, topRow + (ptrdiff_t)line * pitch, (size_t)width * 4);
        return S_OK;
    }
};
}

extern "C" __declspec(dllexport) HRESULT WINAPI CaptureClient(HWND hwnd, unsigned char* pixels, int width, int height) noexcept {
    std::lock_guard<std::mutex> guard(captureLock);
    Apartment apartment;
    try {
        apartment.check();
        if (!active || active->hwnd != hwnd) {
            delete active;
            active = nullptr;
            active = new WindowStream(hwnd);
        }
        return active->getFrame(pixels, width, height);
    } catch (...) {
        delete active;
        active = nullptr;
        return to_hresult();
    }
}

extern "C" __declspec(dllexport) void WINAPI CloseCapture(HWND hwnd) noexcept {
    std::lock_guard<std::mutex> guard(captureLock);
    Apartment apartment;
    if (active && (!hwnd || active->hwnd == hwnd)) {
        delete active;
        active = nullptr;
    }
}

extern "C" __declspec(dllexport) HRESULT WINAPI OpenVideo(const wchar_t* path, void** instance,
    int* width, int* height, LONGLONG* duration) noexcept {
    Apartment apartment;
    try {
        apartment.check();
        auto video = std::make_unique<VideoStream>(path);
        *width = video->width;
        *height = video->height;
        *duration = video->duration;
        *instance = video.release();
        return S_OK;
    } catch (...) { return to_hresult(); }
}

extern "C" __declspec(dllexport) HRESULT WINAPI ReadVideo(void* instance, LONGLONG position, BYTE* pixels) noexcept {
    Apartment apartment;
    try {
        apartment.check();
        return static_cast<VideoStream*>(instance)->read(position, pixels);
    } catch (...) { return to_hresult(); }
}

extern "C" __declspec(dllexport) void WINAPI CloseVideo(void* instance) noexcept {
    Apartment apartment;
    delete static_cast<VideoStream*>(instance);
}
