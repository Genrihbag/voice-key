# VoiceKey Native — сборка и установка

Версия установщика: **0.1.3**. Для Windows x64; нужны .NET Framework 4.8 и Microsoft Visual C++ Redistributable x64. Установщик работает без повышения прав. Он не загружает ускорители, SDK или модели автоматически. При выборе обычного Whisper-движка приложение по запросу получает его и выбранную модель; локальная диктовка после загрузки работает без сети.

Для [GigaAM v4 CTC INT8](https://huggingface.co/ai-babai/gigaam-v4-onnx/tree/v0.3.1/ctc-e2e) программа загружает модель и ONNX Runtime по нажатию «Скачать». Этот вариант использует CPU. Ускорение NVIDIA для Whisper и Parakeet загружается отдельной кнопкой. Движок стартует при диктовке и выгружается через 30 секунд простоя.

## Установка и данные

Запустите `out/VoiceKey-Setup.exe`. Программа устанавливается в `%LOCALAPPDATA%\Programs\VoiceKey`; модели, движок, словари и настройки хранятся отдельно в `%LOCALAPPDATA%\VoiceKeyNative`. При ручном обновлении закройте VoiceKey. При обновлении из приложения оно закроется и запустится автоматически. Удаление программы по умолчанию сохраняет пользовательские данные; их удаление предлагается отдельным подтверждением. Тихое удаление сохраняет их.

## Загрузки и ограничения

- Whisper-модели: [Hugging Face, ggerganov/whisper.cpp](https://huggingface.co/ggerganov/whisper.cpp); экспериментальные Parakeet-модели — [ggml-org/parakeet-GGUF](https://huggingface.co/ggml-org/parakeet-GGUF).
- Движок Whisper и CPU/CUDA runtime: [релиз whisper.cpp b5907](https://github.com/ggml-org/whisper.cpp/releases/tag/b5907). CUDA-вариант предназначен для совместимой NVIDIA GPU; при выборе авто приложение может перейти на CPU. Доступность видеопамяти и драйвера влияет на запуск и скорость.
- В каталоге доступны **134 категории Викисловаря и IT**. Словарь загружается только по клику на его карточке. Источники: [Викисловарь](https://ru.wiktionary.org/) и [IT-словарь ustno](https://github.com/D3EATHWISH/ustno).

Размеры моделей — от 32 МБ до 3,1 ГБ; CUDA — около 736 МБ. Для CPU на слабом ПК начните с GigaAM или Whisper Base. Вариант модели выбирается внутри раскрытой карточки. Оценки памяти приблизительные.

## Сборка из исходников

Из каталога `native` в PowerShell:

1. Установите Visual Studio Build Tools с компонентом **Desktop development with C++** (MSVC x64) и .NET Framework 4.8 Developer Pack.
2. Получите NSIS 3.11 с [официальной страницы загрузок](https://nsis.sourceforge.io/Download) и распакуйте в `native/tools/nsis-3.11` (либо используйте уже имеющуюся там копию).
3. Скачайте [Microsoft ONNX Runtime 1.23.2 Windows x64 SDK ZIP](https://github.com/microsoft/onnxruntime/releases/download/v1.23.2/onnxruntime-win-x64-1.23.2.zip), проверьте SHA-256 `0b38df9af21834e41e73d602d90db5cb06dbd1ca618948b8f1d66d607ac9f3cd`, распакуйте в `native/sandbox/ort/onnxruntime-win-x64-1.23.2` либо задайте `ORT_ROOT` на распакованный каталог.
4. Соберите приложение и установщик:

   ```powershell
   .\build.ps1 -Package
   ```

Готовый установщик появится в `out/VoiceKey-Setup.exe`. Он содержит клиент и два адаптера, без DLL движков и весов моделей.
