# Pitfalls

> **Purpose:** the mistakes that were already made or are easy to make in this project, each with its symptom and the rule that prevents it.
> **Audience:** developers and AI agents.
> **Source of truth:** the code and the verified runs described in the owner documents linked below.
> **Verified:** 2026-12-23 against the server packaging code.

## Server

1. **`voices/` and `dictionary.json` are resolved from the working directory (old versions).** Symptom: 0 voices and an empty dictionary, with no error. Rule: `server.py` resolves `BASE_DIR` itself (next to the executable when frozen, next to `server.py` in the source tree), so the working directory does not matter anymore. (`server/Server.md`)
2. **`dictionary.json` has a load error.** Symptom: `[!] …` in the server console and no dictionary rules at all; `GET /api/health` reports `dictionary.error`, and the client status bar shows «словник: помилка». Rule: validate the JSON after every edit, and restart the server after any change (it reads the file once at startup). (`server/Server.md`)
3. **Long parts are silently truncated.** Symptom: the end of a very long part is missing from the audio. The server now splits such parts as text; only a boundary-free piece is still cut at 500 tokens, and the console shows `[!] Фрагмент обрізано …` in that case. Rule: a truncation warning means a pathological input (for example one giant word); normal long texts are spoken in full. (`server/Server.md`)
4. **`/api/convert` accepts WAV input only, and `m4a` does not work.** Rule: request `mp3` or `wav`. Never `m4a` on the reference machine. (`server/API.md`)
5. **An older server has no `/api/health`.** Symptom: 404. Rule: keep the client fallback to `GET /api/voices`. (`server/API.md`)
6. **CORS headers.** Rule: do not remove or change the headers set in `server.py`. A browser extension uses the same server. (`server/API.md`)
7. **Error bodies come in several formats.** Rule: the client reads JSON `{"error"}` and plain text, and rejects HTML. Do not narrow that to JSON only. (`server/API.md`)
8. **`torch` is not pinned in `requirements.txt`.** Symptom: the server runs on CPU when CUDA was expected. Rule: install the CUDA build of torch first, especially on Windows. (`user/Installation.md`)
9. **Symbols missing from the model vocabulary are dropped silently.** Symptom: a word or a number is missing from the audio, and no error is logged. Rule: read the `[!] Модель пропускає символи` lines in the server console, and convert such characters in the server's text preparation (`prepare_text`). (`server/Server.md`)

## Audio (BASS)

10. **`Bass.Init(0, …)` is the "No sound" device.** Symptom: synthesis succeeds, but there is no sound and no PipeWire stream. Rule: use `Bass.DefaultDevice` (-1). (`reference/Native_Libraries.md`)
11. **The `SyncProcedure` arguments.** The first argument is the sync handle, the second is the channel. Symptom: `TrackEnded` never fires, and the queue stalls. Rule: compare `channel` with the stream handle. (`reference/Native_Libraries.md`)
12. **The lifetime of the audio buffer.** `CreateStream(byte[])` does not copy the data. Symptom: silence or garbage. Rule: keep the array referenced until playback ends. (`reference/Native_Libraries.md`)
13. **`TrackEnded` fires only at the natural end.** `Stop()` does not raise it. Rule: do not use it to detect cancellation. (`architecture/Flows.md`)
14. **A pause requested right after a fragment starts.** Symptom: the pause is lost. Rule: apply it after `PlayAsync` has started; the queue does this already. (`architecture/Flows.md`)
15. **`bass.dll` is missing on Windows.** Symptom: synthesis succeeds on the server, but the playback queue stops with «Черга відтворення зупинилась з помилкою»; the client log shows `DllNotFoundException` at `Bass.Init`. Rule: put the 64-bit `bass.dll` (the `x64/bass.dll` entry from `bass24.zip` at un4seen.com, not the 32-bit top-level one) next to the client executable. (`user/Installation.md`)

## Hotkey and clipboard

15. **The window is activated before the capture.** Symptom: nothing is copied, because `Ctrl+C` goes to this application. Rule: capture first, then activate, then speak. (`architecture/Flows.md`)
16. **`Ctrl+C` is sent while the physical Alt is held.** Symptom: the application receives `Ctrl+Alt+C`. Rule: the hotkey fires after both keys are released, and the capture releases Alt before it sends `Ctrl+C`. (`reference/Native_Libraries.md`)
17. **Terminals.** `Ctrl+C` in a terminal sends SIGINT. Rule: capture from terminals is not supported; the user copies with `Ctrl+Shift+C` and pastes into the field. (`user/Troubleshooting.md`)
18. **X11 is not supported.** Without `WAYLAND_DISPLAY` the capture returns empty text and logs a warning. Rule: do not add an X11 fallback back. (`reference/Native_Libraries.md`)
19. **Old text returned as a capture.** Rule: the capture returns text only when the clipboard has changed since the baseline. Keep this behavior. Consequence: a selection identical to the clipboard text returns nothing. (`reference/Native_Libraries.md`)
20. **`EventSimulator.Create` is expensive.** Rule: create it lazily, as the code does. (`reference/Native_Libraries.md`)

## UI and code

21. **`[ObservableProperty]` on a `partial` property.** The form `public partial string Foo { get; set; }` is correct. Do not "fix" it. (`reference/UI_and_DI.md`)
22. **Every ViewModel is `public partial class`.** Without `partial` the generators produce nothing. (`reference/UI_and_DI.md`)
23. **`ImplicitUsings` are off.** Symptom: `Task`, `File`, `Path` or `Console` cannot be found. Rule: add the `using` directives. (`development/Build_and_Run.md`)
24. **`Design.DataContext="{x:Static …}"` in XAML** is reported by Rider's analyzer. Rule: set the design-time DataContext in code-behind. (`reference/UI_and_DI.md`)
25. **`TextBox.Watermark` is obsolete.** Use `PlaceholderText`. (`reference/UI_and_DI.md`)
26. **Names are case-sensitive on Linux.** `x:Class`, `x:DataType` and file names must match exactly. (`reference/UI_and_DI.md`)
27. **`ViewLocator` naming.** A View must be named `<Name>View` in the matching `Views` namespace. `MainWindow` is the special case. (`reference/UI_and_DI.md`)
28. **Every View and UserControl XAML needs `x:DataType`.** Symptom: the compiled-binding check is lost. Rule: declare `x:DataType="vm:<Name>ViewModel"`. (`reference/UI_and_DI.md`)

## Configuration and repository

29. **Enums in `config.json` are strings.** Write `"Paragraphs"`, not a number. (`user/Configuration.md`)
30. **A broken `config.json`.** The client starts with the defaults and logs a warning. The next save overwrites the broken file. (`user/Configuration.md`)
31. **`Server_py/venv/` is not tracked.** It is ignored by the rule at `.gitignore` line 49. Do not commit it. (`development/Build_and_Run.md`)
32. **User data files.** `Server_py/dictionary.json` and `Server_py/voices/` are project data. Do not change or commit them without a request. (`development/Build_and_Run.md`)

## Server packaging

33. **PyInstaller omits runtime package data.** Symptom: the packaged server exits during startup with `Cannot load dependency data` for `kernels/_internals/python_depends.json`. Rule: collect the `kernels` package data in the spec and make `--check` import `styletts2_inference.models`; verify the Windows artifact manually after download. (`server/Server.md`)
