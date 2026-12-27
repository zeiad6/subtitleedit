"""Normalization rules R1..R8, strict mode, and tokenization.

Every case is a string from ``fixtures/text_fixtures.json``; the expected values
are spelled out here so a rule change fails loudly instead of drifting.
"""

import unittest
import unicodedata

from asr_eval.normalization import (
    ALEF_FOLD,
    ARABIC_MARKS,
    TATWEEL,
    characters,
    normalize_text,
    nfc,
    tokens,
)
from asr_eval.metrics import wer_rate

from tests import load_fixture, text_case

ALEF_MAKSURA = "\u0649"
YEH = "\u064a"
TEH_MARBUTA = "\u0629"
SHADDA = "\u0651"


class NormalizationRulesTests(unittest.TestCase):
    def test_r1_nfc_composition_applies_in_both_modes(self):
        case = text_case("madda-decomposed")
        composed = "\u0622"
        self.assertEqual(nfc(case["reference"]), composed)
        self.assertEqual(normalize_text(case["reference"], "strict"), composed)
        # NFC first composes alef + madda, then R4 folds that alef shape in
        # normalized mode; strict mode stops after NFC.
        self.assertEqual(normalize_text(case["reference"], "normalized"), "ا")
        self.assertEqual(
            wer_rate(case["reference"], case["hypothesis"], "strict").rate, 0.0
        )

    def test_r1_is_nfc_not_nfkc(self):
        # NFKC would rewrite the latin small ligature fi and the numero sign;
        # this harness must not apply compatibility folding in either mode.
        for text in ("\ufb01", "\u2116", "\u00bd"):
            self.assertEqual(normalize_text(text, "strict"), text)
        for text in ("\ufb01", "\u00bd"):
            self.assertEqual(normalize_text(text, "normalized"), text)
            self.assertNotEqual(unicodedata.normalize("NFKC", text), normalize_text(text, "normalized"))
        # The numero sign is a symbol (So), so the independent R7 deletes it in
        # normalized mode; that is not an NFKC compatibility rewrite.
        self.assertEqual(normalize_text("\u2116", "normalized"), "")

    def test_r2_diacritics_removed_only_in_normalized(self):
        case = text_case("diacritics")
        strict = normalize_text(case["reference"], "strict")
        normalized = normalize_text(case["reference"], "normalized")
        self.assertEqual(strict.count(SHADDA), 1)
        self.assertIn("\u064e", strict)  # fatha survives in strict mode
        self.assertEqual(normalized, "كل")
        self.assertEqual(normalized, normalize_text(case["hypothesis"], "normalized"))

    def test_r2_every_documented_arabic_mark_is_removed(self):
        for mark in ARABIC_MARKS:
            self.assertEqual(unicodedata.category(mark), "Mn", mark)
            self.assertEqual(normalize_text("\u0643" + mark, "normalized"), "\u0643")
            self.assertEqual(normalize_text("\u0643" + mark, "strict"), "\u0643" + mark)

    def test_r3_tatweel_removed(self):
        case = text_case("tatweel")
        normalized = normalize_text(case["reference"], "normalized")
        self.assertEqual(normalized, "الحمد")
        self.assertNotIn(TATWEEL, normalized)
        self.assertEqual(strict_count(case["reference"], TATWEEL), 6)
        self.assertIn(TATWEEL, normalize_text(case["reference"], "strict"))

    def test_r4_alef_variants_fold(self):
        for case_id in (
            "alef-hamza-above",
            "alef-hamza-below",
            "alef-madda",
            "alef-wasla",
        ):
            case = text_case(case_id)
            self.assertEqual(
                normalize_text(case["reference"], "normalized"),
                normalize_text(case["hypothesis"], "normalized"),
                case_id,
            )

    def test_r4_fold_table_is_exactly_four_shapes(self):
        self.assertEqual(set(ALEF_FOLD), {"\u0623", "\u0625", "\u0622", "\u0671"})
        self.assertEqual(set(ALEF_FOLD.values()), {"\u0627"})

    def test_r5_yeh_maqsura_not_folded(self):
        case = text_case("yeh-maqsura-preserved")
        reference = normalize_text(case["reference"], "normalized")
        hypothesis = normalize_text(case["hypothesis"], "normalized")
        self.assertIn(ALEF_MAKSURA, reference)
        self.assertIn(YEH, hypothesis)
        self.assertNotIn(ALEF_MAKSURA, hypothesis)
        self.assertNotIn(YEH, reference)
        # The distinction survives in BOTH modes: rate is 1.0 either way.
        self.assertEqual(wer_rate(case["reference"], case["hypothesis"], "strict").rate, 1.0)
        self.assertEqual(
            wer_rate(case["reference"], case["hypothesis"], "normalized").rate, 1.0
        )

    def test_r5_teh_marbuta_not_folded(self):
        case = text_case("teh-marbuta-preserved")
        reference = normalize_text(case["reference"], "normalized")
        self.assertEqual(reference.count(TEH_MARBUTA), 2)
        self.assertNotIn("\u0647", reference)  # heh never appears
        self.assertEqual(ALEF_FOLD.get(TEH_MARBUTA), None)

    def test_r6_ascii_case_folding_only(self):
        case = text_case("ascii-case")
        self.assertEqual(
            normalize_text(case["reference"], "normalized"),
            normalize_text(case["hypothesis"], "normalized"),
        )
        self.assertEqual(normalize_text("Hello Ä", "normalized"), "hello Ä")
        self.assertEqual(normalize_text("Hello", "strict"), "Hello")

    def test_r7_arabic_and_ascii_punctuation_deleted(self):
        arabic = text_case("punctuation-arabic")
        self.assertEqual(normalize_text(arabic["reference"], "normalized"), "هل تعمل يا صديقي")
        ascii_case = text_case("punctuation-ascii")
        # Deleted, not replaced by a space: 'v1.0!' becomes 'v10'.
        self.assertEqual(normalize_text(ascii_case["reference"], "normalized"), "device model v10")
        self.assertEqual(
            normalize_text(ascii_case["reference"], "normalized"),
            normalize_text(ascii_case["hypothesis"], "normalized"),
        )
        self.assertIn("\u060c", normalize_text(arabic["reference"], "strict"))

    def test_r7_digits_are_kept(self):
        case = text_case("arabic-indic-digits")
        normalized = normalize_text(case["reference"], "normalized")
        self.assertEqual(normalized, "عام ١٩٨٥ م")
        self.assertIn("\u0661", normalized)  # Arabic-Indic digit one survives
        self.assertNotEqual(
            wer_rate(case["reference"], case["hypothesis"], "normalized").rate, 0.0
        )

    def test_r8_format_characters_removed(self):
        case = text_case("bidi-controls")
        reference = normalize_text(case["reference"], "normalized")
        self.assertEqual(reference, normalize_text(case["hypothesis"], "normalized"))
        self.assertNotIn("\u200f", reference)
        self.assertIn("\u200f", normalize_text(case["reference"], "strict"))

    def test_tokenization_collapses_unicode_whitespace(self):
        case = text_case("whitespace-collapse")
        self.assertEqual(tokens(case["reference"], "strict"), ["كلمة", "أخرى"])
        self.assertEqual(tokens(case["reference"], "strict"), tokens(case["hypothesis"], "strict"))
        self.assertEqual(tokens("", "strict"), [])
        self.assertEqual(tokens("   \t\n ", "strict"), [])
        self.assertEqual(tokens("كلمة أخرى", "strict"), ["كلمة", "أخرى"])

    def test_characters_exclude_whitespace_only(self):
        self.assertEqual(characters("a b", "strict"), ["a", "b"])
        self.assertEqual(characters("قال مرحبا", "strict"), list("قالمرحبا"))
        self.assertEqual(len(characters("قال مرحبا", "strict")), 8)

    def test_normalization_is_idempotent(self):
        cases = load_fixture("text_fixtures.json")["cases"]
        strings = [case["reference"] for case in cases] + [
            case["hypothesis"] for case in cases
        ]
        for text in strings:
            once = normalize_text(text, "normalized")
            self.assertEqual(normalize_text(once, "normalized"), once, text)
            strict_once = normalize_text(text, "strict")
            self.assertEqual(normalize_text(strict_once, "strict"), strict_once, text)

    def test_unknown_mode_raises(self):
        with self.assertRaises(ValueError):
            normalize_text("abc", "aggressive")
        with self.assertRaises(ValueError):
            tokens("abc", "nfkc")

    def test_empty_reference_cases(self):
        empty_ref = text_case("empty-reference-nonempty-hypothesis")
        self.assertEqual(tokens(empty_ref["reference"], "strict"), [])
        both = text_case("empty-both")
        self.assertEqual(tokens(both["reference"], "normalized"), [])
        self.assertEqual(tokens(both["hypothesis"], "normalized"), [])


def strict_count(text, character):
    return normalize_text(text, "strict").count(character)


if __name__ == "__main__":
    unittest.main()