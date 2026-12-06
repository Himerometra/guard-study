#include <windows.h>
#include <roapi.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Globalization.h>
#include <winrt/Windows.Graphics.Imaging.h>
#include <winrt/Windows.Media.Ocr.h>
#include <winrt/Windows.Storage.Streams.h>
#include <algorithm>
#include <cstdint>
#include <cstring>

namespace {
using namespace winrt;
using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Globalization;
using namespace winrt::Windows::Graphics::Imaging;
using namespace winrt::Windows::Media::Ocr;
using namespace winrt::Windows::Storage::Streams;

struct WinRtApartment {
    HRESULT status = RoInitialize(RO_INIT_MULTITHREADED);
    ~WinRtApartment() { if (SUCCEEDED(status)) RoUninitialize(); }
};

struct Entry {
    int32_t line, kind, textOffset, textLength;
    float left, top, width, height;
};

struct Results {
    Entry* entries;
    int capacity;
    wchar_t* text;
    int textCapacity;
    int entryCount = 0;
    int textLength = 0;

    void add(int line, int kind, const hstring& content, Rect bounds) {
        int length = static_cast<int>(content.size());
        if (entryCount == capacity || length > textCapacity - textLength)
            throw_hresult(HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER));
        std::memcpy(text + textLength, content.data(), static_cast<size_t>(length) * sizeof(wchar_t));
        entries[entryCount++] = Entry{line, kind, textLength, length, bounds.X, bounds.Y, bounds.Width, bounds.Height};
        textLength += length;
    }
};

OcrEngine getEngine(bool preferLatin) {
    const wchar_t* chinese[] = {L"zh-Hans-CN", L"zh-CN", L"zh-Hans"};
    const wchar_t* english[] = {L"en-US", L"en-GB"};
    auto create = [](const auto& candidates) -> OcrEngine {
        for (auto tag : candidates) {
            auto language = Language(tag);
            if (OcrEngine::IsLanguageSupported(language)) {
                if (auto engine = OcrEngine::TryCreateFromLanguage(language)) return engine;
            }
        }
        return nullptr;
    };
    auto first = preferLatin ? create(english) : create(chinese);
    return first ? first : preferLatin ? create(chinese) : create(english);
}
}

extern "C" __declspec(dllexport) HRESULT __stdcall ReadScreenText(const uint8_t* pixels, int width, int height, int mode,
    Entry* entries, int capacity, wchar_t* text, int textCapacity, wchar_t* language, int languageCapacity, int* count) noexcept {
    if (!pixels || !entries || !text || !language || !count || width <= 0 || height <= 0 || capacity <= 0
        || textCapacity <= 0 || languageCapacity <= 1) return E_INVALIDARG;
    *count = 0;
    language[0] = L'\0';
    WinRtApartment apartment;
    if (FAILED(apartment.status)) return apartment.status;
    try {
        uint32_t maximum = OcrEngine::MaxImageDimension();
        if (static_cast<uint32_t>(width) > maximum || static_cast<uint32_t>(height) > maximum) return E_BOUNDS;
        auto engine = getEngine(mode == 1);
        if (!engine) return S_FALSE;
        auto tag = engine.RecognizerLanguage().LanguageTag();
        int tagLength = std::min(static_cast<int>(tag.size()), languageCapacity - 1);
        std::memcpy(language, tag.data(), static_cast<size_t>(tagLength) * sizeof(wchar_t));
        language[tagLength] = L'\0';
        auto byteCount = static_cast<uint32_t>(width) * static_cast<uint32_t>(height) * 4;
        auto data = Buffer(byteCount);
        data.Length(byteCount);
        std::memcpy(data.data(), pixels, byteCount);
        auto bitmap = SoftwareBitmap::CreateCopyFromBuffer(data, BitmapPixelFormat::Bgra8, width, height, BitmapAlphaMode::Ignore);
        auto recognized = engine.RecognizeAsync(bitmap).get();
        Results results{entries, capacity, text, textCapacity};
        int lineIndex = 0;
        for (auto line : recognized.Lines()) {
            bool hasBounds = false;
            Rect lineBounds{};
            for (auto word : line.Words()) {
                auto bounds = word.BoundingRect();
                results.add(lineIndex, 0, word.Text(), bounds);
                if (!hasBounds) {
                    lineBounds = bounds;
                    hasBounds = true;
                } else {
                    float right = std::max(lineBounds.X + lineBounds.Width, bounds.X + bounds.Width);
                    float bottom = std::max(lineBounds.Y + lineBounds.Height, bounds.Y + bounds.Height);
                    lineBounds.X = std::min(lineBounds.X, bounds.X);
                    lineBounds.Y = std::min(lineBounds.Y, bounds.Y);
                    lineBounds.Width = right - lineBounds.X;
                    lineBounds.Height = bottom - lineBounds.Y;
                }
            }
            if (hasBounds) results.add(lineIndex++, 1, line.Text(), lineBounds);
        }
        *count = results.entryCount;
        return S_OK;
    } catch (...) {
        return to_hresult();
    }
}
