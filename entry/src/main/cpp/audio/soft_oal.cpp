// Minimal OpenAL 1.1 compatible mixer for HarmonyOS.
// The game's managed OpenAlSoundEngine (DllImport "soft_oal") talks to this
// library; it mixes into a stereo S16 stream rendered by OHAudio.

#include <atomic>
#include <cmath>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <dlfcn.h>
#include <mutex>
#include <string>
#include <unordered_map>
#include <vector>

#ifndef M_PI
#define M_PI 3.14159265358979323846
#endif

namespace {

constexpr int OUT_RATE = 48000;
constexpr int OUT_CHANNELS = 2;

constexpr int AL_NO_ERROR = 0;
constexpr int AL_INVALID_NAME = 0xA001;
constexpr int AL_INVALID_ENUM = 0xA002;
constexpr int AL_INVALID_VALUE = 0xA003;

constexpr int AL_INITIAL = 0x1011;
constexpr int AL_PLAYING = 0x1012;
constexpr int AL_PAUSED = 0x1013;
constexpr int AL_STOPPED = 0x1014;

constexpr int AL_SOURCE_RELATIVE = 0x0202;
constexpr int AL_LOOPING = 0x1007;
constexpr int AL_BUFFER = 0x1009;
constexpr int AL_SOURCE_STATE = 0x1010;
constexpr int AL_GAIN = 0x100A;
constexpr int AL_PITCH = 0x1003;
constexpr int AL_POSITION = 0x1004;
constexpr int AL_VELOCITY = 0x1006;
constexpr int AL_ORIENTATION = 0x100F;
constexpr int AL_REFERENCE_DISTANCE = 0x1020;
constexpr int AL_ROLLOFF_FACTOR = 0x1021;
constexpr int AL_MAX_DISTANCE = 0x1023;
constexpr int AL_SAMPLE_OFFSET = 0x1025;
constexpr int AL_METERS_PER_UNIT = 0x20004;

struct Buffer {
    std::vector<uint8_t> data;
    int channels = 0;
    int bits = 0;
    int rate = 0;
};

struct Source {
    bool allocated = false;
    uint32_t buffer = 0;
    float gain = 1.0f;
    float refDistance = 1.0f;
    float rolloff = 1.0f;
    float maxDistance = 1e9f;
    bool looping = false;
    bool relative = false;
    float x = 0, y = 0, z = 0;
    int state = AL_INITIAL;
    double posFrames = 0.0;
};

struct AudioFn {
    int (*create)(void** builder, int type) = nullptr;
    int (*destroy)(void* builder) = nullptr;
    int (*setRate)(void* builder, int32_t rate) = nullptr;
    int (*setChannels)(void* builder, int32_t count) = nullptr;
    int (*setSampleFormat)(void* builder, int32_t format) = nullptr;
    int (*setEncoding)(void* builder, int32_t encoding) = nullptr;
    int (*setUsage)(void* builder, int32_t usage) = nullptr;
    int (*setLatency)(void* builder, int32_t mode) = nullptr;
    int (*setWriteCallback)(void* builder, int (*cb)(void*, void*, void*, int32_t), void* user) = nullptr;
    int (*generate)(void* builder, void** renderer) = nullptr;
    int (*start)(void* renderer) = nullptr;
    int (*stop)(void* renderer) = nullptr;
    int (*release)(void* renderer) = nullptr;
};

std::mutex g_mu;
std::unordered_map<uint32_t, Buffer> g_buffers;
std::unordered_map<uint32_t, Source> g_sources;
uint32_t g_nextSource = 1;
uint32_t g_nextBuffer = 1;
int g_lastError = AL_NO_ERROR;

float g_listenerGain = 1.0f;
float g_listenerX = 0, g_listenerY = 0, g_listenerZ = 0;
float g_rightX = 1, g_rightY = 0, g_rightZ = 0;
float g_metersPerUnit = 1.0f;

AudioFn g_audio;
void* g_ohaudio = nullptr;
void* g_renderer = nullptr;
bool g_outputTried = false;
bool g_outputRunning = false;
std::atomic<int> g_bufferCount{0};

std::mutex g_statusMu;
std::string g_status;
constexpr size_t STATUS_MAX = 4096;

void AudioLog(const char* fmt, ...) {
    char buf[512];
    va_list args;
    va_start(args, fmt);
    vsnprintf(buf, sizeof(buf), fmt, args);
    va_end(args);

    fprintf(stderr, "audio: %s\n", buf);

    std::lock_guard<std::mutex> lock(g_statusMu);
    g_status.append("audio: ");
    g_status.append(buf);
    g_status.push_back('\n');
    if (g_status.size() > STATUS_MAX) {
        g_status.erase(0, g_status.size() - STATUS_MAX);
        size_t nl = g_status.find('\n');
        if (nl != std::string::npos)
            g_status.erase(0, nl + 1);
    }
}

void SetError(int error) {
    if (g_lastError == AL_NO_ERROR)
        g_lastError = error;
}

void MixInto(int16_t* out, int frames) {
    static thread_local std::vector<int32_t> acc;
    acc.assign(static_cast<size_t>(frames) * 2, 0);

    {
        std::lock_guard<std::mutex> lock(g_mu);

        for (auto& entry : g_sources) {
            Source& s = entry.second;
            if (!s.allocated || s.state != AL_PLAYING || s.buffer == 0)
                continue;

            auto bufferIt = g_buffers.find(s.buffer);
            if (bufferIt == g_buffers.end())
                continue;

            const Buffer& b = bufferIt->second;
            if (b.rate <= 0 || b.channels <= 0 || b.bits == 0 || b.data.empty())
                continue;

            const int bytesPerSample = b.bits / 8;
            const int frameBytes = bytesPerSample * b.channels;
            const uint64_t frameCount = b.data.size() / frameBytes;
            if (frameCount == 0) {
                if (!s.looping)
                    s.state = AL_STOPPED;
                continue;
            }

            float dgain = 1.0f;
            float panL = 1.0f, panR = 1.0f;
            if (!s.relative) {
                const float rx = s.x - g_listenerX;
                const float ry = s.y - g_listenerY;
                const float rz = s.z - g_listenerZ;
                const float dist = std::sqrt(rx * rx + ry * ry + rz * rz);
                float d = dist;
                if (d > s.refDistance) {
                    if (s.maxDistance > s.refDistance && d > s.maxDistance)
                        d = s.maxDistance;
                    dgain = s.refDistance / (s.refDistance + s.rolloff * (d - s.refDistance));
                }

                float lateral = 0.0f;
                if (dist > 1e-3f)
                    lateral = (rx * g_rightX + ry * g_rightY + rz * g_rightZ) / dist;
                if (lateral > 1.0f) lateral = 1.0f;
                if (lateral < -1.0f) lateral = -1.0f;
                panL = lateral > 0.0f ? 1.0f - lateral : 1.0f;
                panR = lateral < 0.0f ? 1.0f + lateral : 1.0f;
            }

            const float gainL = s.gain * dgain * panL * g_listenerGain;
            const float gainR = s.gain * dgain * panR * g_listenerGain;
            const double step = static_cast<double>(b.rate) / OUT_RATE;

            for (int i = 0; i < frames; i++) {
                if (s.state != AL_PLAYING)
                    break;
                if (s.posFrames >= static_cast<double>(frameCount)) {
                    if (s.looping) {
                        s.posFrames = std::fmod(s.posFrames, static_cast<double>(frameCount));
                    } else {
                        s.state = AL_STOPPED;
                        s.posFrames = static_cast<double>(frameCount);
                        break;
                    }
                }

                uint64_t i0 = static_cast<uint64_t>(s.posFrames);
                if (i0 >= frameCount)
                    i0 = frameCount - 1;
                uint64_t i1 = i0 + 1;
                if (i1 >= frameCount)
                    i1 = s.looping ? 0 : frameCount - 1;
                const float frac = static_cast<float>(s.posFrames - static_cast<double>(i0));

                auto readSample = [&](uint64_t frame, int channel) -> float {
                    const uint8_t* p = b.data.data() + frame * frameBytes + channel * bytesPerSample;
                    if (b.bits == 8)
                        return (static_cast<int>(p[0]) - 128) / 128.0f;
                    int16_t v;
                    std::memcpy(&v, p, sizeof(v));
                    return v / 32768.0f;
                };

                float l, r;
                if (b.channels == 1) {
                    const float a = readSample(i0, 0);
                    const float c = readSample(i1, 0);
                    l = a + (c - a) * frac;
                    r = l;
                } else {
                    const float la = readSample(i0, 0);
                    const float lc = readSample(i1, 0);
                    const float ra = readSample(i0, 1);
                    const float rc = readSample(i1, 1);
                    l = la + (lc - la) * frac;
                    r = ra + (rc - ra) * frac;
                }

                acc[static_cast<size_t>(i) * 2] += static_cast<int32_t>(l * gainL * 32768.0f);
                acc[static_cast<size_t>(i) * 2 + 1] += static_cast<int32_t>(r * gainR * 32768.0f);

                s.posFrames += step;
            }
        }
    }

    for (int i = 0; i < frames * 2; i++) {
        int32_t v = acc[i];
        if (v > 32767) v = 32767;
        if (v < -32768) v = -32768;
        out[i] = static_cast<int16_t>(v);
    }
}

int WriteCallback(void* renderer, void* userData, void* audioData, int32_t audioDataSize) {
    (void)renderer;
    (void)userData;
    const int frames = audioDataSize / (sizeof(int16_t) * OUT_CHANNELS);
    if (frames <= 0)
        return 0;
    MixInto(static_cast<int16_t*>(audioData), frames);
    return 0;
}

void StopOutput() {
    if (g_renderer != nullptr && g_audio.stop != nullptr)
        g_audio.stop(g_renderer);
    if (g_renderer != nullptr && g_audio.release != nullptr)
        g_audio.release(g_renderer);
    g_renderer = nullptr;
    g_outputRunning = false;
    // Allow a later engine instance (e.g. after a mod restart) to bring audio back up.
    g_outputTried = false;
}

void EnsureOutput() {
    if (g_outputTried)
        return;
    g_outputTried = true;

    g_ohaudio = dlopen("libohaudio.so", RTLD_NOW | RTLD_LOCAL);
    if (g_ohaudio == nullptr) {
        AudioLog("libohaudio unavailable: %s; running silent", dlerror());
        return;
    }

    auto load = [&](const char* name) { return dlsym(g_ohaudio, name); };
    g_audio.create = reinterpret_cast<decltype(g_audio.create)>(load("OH_AudioStreamBuilder_Create"));
    g_audio.destroy = reinterpret_cast<decltype(g_audio.destroy)>(load("OH_AudioStreamBuilder_Destroy"));
    g_audio.setRate = reinterpret_cast<decltype(g_audio.setRate)>(load("OH_AudioStreamBuilder_SetSamplingRate"));
    g_audio.setChannels = reinterpret_cast<decltype(g_audio.setChannels)>(load("OH_AudioStreamBuilder_SetChannelCount"));
    g_audio.setSampleFormat = reinterpret_cast<decltype(g_audio.setSampleFormat)>(load("OH_AudioStreamBuilder_SetSampleFormat"));
    g_audio.setEncoding = reinterpret_cast<decltype(g_audio.setEncoding)>(load("OH_AudioStreamBuilder_SetEncodingType"));
    g_audio.setUsage = reinterpret_cast<decltype(g_audio.setUsage)>(load("OH_AudioStreamBuilder_SetRendererInfo"));
    g_audio.setLatency = reinterpret_cast<decltype(g_audio.setLatency)>(load("OH_AudioStreamBuilder_SetLatencyMode"));
    g_audio.setWriteCallback = reinterpret_cast<decltype(g_audio.setWriteCallback)>(load("OH_AudioStreamBuilder_SetRendererWriteDataCallback"));
    g_audio.generate = reinterpret_cast<decltype(g_audio.generate)>(load("OH_AudioStreamBuilder_GenerateRenderer"));
    g_audio.start = reinterpret_cast<decltype(g_audio.start)>(load("OH_AudioRenderer_Start"));
    g_audio.stop = reinterpret_cast<decltype(g_audio.stop)>(load("OH_AudioRenderer_Stop"));
    g_audio.release = reinterpret_cast<decltype(g_audio.release)>(load("OH_AudioRenderer_Release"));

    if (g_audio.create == nullptr || g_audio.generate == nullptr || g_audio.start == nullptr ||
        g_audio.setWriteCallback == nullptr) {
        AudioLog("libohaudio missing required symbols; running silent");
        return;
    }

    void* builder = nullptr;
    if (g_audio.create(&builder, 1 /* AUDIOSTREAM_TYPE_RENDERER */) != 0 || builder == nullptr) {
        AudioLog("audio stream builder create failed");
        return;
    }

    g_audio.setRate(builder, OUT_RATE);
    g_audio.setChannels(builder, OUT_CHANNELS);
    g_audio.setSampleFormat(builder, 1 /* AUDIOSTREAM_SAMPLE_S16LE */);
    if (g_audio.setEncoding) g_audio.setEncoding(builder, 0 /* RAW */);
    if (g_audio.setUsage) g_audio.setUsage(builder, 11 /* AUDIOSTREAM_USAGE_GAME */);
    if (g_audio.setLatency) g_audio.setLatency(builder, 0 /* NORMAL */);
    g_audio.setWriteCallback(builder, WriteCallback, nullptr);

    if (g_audio.generate(builder, &g_renderer) != 0 || g_renderer == nullptr) {
        AudioLog("audio renderer create failed");
        g_audio.destroy(builder);
        return;
    }
    if (g_audio.destroy)
        g_audio.destroy(builder);

    const int rc = g_audio.start(g_renderer);
    if (rc != 0) {
        AudioLog("audio renderer start rc=%d; running silent", rc);
        if (g_audio.release) g_audio.release(g_renderer);
        g_renderer = nullptr;
        return;
    }

    g_outputRunning = true;
    AudioLog("renderer started %dHz stereo16 via OHAudio", OUT_RATE);
}

} // namespace

extern "C" const char* OhosAudioStatusText() {
    static std::string copy;
    std::lock_guard<std::mutex> lock(g_statusMu);
    copy = g_status;
    return copy.c_str();
}

extern "C" int alGetError() {
    const int error = g_lastError;
    g_lastError = AL_NO_ERROR;
    return error;
}

extern "C" void alGenSources(int count, uint32_t* sources) {
    if (count <= 0 || sources == nullptr) {
        SetError(AL_INVALID_VALUE);
        return;
    }
    std::lock_guard<std::mutex> lock(g_mu);
    for (int i = 0; i < count; i++) {
        const uint32_t id = g_nextSource++;
        g_sources[id] = Source();
        g_sources[id].allocated = true;
        sources[i] = id;
    }
}

extern "C" void alDeleteSources(int count, const uint32_t* sources) {
    if (count <= 0 || sources == nullptr)
        return;
    std::lock_guard<std::mutex> lock(g_mu);
    for (int i = 0; i < count; i++)
        g_sources.erase(sources[i]);
}

extern "C" void alGenBuffers(int count, uint32_t* buffers) {
    if (count <= 0 || buffers == nullptr) {
        SetError(AL_INVALID_VALUE);
        return;
    }
    std::lock_guard<std::mutex> lock(g_mu);
    for (int i = 0; i < count; i++) {
        const uint32_t id = g_nextBuffer++;
        g_buffers[id] = Buffer();
        buffers[i] = id;
    }
}

extern "C" void alDeleteBuffers(int count, const uint32_t* buffers) {
    if (count <= 0 || buffers == nullptr)
        return;
    std::lock_guard<std::mutex> lock(g_mu);
    for (int i = 0; i < count; i++) {
        g_buffers.erase(buffers[i]);
        for (auto& entry : g_sources)
            if (entry.second.buffer == buffers[i])
                entry.second.buffer = 0;
    }
}

extern "C" void alBufferData(uint32_t buffer, int format, const uint8_t* data, int size, int rate) {
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_buffers.find(buffer);
    if (it == g_buffers.end()) {
        SetError(AL_INVALID_NAME);
        return;
    }
    Buffer& b = it->second;
    switch (format) {
        case 0x1100: b.channels = 1; b.bits = 8; break;   // AL_FORMAT_MONO8
        case 0x1101: b.channels = 1; b.bits = 16; break;  // AL_FORMAT_MONO16
        case 0x1102: b.channels = 2; b.bits = 8; break;   // AL_FORMAT_STEREO8
        case 0x1103: b.channels = 2; b.bits = 16; break;  // AL_FORMAT_STEREO16
        default:
            SetError(AL_INVALID_ENUM);
            return;
    }
    b.rate = rate;
    b.data.assign(data, data + (size > 0 ? size : 0));
    const int n = ++g_bufferCount;
    const bool large = size >= 512 * 1024;
    if (n <= 3 || n % 100 == 0 || large)
        AudioLog("buffer #%d %dHz %dch %dbit %d bytes%s", n, rate, b.channels, b.bits, size,
            large ? " (large)" : "");
}

extern "C" void alSourcei(uint32_t source, int param, int value) {
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_sources.find(source);
    if (it == g_sources.end()) {
        SetError(AL_INVALID_NAME);
        return;
    }
    Source& s = it->second;
    switch (param) {
        case AL_BUFFER:
            s.buffer = value > 0 ? static_cast<uint32_t>(value) : 0;
            s.posFrames = 0.0;
            break;
        case AL_LOOPING:
            s.looping = value != 0;
            break;
        case AL_SOURCE_RELATIVE:
            s.relative = value != 0;
            break;
        default:
            SetError(AL_INVALID_ENUM);
            break;
    }
}

extern "C" void alSourcef(uint32_t source, int param, float value) {
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_sources.find(source);
    if (it == g_sources.end()) {
        SetError(AL_INVALID_NAME);
        return;
    }
    Source& s = it->second;
    switch (param) {
        case AL_GAIN: s.gain = value; break;
        case AL_PITCH: break;
        case AL_REFERENCE_DISTANCE: s.refDistance = value; break;
        case AL_ROLLOFF_FACTOR: s.rolloff = value; break;
        case AL_MAX_DISTANCE: s.maxDistance = value; break;
        default: SetError(AL_INVALID_ENUM); break;
    }
}

extern "C" void alSource3f(uint32_t source, int param, float x, float y, float z) {
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_sources.find(source);
    if (it == g_sources.end()) {
        SetError(AL_INVALID_NAME);
        return;
    }
    if (param == AL_POSITION) {
        it->second.x = x;
        it->second.y = y;
        it->second.z = z;
    } else if (param != AL_VELOCITY) {
        SetError(AL_INVALID_ENUM);
    }
}

extern "C" void alGetSourcei(uint32_t source, int param, int* value) {
    if (value == nullptr)
        return;
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_sources.find(source);
    if (it == g_sources.end()) {
        SetError(AL_INVALID_NAME);
        *value = 0;
        return;
    }
    const Source& s = it->second;
    switch (param) {
        case AL_SOURCE_STATE: *value = s.state; break;
        case AL_SAMPLE_OFFSET: *value = static_cast<int>(s.posFrames); break;
        default:
            SetError(AL_INVALID_ENUM);
            *value = 0;
            break;
    }
}

extern "C" void alGetSourcef(uint32_t source, int param, float* value) {
    if (value == nullptr)
        return;
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_sources.find(source);
    if (it == g_sources.end()) {
        SetError(AL_INVALID_NAME);
        *value = 0;
        return;
    }
    if (param == AL_GAIN)
        *value = it->second.gain;
    else {
        SetError(AL_INVALID_ENUM);
        *value = 0;
    }
}

extern "C" void alSourcePlay(uint32_t source) {
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_sources.find(source);
    if (it == g_sources.end()) {
        SetError(AL_INVALID_NAME);
        return;
    }
    Source& s = it->second;
    if (s.state != AL_PAUSED) {
        auto bufferIt = g_buffers.find(s.buffer);
        if (s.buffer != 0 && bufferIt != g_buffers.end()) {
            const Buffer& b = bufferIt->second;
            const int frameBytes = (b.bits / 8) * b.channels;
            const uint64_t frames = frameBytes > 0 ? b.data.size() / frameBytes : 0;
            if (s.posFrames >= static_cast<double>(frames))
                s.posFrames = 0.0;
            if (b.data.size() >= 512 * 1024)
                AudioLog("play source=%u buffer=%u %dHz %dch %dbit %llu frames from %.0f",
                    source, s.buffer, b.rate, b.channels, b.bits,
                    static_cast<unsigned long long>(frames), s.posFrames);
        }
    }
    s.state = AL_PLAYING;
}

extern "C" void alSourceStop(uint32_t source) {
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_sources.find(source);
    if (it == g_sources.end()) {
        SetError(AL_INVALID_NAME);
        return;
    }
    Source& s = it->second;

    // Match OpenAL Soft: stopping a source that never started leaves it in
    // AL_INITIAL. The async music loader relies on this to tell a normal load
    // (INITIAL -> play) apart from a pause during loading (STOPPED -> rewind).
    if (s.state == AL_PLAYING || s.state == AL_PAUSED) {
        s.state = AL_STOPPED;
        s.posFrames = 0.0;
    }
}

extern "C" void alSourcePause(uint32_t source) {
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_sources.find(source);
    if (it == g_sources.end()) {
        SetError(AL_INVALID_NAME);
        return;
    }
    if (it->second.state == AL_PLAYING)
        it->second.state = AL_PAUSED;
}

extern "C" void alSourceRewind(uint32_t source) {
    std::lock_guard<std::mutex> lock(g_mu);
    auto it = g_sources.find(source);
    if (it == g_sources.end()) {
        SetError(AL_INVALID_NAME);
        return;
    }
    it->second.state = AL_INITIAL;
    it->second.posFrames = 0.0;
}

extern "C" void alListenerf(int param, float value) {
    std::lock_guard<std::mutex> lock(g_mu);
    if (param == AL_GAIN)
        g_listenerGain = value;
    else if (param == AL_METERS_PER_UNIT)
        g_metersPerUnit = value;
}

extern "C" void alListener3f(int param, float x, float y, float z) {
    std::lock_guard<std::mutex> lock(g_mu);
    if (param == AL_POSITION) {
        g_listenerX = x;
        g_listenerY = y;
        g_listenerZ = z;
    }
}

extern "C" void alListenerfv(int param, const float* values) {
    if (values == nullptr)
        return;
    std::lock_guard<std::mutex> lock(g_mu);
    if (param != AL_ORIENTATION)
        return;

    const float atx = values[0], aty = values[1], atz = values[2];
    const float upx = values[3], upy = values[4], upz = values[5];
    float rx = aty * upz - atz * upy;
    float ry = atz * upx - atx * upz;
    float rz = atx * upy - aty * upx;
    const float len = std::sqrt(rx * rx + ry * ry + rz * rz);
    if (len > 1e-6f) {
        g_rightX = rx / len;
        g_rightY = ry / len;
        g_rightZ = rz / len;
    } else {
        g_rightX = 1;
        g_rightY = 0;
        g_rightZ = 0;
    }
}

extern "C" void* alcOpenDevice(const char* name) {
    (void)name;
    EnsureOutput();
    return reinterpret_cast<void*>(1);
}

extern "C" void alcCloseDevice(void* device) {
    (void)device;
    // Do not hold g_mu: stopping the renderer waits for the write callback,
    // which takes g_mu itself.
    StopOutput();
}

extern "C" void* alcCreateContext(void* device, const int* attributes) {
    (void)device;
    (void)attributes;
    return reinterpret_cast<void*>(2);
}

extern "C" int alcMakeContextCurrent(void* context) {
    if (context != nullptr)
        EnsureOutput();
    return 1;
}

extern "C" void alcDestroyContext(void* context) {
    (void)context;
    StopOutput();
}

extern "C" int alcIsExtensionPresent(void* device, const char* name) {
    (void)device;
    (void)name;
    return 0;
}

extern "C" const char* alcGetString(void* device, int param) {
    (void)device;
    (void)param;
    // Device list format is a null-terminated list ended by a second null.
    static const char emptyList[2] = { '\0', '\0' };
    return emptyList;
}