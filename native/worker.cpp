#include "whisper.h"
#include "parakeet.h"
#define NOMINMAX
#include <windows.h>
#include "limits.hpp"
#include <algorithm>
#include <cstdio>
#include <cstdint>
#include <cstring>
#include <fcntl.h>
#include <io.h>
#include <string>
#include <vector>
#include <thread>

// Private pipe: sample count + PCM16, then a length-prefixed UTF-8 prompt.
static bool reply(const std::string &text) {
    uint32_t size = (uint32_t) text.size();
    return fwrite(&size,4,1,stdout)==1 && fwrite(text.data(),1,size,stdout)==size && fflush(stdout)==0;
}

int main(int argc, char **argv) {
    if (argc != 3) return 2;
    if(!apply_limits())return 7;
    _setmode(_fileno(stdin),_O_BINARY);
    _setmode(_fileno(stdout),_O_BINARY);
    ggml_backend_load_all();
    const bool gpu = strcmp(argv[2],"cuda")==0;
    if (gpu && !ggml_backend_dev_by_type(GGML_BACKEND_DEVICE_TYPE_GPU)) return 3;
    const bool is_parakeet = strstr(argv[1],"ggml-parakeet-") != nullptr;
    HMODULE library = nullptr;
#define PARAKEET_FUNCTION(name) decltype(&name) p_##name = nullptr
    PARAKEET_FUNCTION(parakeet_context_default_params);
    PARAKEET_FUNCTION(parakeet_init_from_file_with_params);
    PARAKEET_FUNCTION(parakeet_full_default_params);
    PARAKEET_FUNCTION(parakeet_full);
    PARAKEET_FUNCTION(parakeet_full_n_segments);
    PARAKEET_FUNCTION(parakeet_full_get_segment_text);
    PARAKEET_FUNCTION(parakeet_free);
#undef PARAKEET_FUNCTION
    parakeet_context *parakeet = nullptr;
    parakeet_full_params pp{};
    if (is_parakeet) {
        library = LoadLibraryExW(L"parakeet.dll", nullptr, LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        if (!library) return 4;
#define LOAD_PARAKEET(name) p_##name = reinterpret_cast<decltype(p_##name)>(GetProcAddress(library, #name)); if (!p_##name) return 4
        LOAD_PARAKEET(parakeet_context_default_params);
        LOAD_PARAKEET(parakeet_init_from_file_with_params);
        LOAD_PARAKEET(parakeet_full_default_params);
        LOAD_PARAKEET(parakeet_full);
        LOAD_PARAKEET(parakeet_full_n_segments);
        LOAD_PARAKEET(parakeet_full_get_segment_text);
        LOAD_PARAKEET(parakeet_free);
#undef LOAD_PARAKEET
        auto params = p_parakeet_context_default_params();
        params.use_gpu = gpu;
        parakeet = p_parakeet_init_from_file_with_params(argv[1], params);
        if (!parakeet) return 4;
        pp = p_parakeet_full_default_params(PARAKEET_SAMPLING_GREEDY);
        pp.n_threads = std::clamp((int)std::thread::hardware_concurrency()/2,1,6);
        pp.no_context = true;
    }
    auto options=whisper_context_default_params();
    options.use_gpu=gpu;
    auto *ctx=is_parakeet ? nullptr : whisper_init_from_file_with_params(argv[1],options);
    if (!is_parakeet && !ctx) return 4;
    auto p=whisper_full_default_params(WHISPER_SAMPLING_BEAM_SEARCH);
    p.language="ru";
    p.n_threads=std::clamp((int)std::thread::hardware_concurrency()/2,1,6);
    p.no_context=true;
    p.single_segment=false;
    p.no_timestamps=false;
    p.print_progress=p.print_realtime=p.print_special=p.print_timestamps=false;
    p.temperature_inc=0;
    if (!reply(gpu?"cuda":"cpu")) return 5;
    uint32_t n=0;
    while (fread(&n,4,1,stdin)==1) {
        const bool full_window=(n & 0x80000000u)!=0;
        n &= 0x7fffffffu;
        if(n==0 || n>16000*30)break;
        std::vector<int16_t> pcm(n);
        if (fread(pcm.data(),2,n,stdin)!=n) break;
        uint32_t size=0;
        if(fread(&size,4,1,stdin)!=1 || size>2048)break;
        std::string prompt(size,'\0');
        if(fread(prompt.data(),1,size,stdin)!=size)break;
        p.initial_prompt=prompt.empty()?nullptr:prompt.c_str();
        std::vector<float> audio(std::max(n,16000u),0);
        for (size_t i=0;i<n;++i) audio[i]=pcm[i]/32768.f;
        std::string result;
        if (is_parakeet) {
            if (p_parakeet_full(parakeet,pp,audio.data(),(int)n)!=0) return 6;
            for (int i=0;i<p_parakeet_full_n_segments(parakeet);i++)
                result+=p_parakeet_full_get_segment_text(parakeet,i);
        } else {
            p.audio_ctx=gpu||full_window?0:std::clamp((int)(n/320)+300,512,1500);
            if (whisper_full(ctx,p,audio.data(),(int)audio.size())!=0) return 6;
            for(int i=0;i<whisper_full_n_segments(ctx);i++)
                if(whisper_full_get_segment_no_speech_prob(ctx,i)<0.8f)
                    result+=whisper_full_get_segment_text(ctx,i);
        }
        if(!reply(result)) break;
    }
    if (parakeet) p_parakeet_free(parakeet);
    if (library) FreeLibrary(library);
    if (ctx) whisper_free(ctx);
    return 0;
}
