# Manual test scenarios

> **Purpose:** the checklist of manual verification for the client. The project has no test project by decision (`Roadmap.md`), so these scenarios are the regression check after a behavior change.
> **Audience:** developers and AI agents who verify a change.
> **Source of truth:** the behavior described in `architecture/Flows.md` and `user/User_Guide.md`.
> **Verified:** 2026-12-05. The scenarios were confirmed by the user on the reference machine (Linux) when they were first written; the server-control scenarios (28–31) and the hotkey/synthesis/export scenarios were also confirmed on Windows 11 with the packaged server.

## How to use this checklist

1. Start the server from `Server_py/`, wait until `/api/health` answers, then start the client (`dotnet run`).
2. Run the scenarios that touch the changed area. After large changes, run all of them.
3. Scenarios 1–3 and 13 need a **physical** `Alt+Q` press: the hook ignores simulated events.
4. Keep the console output open: most failures are logged there.

## Scenarios

| # | Scenario | Expected result |
|---|---|---|
| 1 | `Alt+Q` in a browser, auto-speech on | Text is captured; the first batch plays without pressing «Озвучити» |
| 2 | `Alt+Q` with activation on | Text is captured first, then the window is active, the Quick TTS tab is open, sound plays |
| 3 | Activation off | The window does not take focus, but the text is captured and spoken |
| 4 | Empty selection | Status «Нічого не захоплено», the window does not activate |
| 5 | «Абзаци» (Paragraphs) mode | Fragments follow the paragraphs; long paragraphs are split further |
| 6 | «Речення» (Sentences) mode | One fragment is one sentence; no sentence is cut |
| 7 | «До 250 символів» (Up to 250) mode | No fragment is longer than 250 characters, except where no split is possible |
| 8 | Batch size 5, text of 12 fragments | Batch 1 (fragments 1–5) plays, then a pause; ▶ or «Наступний пакет» starts 6–10; then 11–12 |
| 9 | Batch size 1 and batch size 10 | Batch boundaries are correct; the counters stay in sync |
| 10 | Pause in the middle of a fragment | Sound stops; ▶ resumes from the same position |
| 11 | Pause between fragments | The next fragment does not start until ▶ |
| 12 | Stop during a batch | Sound and queue stop; the counters reset |
| 13 | New `Alt+Q` during playback | The previous queue stops; the new one starts |
| 14 | Sliders | Step 0.1; values such as `1.0` and `0.7`, never `0.30000000000000004` |
| 15 | No X11 tools on `PATH`, Wayland session | Capture through `wl-paste` works; no fallback to X11 is attempted |
| 16 | Old `config.json` without the new fields | Loads; the new fields have their default values |
| 17 | Restart | New settings are saved and applied |
| 18 | MP3 export (default) | After choosing a path, an `.mp3` is created that plays in a media player; the sound is the whole text |
| 19 | WAV export | A valid WAV is created (24 kHz, mono, 16-bit); the duration is close to the sum of the fragments |
| 20 | Export cancelled | No temporary or target file remains; status «Експорт скасовано» |
| 21 | Export during playback | Playback stops, the export starts, and the file is in place when it finishes |
| 22 | Export of a text with one fragment | MP3 and WAV are created correctly, with no empty headers |
| 23 | MP3 conversion fails (for example, no ffmpeg on the server) | The server error is shown; WAV export still works |
| 24 | «Озвучити» (Speak) with the text `У 2026 році ми пройшли 5 км. Курс 40,50 грн, знижка 50%.` | The numbers are spoken as words, for example «дві тисячі двадцять шостому році», «п'ять кілометрів», «сорок гривень п'ятдесят копійок», «п'ятдесят відсотків». No number is skipped |
| 25 | MP3 export of the text from scenario 24 | The sound of the file contains the same number words |
| 26 | Broken `dictionary.json` (back it up first, add a trailing comma, restart the server) | The server console shows the dictionary error, `/api/health` reports `dictionary.error`, and the status bar shows `… · словник: помилка`; synthesis still works. Restore the backup and restart: the warning is gone |
| 27 | Long text without sentence breaks (about 600 words, no `.?!:;`) | The whole text is spoken; the server console shows `[i] Довгий фрагмент поділено` and no truncation warning |
| 28 | Start the packaged server from Settings («Запустити сервер», server folder next to the client or a path in «Шлях до сервера») | No console window appears; after the model loads (~45 s, minutes on the first run) the status is «Сервер запущено», voices appear, synthesis works; the server log exists at `<local app data>/ua-tts/logs/server.log` |
| 29 | Stop the server from Settings («Зупинити сервер») | The process is gone (health check fails, status «Офлайн»); restarting the client does not revive it |
| 30 | Server started by hand (double-click the exe), then «Запустити сервер» in the client | The client adopts it (status «Сервер запущено вручну»), no second process; «Зупинити сервер» terminates it (including on Windows, where `taskkill /T /F` is the fallback) |
| 31 | Wrong path in «Шлях до сервера», then «Запустити сервер» | An error names the missing file; nothing starts |
| 32 | Quick TTS export | No dialog appears; the file lands in the audio output folder (Downloads by default) as `UA_TTS_….mp3`; a second export gets `_1` |
| 33 | Reader: pick/drop a small PDF (1 part) | Progress by page/fragment/part; `Book_001.mp3` (or `.wav`) is created in the output folder, text is never shown |
| 34 | Reader: scanned PDF (no text layer) | Error «У файлі не знайдено текстового шару (можливо, це сканований PDF). OCR не підтримується.»; no parts are created |
| 35 | Reader: cancel mid-book | Unfinished `.tmp.wav` is removed; finished parts stay; status «Обробку скасовано» |
| 36 | Settings: audio output folder via «Оглянути…» and via a typed path | After «Зберегти» the value persists; invalid (relative/unwritable) paths are rejected with a Ukrainian error; Reader and Quick TTS write into the chosen folder |
| 37 | Reader: one fragment fails synthesis (temporarily break a voice or the server) | The fragment is retried 3 times, then skipped (`… (пропущено 1)` in the progress line, a warning in the log); the book continues and finishes |
| 38 | Reader: some parts already exist in the output folder | Numbering starts after the last existing part; the final status notes the start number |
| 39 | Reader: long book | The progress line shows the estimated time left for the whole book (`до кінця ~…`) and for the current part (`частина ~…`); memory stays bounded (parts appear as they are finished) |
| 40 | Reader: cancel in the middle of a book | Finished parts stay in the folder; `{Book}.manifest.json` next to them lists exactly those parts, their fragment counts, the last completed fragment and a settings snapshot; the unfinished part is not in the manifest |
| 41 | Reader: resume after a cancel | Picking the same PDF shows the **«Продовжити»** (Resume) button with the manifest summary; resume synthesizes only the remaining fragments, parts continue numbering; changing settings or the PDF size/date shows the mismatch error and asks to start with «Обробити» instead |
| 42 | Quick TTS: text pasted from a PDF with line-break hyphens (`по-\nчалося`, soft hyphen) | The words are spoken as single words (`почалося`), not as two pieces; a spaced dash and a paragraph break are left intact |
| 43 | Reader: interrupted part, then resume | Cancel (or kill the client) in the middle of a part: the manifest lists only finished parts and the fragment counts of those parts; an orphan part file or `.tmp.wav` left in the folder is removed on resume; the interrupted part is re-synthesized from its first fragment, with no gap in the audio. A manifest written by an older build shows the chunking-version mismatch error on «Продовжити» |
| 44 | Reader: settings chunking mode does not affect the book | Change the text chunking mode in the settings and re-run a book: the fragments are still packed complete sentences up to 1000 characters; resuming a book after changing only the settings mode works (no mismatch error). On the server console, a long sentence is spoken in full, with no «Фрагмент обрізано» warning |
| 45 | Reader: PDF lines are joined before chunking | In a PDF whose sentences wrap across visual lines, the audio flows without a prosody break at each line end; fragments end on sentence boundaries and reach up to 1000 characters. A blank line in the source still starts a new paragraph |
| 46 | Reader: DOCX, ODT and TXT files | Pick or drop a small `.docx`, `.odt` and `.txt` file: each is parsed whole and written as numbered parts like a PDF; an unsupported extension (for example `.doc`) is rejected with the formats error |

## Checks before a release

- `dotnet build` reports 0 warnings and 0 errors.
- The server log shows no `[!] Помилка словника` (dictionary error) at startup.
- The server console shows no `[!] Модель пропускає символи` line during scenarios 24–25.
- Settings: change a value, press «Зберегти», restart the client; the value is still there.
- A physical `Alt+Q` press works after a fresh start of the client.
- The documents in `Doc/` that describe the changed behavior are updated, and their `Verified` dates are refreshed.
