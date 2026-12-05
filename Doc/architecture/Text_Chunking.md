# Text chunking

> **Purpose:** how text is split into fragments before synthesis: the inputs, the three modes and the exact rules.
> **Audience:** developers and AI agents.
> **Source of truth:** `Infrastructure/Text/SentenceAwareTextChunker.cs`, `Core/Interfaces/ITextChunker.cs` (`AlgorithmVersion`), `Core/Enums/TextChunkingMode.cs`, `Core/Models/TextChunkingOptions.cs`.
> **Verified:** 2026-12-05.

## Inputs and outputs

- Interface: `ITextChunker.Split(string text, TextChunkingOptions options)` returns `IReadOnlyList<TextFragment>`.
- `TextFragment(Index, Text)`: `Index` starts at 1 and has no gaps.
- `TextChunkingOptions.Mode`: `Paragraphs` (the default value of the options record and of the config), `Sentences`, `MaxLength`.
- `TextChunkingOptions.MaxChunkLength`: 250 by default (`DefaultMaxChunkLength`). A value of 0 or less falls back to 250.
- Empty or whitespace-only text returns an empty list. No exception is thrown.

| Mode (`TextChunkingMode`) | UI label (Settings) |
|---|---|
| `Paragraphs` | «Абзаци» |
| `Sentences` | «Речення» |
| `MaxLength` | «До 250 символів (розумне пакування)» |

## Pipeline

0. **Dehyphenate.** A word split across a line break is rejoined: a letter directly followed by `-` (or a soft hyphen U+00AD), a single line break, and a lowercase letter (Cyrillic `а–я` plus `і`, `ї`, `є`, `ґ`, or Latin `a–z`) starting the next line become one word. Soft hyphens and other invisible formatting characters (U+200B, U+2060, U+FEFF) anywhere else are removed. A spaced dash, a paragraph break, and an uppercase letter or digit after the break are left intact; a dangling hyphen at the end of the text is kept. A genuinely hyphenated compound broken at the same place (for example `синьо-\nжовтий`) is glued as a known side effect — without a dictionary the two cases cannot be told apart.
1. **Normalize.** CRLF becomes LF. A single line break is a wrapped line and becomes a space; two or more consecutive line breaks (a blank line) stay a paragraph break. Every other whitespace character becomes a space, and runs of spaces collapse into one. The text is trimmed.
2. **Paragraphs.** The normalized text is split at line breaks. Every non-empty span between paragraph breaks is a paragraph.
3. **Sentences.** A paragraph is split after `.`, `!`, `?` or `…` when the next token starts with an uppercase letter (Cyrillic `А–Я`, `І`, `Ї`, `Є`, `Ґ`, or Latin `A–Z`) or a digit. An opening quote or bracket (`«`, `"`, `'`, `(`, `[`) before that letter is allowed. A lowercase letter after a period does not start a new sentence.
4. **Abbreviation guard.** A split is suppressed after these abbreviations (matched case-insensitively, as whole words): `т.д.`, `т.п.`, `і т.ін.`, `р.`, `м.`, `вул.`, `ім.`, `проф.`, `акад.`, `див.`, `напр.`. A single uppercase letter followed by a period (an initial, such as `І.` or `J.`) also does not end a sentence.
5. **Mode rules** (below).
6. **Merge short fragments** (not in `Sentences` mode). A fragment shorter than 20 characters is appended to the previous fragment if the result fits into `MaxChunkLength`.
7. **Finish.** Each fragment is trimmed, empty fragments are removed, and indexes are assigned from 1.

## Mode rules

| Mode | Rule |
|---|---|
| `Paragraphs` | A paragraph that fits the limit is one fragment. A longer paragraph is packed by sentences (see packing). |
| `Sentences` | One sentence is one fragment. A sentence longer than the limit is hard-split. Short sentences are not merged. |
| `MaxLength` | Inside each paragraph, consecutive sentences are packed while they fit the limit. A sentence longer than the limit is hard-split. Packing does not cross paragraph boundaries; the only exception is the short-fragment merge (step 6). |

**Packing.** The next sentence is appended to the current fragment with one space between them, if the result stays within the limit. Otherwise the current fragment is closed and a new one starts. A sentence longer than the limit is handled by hard split, after the current fragment is closed.

**Hard split.** While the remaining text is longer than the limit, the cut is placed at the last space, comma, semicolon or colon found between `limit / 2` and `limit`, searching backward from the limit. If there is none, the text is cut exactly at the limit. Each piece is trimmed.

## Practical consequences

- A fragment is never longer than the limit, except when a hard split cannot find a separator. A cut then happens at the limit, which may be in the middle of a word.
- In `Paragraphs` and `MaxLength` a very short fragment can be joined with the previous one, so the fragment count can be lower than the count of paragraphs.
- Text without any punctuation is split only by spaces, commas, semicolons and colons.
- The chunker changes the text in exactly two ways: dehyphenation (step 0) and whitespace normalization plus trimming. This applies to every caller (Quick TTS, export, Reader), so text pasted from a PDF is dehyphenated the same way.
- `ITextChunker.AlgorithmVersion` identifies the fragmentation algorithm. Any change that can alter fragment boundaries or counts must bump it: the Reader resume manifest stores the version and resume is refused when it differs.
- The Reader does not use the settings mode: it always chunks with `MaxLength` and a 1000-character limit, so changing the mode in the settings affects Quick TTS only. `MaxChunkLength` has no UI control; the default is 250 characters.
