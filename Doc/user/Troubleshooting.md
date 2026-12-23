# Troubleshooting and known limitations

> **Purpose:** typical problems with their causes and fixes, and the limits of the current version.
> **Audience:** users.
> **Source of truth:** `reference/Native_Libraries.md`, `server/Server.md`, `architecture/Flows.md`, and the code paths named below.
> **Verified:** 2026-12-23 against the server code and the reported startup log.

## The server is offline («Офлайн»)

- The server is not running. From the source tree start it with `./Server_py/run_server.sh` on Linux (or start the packaged server: double-click `UA_TTS_Server`, or use «Запустити сервер» in the client's Settings).
- The first start takes about 45 seconds while the model loads.
- Check the server: `curl -sS http://127.0.0.1:5000/api/health`.
- The address is wrong. Fix `serverUrl` in Settings and restart the client.

## Synthesis fails with a server error

The message shown is the server's error text. Common cases:

- `No voices loaded`: the `voices/` folder is empty or the voice files did not load. Check the server console.
- `No audio generated`: the text had nothing to pronounce.

## Packaged server exits during startup

If the log contains `Cannot load dependency data` and references
`_internal/kernels/_internals/python_depends.json`, the package is missing
runtime data required by `transformers`. Download a newly built server package
after the packaging fix. Replace the complete package folder, including
`_internal/`, rather than only the executable; back up user data such as
`voices/`, `dictionary.json`, the model cache and logs first.

## The server console shows «Помилка словника» (dictionary error)

The server reads `Server_py/dictionary.json` once at startup. If the JSON is invalid, the server prints `[!] Помилка словника` and applies no dictionary rules. If the server prints the error, look for a syntax error, for example a trailing comma after an entry. Remove it, then restart the server. See `server/Server.md`.

## No sound on Linux

- Check that the BASS library is installed: `/usr/lib/libbass.so` must exist (AUR package `libbass`).
- The client plays through the default output device. With PipeWire, `pactl list sink-inputs` shows the client's stream while it plays.
- Check that the right output is the default device in PipeWire.

## No sound on Windows

- The BASS library is missing or wrong. The 64-bit `bass.dll` (from `bass24.zip` at un4seen.com, the `x64/bass.dll` entry) must lie next to `UA_TTS_Client.exe`. Without it, playback fails with «Черга відтворення зупинилась з помилкою» and the client log shows `DllNotFoundException` at `Bass.Init`.
- The client log (next to the executable: `logs/client.log`) shows the exact error.

## Alt+Q captures nothing

- Nothing was selected in the active window.
- The active window is a terminal. Copy with `Ctrl+Shift+C`, then paste with `Ctrl+V` into the field.
- `wl-paste` is missing. Install `wl-clipboard`.
- The session is not Wayland, so `WAYLAND_DISPLAY` is not set. X11 is not supported.
- Keyboard simulation failed: no access to `/dev/uinput`. The user must be in the `input` group, then log in again.
- The clipboard did not change within 900 ms. The client then returns empty text instead of the old clipboard content. The same happens when the selected text is identical to the text already in the clipboard, because the two cannot be told apart. Workaround: copy any other text first, then select the text and press `Alt+Q`.

## Alt+Q does nothing at all

- The global hook did not start. The console log should contain the message that the hotkey is active. If it does not, look for an error in the log.
- The user has no access to `/dev/uinput`. Add the user to the `input` group, then log in again.

## The window does not come to the front after Alt+Q

Window activation is best effort. On Wayland the compositor may refuse focus changes. Capture and speech still work.

## MP3 export fails

MP3 is converted on the server with ffmpeg. If ffmpeg does not work, the server returns an error, and the client shows its text. Save as **WAV** instead. WAV needs no conversion.

## Dictionary error

The status bar shows `… · словник: помилка` (dictionary error): the server runs, but synthesis goes without dictionary rules, so some words may sound wrong.

Causes: invalid JSON in `Server_py/dictionary.json` (a trailing comma is typical), a missing file, or entries whose key or value is not a non-empty string (those are skipped one by one). To fix: back up the file, validate the JSON, restore the entries, and restart the server — the dictionary is read once at startup.

## Limits to know about

- The server address is read at startup. Changing it needs a restart.
- During export, the whole WAV is kept in memory. Very long texts need more memory.
- Very long parts are split by the server until they fit; only a piece with no word boundary at all is cut at 500 tokens (`server/Server.md`).
- By default playback pauses after each batch. This is intentional. Turn off **«Пауза після кожного пакета»** to play all batches without pauses.
- The Character Voice tab is a placeholder. The Reader needs a document with text (a PDF needs a text layer — scans are not supported).
- The hotkey cannot be changed yet.

## Logs

- The client writes its log to the console (the output of `dotnet run`) and to `logs/client.log` next to the client executable (with rotation at 10 MB).
- The packaged server writes its log to `UA_TTS_Server/logs/server.log` next to its executable. From the source tree the log is in the user data directory (`~/.local/share/ua-tts/logs/server.log` on Linux, `%LocalAppData%\ua-tts\logs\server.log` on Windows).
