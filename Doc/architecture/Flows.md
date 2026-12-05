# Execution flows

> **Purpose:** the order of operations for startup, the hotkey, synthesis and playback, export and settings. Read this before changing any of these flows: the order matters.
> **Audience:** developers and AI agents.
> **Source of truth:** `ViewModels/MainWindowViewModel.cs`, `ViewModels/Tabs/QuickTtsViewModel.cs`, `ViewModels/Components/PlaybackControlViewModel.cs`, `Infrastructure/Playback/FragmentPlaybackService.cs`, `Infrastructure/Audio/AudioExportService.cs`, `Infrastructure/Automation/*.cs`, `App.axaml.cs`.
> **Verified:** 2026-12-05.

## 1. Startup

`App.OnFrameworkInitializationCompleted` builds the DI container and creates `MainWindow` with `MainWindowViewModel` as the DataContext. When the window opens, `MainWindowViewModel.InitializeAsync()` runs these steps:

1. Subscribe to `IGlobalHotkeyService.HotkeyPressed` and call `Start()`.
2. `SettingsViewModel.InitializeAsync()` loads the voices (`GET /api/voices`).
3. `RefreshServerStatusAsync()` calls `GET /api/health`. On 404 it falls back to `GET /api/voices` (an older server without the health endpoint).
4. `MonitorServerAsync()` checks the server every 15 seconds with a `PeriodicTimer`.

If initialization throws, the server status becomes an error with the text «Помилка ініціалізації» (Initialization error).

## 2. Alt+Q: from the hotkey to speech

1. `SharpHookGlobalHotkeyService` tracks the Alt keys (left and right) and `Q`. Pressing `Q` while Alt is held arms the hotkey. Auto-repeat of `Q` does not make it fire twice. The hotkey is raised only after **both** keys are released. Simulated events are ignored (`IsEventSimulated`).
2. The event is raised on the thread pool. `MainWindowViewModel.OnHotkeyPressed` marshals it to the UI thread: `OnUiThread(() => HandleHotkeyAsync())`.
3. If a capture is already running (`_hotkeyCaptureInProgress`), the new event is ignored.
4. **Capture, always first.** `QuickTtsViewModel.CaptureForHotkeyAsync` calls `IClipboardAutomationService.CaptureSelectedTextAsync`:
   - remembers the current clipboard text as the baseline;
   - releases Alt (left and right), then presses and releases `Ctrl+C` through SharpHook `EventSimulator`;
   - polls the clipboard every 50 ms for at most 900 ms until the text differs from the baseline;
   - on Linux the text comes from `wl-paste --no-newline`; on Windows from TextCopy.
   If the text never changes, the result is empty. This includes a selection identical to the current clipboard text.
5. **Empty result:** the status «Нічого не захоплено — виділіть текст в активному вікні.» (Nothing captured — select text in the active window) is shown. The flow stops: no activation, no speech.
6. **Activation (only if `activateOnHotkey` is on):** `SelectedTabIndex` becomes 0 (Quick TTS) and `ActivateRequested` is raised. `App.axaml.cs` restores a minimized window and calls `Window.Activate()`. On Wayland the compositor may ignore the request.
7. **Speech (only if `autoSynthesizeOnHotkey` is on):** `QuickTtsViewModel.SynthesizeCurrentTextAsync` (section 3).

**The order is critical.** Activating the window before the capture makes `Ctrl+C` go to this application, so nothing is copied.

## 3. Synthesis and the playback queue

`QuickTtsViewModel.SynthesizeCurrentTextAsync` is shared by the «Озвучити» (Speak) button and by the hotkey:

1. `Text.Trim()`. An empty text leads to the status «Немає тексту для озвучення.» (No text to speak).
2. `ITextChunker.Split(text, { Mode = settings.ChunkingMode })`. The maximum length is the default 250 characters.
3. The batch size is clamped to 1–10. `IsBusy` becomes true and the status «Підготовлено N фрагментів…» (Prepared N fragments…) is shown.
4. `PlaybackControlViewModel.StartQueueAsync(fragments, voice, speed, batchSize, pauseAfterEachBatch, ct)` calls `FragmentPlaybackService.StartAsync`:
   - stops the previous queue and audio. A new `Alt+Q` therefore replaces a running queue;
   - starts a background pipeline and **returns as soon as the first fragment has started playing**;
   - in the pipeline, fragments are synthesized one at a time. While fragment *i* plays, fragment *i+1* is already being synthesized;
   - each fragment plays through `IAudioPlayerService.PlayAsync(byte[])`. The pipeline waits for `TrackEnded` before it moves on;
   - at the end of a batch, if `pauseAfterEachBatch` is on, `IsBatchPending` becomes true, `BatchCompleted` is raised and the queue waits. Otherwise the next batch starts at once;
   - after the last fragment, `QueueCompleted` is raised.
5. A failure before the first fragment starts is thrown from `StartAsync` and shown as `ErrorMessage`. A `TtsApiException` shows the server's text.
6. A failure after the first fragment starts raises `Failed`. `PlaybackControlViewModel` sets the state «Помилка аудіо» (Audio error), and `QuickTtsViewModel` shows «Черга відтворення зупинилася з помилкою. Деталі — у журналі застосунку.» (The playback queue stopped with an error. See the application log).

### Controls

| Control | Behavior |
|---|---|
| ▶/⏸ in the mini player | If a batch is pending, start the next batch. While playing, pause. While paused, resume. |
| «Наступний пакет (X з Y)» (Next batch) | Starts the next batch (`ContinueAsync`). Visible only while a batch is pending. |
| ■ in the mini player | If a queue exists or a batch is pending: stop the queue and reset the counters. Otherwise stop the audio. |
| Pause between fragments | The next fragment does not start until playback is resumed (`WaitIfPausedAsync`). |
| Pause during a fragment | The audio pauses and resumes from the same position. A pause requested right after the fragment starts is applied once `PlayAsync` has started. |

**Track end.** `IAudioPlayerService.TrackEnded` is raised only at the natural end of a track. `Stop()` and replacing the stream do not raise it.

## 4. Export (MP3 or WAV)

`QuickTtsViewModel.ExportAsync` runs in this order:

1. The format comes from `settings.ExportFormat`. The file is written silently to `AudioOutputPath.Resolve(settings.AudioOutputDirectory)` (the Downloads default) as `UA_TTS_yyyy-MM-dd_HH-mm-ss.mp3` (or `.wav`); on a collision `_1`, `_2`, … is appended. No dialog is shown.
2. Playback is stopped (`PlaybackControlViewModel.StopCommand`). This keeps the export from competing with the queue for the GPU.
3. `IAudioExportService.ExportAsync(request, progress, ct)`:
   1. `ITextChunker.Split` with the current chunking mode. No fragments → `ArgumentException`.
   2. Each fragment is synthesized sequentially (`Volume = 1.0`, `Translate = false`). Stage: `Synthesizing`.
   3. `WavAudioConcatenator.Concat` checks every fragment (RIFF/WAVE, `fmt ` is PCM, mono, 24 kHz, 16 bit, `data` present) and writes one WAV with a new header. Stage: `Concatenating`.
   4. MP3 only: `ITtsApiClient.ConvertAsync(wav, "mp3")` → `POST /api/convert`. Stage: `Converting`.
   5. Atomic write: a hidden temporary file (`.<name>.<guid>.tmp`) is written in the target folder, then moved over the destination with `File.Move(..., overwrite: true)`. Stage: `Writing`. A cancel or an error deletes the temporary file.
4. Progress texts: «Експорт: підготовка…», «Експорт: синтез N із M…», «Експорт: склеювання…», «Експорт: конвертація в MP3…», «Експорт: запис файлу…». Success: «Збережено: <path>». Cancel: «Експорт скасовано.».
5. During the export, capture, synthesis and export buttons are disabled and `Alt+Q` capture is ignored, so the text cannot change in the middle of the operation.

## 5. Reader book export (documents → numbered parts)

`ReaderViewModel.ProcessAsync` delegates to `IReaderBookExportService.ExportBookAsync` (`Infrastructure/Audio/ReaderBookExportService.cs`). The extracted text is never shown in the UI.

1. Voice, speed and format come from `SettingsViewModel` (the same values as Quick TTS); the output folder is `AudioOutputPath.Resolve(settings.AudioOutputDirectory)`. No dialog is shown.
2. The document is parsed through `ITtsApiClient.ParseFileRangeAsync` → `POST /api/parse_file` with `start_page`/`page_count`. A PDF is parsed in batches of 100 pages and the response carries `total_pages`; DOCX, ODT and TXT ignore the range fields, so the whole text arrives in one call with `total_pages = null`. Each batch is chunked with `ITextChunker` using fixed book options (`MaxLength` mode, 1000 characters), independent of the settings chunking mode, which applies to Quick TTS only. Wrapped PDF lines are joined into sentences first (a single line break becomes a space, a blank line stays a paragraph break), so fragments reach the 1000-character limit and end on sentence boundaries instead of at visual line ends. A last line ending in a hyphen is carried over to the next batch, so a word split across the batch boundary is dehyphenated together with its continuation. No fragments at all → «У файлі не знайдено текстового шару (можливо, це сканований PDF). OCR не підтримується.».
3. Fragments are synthesized sequentially (retry ×3) and appended to the current part through `WavStreamWriter` (streamed to a hidden `.tmp.wav`, same WAV layout as `WavAudioConcatenator`, no in-memory accumulation). When a part reaches about 12 000 characters it is closed: WAV is renamed to `{Book}_001.wav`, MP3 goes through `ITtsApiClient.ConvertAsync` and is written atomically to `{Book}_001.mp3`.
4. Progress (`BookExportProgress`) is shown as parsing/synthesis/part texts. Synthesis shows the estimated time left for the whole book (extrapolated from parsed pages and the average synthesis rate) and for the current part, plus a skip counter. Cancel (the command's token) stops the loop and deletes the unfinished `.tmp.wav`; finished parts stay in the folder. Manifest counters advance only when a part is finished, so an interrupted part is re-synthesized from its first fragment on resume; part files and temporary WAVs not listed in the manifest are removed on resume. Resume is refused when the manifest's chunking algorithm version (`ChunkingVersion`) differs from the current `ITextChunker.AlgorithmVersion`.

## 6. Settings

- `SettingsViewModel` holds the values that the UI edits. Changes take effect immediately. The hotkey toggles are read at the moment `Alt+Q` is pressed.
- **«Зберегти»** (Save) validates the server URL (an absolute `http` or `https` URL) and then calls `ISettingsService.SaveAsync`.
- The server URL is used for `HttpClient.BaseAddress`, which is set once at startup. A change takes effect after a restart.

## 7. Tabs and window activation

- `MainWindow.axaml` binds the `TabControl` selection to `SelectedTabIndex`. Quick TTS is index 0.
- `ActivateRequested` is handled in `App.axaml.cs` (see section 2).

## 8. Packaged server control (manual only)

The packaged server (`UA_TTS_Server` next to the client publish, or a path set in the settings) is started and stopped by hand from the Settings tab. There is no auto-start and no start on `Alt+Q`. On client exit the server keeps running; the next client session adopts it through the health check.

1. **Start** (`SettingsViewModel.StartServerCommand` → `IServerProcessService.StartAsync`):
   - the executable is resolved from an explicit path (settings), else `<appdir>/UA_TTS_Server/UA_TTS_Server(.exe)` (the package folder next to the client), else the dev build folder `Server_py/dist/UA_TTS_Server/`;
   - if a server already answers on the configured address, it is adopted (`IsStartedByClient = false`) and no second instance is started;
   - otherwise the executable is launched without a console window (`CreateNoWindow`, stdout/stderr drained and discarded — the server mirrors everything into its own log file);
   - the service polls `GET /api/health` every 2 seconds (up to 10 minutes): the first start downloads the model, so minutes are normal. If the process exits first, the start fails with a pointer to the log file;
   - on success the voice list is refreshed.
2. **Stop** (`StopServerCommand` → `StopAsync`): kills the process started by the client (whole tree; on Windows with a `taskkill /T /F` fallback), plus any leftover instance of the packaged server (same executable name — a hand-started or adopted server). The button is an explicit manual request, so stopping a hand-started server is intended behavior.
3. **Log** (`OpenLogCommand`): opens the server log file (`UA_TTS_Server/logs/server.log` next to the client) with the default application. The client itself writes `logs/client.log` next to its own executable.
4. The server path setting (`ServerExecutablePath`, empty = default) is saved in `config.json` with the other settings. In development (`dotnet run` from the repository root) the service also finds `Server_py/dist/UA_TTS_Server/`.
