Throw screenshots at local LLMs! v1.7.0
=======================================

(日本語の説明は README.ja.txt にあります)

A Windows tool that throws the image inside an on-screen frame at local LLMs
running on your PC (a built-in engine; Ollama is optional), and shows the answer transparently right inside the capture frame.

The image is sent together with the instructions (prompt) set for each preset.
Use it for translation, OCR, formulas, tables and more. You can also send text read
by the built-in OCR (PP-OCRv6). The AI engine (llama.cpp) is built in,
so you do not need to install Ollama.
Answers can be copied to the clipboard as they arrive, and can also be shown outside the frame.
Anything on your screen works: games, PDFs, videos, web pages, other apps.


■ What it does

  Four presets are ready from the start.

  - Translate: reads the text in the frame and translates it
               (into English when the display language is English, into Japanese when it is Japanese).
  - OCR      : reads the text in the frame as plain text (no model download needed).
  - Formula  : reads formulas so you can copy them as LaTeX or as an image.
  - Table    : reads tables so you can paste them straight into Excel.

  Many things can be changed in Settings:

  - Change the model and instructions, or make your own presets
  - Detect regions on screen automatically and show the result on top of the original
    text inside the frame (with the built-in OCR or a VLM)
  - Set background color, text color and opacity for inside the frame and the outer window
  - Choose whether to transcribe first and send text to the LLM, or send the image as is
    to a vision model (VLM)
  - Throw automatically when the screen stops changing, copy answers automatically,
    ask follow-up questions, minimize to the system tray, and more
  - Switch the display language (Auto / 日本語 / English; Auto follows the Windows language)
  - Install and delete models (for the built-in engine, or Ollama models) directly from
    Settings -> "LLM connection"
  - Right-click formulas and tables in the answer panel to edit misread results directly


■ Good for

  - Reading lines you can't copy, or text drawn on walls and signs, in games that aren't translated
  - Pulling formulas and tables out of papers and textbooks as LaTeX or tables


■ Getting started

  1. Unzip and run
     - Right-click the downloaded zip (Bunnagetaro-v1.7.0-win-x64.zip) and choose
       "Extract All" to extract it anywhere.
     - Open the extracted Bunnagetaro folder and run Bunnagetaro.exe.
       * Moving only the exe somewhere else won't work (it needs the DLLs and the Models folder).
         To start it from the desktop, make a shortcut.
       * If Windows SmartScreen warns you on the first run, choose "More info" -> "Run anyway".
     * You do NOT need to install Ollama: the AI engine (llama.cpp) is included in the zip.
       The "OCR" preset (built-in OCR only) works without downloading any model,
       so you can skip step 2 if you only use it.

  2. Download the models (for Translate, Formula and Table)
     Open Settings -> "LLM connection", and under Models, click "Install" next to
     the models for the presets you want. They are downloaded from Hugging Face
     (you can delete them with "Delete" when you no longer need them).

     - Translate (PLaMo 3 Translate 0.8B (default, about 0.6 GB) / 2B, high accuracy (about 1.8 GB))
         plamo-3-translate-0.8b / plamo-3-translate-2b
       * If your PC (GPU memory) can handle it, the 2B version usually translates
         better. After installing it, change the model name in the preset settings
         to plamo-3-translate-2b to use it.
       * PLaMo is released under the PLaMo Community License. Personal and
         academic use is free. Commercial use (including use at work) requires
         registering with Preferred Networks first, and other conditions apply.
         Please read the license before downloading:
         https://plamo.preferredai.jp/info/plamo-community-license-en
     - OCR / Formula (GLM-OCR, about 1.4 GB): glm-ocr
     - Table (PaddleOCR-VL 1.8, about 1.8 GB): PaddleOCR-VL-1.8

     The model name you see in the preset settings is the model that runs.
     Only the models in this list can be installed with the built-in engine.

  3. Using Ollama instead (optional)
     If you already use Ollama, or want other models (gemma4, qwen3-vl, etc.),
     open Settings -> "LLM connection" and turn on
     "Use Ollama (instead of the built-in engine)".
     - Install the Windows version from https://ollama.com/download and start it
       (it is running when its icon is in the system tray).
     - Install models under Models (for other models, turn on "Expert mode" to use
       "Other models", or run "ollama pull" in a command prompt), and change both
       the model and the instructions in the preset settings.
     - Model names differ between the two engines. Ollama uses: glm-ocr,
       hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF (Ollama cannot run 1.8),
       hf.co/pfnet/plamo-3-translate-0.8b-GGUF:Q4_K_M and
       hf.co/pfnet/plamo-3-translate-2b-GGUF:Q4_K_M.
     - The app never rewrites your presets when you switch. If a preset's model does
       not fit the engine, the error message tells you the model to use instead,
       and you change the model field yourself.
     If you upgraded from an earlier version that used Ollama, it keeps using Ollama
     (the switch starts ON; the log says so). Turn it OFF to use the built-in engine.

  4. Start using it
     - Once the models are installed, the model list updates automatically.
     - Click "Open capture window", place the frame over the area you want to read,
       and click "Throw" on the bar.


■ Default presets

  - Translate: Layout detection -> Pre-processing Built-in OCR (PP-OCRv6 small) -> LLM processing PLaMo 3 Translate (plamo-3-translate-0.8b)
  - OCR      : Layout detection -> Pre-processing Built-in OCR (PP-OCRv6 small / medium included) only. No model download needed
  - Formula  : image as is -> LLM processing GLM-OCR (glm-ocr) (right-click to copy as LaTeX / image)
  - Table    : image as is -> LLM processing PaddleOCR-VL 1.8 (PaddleOCR-VL-1.8) (right-click to copy for Excel)
  (The model names above are for the built-in engine. Ollama uses different names; see step 3.)

  Under "Processing flow" in Settings, you can turn each step on or off per preset:
  1 Layout detection (PP-DocLayoutV4) -> 2 Pre-processing (Built-in OCR / VLM) -> 3 LLM processing.
  With layout detection on, results are shown on top of the original text inside the frame.


■ Requirements

  - OS: Windows 10 / 11 (64-bit)
  - AI engine: llama.cpp (included, Vulkan build). Ollama is optional
    (default URL: http://localhost:11434; turn on "Use Ollama" in Settings)
  - Microsoft Edge WebView2 Runtime: normally included with Windows 10 / 11
  - Performance guide: the default presets (with their models) were checked to run well
    enough to be practical on the PC below (not fast). PCs with a dedicated GPU run faster.
      CPU: Intel Core 5 320 (6 cores) / Memory: 16 GB / GPU: integrated (Intel Graphics)


■ Settings, logs and uninstalling

  Settings, logs and the models you download are saved in %APPDATA%\Bunnagetaro5
  (models in its models folder).
  If a file named portable.txt is next to Bunnagetaro.exe, they are kept in the
  Data folder next to the exe instead (so you can carry it on a USB stick).
  To uninstall, delete the extracted folder and %APPDATA%\Bunnagetaro5.


■ Source code

  The source code is on GitHub:
  https://github.com/pirorish/Bunnagetaro


■ License

  - This software is released under the MIT License (see the included LICENSE).
    You may use, modify and redistribute it freely for personal or commercial use (no warranty).
  - For the licenses of the bundled third-party software (PP-OCRv6 / PP-DocLayoutV4 / ONNX Runtime /
    DirectML / KaTeX / llama.cpp, etc.), see THIRD_PARTY_NOTICES.txt (and "About" in the app).
  - Models you download (in the app or with Ollama) are subject to the license terms of each model's provider.
