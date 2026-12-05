# Reader tab — план робіт (тимчасовий)

> Тимчасовий файл плану для погодження. Не є джерелом правди в репозиторії.
> После затвердження — видалити (або за бажання перенести значно менше до `Doc/Roadmap.md` як закриту виконану пункт-історію).
> Джерело фактів про поточну реалізацію: `Doc/README.md` і файли, вказані нижче. Якщо в цьому плані та в коді — розбіжність, правий код; план слід оновити.

## Ціль

Reader tab: користувач обирає або перетягує PDF-файл → програма витягає текст з сервера, синтезує озвучку послідовно (≈15 хв/частина) → пише частини `Book_001.mp3` / `Book_002.mp3` (або `.wav`) в теку з налаштувань. Текст у UI не показується. Натомість — прогрес (сторінки → фрагменти → частини) + скасування + поетапне продовження (resume) для великих книг (2000+ сторінок A4).

DOCX/ODT/TXT — НЕ в цій версії (сервер вміє, але фільтр/UI залишимо на PDF; додамо пізніше одним рядком).

## Зафіксовані рішення (погоджено користувачем)

| # | Питання | Рішення |
|---|---|---|
| 1 | Велика книга — один файл чи частини | **Частини** `Book_001.mp3`, `Book_002.mp3`, … — один файл на 80–100 год аудіо фізично неможливий (див. «Чому не один файл») |
| 2 | Quick TTS зберігає куди | **Мовчки в папку з налаштувань, без діалогу** (як і Reader) |
| 3 | Reader зберігає куди | **Мовчки в папку з налаштувань, без діалогу** |
| 4 | Папка за замовчуванням | Системна **Downloads** (`%USERPROFILE%\Downloads` / `~/Downloads`), якщо її нема — Personal |
| 5 | Папку можна вказати | Так і так: **TextBox (ручний ввід)** + кнопка **«Оглянути…»** (системний picker) |
| 6 | Стримінг WAV не має зламати Quick TTS | **Новий окремий цикл** (`WavStreamWriter` + book-export); `AudioExportService` і `QuickTtsViewModel` для синхронізації не змінюються за винятком місця збереження (див. Фазу 1, крок 1.3) |
| 7 | Серверні зміни для parse | **Дозволено мінімальне розширення** існуючого `POST /api/parse_file`: опціональні `start_page`/`page_count`, відповідь + `total_pages`. Нового ендпоінта не робимо |
| 8 | Resume | **Потрібен**, але **розділити на три окремі етапи** (Фаза 2A/2B/2C), не все скопом. Маніфест лежить **поруч із аудіофайлами** |
| 9 | Текст показувати в UI | **Ні** — тільки прогрес/статуси/помилки |
| 10 | Налаштування (голос/швидкість/чанкування/формат) | Тільки з вкладки **«Налаштування»** (`SettingsViewModel`); у Reader дублювати UI не будемо |
| 11 | Тестовий проєкт | **Не заводити** (рішення проєкту, `Doc/Roadmap.md`) — верифікація ручними сценаріями + тимчасові харнеси поза репозиторієм |

## Чому не один файл на всю книгу

Оцінка: ≈2000 символів/сторінка → 2000 сторінок ≈ **4–5 млн символів ≈ 80–100 год аудіо**.

1. `_Поточний_ AudioExportService` тримає `List<byte[]>` усіх WAV, потім ще одну копію в `WavAudioConcatenator`, потім сілає весь WAV на `/api/convert` як `ByteArrayContent`. WAV ≈48 КБ/с → 100 год ≈ **14 ГБ**, але `byte[]` ≤2 ГБ, а 32-бітний RIFF-заголовок WAV ≤4 ГБ. Один файл падає задовго до кінця, ще до пам'яті сервера.
2. `/api/convert` отримує весь WAV одним запитом; серверний ліміт `MAX_CONTENT_LENGTH = 500 МБ` — одна велика частина туди не влізе.
3. Один запит `parse_file` на 2000 сторінок: pypdf — 7–20 хв, клієнтський тайм-аут 5 хв, прогресу нема, відповідь — один гігантський JSON-рядок.

Тому: **сторінкові батчі парсингу** (див. розширення сервера) + **частини по фрагментах** + **стримінг WAV на диск**.

## Архітектура цільового рішення

```text
                    ┌── SettingsViewModel ──────────────────────────┐
                    │ голос / швидкість / чанкування / формат mp3|wav│
                    │ AudioOutputDirectory (новий, default Downloads)│
                    └──────────────────────┬────────────────────────┘
                                           │ читає
[PDF вибрано / перетягнуто]                ▼
   ReaderViewModel ─── parse батчами 100 стор. ─── POST /api/parse_file (start_page/page_count)
            │   прогрес: "Сторінки 100–200 з 2000"
            ▼
   ITextChunker.Split (батч тексту → фрагменти)
            ▼
   ReaderBookExportService ──► SynthesizeAsync (послідовно, retry ×3)
            │                         │
            │                         ▼
            │              WAV-фрагмент → WavStreamWriter → tmp WAV частини на диску
            │                         │
            │              частини назбиралось ~12000 символів → закрити WAV
            │                         │
            ▼                         ▼ (MP3 лише для mp3-режиму)
   ConvertAsync(tmp WAV) ─────►  Book_001.mp3 (атомний rename з .tmp)
            │
            ├─ прогрес: "Синтез 1234 з 18750 · Частина 003/42"
            ├─ Маніфест {Book}.manifest.json поруч ── (Фаза 2B/2C)
            └─ скасування (CancellationToken з кнопки)
```

### Концепції дублюються не в UI
- Доступна тільки Reader-сторінка: ім'я файлу, розмір, прогресбар, кнопки «Вибрати PDF…», «Обробити», «Скасувати», (у Фазі 2C) «Продовжити», статуси/помилки.
- перетягування (`AllowDrop`, `DragDropEventArgs.GetFileNames()` в Avalonia) — на `ReaderView`.
- файл PDF вибирається через `IFileOpenDialogService` (новий, `Views/Services/`, фільтр `*.pdf`).
- папка в Settings вибирається через picker тек (`OpenFolderPickerAsync`) — новий `IFolderPickerService` у `Views/Services/`.

### Розмір частини
Стала константа на старті (потім — за бажання — винести в конфіг):
- Ціль: **≈12 000 символів** (~15 хв аудіо, WAV частини ≈ 40 МБ).
- Фрагмент ніколи не рветься: частини збираються з цілих `TextFragment`.

### Маніфест (деталі — Фази 2B/2C)
- Файл: поруч із частинами, `{ім'я книги}.manifest.json`, атомний запис (temp + rename, як у `JsonSettingsService`).
- Вміст: повний шлях + розмір + LastWriteUtc PDF; скупшот голос/швидкість/чанкування/формат; `lastCompletedFragment`; список завершених частин (номер + кількість фрагментів у ній); застосовується після кожної завершеної частини + при скасуванні/помилці.
- На «Продовжити»: перевірити, що PDF не мінявся (шлях+розмір+дата); перепарсити батчами; прогнати чанкер; пропустити фрагменти ≤ `lastCompletedFragment`; писати з наступної частини.

## Фаза 1 — MVP (PDF → Book_001.mp3…, прогрес, скасування, папка в Settings, Quick TTS мовчки)

### 1.1 Сервер: мінімальне розширення parse (дані → бекенд)
- `Server_py/server.py`:
  - `api_parse_file` (~рядок 623): приймає опціональні form-поля `start_page` (0-based, default 0) та `page_count` (default = all); для PDF ріже `reader.pages[start:start+count]`.
  - `extract_text_from_pdf(file_stream, start=0, count=None)` — повертає текст лише слайсу; для DOCX/ODT/TXT (`page_count` ігнорується) і без полів поведінка — як раніше.
  - У відповідь додати `total_pages` (для не-PDF — `null`). Зворотна сумісність: старий клієнт зайве поле ігнорує.
- `Doc/server/API.md` (секція `POST /api/parse_file`): описати нові поля у тому ж коміті.
- Обмеження: скановані PDF (нема текстового шару) → `extract_text` порожній. На MVP — детектуємо порожній батч і показуємо помилку «У файлі не знайдено текстового шару (можливо, скан)»; OCR — out of scope цієї версії.

### 1.2 Клієнт: parse батчами
- `Core/Interfaces/ITtsApiClient.cs`: новий метод `ParseFileRangeAsync(Stream, string fileName, int startPage, int pageCount, CancellationToken)` → `ParsedFileText` (текст + `total_pages`). Існуючий `ParseFileAsync` лишити для DOCX/ODT/TXT і для теперішнього референсу.
- `Core/Models/ParsedFileText.cs`: `Text`, `TotalPages` (nullable).
- `Infrastructure/Api/TtsApiClient.cs`: реалізація (form: `file`, `start_page`, `page_count`); `TextResponseDto` — додати `[JsonPropertyName("total_pages")] TotalPages`.
- Батчпарсинг виконується в `ReaderViewModel` (або — краще — у book-export сервісі): для PDF — крок 100 сторінок, поки `startPage < totalPages`; кожен батч — окремий HTTP-виклик (файл перезаливається — на localhost прийнятень), кожен уписується в 5-хв тайм-аут.

### 1.3 Налаштування: папка для аудіо (і для Reader, і для Quick TTS)
- `Core/Models/AppConfig.cs`: нова властивість `AudioOutputDirectory` (`string?`), `null`/порожньо = динамічне default.
- Новий хелпер (на вибір на старті роботи — `Core/` чи `Infrastructure/Storage/`): `AudioOutputPath.ResolveDefault()` → `Path.Combine(UserProfile, "Downloads")`, якщо нема — `Personal`; `Resolve(configured)` → повний шлях. Пояснити в XML-коментарі, чому не `SpecialFolder` (нема Downloads).
- `SettingsViewModel`: властивість `AudioOutputDirectory`; `ApplyConfig`/`SaveAsync` — додати туди; ВАЛІДАЦІЯ при збереженні: абсолютний шлях, `Directory.CreateDirectory` (створюємо, якщо нема), перевірка на запис (probe-файл, видалити одразу); помилка — українською. Збереження у `config.json` — без змін логіки `JsonSettingsService` (він просто серіалізує `AppConfig`).
- `SettingsView.axaml`: TextBox (той самий binding) + кнопка «Оглянути…» (команда в VM → `IFolderPickerService.PickFolderAsync(currentPath)` → записання шляху назад у властивість).
- `Views/Services/AvaloniaFolderPickerService.cs` (новий) + `Core/Interfaces/IFolderPickerService.cs`: обгортка `IStorageProvider.OpenFolderPickerAsync` (Call тільки з UI потоку, як у save-сервісу).
- Quick TTS: `QuickTtsViewModel.ExportCommand` більше не відкриває `IFileSaveDialogService`, а:
  - резолвить папку (`AudioOutputPath.Resolve(Settings.AudioOutputDirectory)`),
  - генерує ім'я `UA_TTS_yyyy-MM-dd_HH-mm[-ss]` + розширення за `Settings.ExportFormat`,
  - при колізії — `…_1`, `…_2` (перевірка `File.Exists`, не перезапис мовчки),
  - передає повний шлях у `AudioExportRequest.DestinationPath` (атомний запис уже є в `AudioExportService`).
  - `IFileSaveDialogService` лишається в DI (не ламаємо поточних споживачів), але Quick TTS його не викликає; хінт у UI оновлюється («збережеться в …»).
- Reader: ім'я частини — від імені PDF без розширення (`Book_001.mp3`), частини в ту саму папку; колізії — як у Quick TTS (`_1`, `_2`).

### 1.4 Стримінг WAV і сервіс книг (ізольовано від Quick TTS)
- `Infrastructure/Audio/WavStreamWriter.cs` (новий): `IDisposable`, пише PCM-дані по мірі надходження (`WritePcm(byte[] dataChunk)`), на `Dispose`/`FlushAsync` дописує/переписує RIFF-заголовок на місце (44 байти зарезервовано на старті). ВАЛІДАЦІЯ фрагментів — переиспользувати логіку `WavAudioConcatenator.ExtractDataChunk` (зробити її `internal` зі спільним хелпером, або викликати з нового класу через `internal static`; принаймні не копіювати дублікат без причини). Те саме розділення RIFF/wavefmt/data, підтримка чанків до/після `data`.
- `Core/Interfaces/IReaderBookExportService.cs` + `Infrastructure/Audio/ReaderBookExportService.cs` (нові): метод виду
  `ExportBookAsync(BookExportRequest request, IProgress<BookExportProgress>, CancellationToken)`,
  де `BookExportRequest` містить: шлях до PDF, вихідну папку, ім'я базове, формат, голос, швидкість, чанкування, розмір батчу парсингу, цільовий розмір частини.
  - Цикл: `while startPage < totalPages` → `ParseFileRangeAsync` → `ITextChunker.Split` → накопичувач фрагментів → Synthesis (послідовно, `ITtsApiClient.SynthesizeAsync`, retry ×3 з логуванням) → `WavStreamWriter.WritePcm` → набравши ≈12000 символів — закрити WAV → (mp3) `ConvertAsync(tmpWav)` → атомний rename у `Book_NNN.mp3`; для wav — перейменувати tmp →фінал.
  - Прогрес: новий тип `BookExportProgress` (етап `Parsing`/`Synthesizing`/`WritingPart`, поточна сторінка/всього, поточний фрагмент/всього поки відомий, поточна частина) — у VM мапимо на текст/відсоток грубо (сторінки+фрагменти).
  - Скасування: `CancellationToken` — зупинити, прибрати незавершений `*.tmp`.
  - Послідовність: ніколи паралельно (GPU), як в інших сервісах.
- Реєстрація в `App.axaml.cs` (DI тільки там).

### 1.5 Reader UI + VM
- `ViewModels/Tabs/ReaderViewModel.cs`: повна заміна з placeholder → DI-конструктор (`ITtsApiClient`/`ITextChunker`/`SettingsViewModel`/`IReaderBookExportService`/`IFileOpenDialogService`/логер), `public partial class`.
- Властивості: `SourceFileName`, `SourceFileSizeText`, `IsProcessing`, `ProgressText`, `ProgressPercent`, `StatusMessage`, `ErrorMessage`, готові частини (список шляхів, для простоти — текстовий рядок «Готово: …»).
- Команди: `PickPdfCommand` (діалог → запам'ятати шлях), `ProcessCommand` (запускає book-export, `IncludeCancelCommand`), `CancelCommand` (скасування), `ResetCommand` (новий файл).
- Шлях PDF до book-export беремо з діалогу (IFileOpenDialog повертає шлях); файловий потік відкриваємо в сервісі на час обробки.
- `Views/Tabs/ReaderView.axaml`: drop-зона (`AllowDrop`, `DragDropEventArgs`), кнопка «Вибрати PDF…», прогресбар (детермінований, коли відомий %), «Скасувати», статуси, хінт («Текст не показується. Частини збережуться в теку з налаштувань: …»). `x:DataType` обов'язковий.
- `Views/Tabs/ReaderView.axaml.cs` — `Design.IsDesignMode` → `DesignData.Reader`.
- `Views/Tabs/QuickTtsView.axaml` — текст кнопки «Зберегти аудіо…» оновити (напр. «Зберегти аудіо (в папку з налаштувань)»), хінт про місце збереження.
- `ViewModels/Design/DesignData.cs`: прев'ю для Reader + фейки `IFileOpenDialogService`/`IFolderPickerService`; `QuickTts` прев'ю і далі створюється вручну.
- `ViewModels/MainWindowViewModel.cs:71`: `Reader` перестає бути `new()`, отримує VM через DI.
- DI в `App.axaml.cs`: зареєструвати нові сервіси й `ReaderViewModel` (singleton, як інші Tabs).

### 1.6 Документація Фази 1
- `Doc/server/API.md` — parse-розширення (1.1).
- `Doc/user/Configuration.md` — нова опція папки аудіо + default Downloads.
- `Doc/user/User_Guide.md` — Reader більше не placeholder, поведінка Quick TTS (мовчки в папку).
- `Doc/architecture/Flows.md` — нова прогулянка Reader.
- `Doc/Roadmap.md` — рядок Reader прибрати з «Out of scope» (або позначити як «реалізовано в …»).
- `Doc/development/Manual_Test_Scenarios.md` — сценарії: малий PDF (1 частина), сканування, скасування, Quick TTS в папку.

## Фаза 2A — Стійкість експорту (без resume)
Окремі кроки, кожен — свій коміт+ручна перевірка; маніфесту тут ще нема.

1. Retry/skip fragменту остаточно: після ×3 скидаємо фрагмент, логуємо (`ILogger`) і продовжуємо, при помилці на частині — частину не пишемо як готову, tmp чистимо, помилка — у UI. (Частково закладається в Фазі 1, тут — остаточна полірування і ручні сценарії.)
2. Прогрес/ETA детальніший: швидкість синтезів (сек/фрагмент) і оцінка часу завершившись.
3. Обробка колізій імен: якщо `Book_001.mp3` вже існує і не належить цій книзі — починати нумерацію з вільного номера, статус у UI.
4. Doc sync (Scenarios, Troubleshooting).

## Фаза 2B — Маніфест: запис (без читання/resume)
1. `ReaderManifest` (модель у `Core/Models/`): PDF-шлях/розмір/дата, снапшот налаштувань, `lastCompletedFragment`, список частин.
2. Сервіс `ReaderManifestStore` (`Infrastructure/Storage/`): атомний запис одного JSON поруч із частинами (`{книга}.manifest.json`); виклики після кожної завершеної частини + на скасуванні/помилці.
3. Book-export приймає `manifestPath` і викликає store всередині циклу (всередині частини — тільки in-memory лічильник).
4. Ручні сценарії: перервати на 2/3 → перевірити, що маніфест і частини на місці.

## Фаза 2C — Маніфест: читання і «Продовжити»
1. Store: читання, валідація (PDF існує, розмір/дата збігаються, формат/голос/швидкість/чанкування схожі — за потреби питаємо користувача чи почати з нуля).
2. ReaderViewModel: кнопка «Продовжити» активна, коли для вибраного PDF є маніфест; `ProcessCommand` або пропускає фрагменти ≤ `lastCompletedFragment` (прогреш «Пропущено N готових»), або стартує з нуля.
3. Нумерація частин продовжується з маніфесту, а не з 1.
4. Doc sync: сценарії resume, видалення маніфесту вручну, що станеться при переміщенні PDF.

## Поведінкові деталі (до погодження перед стартом)
- Ім'я базове книга: `Path.GetFileNameWithoutExtension(pdf)`, очищення недозволених символів, порожнє ім'я → `Book`.
- Кінець повної частини для WAV: tmp → rename у фінал (існує вже атомний патерн).
- Гучність: у синтезі фікс `Volume = 1.0` (як у `AudioExportService`), як і раніше, — читату конфіг гучності плеєра тут не застосовуємо.
- Форматування тривалого часу/прогресу — UA-рядки, як у решті VM.
- Усі публічні методи — `ConfigureAwait(false)` де доречно (паттерн проєкту), XML-коментарі англійською, UI/лог/помилки — українською, `[ObservableProperty]` у VM, `#nullable enable`, guard clauses.
- Спільний вибір папки (Settings) і збереження (Reader/Quick TTS) — одна резолв-логіка, не три копії mapping `Downloads`.

## Перевірка без тест-проєкту
- `dotnet build` — 0 попереджень, 0 помилок.
- Ручні сценарії файл `Doc/development/Manual_Test_Scenarios.md` (після Фази 1 — додати Reader-розділ).
- Тимчасові harneси (якщо потрібні) — поза репозиторієм, видаляти після.
- Сервер: `curl`-приклади з `API.md` для parse-батчів (PDF, DOCX без змін, порожній скан).
- Нагрузковий прогін: 100-сторінковий PDF; для 2000+ — прогнати на реальній книзі у фоновому режимі (синтез тривалий) і переконатися: пам'ять стабільна, частини з'являються по ходу, скасування чистить tmp.

## Що НЕ робимо в цій версії
- OCR сканів.
- DOCX/ODT/TXT UI (сервер вміє).
- Відтворення в mini-player з Reader.
- Історії/списку раніше оброблених книг.
- Налаштування розміру частини (константа).
- Нові ендпоінти сервера (тільки поля parse).

## Кроки старту після затвердження
1. Фаза 1.1 (сервер) → `dotnet build` + `curl` перевірка parse-батчів.
2. Фаза 1.3 (папка Settings) → Quick TTS мовчки в папку → ручна перевірка Quick TTS.
3. Фаза 1.2+1.4+1.5 (клієнт Reader) → ручні сценарії малого PDF (1–3 частини).
4. Фаза 1.6 docs → коміт Фази 1.
5. Фази 2A → 2B → 2C (окремі ітерації, кожна зі своїм ручним прогіном).
