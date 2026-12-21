#include <onnxruntime_cxx_api.h>
#include "limits.hpp"
#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <fcntl.h>
#include <filesystem>
#include <fstream>
#include <io.h>
#include <stdexcept>
#include <string>
#include <unordered_map>
#include <vector>

static bool reply(const std::string &text) {
    uint32_t size = (uint32_t)text.size();
    return fwrite(&size,4,1,stdout)==1 && fwrite(text.data(),1,size,stdout)==size && fflush(stdout)==0;
}

static std::unordered_map<int64_t, std::string> load_tokens(const std::filesystem::path &path) {
    std::ifstream file(path, std::ios::binary);
    if (!file) throw std::runtime_error("Cannot open tokens.txt");
    std::unordered_map<int64_t, std::string> tokens;
    std::string line;
    while (std::getline(file, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        auto split = line.rfind(' ');
        if (split == std::string::npos) throw std::runtime_error("Invalid tokens.txt");
        std::string token = line.substr(0, split);
        for (size_t pos = 0; (pos = token.find("\xe2\x96\x81", pos)) != std::string::npos; ++pos)
            token.replace(pos, 3, " ");
        size_t used = 0;
        auto id = std::stoll(line.substr(split + 1), &used);
        if (used != line.size() - split - 1 || !tokens.emplace(id, token).second)
            throw std::runtime_error("Invalid token ID");
    }
    if (file.bad() || tokens.empty()) throw std::runtime_error("Cannot read tokens.txt");
    return tokens;
}

static std::vector<Ort::Value> run(Ort::Session &session, const char *const *inputs, Ort::Value *values) {
    if (session.GetOutputCount() != 2) throw std::runtime_error("Expected two model outputs");
    Ort::AllocatorWithDefaultOptions allocator;
    auto output0 = session.GetOutputNameAllocated(0, allocator);
    auto output1 = session.GetOutputNameAllocated(1, allocator);
    const char *outputs[] = {output0.get(), output1.get()};
    return session.Run(Ort::RunOptions{nullptr}, inputs, values, 2, outputs, 2);
}

static std::string transcribe(Ort::Session &frontend, Ort::Session &asr,
                              const std::unordered_map<int64_t, std::string> &tokens,
                              const std::vector<int16_t> &pcm) {
    // The upstream frontend accepts at least 320 samples.
    std::vector<float> audio(std::max<size_t>(pcm.size(), 320), 0);
    for (size_t i = 0; i < pcm.size(); ++i) audio[i] = pcm[i] / 32768.f;
    int64_t length = (int64_t)audio.size();
    int64_t audio_shape[] = {1, length};
    int64_t length_shape[] = {1};
    auto memory = Ort::MemoryInfo::CreateCpu(OrtArenaAllocator, OrtMemTypeDefault);
    Ort::Value input[] = {
        Ort::Value::CreateTensor<float>(memory, audio.data(), audio.size(), audio_shape, 2),
        Ort::Value::CreateTensor<int64_t>(memory, &length, 1, length_shape, 1)
    };
    const char *frontend_names[] = {"waveforms", "waveform_lengths"};
    auto features = run(frontend, frontend_names, input);
    const char *asr_names[] = {"features", "feature_lengths"};
    auto output = run(asr, asr_names, features.data());
    auto info = output[0].GetTensorTypeAndShapeInfo();
    auto shape = info.GetShape();
    auto lengths_info = output[1].GetTensorTypeAndShapeInfo();
    if (info.GetElementType() != ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT ||
        lengths_info.GetElementType() != ONNX_TENSOR_ELEMENT_DATA_TYPE_INT64 ||
        lengths_info.GetElementCount() < 1 || shape.size() != 3 ||
        shape[0] != 1 || shape[1] < 0 || shape[2] <= 145)
        throw std::runtime_error("Unexpected ASR output shape or type");
    int64_t frames = output[1].GetTensorData<int64_t>()[0];
    if (frames < 0 || frames > shape[1]) throw std::runtime_error("Invalid encoded length");
    const float *scores = output[0].GetTensorData<float>();
    std::string result;
    int64_t previous = -1;
    for (int64_t frame = 0; frame < frames; ++frame) {
        const float *row = scores + frame * shape[2];
        int64_t id = std::max_element(row, row + shape[2]) - row;
        if (id != previous && id != 145) {
            auto token = tokens.find(id);
            if (token == tokens.end()) throw std::runtime_error("Token ID missing from tokens.txt");
            result += token->second;
        }
        previous = id;
    }
    return result;
}

int wmain(int argc, wchar_t **argv) {
    if (argc != 3 || wcscmp(argv[2], L"cpu") != 0) return 2;
    if(!apply_limits())return 7;
    _setmode(_fileno(stdin), _O_BINARY);
    _setmode(_fileno(stdout), _O_BINARY);
    bool initialized = false;
    try {
        std::filesystem::path model(argv[1]);
        auto tokens = load_tokens(model.parent_path() / L"tokens.txt");
        Ort::Env env(ORT_LOGGING_LEVEL_WARNING, "GigaEngine");
        Ort::SessionOptions options;
        options.SetIntraOpNumThreads(3);
        options.SetInterOpNumThreads(1);
        Ort::Session frontend(env, (model.parent_path() / L"preprocessor.onnx").c_str(), options);
        Ort::Session asr(env, model.c_str(), options);
        initialized = true;
        if (!reply("cpu")) return 5;
        uint32_t n = 0;
        while (fread(&n,4,1,stdin)==1 && n>0 && n<=16000*30) {
            std::vector<int16_t> pcm(n);
            if (fread(pcm.data(),2,n,stdin)!=n) break;
            uint32_t size = 0;
            if (fread(&size,4,1,stdin)!=1 || size>2048) break;
            std::string prompt(size, '\0');
            if (fread(prompt.data(),1,size,stdin)!=size) break;
            if (!reply(transcribe(frontend, asr, tokens, pcm))) break;
        }
        return 0;
    } catch (const std::exception &error) {
        fprintf(stderr, "GigaEngine: %s\n", error.what());
        return initialized ? 6 : 4;
    }
}
