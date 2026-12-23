import argparse
import os
import sys
import builtins
import warnings
import json
import re
import io
import glob
import logging
import multiprocessing
from pathlib import Path


# --- Portable paths (source tree and PyInstaller-frozen executable) ---
# Voices and the dictionary are looked up next to the executable (frozen)
# or next to this file (source tree), never relative to the working directory.
def _detect_base_dir():
    if getattr(sys, "frozen", False):
        return Path(sys.executable).resolve().parent
    return Path(__file__).resolve().parent


BASE_DIR = _detect_base_dir()


def _default_data_dir():
    """Writable data directory (log file, Hugging Face cache).

    For the packaged (frozen) server this is the package folder next to
    the executable (<UA_TTS_Server>/), so the whole package is
    self-contained and portable. In the source tree it stays in the
    per-user application data folder. On Windows the name is lowercase
    "ua-tts" to match the path the client uses for the server log file.
    """
    if getattr(sys, "frozen", False):
        return BASE_DIR
    if sys.platform == "win32":
        base = os.environ.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
        return Path(base) / "ua-tts"
    xdg = os.environ.get("XDG_DATA_HOME")
    base = Path(xdg) if xdg else Path.home() / ".local" / "share"
    return base / "ua-tts"


DATA_DIR = _default_data_dir()
_DEFAULT_LOG_FILE = DATA_DIR / "logs" / "server.log"
_DEFAULT_HF_HOME = DATA_DIR / "hf"


def _parse_args():
    parser = argparse.ArgumentParser(description="UA TTS Server (StyleTTS2, Flask).")
    parser.add_argument("--log-file", default=str(_DEFAULT_LOG_FILE),
                        help="path to the log file (default: %(default)s)")
    parser.add_argument("--log-level", default="INFO",
                        choices=["DEBUG", "INFO", "WARNING", "ERROR"],
                        help="log level for standard library loggers (default: %(default)s)")
    parser.add_argument("--port", type=int, default=5000, help="port to listen on (default: %(default)s)")
    parser.add_argument("--check", action="store_true",
                        help="check that critical imports work, then exit without loading the model")
    return parser.parse_args()


ARGS = _parse_args()

# The model cache lives in the user data directory, so the first start
# downloads it there and later starts work offline. An already set HF_HOME
# is respected. This must be set before transformers/huggingface_hub import.
os.environ.setdefault("HF_HOME", str(_DEFAULT_HF_HOME))

# On Windows the console may use a legacy code page; force UTF-8 so that
# Ukrainian log lines are not shown as mojibake.
if sys.platform == "win32":
    for _stream in (sys.stdout, sys.stderr):
        try:
            _stream.reconfigure(encoding="utf-8", errors="replace")
        except Exception:
            pass

# The root logger is configured only after the Tee replacement below, so
# Flask/werkzeug lines ("Running on ...") also land in the log file.
# (basicConfig captures sys.stderr at call time.)

# --- Logging: every print goes to the console and to the log file ---
_LOG_PATH = Path(ARGS.log_file)
try:
    _LOG_PATH.parent.mkdir(parents=True, exist_ok=True)
    if _LOG_PATH.is_file() and _LOG_PATH.stat().st_size > 10 * 1024 * 1024:
        os.replace(_LOG_PATH, _LOG_PATH.with_suffix(".log.1"))
    _LOG_FILE = io.open(_LOG_PATH, "a", encoding="utf-8", errors="replace", buffering=1)
except Exception:
    _LOG_FILE = None


class _Tee:
    """Writes to several streams at once (console + log file)."""

    def __init__(self, *streams):
        self._streams = streams

    def write(self, data):
        for stream in self._streams:
            if stream is None:
                continue
            try:
                stream.write(data)
                stream.flush()
            except Exception:
                pass
        return len(data)

    def flush(self):
        for stream in self._streams:
            if stream is None:
                continue
            try:
                stream.flush()
            except Exception:
                pass

    def isatty(self):
        return any(getattr(s, "isatty", lambda: False)() for s in self._streams if s is not None)


_CONSOLE_OUT = sys.stdout
_CONSOLE_ERR = sys.stderr
sys.stdout = _Tee(_CONSOLE_OUT, _LOG_FILE)
sys.stderr = _Tee(_CONSOLE_ERR, _LOG_FILE)

logging.basicConfig(level=getattr(logging, ARGS.log_level, logging.INFO))

print(f" [i] Лог сервера: {_LOG_PATH}")


# --- Bundled ffmpeg (placed next to the frozen executable) ---
def _find_bundled_ffmpeg():
    preferred = "ffmpeg.exe" if sys.platform == "win32" else "ffmpeg"
    roots = [BASE_DIR]
    meipass = getattr(sys, "_MEIPASS", None)
    if meipass:
        roots.append(Path(meipass))
    for root in roots:
        folder = root / "ffmpeg"
        exact = folder / preferred
        if exact.is_file():
            return exact
        # imageio-ffmpeg names its binary e.g. ffmpeg-linux-x86_64-v9.0.2.
        if folder.is_dir():
            for candidate in sorted(folder.glob("ffmpeg*")):
                if candidate.is_file():
                    return candidate
    return None


_BUNDLED_FFMPEG = _find_bundled_ffmpeg()

# --- FIX 1: Encoding fix for Windows ---
_real_open = builtins.open

def _utf8_open(*args, **kwargs):
    mode = 'r'
    if len(args) > 1:
        mode = args[1]
    elif 'mode' in kwargs:
        mode = kwargs['mode']
    
    if 'b' not in mode and 'encoding' not in kwargs:
        kwargs['encoding'] = 'utf-8'
        
    return _real_open(*args, **kwargs)

builtins.open = _utf8_open
# -------------------------------------------------------------

warnings.filterwarnings("ignore", category=SyntaxWarning)
warnings.filterwarnings("ignore", category=UserWarning)


def _run_check():
    """Import check for CI smoke tests: no model is loaded, no download."""
    import importlib
    modules = [
        "torch",
        "flask",
        "styletts2_inference.models",
        "ukrainian_word_stress",
        "ipa_uk",
        "verbalizer",
    ]
    for name in modules:
        importlib.import_module(name)
    print(f" [i] Перевірка імпортів успішна: {', '.join(modules)}")
    return 0


if ARGS.check:
    sys.exit(_run_check())


from deep_translator import GoogleTranslator

import torch
import scipy.io.wavfile
import numpy as np
from flask import Flask, request, send_file, jsonify
from unicodedata import normalize

# --- IMPORT DOC PARSERS ---
try:
    from pypdf import PdfReader
except ImportError:
    PdfReader = None

try:
    import docx
except ImportError:
    docx = None

try:
    from odf.opendocument import load as load_odf
    from odf.text import P
except ImportError:
    load_odf = None
# ---------------------------

if _BUNDLED_FFMPEG is not None:
    os.environ["PATH"] = str(_BUNDLED_FFMPEG.parent) + os.pathsep + os.environ.get("PATH", "")
    print(f" [i] FFmpeg: пакетний {_BUNDLED_FFMPEG}")
else:
    try:
        import static_ffmpeg
        static_ffmpeg.add_paths()
        print(" [i] FFmpeg шляхи додано через static_ffmpeg")
    except ImportError:
        pass

from styletts2_inference.models import StyleTTS2
from ukrainian_word_stress import Stressifier, StressSymbol
from ipa_uk import ipa
from verbalizer import verbalize

try:
    if _BUNDLED_FFMPEG is not None:
        warnings.filterwarnings("ignore", message="Couldn't find ffmpeg.*")
    from pydub import AudioSegment
    from pydub.utils import which
    if _BUNDLED_FFMPEG is not None:
        AudioSegment.converter = str(_BUNDLED_FFMPEG)
    # With a bundled ffmpeg the converter is set explicitly; pydub's own
    # "Couldn't find ffmpeg" warning (PATH has no file literally named
    # "ffmpeg") is noise then.
    if _BUNDLED_FFMPEG is None and which("ffmpeg") is None:
        print(" [!] УВАГА: Pydub не бачить ffmpeg")
except ImportError:
    pass

app = Flask(__name__)

# --- FIX 2: INCREASED REQUEST SIZE LIMIT TO 500 MB ---
# Previously it was 16MB, which caused large files to be rejected with error 413 (Payload Too Large),
# which could be perceived by the client as a 401 or a connection failure.
app.config['MAX_CONTENT_LENGTH'] = 500 * 1024 * 1024  
# -------------------------------------------------------

# --- FIX 3: ADDED CORS HEADERS FOR BROWSER EXTENSIONS ---
@app.after_request
def after_request(response):
    response.headers.add('Access-Control-Allow-Origin', '*')
    response.headers.add('Access-Control-Allow-Headers', 'Content-Type,Authorization')
    response.headers.add('Access-Control-Allow-Methods', 'GET,PUT,POST,DELETE,OPTIONS')
    return response
# -------------------------------------------------------------

# --- Settings ---
device = 'cuda' if torch.cuda.is_available() else 'cpu'
print(f"Використовується пристрій: {device}")

print("Завантаження StyleTTS2...")
model = StyleTTS2(hf_path='patriotyk/styletts2_ukrainian_multispeaker', device=device)

voices = {}
print("Сканування голосів...")
voice_files = glob.glob(os.path.join(BASE_DIR, "voices", "*.pt"))
if not voice_files: voice_files = glob.glob(os.path.join(BASE_DIR, "*.pt"))

for file_path in voice_files:
    voice_name = os.path.splitext(os.path.basename(file_path))[0]
    try:
        voices[voice_name] = torch.load(file_path, map_location=device)
        print(f" [+] Завантажено голос: {voice_name}")
    except Exception as e:
        print(f" [!] Помилка завантаження {voice_name}: {e}")

stressify = Stressifier()

# --- PRONUNCIATION DICTIONARY AND AUTO-TRANSLITERATION ---
dict_rules = []
latin_dict_rules = []

# --- DICTIONARY LOAD STATE (surfaced via GET /api/health) ---
# None means the dictionary was loaded; otherwise the load error text.
dictionary_error = None

# --- TEXT REPLACEMENTS BEFORE SYNTHESIS ---
# Literal (old, new) pairs applied in order at the start of prepare_text.
# To add a rule, append one tuple here; no other code change is needed.
TEXT_REPLACEMENTS = [(";", " . ")]

def load_dictionary():
    global dict_rules, latin_dict_rules, dictionary_error
    dict_path = os.path.join(BASE_DIR, "dictionary.json")
    if not os.path.exists(dict_path):
        dictionary_error = "Файл dictionary.json не знайдено; синтез без словника."
        print(f" [!] {dictionary_error}")
        return

    try:
        with open(dict_path, "r", encoding="utf-8") as f:
            custom_dict = json.load(f)

        if not isinstance(custom_dict, dict):
            raise ValueError("Кореневий елемент має бути об'єктом.")

        sorted_keys = sorted(custom_dict.keys(), key=len, reverse=True)
        rules = []
        latin_rules = []
        skipped = 0
        for key in sorted_keys:
            val = custom_dict[key]
            if not key or not isinstance(val, str) or not val:
                print(f" [!] Пропущено правило словника: {key!r}")
                skipped += 1
                continue
            pattern_str = re.escape(key)
            prefix = r'\b' if (key[0].isalnum() or key[0] == '_') else ''
            suffix = r'\b' if (key[-1].isalnum() or key[-1] == '_') else ''
            final_pattern = f"{prefix}{pattern_str}{suffix}"
            rule = (re.compile(final_pattern, re.IGNORECASE), val)
            rules.append(rule)
            if re.search(r'[a-zA-Z]', key):
                latin_rules.append(rule)
        dict_rules = rules
        latin_dict_rules = latin_rules
        dictionary_error = None
        print(f" [i] Словник завантажено: {len(rules)} правил.")
        if skipped:
            print(f" [!] Пропущено битих правил словника: {skipped}")
    except Exception as e:
        dictionary_error = f"Помилка словника: {e}; синтез без словника."
        print(f" [!] {dictionary_error}")

load_dictionary()

SERVER_VERSION = "1.0.0"
print(
    f"UA TTS Server v{SERVER_VERSION} | Python {sys.version.split()[0]} | "
    f"пристрій: {device} | голосів: {len(voices)} | лог: {_LOG_PATH}"
)

def transliterate_english_to_ukrainian(text):
    mappings_multi = [
        (r"tion\b", "шн"), (r"sion\b", "шн"), (r"ture\b", "чер"),
        (r"sh", "ш"), (r"ch", "ч"), (r"kh", "х"), (r"zh", "ж"), (r"th", "т"), (r"ph", "ф"),
        (r"qu", "кв"), (r"ck", "к"), (r"wh", "в"), (r"wr", "р"),
        (r"ee", "і"), (r"ea", "і"), (r"oo", "у"), (r"ou", "ау"), (r"ai", "ей"), (r"ay", "ей"),
        (r"ie", "і"), (r"ei", "ей"), (r"ju", "джу"), (r"yo", "йо"), (r"ya", "я"),
        (r"kn", "н"),
    ]
    mappings_single = {
        'a': 'а', 'b': 'б', 'c': 'к', 'd': 'д', 'e': 'е', 'f': 'ф', 
        'g': 'г', 'h': 'х', 'i': 'і', 'j': 'дж', 'k': 'к', 'l': 'л', 
        'm': 'м', 'n': 'н', 'o': 'о', 'p': 'п', 'q': 'к', 'r': 'р', 
        's': 'с', 't': 'т', 'u': 'ю', 'v': 'в', 'w': 'в', 'x': 'кс', 
        'y': 'і', 'z': 'з'
    }
    processed = text.lower()
    for en, ua in mappings_multi:
        processed = re.sub(en, ua, processed)
    result = ""
    for char in processed:
        result += mappings_single.get(char, char)
    return result

def apply_dictionary_and_translit(text):
    if not text: return text
    if dict_rules:
        for pattern, replacement in dict_rules:
            text = pattern.sub(replacement, text)
    english_words = re.findall(r'\b[a-zA-Z]+\b', text)
    english_words = set(english_words)
    for word in english_words:
        transliterated = transliterate_english_to_ukrainian(word)
        text = re.sub(r'\b' + re.escape(word) + r'\b', transliterated, text, flags=re.IGNORECASE)
    return text

def apply_text_replacements(text):
    if not text: return text
    for old, new in TEXT_REPLACEMENTS:
        text = text.replace(old, new)
    return text

def apply_latin_dictionary(text):
    if not text: return text
    for pattern, replacement in latin_dict_rules:
        text = pattern.sub(replacement, text)
    return text

def prepare_text(text):
    text = apply_text_replacements(text)
    text = apply_latin_dictionary(text)
    text = verbalize(text)
    return apply_dictionary_and_translit(text)

# --- Helper functions ---

# The model call handles at most this many tokens; longer parts are
# split as text (never mid-word) until every piece fits. The model itself
# caps the sequence length at 512 tokens (above that it raises a tensor
# size error), so this limit must stay below 512.
MAX_TOKENS = 500

def split_to_parts(text):
    split_symbols = '.?!:;\n'
    parts = ['']
    index = 0
    for s in text:
        parts[index] += s
        if s in split_symbols and len(parts[index]) > 30:
            index += 1
            parts.append('')
    return [p.strip() for p in parts if p.strip()]

def split_long_text(text):
    """Splits text in two at the best boundary near the middle.

    Boundary priority: a sentence end, then clause punctuation, then a word
    space; the closest candidate to the middle wins. Both halves are
    non-empty and strictly shorter than the input. Returns [text] unchanged
    when no boundary exists (the caller then falls back to a hard cut).
    """
    text = text.strip()
    if len(text) < 2:
        return [text]

    middle = len(text) // 2
    best = -1
    best_rank = -1
    for i, symbol in enumerate(text[:-1]):
        if text[i + 1] not in ' \t\n':
            continue
        if symbol in '.!?…':
            rank = 2
        elif symbol in ';:,—–-':
            rank = 1
        else:
            continue
        best_distance = abs(best - middle) if best >= 0 else None
        if best < 0 or abs(i - middle) < best_distance or (
                abs(i - middle) == best_distance and rank > best_rank):
            best, best_rank = i, rank

    if best < 0:
        space = text.rfind(' ', 0, middle + 1)
        if space <= 0:
            space = text.find(' ', middle + 1)
        if space <= 0:
            return [text]
        best = space

    head, tail = text[:best + 1].strip(), text[best + 1:].strip()
    if not head or not tail:
        return [text]
    return [head, tail]

def clean_text(text):
    text = normalize('NFKC', text)
    text = text.replace('+', StressSymbol.CombiningAcuteAccent)
    text = re.sub(r'[᠆‐‑‒–—―⁻₋−⸺⸻]', '-', text)
    return text

# --- FILE PARSING HELPERS ---

def extract_text_from_pdf(file_stream, start=0, count=None):
    if not PdfReader: raise ImportError("pypdf not installed")
    reader = PdfReader(file_stream)
    pages = reader.pages
    total = len(pages)
    start = max(0, min(start, total))
    end = total if count is None else min(total, start + max(0, count))
    text = []
    for page in pages[start:end]:
        txt = page.extract_text()
        if txt: text.append(txt)
    return "\n".join(text), total

def extract_text_from_docx(file_stream):
    if not docx: raise ImportError("python-docx not installed")
    doc = docx.Document(file_stream)
    return "\n".join([para.text for para in doc.paragraphs])

def extract_text_from_odt(file_stream):
    if not load_odf: raise ImportError("odfpy not installed")
    doc = load_odf(file_stream)
    return "\n".join([str(p) for p in doc.getElementsByType(P)])

# --- API Endpoints ---

@app.route('/api/voices', methods=['GET'])
def api_get_voices():
    return jsonify(list(voices.keys()))

@app.route('/api/health', methods=['GET'])
def api_health():
    return jsonify({
        "status": "ok",
        "device": device,
        "voices": len(voices),
        "model": "patriotyk/styletts2_ukrainian_multispeaker",
        "dictionary": {
            "rules": len(dict_rules),
            "error": dictionary_error,
        },
    })

@app.route('/api/verbalize', methods=['POST'])
def api_verbalize():
    data = request.json
    text = data.get('text', '')

    if not text: return jsonify({"error": "No text"}), 400

    try:
        text = prepare_text(text)
        return jsonify({"text": text})
    except Exception as e:
        print(f"Verbalization error: {e}")
        return jsonify({"error": str(e)}), 500

@app.route('/api/synthesize', methods=['POST'])
def api_synthesize():
    data = request.json
    text = data.get('text', '')
    voice_name = data.get('voice')
    speed = data.get('speed', 1.0)
    volume = data.get('volume', 1.0) 
    do_translate = data.get('translate', False) # NEW PARAMETER: determines whether translation is needed

    # --- TRANSLATION BLOCK (runs ONLY if do_translate == True) ---
    if do_translate and text:
        try:
            # Translate to Ukrainian with automatic source language detection
            text = GoogleTranslator(source='auto', target='uk').translate(text)
            print(f" [Переклад для розширення]: {text}")
        except Exception as e:
            print(f" [!] Помилка перекладу: {e}")
    # -----------------------------------------------------------------

    style = voices.get(voice_name)
    if style is None:
        if voices: style = voices[list(voices.keys())[0]]
        else: return jsonify({"error": "No voices loaded"}), 500

    try:
        text = prepare_text(text)
        parts = split_to_parts(text)
        audio_segments = []

        with torch.no_grad():
            queue = list(parts)
            while queue:
                part = queue.pop(0)
                cleaned = clean_text(part)
                stressed = stressify(cleaned)
                phonemes = ipa(stressed)

                if not phonemes: continue

                dropped = sorted({c for c in phonemes if c not in model.tokenizer.vocab_dict})
                if dropped:
                    print(f" [!] Модель пропускає символи {''.join(dropped)} у фрагменті: {part}")

                tokens = model.tokenizer.encode(phonemes)
                if len(tokens) > MAX_TOKENS:
                    subs = split_long_text(part)
                    if len(subs) > 1:
                        print(f" [i] Довгий фрагмент поділено ({len(tokens)} токенів).")
                        queue = subs + queue
                        continue
                    print(f" [!] Фрагмент обрізано до {MAX_TOKENS} токенів: {part}")
                    tokens = tokens[:MAX_TOKENS]

                wav_tensor = model(tokens, speed=speed, s_prev=style)
                audio_segments.append(wav_tensor)

        if not audio_segments:
            return jsonify({"error": "No audio generated"}), 500

        full_audio = torch.cat(audio_segments, dim=0).cpu().numpy()
        
        if volume != 1.0:
            full_audio = full_audio * volume

        full_audio = np.clip(full_audio, -1.0, 1.0)
        full_audio = (full_audio * 32767).astype(np.int16)
        
        buffer = io.BytesIO()
        scipy.io.wavfile.write(buffer, 24000, full_audio)
        buffer.seek(0)
        return send_file(buffer, mimetype="audio/wav")

    except Exception as e:
        print(f"Synthesis Error: {e}")
        return jsonify({"error": str(e)}), 500

@app.route('/api/convert', methods=['POST'])
def api_convert():
    if 'file' not in request.files: return jsonify({"error": "No file"}), 400
    file = request.files['file']
    fmt = request.form.get('format', 'mp3')
    try:
        audio = AudioSegment.from_wav(file)
        out_buf = io.BytesIO()
        audio.export(out_buf, format=fmt)
        out_buf.seek(0)
        return send_file(out_buf, mimetype=f"audio/{fmt}")
    except Exception as e:
        return jsonify({"error": str(e)}), 500

@app.route('/api/parse_file', methods=['POST'])
def api_parse_file():
    if 'file' not in request.files: return jsonify({"error": "No file"}), 400
    file = request.files['file']
    filename = file.filename.lower()
    
    try:
        # Optional page range for PDF (used by the Reader for large books):
        # start_page is 0-based, page_count limits the slice. Ignored for other formats.
        def _int_field(name, default):
            try:
                return int(request.form.get(name, default))
            except (TypeError, ValueError):
                return default
        start_page = _int_field('start_page', 0)
        page_count = _int_field('page_count', -1)
        text = ""
        total_pages = None
        if filename.endswith('.pdf'):
            text, total_pages = extract_text_from_pdf(
                file, start=start_page, count=None if page_count < 0 else page_count)
        elif filename.endswith('.docx'):
            text = extract_text_from_docx(file)
        elif filename.endswith('.odt'):
            text = extract_text_from_odt(file)
        elif filename.endswith('.txt'):
            text = file.read().decode('utf-8', errors='ignore')
        else:
            return jsonify({"error": "Unsupported format"}), 400

        return jsonify({"text": text, "total_pages": total_pages})
    except ImportError as ie:
        return jsonify({"error": f"Missing library: {ie}"}), 500
    except Exception as e:
        return jsonify({"error": str(e)}), 500

if __name__ == '__main__':
    if getattr(sys, "frozen", False):
        multiprocessing.freeze_support()
    app.run(host="127.0.0.1", port=ARGS.port, debug=False)