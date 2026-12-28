# VoiceKey Native — сборка и установка

Версия установщика: **0.1.10**. Для Windows x64; нужны .NET Framework 4.8 и Microsoft Visual C++ Redistributable x64. Установщик работает без повышения прав. Модели и ускорители скачиваются по запросу.

Для [GigaAM v4 CTC INT8](https://huggingface.co/ai-babai/gigaam-v4-onnx/tree/v0.3.1/ctc-e2e) программа загружает модель и ONNX Runtime по нажатию «Скачать». Этот вариант использует CPU. Ускорение NVIDIA для Whisper и Parakeet загружается отдельной кнопкой. Движок стартует при диктовке. Срок выгрузки при простое настраивается, по умолчанию — 30 секунд.

## Установка и данные

Запустите `out/VoiceKey-Setup.exe`. Программа устанавливается в `%LOCALAPPDATA%\Programs\VoiceKey`; модели, движок, словари и настройки хранятся отдельно в `%LOCALAPPDATA%\VoiceKeyNative`. При ручном обновлении закройте VoiceKey. При обновлении из приложения оно закроется и запустится автоматически. Удаление программы по умолчанию сохраняет пользовательские данные; их удаление предлагается отдельным подтверждением. Тихое удаление сохраняет их.

## Загрузки и ограничения

- Whisper-модели: [Hugging Face, ggerganov/whisper.cpp](https://huggingface.co/ggerganov/whisper.cpp); экспериментальные Parakeet-модели — [ggml-org/parakeet-GGUF](https://huggingface.co/ggml-org/parakeet-GGUF).
- Движок Whisper и CPU/CUDA runtime: [релиз whisper.cpp b5907](https://github.com/ggml-org/whisper.cpp/releases/tag/b5907). CUDA-вариант предназначен для совместимой NVIDIA GPU; при выборе авто приложение может перейти на CPU. Доступность видеопамяти и драйвера влияет на запуск и скорость.
- В каталоге доступны **134 категории Викисловаря и IT**. Словарь загружается только по клику на его карточке. Источники: [Викисловарь](https://ru.wiktionary.org/) и [IT-словарь ustno](https://github.com/D3EATHWISH/ustno).

Размеры моделей — от 32 МБ до 3,1 ГБ; CUDA — около 736 МБ. Для CPU на слабом ПК начните с GigaAM или Whisper Base. Вариант модели выбирается внутри раскрытой карточки. Оценки памяти приблизительные.

## Сборка из исходников

Из каталога `native` в PowerShell:

1. Установите Visual Studio Build Tools с компонентом **Desktop development with C++** (MSVC x64), .NET Framework 4.8 Developer Pack, Git и Rust stable x64 MSVC (`rustc` в PATH или полный путь к `rustc.exe` в `RUSTC`). `tiny.ps1` загружает исходники TinyASR зафиксированной ревизии без моделей и сверяет их с деревом Git.
2. Получите NSIS 3.11 с [официальной страницы загрузок](https://nsis.sourceforge.io/Download) и распакуйте в `native/tools/nsis-3.11` (либо используйте уже имеющуюся там копию).
3. Скачайте [Microsoft ONNX Runtime 1.23.2 Windows x64 SDK ZIP](https://github.com/microsoft/onnxruntime/releases/download/v1.23.2/onnxruntime-win-x64-1.23.2.zip), проверьте SHA-256 `0b38df9af21834e41e73d602d90db5cb06dbd1ca618948b8f1d66d607ac9f3cd`, распакуйте в `native/sandbox/ort/onnxruntime-win-x64-1.23.2` либо задайте `ORT_ROOT` на распакованный каталог.
4. Соберите приложение и установщик:

   ```powershell
   .\build.ps1 -Package
   ```

Готовый установщик появится в `out/VoiceKey-Setup.exe`. Он содержит клиент, адаптеры Whisper и GigaAM и отдельный процесс TinyEngine, без DLL движков и весов моделей. Для импортируемых файлов проверяется SHA-256 из Hugging Face LFS либо Git blob ID из GitHub. Новые веса скачиваются отдельно от обновлений исполняемого кода.

## CI и релизы

GitHub Actions запускает проверки при push владельца в `main` и вручную на этой ветке. Используется отдельный Windows x64 runner с меткой `voicekey-local`. Не запускайте на нём задания из недоверенных веток или PR.

`VOICEKEY_CI_ROOT` указывает на каталог вне checkout: `nsis-3.11`, `onnxruntime-win-x64-1.23.2`, `ffmpeg-9.1-essentials_build.zip` и `sandbox` с тестовыми движками и моделями. Синтетическая запись `native/benchmark.wav` общая для приложения и CI. Не используйте каталог установленного приложения. Для тестов нужен Python 3, для проверки сборки — Microsoft Defender, для публикации — GitHub CLI.

Для релиза добавьте `releases/<версия>.md` и начните сообщение коммита с `release: v<версия>` либо выберите `release` при ручном запуске. Задача публикации ждёт успешного CI, собирает установщик из того же коммита, проверяет версию, распаковывает его без установки и сверяет файлы. Если `main` уже изменился, публикация отменяется.
