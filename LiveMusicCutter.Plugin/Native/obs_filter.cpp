#include <obs-module.h>
#include <media-io/audio-io.h>
#include <util/bmem.h>
#include <nethost.h>
#include <hostfxr.h>
#include <coreclr_delegates.h>
#include <windows.h>
#include <filesystem>
#include <mutex>
#include <string>
#include <cstring>
#include <cmath>

OBS_DECLARE_MODULE()
MODULE_EXPORT const char *obs_module_description(void) { return "Reference-based live music removal"; }

namespace {
using CreateFn = void *(__cdecl *)(const char *, int, int, char *, int);
using ProcessFn = int (__cdecl *)(void *, float *, float *, int);
using DiagnosticsFn = void (__cdecl *)(void *, char *, int);
using DestroyFn = void (__cdecl *)(void *);
CreateFn managed_create = nullptr;
ProcessFn managed_process = nullptr;
DestroyFn managed_destroy = nullptr;
DiagnosticsFn managed_diagnostics = nullptr;
HMODULE host_library = nullptr;
HMODULE nethost_library = nullptr;

bool initialize_managed()
{
    // OBSと.NETのCRT設定を分離するため、nethostをDLLとして読み込む。
    char *nethost_file = obs_module_file("managed/nethost.dll");
    if (!nethost_file) return false;
    std::filesystem::path nethost_path = std::filesystem::u8path(nethost_file);
    bfree(nethost_file);
    nethost_library = LoadLibraryW(nethost_path.c_str());
    if (!nethost_library) {
        blog(LOG_ERROR, "[LiveMusicCutter] Failed to load nethost.dll: %lu", GetLastError());
        return false;
    }
    auto resolve_host = reinterpret_cast<decltype(&get_hostfxr_path)>(
        GetProcAddress(nethost_library, "get_hostfxr_path"));
    if (!resolve_host) return false;

    char_t host_path[4096];
    size_t length = 4096;
    if (resolve_host(host_path, &length, nullptr) != 0) return false;
    host_library = LoadLibraryW(host_path);
    if (!host_library) return false;
    auto init = reinterpret_cast<hostfxr_initialize_for_runtime_config_fn>(GetProcAddress(host_library, "hostfxr_initialize_for_runtime_config"));
    auto get_delegate = reinterpret_cast<hostfxr_get_runtime_delegate_fn>(GetProcAddress(host_library, "hostfxr_get_runtime_delegate"));
    auto close = reinterpret_cast<hostfxr_close_fn>(GetProcAddress(host_library, "hostfxr_close"));
    if (!init || !get_delegate || !close) return false;

    char *data = obs_module_file("managed");
    if (!data) return false;
    std::filesystem::path directory = std::filesystem::u8path(data);
    bfree(data);
    auto config = directory / L"LiveMusicCutter.Plugin.runtimeconfig.json";
    auto assembly = directory / L"LiveMusicCutter.Plugin.dll";
    hostfxr_handle context = nullptr;
    int rc = init(config.c_str(), nullptr, &context);
    if (rc < 0 || !context) return false;
    void *delegate = nullptr;
    rc = get_delegate(context, hdt_load_assembly_and_get_function_pointer, &delegate);
    close(context);
    if (rc < 0 || !delegate) return false;
    auto load = reinterpret_cast<load_assembly_and_get_function_pointer_fn>(delegate);
    const wchar_t *type = L"LiveMusicCutter.Plugin.NativeBridge, LiveMusicCutter.Plugin";
    void *create = nullptr, *process = nullptr, *destroy = nullptr, *diagnostics = nullptr;
    if (load(assembly.c_str(), type, L"Create", UNMANAGEDCALLERSONLY_METHOD, nullptr, &create) != 0 ||
        load(assembly.c_str(), type, L"Process", UNMANAGEDCALLERSONLY_METHOD, nullptr, &process) != 0 ||
        load(assembly.c_str(), type, L"Destroy", UNMANAGEDCALLERSONLY_METHOD, nullptr, &destroy) != 0 ||
        load(assembly.c_str(), type, L"GetDiagnostics", UNMANAGEDCALLERSONLY_METHOD, nullptr, &diagnostics) != 0) return false;
    managed_create = reinterpret_cast<CreateFn>(create);
    managed_process = reinterpret_cast<ProcessFn>(process);
    managed_destroy = reinterpret_cast<DestroyFn>(destroy);
    managed_diagnostics = reinterpret_cast<DiagnosticsFn>(diagnostics);
    return true;
}

struct Filter {
    std::mutex mutex;
    void *engine = nullptr;
    std::string path;
    int delay = 20;
    bool ai = true;
    bool strong = true;
    bool neural = true;
    unsigned long long input_frames = 0;
    unsigned long long process_errors = 0;
    unsigned long long last_log = 0;
    bool format_logged = false;
    float input_peak = 0.0f;
    float output_peak = 0.0f;
};

const char *name(void *) { return "Live Music Cutter (Experimental)"; }

void defaults(obs_data_t *settings)
{
    obs_data_set_default_int(settings, "delay", 20);
    obs_data_set_default_bool(settings, "ai", true);
    obs_data_set_default_bool(settings, "strong", true);
    obs_data_set_default_bool(settings, "neural", true);
}

obs_properties_t *properties(void *)
{
    auto *props = obs_properties_create();
    obs_properties_add_path(props, "model", "Model folder", OBS_PATH_DIRECTORY, nullptr, nullptr);
    obs_properties_add_int(props, "delay", "Audio delay (seconds)", 10, 60, 5);
    obs_properties_add_bool(props, "ai", "AI match confirmation");
    obs_properties_add_bool(props, "strong", "Strong suppression");
    obs_properties_add_bool(props, "neural", "Neural separation");
    return props;
}

void update(void *data, obs_data_t *settings)
{
    auto *filter = static_cast<Filter *>(data);
    std::string path = obs_data_get_string(settings, "model");
    int delay = static_cast<int>(obs_data_get_int(settings, "delay"));
    bool ai = obs_data_get_bool(settings, "ai");
    bool strong = obs_data_get_bool(settings, "strong");
    bool neural = obs_data_get_bool(settings, "neural");
    if (path == filter->path && delay == filter->delay && ai == filter->ai && strong == filter->strong && neural == filter->neural) return;
    void *next = nullptr;
    char error[16384] = {};
    if (!path.empty()) {
        blog(LOG_INFO, "[LiveMusicCutter] Loading model: %s / delay=%d / ai=%d / strong=%d / neural=%d",
             path.c_str(), delay, static_cast<int>(ai), static_cast<int>(strong), static_cast<int>(neural));
        next = managed_create(path.c_str(), delay, (ai ? 1 : 0) | (strong ? 2 : 0) | (neural ? 4 : 0),
                              error, static_cast<int>(sizeof(error)));
    }
    void *old;
    {
        std::lock_guard<std::mutex> lock(filter->mutex);
        old = filter->engine;
        filter->engine = next;
        filter->input_frames = 0;
        filter->process_errors = 0;
        filter->last_log = 0;
        filter->format_logged = false;
        filter->input_peak = 0.0f;
        filter->output_peak = 0.0f;
        filter->path = path;
        filter->delay = delay;
        filter->ai = ai;
        filter->strong = strong;
        filter->neural = neural;
    }
    if (old) managed_destroy(old);
    if (!next && !path.empty()) {
        blog(LOG_ERROR, "[LiveMusicCutter] Model load failed; audio muted.\n%s", error[0] ? error : "No managed exception details.");
    } else if (next) {
        blog(LOG_INFO, "[LiveMusicCutter] Model loaded successfully.");
    }
}

void *create(obs_data_t *settings, obs_source_t *)
{
    auto *filter = new Filter();
    update(filter, settings);
    return filter;
}

void destroy(void *data)
{
    auto *filter = static_cast<Filter *>(data);
    if (filter->engine) managed_destroy(filter->engine);
    delete filter;
}

void mute_audio(obs_audio_data *audio)
{
    for (size_t channel = 0; channel < MAX_AV_PLANES; channel++)
        if (audio->data[channel]) std::memset(audio->data[channel], 0, audio->frames * sizeof(float));
}

obs_audio_data *filter_audio(void *data, obs_audio_data *audio)
{
    auto *filter = static_cast<Filter *>(data);
    if (!audio) return audio;
    obs_audio_info info{};
    if (!obs_get_audio_info(&info)) return audio;
    std::lock_guard<std::mutex> lock(filter->mutex);
    if (!filter->format_logged) {
        blog(LOG_INFO, "[LiveMusicCutter] Audio callback: rate=%u / speakers=%d / left=%d / right=%d / frames=%u",
             info.samples_per_sec, static_cast<int>(info.speakers), static_cast<int>(audio->data[0] != nullptr),
             static_cast<int>(audio->data[1] != nullptr), audio->frames);
        filter->format_logged = true;
    }
    if (info.samples_per_sec != 48000 || info.speakers != SPEAKERS_STEREO || !audio->data[0] || !audio->data[1]) {
        mute_audio(audio);
        return audio;
    }
    if (!filter->engine) {
        mute_audio(audio);
        return audio;
    }
    // 過去のサンプルを現在のタイムスタンプで返す。映像と他の音声は別途同じ量を遅延させる。
    auto *left = reinterpret_cast<float *>(audio->data[0]);
    auto *right = reinterpret_cast<float *>(audio->data[1]);
    // 5秒ごとに入力と出力のピーク値を記録し、無音の発生箇所を切り分ける。
    for (uint32_t i = 0; i < audio->frames; i++) {
        float l = std::abs(left[i]);
        float r = std::abs(right[i]);
        if (l > filter->input_peak) filter->input_peak = l;
        if (r > filter->input_peak) filter->input_peak = r;
    }
    if (!managed_process(filter->engine, left, right, static_cast<int>(audio->frames)))
        filter->process_errors++;
    filter->input_frames += audio->frames;
    for (uint32_t i = 0; i < audio->frames; i++) {
        float l = std::abs(left[i]);
        float r = std::abs(right[i]);
        if (l > filter->output_peak) filter->output_peak = l;
        if (r > filter->output_peak) filter->output_peak = r;
    }
    unsigned long long now = GetTickCount64();
    if (filter->last_log == 0 || now - filter->last_log >= 5000) {
        char status[8192] = {};
        managed_diagnostics(filter->engine, status, static_cast<int>(sizeof(status)));
        blog(LOG_INFO, "[LiveMusicCutter] Audio: received=%.2fs / in=%.5f / out=%.5f / processErrors=%llu / %s",
             static_cast<double>(filter->input_frames) / 48000.0,
             static_cast<double>(filter->input_peak), static_cast<double>(filter->output_peak),
             filter->process_errors, status);
        filter->last_log = now;
        filter->input_peak = 0.0f;
        filter->output_peak = 0.0f;
    }
    return audio;
}
} // namespace

bool obs_module_load(void)
{
    if (!initialize_managed()) {
        blog(LOG_ERROR, "[LiveMusicCutter] Failed to initialize .NET hosting.");
        return false;
    }
    obs_source_info info{};
    info.id = "live_music_cutter_filter";
    info.type = OBS_SOURCE_TYPE_FILTER;
    info.output_flags = OBS_SOURCE_AUDIO;
    info.get_name = name;
    info.create = create;
    info.destroy = destroy;
    info.get_defaults = defaults;
    info.get_properties = properties;
    info.update = update;
    info.filter_audio = filter_audio;
    obs_register_source(&info);
    return true;
}
