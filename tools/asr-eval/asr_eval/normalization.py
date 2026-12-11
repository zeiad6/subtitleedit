"""Text normalization for ASR scoring, with two explicit modes.

Every rule applied by :func:`normalize_text` is documented here and pinned by
``tests/test_normalization.py``. The guiding constraint is *avoid
dialect-destructive over-normalization*: this module never rewrites dialect
words, never merges yeh/alef-maqsura variants, never folds teh marbuta, never
converts Arabic-Indic digits, and never maps dialect to Modern Standard Arabic.
It only removes decoration (vowel marks, tatweel, bidi controls) and resolves
the purely orthographic alef-shaping ambiguity, because those are transcription
conventions rather than recognition content.

Modes
-----
``strict``
    Unicode NFC composition only. Diacritics, tatweel, alef variants, yeh
    variants, teh marbuta, punctuation, symbols, letter case, bidi controls and
    digits are all preserved exactly as written.
``normalized``
    NFC, then the rules R2..R8 below.

Rules, applied in this order to the ``normalized`` mode
-------------------------------------------------------
R1  NFC (``unicodedata.normalize("NFC", text)``). Canonical equivalence only:
    no compatibility folding (NFKC is deliberately NOT used, it would rewrite
    digits and compatibility presentation forms).
R2  Remove every combining mark: characters whose Unicode general category is
    ``Mn``. In Arabic script these are the vowel marks (harakat, U+064B-U+065F),
    the Quranic annotation marks (U+0610-U+061A, U+06D6-U+06ED), the maddah and
    hamza marks (U+0653-U+0655) and the superscript alef (U+0670). ASR output
    is essentially never diacritized, so scoring a diacritized reference
    against an undiacritized hypothesis measures a convention, not recognition.
R3  Remove tatweel / kashida (U+0640). Purely typographic elongation.
R4  Fold the four alef shapes to bare alef (U+0627): U+0623 (alef with hamza
    above), U+0625 (alef with hamza below), U+0622 (alef with madda above) and
    U+0671 (alef wasla). These four shapes are spelling variants of the same
    sound and ASR engines are inconsistent about which one they emit.
R5  (deliberately absent) Do NOT fold U+064A (yeh) to U+0649 (alef maksura) or
    the reverse, and do NOT fold U+0629 (teh marbuta) to U+0647 (heh). Those
    pairs carry morphological and dialect information: final *-i* vs *-a*
    distinguishes Egyptian verb forms and names, and teh marbuta vs heh
    distinguishes dialect words that a dialect ASR is supposed to get right.
    Folding them would silently change what is being measured.
R6  ASCII case folding: ``A-Z`` become ``a-z``. Non-ASCII letters are left
    alone (no ``str.casefold``, which would rewrite e.g. German sharp s and
    would not help Arabic). Code-switched English words are case-inconsistent
    across ASR engines and references.
R7  Remove Unicode punctuation (category ``P*``) and symbols (category ``S*``):
    ASCII punctuation, the Arabic comma U+060C, Arabic semicolon U+061B,
    Arabic question mark U+061F and so on. Punctuation is deleted, not replaced
    by a space - the same convention used by common WER normalizers - and the
    rule is applied identically to reference and hypothesis, so it cannot bias
    either side. Digits (category ``Nd``) and letters are kept.
R8  Remove zero-width / bidi format characters (category ``Cf``): U+200E LRM,
    U+200F RLM, U+200C ZWNJ, U+200D ZWJ, U+00AD soft hyphen, U+FEFF BOM. They
    are invisible and no ASR engine emits them.

Whitespace is collapsed to single ASCII spaces by tokenization, which uses
``str.split()`` (Unicode whitespace runs, no empty tokens; Python documents that
"splitting an empty string or a string consisting of just whitespace ... returns
[]"). Whitespace itself is never inserted or removed inside a word by any rule.
"""

import unicodedata

from . import NORMALIZED, STRICT


def nfc(text):
    """R1: canonical composition. Applied in BOTH modes."""
    return unicodedata.normalize("NFC", text)


TATWEEL = "\u0640"

# R4 - the four alef shapes that fold onto bare alef U+0627.
ALEF_FOLD = {
    "\u0623": "\u0627",  # أ  ALEF WITH HAMZA ABOVE
    "\u0625": "\u0627",  # إ  ALEF WITH HAMZA BELOW
    "\u0622": "\u0627",  # آ  ALEF WITH MADDA ABOVE
    "\u0671": "\u0627",  # ٱ  ALEF WASLA
}

# R2 - spelled out for documentation and tests. Some code points inside the
# broad Quranic annotation block are Cf/Po rather than combining marks, so filter
# by the same general category the implementation uses instead of mislabelling them.
def _mn_codepoints(*ranges):
    return "".join(
        chr(codepoint)
        for bounds in ranges
        for codepoint in range(*bounds)
        if unicodedata.category(chr(codepoint)) == "Mn"
    )


ARABIC_MARKS = _mn_codepoints(
    (0x0610, 0x061B),  # Quranic annotation signs
    (0x064B, 0x0660),  # harakat + vowel marks
    (0x0670, 0x0671),  # superscript alef
    (0x06D6, 0x06EE),  # Quranic annotation marks
)

# R7 example set; enforcement is by general category, not by this list.
ARABIC_PUNCTUATION = "\u060c\u061b\u061f\u066a\u066b\u066c"  # ، ؛ ؟ ٪ ٫ ٬

ASCII_CASE = {c: c + 32 for c in range(ord("A"), ord("Z") + 1)}


def _fold_ascii_case(text):
    return text.translate(ASCII_CASE)


def normalize_text(text, mode):
    """Return ``text`` under ``mode`` (``strict`` or ``normalized``).

    ``strict`` performs R1 (NFC) and nothing else. ``normalized`` performs
    R1..R8 in the documented order. Unknown modes raise ``ValueError``.
    """
    if mode == STRICT:
        return nfc(text)
    if mode != NORMALIZED:
        raise ValueError("unknown normalization mode: %r" % (mode,))

    out = []
    for ch in nfc(text):
        category = unicodedata.category(ch)
        if category == "Mn":  # R2 vowel/Quranic marks
            continue
        if ch == TATWEEL:  # R3
            continue
        ch = ALEF_FOLD.get(ch, ch)  # R4
        if "A" <= ch <= "Z":  # R6
            ch = chr(ord(ch) + 32)
        if category.startswith("P") or category.startswith("S"):  # R7
            continue
        if category == "Cf":  # R8
            continue
        out.append(ch)
    return "".join(out)


def tokens(text, mode):
    """Whitespace tokenization of ``text`` under ``mode``.

    Tokenization happens after normalization, so the ``normalized`` mode also
    collapses punctuation runs and consecutive whitespace into word boundaries.
    """
    return normalize_text(text, mode).split()


def characters(text, mode):
    """Characters of ``text`` under ``mode``, whitespace excluded.

    Used for CER. Whitespace is the word boundary and is already scored by WER,
    so it is excluded here; in ``strict`` mode punctuation is kept and therefore
    counted, in ``normalized`` mode R7 has already deleted it.
    """
    return [ch for ch in normalize_text(text, mode) if not ch.isspace()]