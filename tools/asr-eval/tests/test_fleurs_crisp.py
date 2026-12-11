"""Offline unit tests for FLEURS TSV/SRT parsing and archive path containment."""

import pathlib
import tarfile
import tempfile
import unittest

import fleurs_crisp


class FleursParsingTests(unittest.TestCase):
    def test_parse_tsv_uses_raw_reference_and_samples(self):
        rows = fleurs_crisp.parse_tsv(
            "1\tclip.wav\tمرحبا، بالعالم\tمرحبا بالعالم\tletters\t32000\tFEMALE\n",
            1,
        )
        self.assertEqual(rows[0]["filename"], "clip.wav")
        self.assertEqual(rows[0]["reference"], "مرحبا، بالعالم")
        self.assertEqual(rows[0]["duration_seconds"], 2.0)
        self.assertEqual(rows[0]["sample_rate_hz"], 16000)

    def test_dataset_id_and_language_are_explicit(self):
        rows = fleurs_crisp.parse_tsv("1\tclip.wav\tHello world\tHello world\tletters\t16000\tMALE\n", 1, "en_us")
        self.assertTrue(rows[0]["id"].startswith("en_us-test-"))
        self.assertEqual(fleurs_crisp.DATASETS["en_us"]["language"], "en")
        self.assertEqual(fleurs_crisp.DATASETS["en_us"]["clips"], 647)

    def test_parse_tsv_rejects_short_or_shortened_input(self):
        with self.assertRaises(ValueError):
            fleurs_crisp.parse_tsv("too\tshort\n", 1)
        with self.assertRaises(ValueError):
            fleurs_crisp.parse_tsv("", 1)

    def test_srt_text_discards_indices_and_timings(self):
        text = "1\n00:00:00,000 --> 00:00:01,500\nأول سطر\nثانٍ\n\n2\n00:00:01,500 --> 00:00:02,000\nتمام\n"
        self.assertEqual(fleurs_crisp.srt_text(text), "أول سطر ثانٍ تمام")
        self.assertEqual(fleurs_crisp.srt_text("1\n00:00:00,000 --> 00:00:01,000\n"), "")


class ArchiveContainmentTests(unittest.TestCase):
    def test_parent_traversal_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            archive = pathlib.Path(directory) / "bad.tar"
            with tarfile.open(archive, "w") as tar:
                source = pathlib.Path(directory) / "payload"
                source.write_text("x", encoding="utf-8")
                tar.add(source, arcname="../escape")
            with self.assertRaises(RuntimeError):
                fleurs_crisp.safe_extract(archive, pathlib.Path(directory) / "out")

    def test_regular_file_is_extracted_with_mode(self):
        with tempfile.TemporaryDirectory() as directory:
            archive = pathlib.Path(directory) / "good.tar"
            with tarfile.open(archive, "w") as tar:
                source = pathlib.Path(directory) / "payload"
                source.write_text("safe", encoding="utf-8")
                source.chmod(0o755)
                tar.add(source, arcname="bin/crispasr")
            output = pathlib.Path(directory) / "out"
            fleurs_crisp.safe_extract(archive, output)
            extracted = output / "bin" / "crispasr"
            self.assertEqual(extracted.read_text(encoding="utf-8"), "safe")
            self.assertTrue(extracted.stat().st_mode & 0o100)


if __name__ == "__main__":
    unittest.main()
