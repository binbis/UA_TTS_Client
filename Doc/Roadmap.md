# Roadmap and backlog

> **Purpose:** open items, out-of-scope decisions and known future work. This is the only place for the backlog. Plans for individual tasks are not stored in the repository.
> **Audience:** developers and AI agents who choose the next task.
> **Source of truth:** this file for the backlog. Facts about current behavior live in the owner documents (see `Doc/README.md`).
> **Verified:** 2026-12-05. Windows runtime and the packaged server were verified on a real Windows 11 machine (see `user/Installation.md`).

## Out of scope (decided)

| Item | Status | Where the current state is described |
|---|---|---|
| Test project (xUnit, FluentAssertions, NSubstitute) | Not created. Verification is manual scenarios and temporary harnesses outside the repository | `development/Manual_Test_Scenarios.md`, `Code_Standards_Prompt.md` (section 5, for the future) |

| Character Voice tab | Placeholder, no functionality | `ViewModels/Tabs/CharacterVoiceViewModel.cs` |
| Hotkey editor | Not implemented. `AppConfig.Hotkey` is stored but the hook always uses `Alt+Q` | `user/Configuration.md`, `development/Extension_Points.md` |
| Server or API changes | Limited to the speech text (verbalization, dictionary rules) and to the `parse_file` page-range fields for the Reader. No new endpoints; the client uses the existing endpoints only | `server/Server.md`, `server/API.md` |
| Video track in audio export | Not planned. The MP3 export contains audio only | `architecture/Overview.md` |
| Automatic continuation of batches | Available as the `pauseAfterEachBatch = false` setting. No further automation planned | `architecture/Flows.md` |
| Currency and magnitude abbreviations in the dictionary (`грн`, `млн`, `млрд`) | Applied after verbalization, so the verbalizer reads them with the number. Moving them before verbalization gives a wrong reading, for example `40,50 грн` is read as a decimal | `server/Server.md` |

## Open items

1. **Long texts in export.** The whole WAV is kept in memory (about 48 KB of audio per second). Streaming to a temporary file is a possible optimization.
2. **Identical clipboard text.** A selection that equals the current clipboard text is not detected, so the capture returns nothing (`user/Troubleshooting.md`). Options: clear the clipboard before the copy, which replaces the user's clipboard content, or copy a marker first. Decide before implementing.
3. **Naming.** `WaylandClipboardAutomationService` also runs on Windows. A rename is optional.
4. **Verbalizer errors.** The known reading errors are listed in `server/Server.md`: ranges with «з», compound ordinals, `4а`, `Гб`, phone numbers with a leading zero. Fix each one by a rule in the text preparation, or by a dictionary entry for a word (not for currency or magnitude abbreviations, see the table above).
5. **Hotkey configuration.** Make the hotkey configurable when the hotkey editor is needed. The hook logic must read the key from the settings.
6. **Follow the spoken fragment in Quick TTS.** The mini player shows only the first 60 characters of the current fragment (`FragmentPreviewLength`), so it is hard to tell which part of a long text is being spoken. UI work only (the `FragmentStarted` event already carries the full fragment on the UI thread):
    - show the full current fragment text instead of the 60-character preview;
    - highlight the spoken fragment: a plain `TextBox` cannot color a span, so this needs a read-only mirror (`TextBlock` with runs) or a fragment list; either way `TextFragment` must carry the offset, because the chunker normalizes whitespace and offsets do not map 1:1 onto the edit box;
    - auto-scroll to the current fragment when it starts (fragment list with selection + `ScrollIntoView`), i.e. automatic following.
    Decide the presentation before implementing; editing the text mid-queue must detach the highlight (the queue is a snapshot). (`ViewModels/Components/PlaybackControlViewModel.cs`, `Views/Tabs/QuickTtsView.axaml`, `Core/Models/TextFragment.cs`)
8. **Hyphenated line breaks from PDFs.** `pypdf` keeps the line-break hyphen, so a word split across lines as `по-чалося` reaches the chunker/verbalizer with the hyphen and is read as two pieces instead of `почалося`. Fix by joining `word-` + next line into one word before chunking (client text preparation in `ReaderBookExportService`, or in `extract_text_from_pdf` on the server — decide), covering the soft hyphen (U+00AD) and hyphen-minus. Care needed: genuinely hyphenated compounds must not be glued; a rule (hyphen + newline, lowercase continuation) plus manual verification is required, since the chunker normalizes whitespace but leaves the hyphen.
