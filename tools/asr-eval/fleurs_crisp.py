#!/usr/bin/env python3
"""Run pinned FLEURS ar_eg/en_us evaluations with the verified CrispASR CPU binary.

No Python packages are installed. Engine, model and audio-archive bytes are verified before
use; the pinned TSV's measured SHA-256 is retained. This runner is deliberately explicit that
one process is launched per clip, so wall time includes process/model initialization every time.
"""

import argparse
import datetime
import hashlib
import json
import pathlib
import re
import shutil
import stat
import subprocess
import sys
import tarfile
import time
import urllib.request

FLEURS_REVISION = "70bb2e84b976b7e960aa89f1c648e09c59f894dd"
FLEURS_BASE = "https://huggingface.co/datasets/google/fleurs/resolve/" + FLEURS_REVISION
DATASETS = {
    "ar_eg": {
        "language": "ar",
        "clips": 428,
        "audio_url": FLEURS_BASE + "/data/ar_eg/audio/test.tar.gz",
        "audio_sha256": "787dc348725c0924ff58c8e379d4ef41a7e488dc2ab2990a0eba4a063856edb1",
        "audio_size": 243532527,
        "tsv_url": FLEURS_BASE + "/data/ar_eg/test.tsv",
    },
    "en_us": {
        "language": "en",
        "clips": 647,
        "audio_url": FLEURS_BASE + "/data/en_us/audio/test.tar.gz",
        "audio_sha256": "d9c2e37b41aacd41bc283554a0a82b5476b36887049774ecb2819dcaaa55a356",
        "audio_size": 289851356,
        "tsv_url": FLEURS_BASE + "/data/en_us/test.tsv",
    },
}
ENGINE_URL = (
    "https://github.com/CrispStrobe/CrispASR/releases/download/v0.8.56/"
    "crispasr-linux-x86_64.tar.gz"
)
ENGINE_SHA256 = "d753528f250c7b17194067caa76b086fbed42331d7c06628671cf25be9155107"
MODELS = {
    "rumble-2-flash-q8_0": {
        "backend": "qwen3",
        "url": "https://huggingface.co/cstr/rumble-2-flash-GGUF/resolve/main/rumble-2-flash-q8_0.gguf",
        "filename": "rumble-2-flash-q8_0.gguf",
        "sha256": "a00f6ffc3b8db2ff32ae9d54b6f70bb90ba351937030f903b828543a751bf5bb",
        "size": 657019392,
        "license": "apache-2.0",
    },
    "qwen3-asr-0.6b-q4_k": {
        "backend": "qwen3",
        "url": "https://huggingface.co/cstr/qwen3-asr-0.6b-GGUF/resolve/main/qwen3-asr-0.6b-q4_k.gguf",
        "filename": "qwen3-asr-0.6b-q4_k.gguf",
        "sha256": "968e5695eaa8a6cafa2da1e080869072fdba8f3509c4b8dc1f489d519629bc91",
        "size": 669367968,
        "license": "apache-2.0",
    },
}
SRT_TIME = re.compile(r"^\s*\d+\s*$|^\s*\d{1,2}:\d{2}:\d{2}[,.]\d+\s+-->")


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def download(url, destination, expected_sha256=None, expected_size=None):
    destination = pathlib.Path(destination)
    destination.parent.mkdir(parents=True, exist_ok=True)
    if destination.exists():
        actual = sha256(destination)
        if (expected_sha256 is None or actual == expected_sha256) and (
            expected_size is None or destination.stat().st_size == expected_size
        ):
            return actual
        destination.unlink()

    part = destination.with_name(destination.name + ".part")
    part.unlink(missing_ok=True)
    request = urllib.request.Request(url, headers={"User-Agent": "SubtitleEdit-ASR-Eval/1.0"})
    try:
        with urllib.request.urlopen(request, timeout=120) as response, part.open("xb") as output:
            shutil.copyfileobj(response, output, length=1 << 20)
        actual = sha256(part)
        if expected_sha256 is not None and actual != expected_sha256:
            raise RuntimeError("SHA-256 mismatch for %s: expected %s, got %s" % (url, expected_sha256, actual))
        if expected_size is not None and part.stat().st_size != expected_size:
            raise RuntimeError("size mismatch for %s: expected %d, got %d" % (url, expected_size, part.stat().st_size))
        part.replace(destination)
        return actual
    except Exception:
        part.unlink(missing_ok=True)
        raise


def contained(root, path):
    root = root.resolve()
    path = path.resolve()
    try:
        path.relative_to(root)
    except ValueError as error:
        raise RuntimeError("archive entry escapes extraction root: %s" % path) from error


def safe_extract(archive, root):
    """Extract regular files and contained symlinks; reject hardlinks/special files."""
    root = pathlib.Path(root)
    root.mkdir(parents=True, exist_ok=True)
    with tarfile.open(archive, "r:*") as tar:
        for member in tar:
            name = pathlib.PurePosixPath(member.name)
            if name.is_absolute() or ".." in name.parts:
                raise RuntimeError("unsafe archive path: %s" % member.name)
            destination = root.joinpath(*name.parts)
            contained(root, destination)
            if member.isdir():
                destination.mkdir(parents=True, exist_ok=True)
            elif member.isfile():
                destination.parent.mkdir(parents=True, exist_ok=True)
                source = tar.extractfile(member)
                if source is None:
                    raise RuntimeError("cannot read archive entry: %s" % member.name)
                with source, destination.open("wb") as output:
                    shutil.copyfileobj(source, output, length=1 << 20)
                destination.chmod(stat.S_IMODE(member.mode))
            elif member.issym():
                link_target = pathlib.PurePosixPath(member.linkname)
                if link_target.is_absolute():
                    raise RuntimeError("absolute archive symlink: %s" % member.name)
                destination.parent.mkdir(parents=True, exist_ok=True)
                contained(root, destination.parent / link_target)
                if destination.exists() or destination.is_symlink():
                    destination.unlink()
                destination.symlink_to(member.linkname)
            else:
                raise RuntimeError("unsupported archive entry type: %s" % member.name)


def parse_tsv(text, limit, dataset="ar_eg"):
    rows = []
    for line_number, line in enumerate(text.splitlines(), 1):
        if not line.strip():
            continue
        fields = line.split("\t")
        if len(fields) < 6:
            raise ValueError("TSV line %d has fewer than six fields" % line_number)
        samples = int(fields[5])
        rows.append(
            {
                "id": "%s-test-%04d-%s" % (dataset, len(rows) + 1, fields[1].rsplit(".", 1)[0]),
                "filename": fields[1],
                "reference": fields[2],
                "duration_seconds": samples / 16000.0,
                "sample_rate_hz": 16000,
            }
        )
        if len(rows) >= limit:
            break
    if len(rows) != limit:
        raise ValueError("requested %d clips but parsed %d" % (limit, len(rows)))
    return rows


def extract_selected_audio(archive, rows, destination):
    destination = pathlib.Path(destination)
    destination.mkdir(parents=True, exist_ok=True)
    wanted = {row["filename"]: row for row in rows}
    found = set()
    with tarfile.open(archive, "r:gz") as tar:
        for member in tar:
            basename = pathlib.PurePosixPath(member.name).name
            if basename not in wanted or not member.isfile():
                continue
            source = tar.extractfile(member)
            if source is None:
                raise RuntimeError("cannot read audio entry: %s" % member.name)
            with source, (destination / basename).open("wb") as output:
                shutil.copyfileobj(source, output, length=1 << 20)
            found.add(basename)
            if len(found) == len(wanted):
                break
    missing = sorted(set(wanted) - found)
    if missing:
        raise RuntimeError("selected audio files missing from archive: %s" % ", ".join(missing))


def srt_text(text):
    lines = []
    for line in text.splitlines():
        if not line.strip() or SRT_TIME.match(line):
            continue
        if "-->" in line:
            continue
        lines.append(line.strip())
    return " ".join(lines).strip()


def read_transcript(clip_dir):
    candidates = sorted(clip_dir.glob("*.srt"))
    if not candidates:
        return None
    preferred = clip_dir / "input.srt"
    path = preferred if preferred in candidates else candidates[0]
    return srt_text(path.read_text(encoding="utf-8-sig"))


def max_rss_kib(log_text):
    match = re.search(r"Maximum resident set size \(kbytes\):\s*(\d+)", log_text)
    return int(match.group(1)) if match else None


def log_text(value):
    if value is None:
        return ""
    if isinstance(value, bytes):
        return value.decode("utf-8", errors="replace")
    return value


def run_model(model_id, model, engine, rows, audio_dir, output_dir, dataset_id, language):
    model_dir = output_dir / model_id
    model_dir.mkdir(parents=True, exist_ok=True)
    utterances = []
    runtime_rows = []
    for row in rows:
        clip_dir = model_dir / row["id"]
        clip_dir.mkdir(parents=True, exist_ok=True)
        audio_source = audio_dir / row["filename"]
        audio_input = clip_dir / "input.wav"
        if not audio_input.exists():
            audio_input.symlink_to(audio_source)
        command = [
            "/usr/bin/time", "-v", str(engine),
            "--backend", model["backend"], "-l", language, "-m", str(model["path"]),
            "-f", str(audio_input), "--output-srt",
        ]
        started = time.perf_counter()
        error = None
        try:
            completed = subprocess.run(
                command,
                cwd=clip_dir,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                text=True,
                encoding="utf-8",
                errors="replace",
                timeout=900,
                check=False,
            )
            wall = time.perf_counter() - started
            (clip_dir / "stdout.log").write_text(completed.stdout, encoding="utf-8")
            (clip_dir / "stderr.log").write_text(completed.stderr, encoding="utf-8")
            transcript = read_transcript(clip_dir)
            if completed.returncode != 0:
                error = "crispasr exited %d" % completed.returncode
            elif transcript is None:
                error = "no SRT transcript was produced"
            max_rss = max_rss_kib(completed.stderr)
        except subprocess.TimeoutExpired as exception:
            wall = time.perf_counter() - started
            error = "crispasr exceeded the 900-second per-clip timeout"
            transcript = None
            max_rss = None
            (clip_dir / "stdout.log").write_text(log_text(exception.stdout), encoding="utf-8")
            (clip_dir / "stderr.log").write_text(log_text(exception.stderr), encoding="utf-8")
        if error is not None:
            transcript = ""
        utterances.append(
            {
                "id": row["id"],
                "reference_text": row["reference"],
                "hypothesis_text": transcript or "",
                "audio": {
                    "duration_seconds": row["duration_seconds"],
                    "path": row["filename"],
                    "sample_rate_hz": row["sample_rate_hz"],
                },
            }
        )
        runtime_rows.append(
            {
                "id": row["id"],
                "audio_seconds": row["duration_seconds"],
                "wall_seconds": wall,
                "rtf_process_per_clip": wall / row["duration_seconds"] if row["duration_seconds"] else None,
                "max_rss_kib": max_rss,
                "failure": error,
                "log_dir": str(clip_dir),
            }
        )
        print("%s %s: %.2fs, failure=%s" % (model_id, row["id"], wall, error), flush=True)

    payload = {
        "schema_version": "1.0",
        "dataset": {
            "name": "google/fleurs %s test" % dataset_id,
            "language": language,
            "source_revision": FLEURS_REVISION,
            "license": "cc-by-4.0",
            "notes": "Raw reference transcription is TSV field 3. Clips are the first N rows, not a random sample.",
        },
        "models": [
            {
                "id": model_id,
                "hash": "sha256:" + model["sha256"],
                "hash_source": "Hugging Face Git LFS metadata; verified after download",
            }
        ],
        "modes": ["strict", "normalized"],
        "utterances": utterances,
    }
    input_path = model_dir / "input.json"
    input_path.write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    completed = subprocess.run(
        [sys.executable, "-m", "asr_eval", str(input_path), "-o", str(model_dir / "output.json")],
        cwd=pathlib.Path(__file__).resolve().parent,
        check=False,
    )
    if completed.returncode != 0:
        raise RuntimeError("asr_eval failed for %s" % model_id)
    failures = [row for row in runtime_rows if row["failure"]]
    audio_seconds = sum(row["audio_seconds"] for row in runtime_rows)
    wall_seconds = sum(row["wall_seconds"] for row in runtime_rows)
    runtime = {
        "model": model_id,
        "clips": len(runtime_rows),
        "failed_clips": len(failures),
        "failure_rate": len(failures) / len(runtime_rows),
        "audio_seconds": audio_seconds,
        "wall_seconds": wall_seconds,
        "rtf_process_per_clip_sum": wall_seconds / audio_seconds if audio_seconds else None,
        "peak_max_rss_kib": max((row["max_rss_kib"] or 0 for row in runtime_rows), default=0) or None,
        "timing_scope": "One new crispasr process per clip; includes process/model initialization on every clip. Not a persistent-server throughput measurement.",
        "rows": runtime_rows,
    }
    (model_dir / "runtime.json").write_text(json.dumps(runtime, indent=2) + "\n", encoding="utf-8")
    return runtime


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--work-dir", required=True)
    parser.add_argument("--output-dir", required=True)
    parser.add_argument("--dataset", choices=sorted(DATASETS), default="ar_eg")
    parser.add_argument("--clips", type=int, default=0, help="number of leading test rows; 0 means the full split")
    parser.add_argument("--models", default=",".join(MODELS))
    return parser.parse_args(argv)


def main(argv=None):
    args = parse_args(argv)
    dataset_id = args.dataset
    dataset = DATASETS[dataset_id]
    clip_count = args.clips if args.clips > 0 else dataset["clips"]
    if clip_count < 1 or clip_count > dataset["clips"]:
        raise ValueError("--clips must be between 1 and %d for %s, or 0 for the full split" % (dataset["clips"], dataset_id))
    model_ids = args.models.split(",")
    unknown = sorted(set(model_ids) - set(MODELS))
    if unknown:
        raise ValueError("unknown models: %s" % ", ".join(unknown))
    work = pathlib.Path(args.work_dir).resolve()
    output = pathlib.Path(args.output_dir).resolve()
    output.mkdir(parents=True, exist_ok=True)
    cache = work / "cache"
    engine_archive = cache / "crispasr-linux-x86_64.tar.gz"
    download(ENGINE_URL, engine_archive, ENGINE_SHA256)
    safe_extract(engine_archive, work / "engine")
    engines = sorted(path for path in (work / "engine").rglob("crispasr") if path.is_file())
    if not engines:
        raise RuntimeError("crispasr executable not found in verified archive")
    engine = engines[0]
    engine.chmod(engine.stat().st_mode | stat.S_IXUSR)
    version = subprocess.run([str(engine), "--version"], capture_output=True, text=True, check=False)
    (output / "engine-version.txt").write_text(version.stdout + version.stderr, encoding="utf-8")
    if version.returncode != 0:
        raise RuntimeError("crispasr --version failed with %d" % version.returncode)

    tsv_path = cache / (dataset_id + "-test.tsv")
    tsv_sha = download(dataset["tsv_url"], tsv_path)
    rows = parse_tsv(tsv_path.read_text(encoding="utf-8-sig"), clip_count, dataset_id)
    audio_archive = cache / (dataset_id + "-test.tar.gz")
    download(dataset["audio_url"], audio_archive, dataset["audio_sha256"], dataset["audio_size"])
    extract_selected_audio(audio_archive, rows, work / "audio")
    for model_id in model_ids:
        model = dict(MODELS[model_id])
        model["path"] = cache / model["filename"]
        download(model["url"], model["path"], model["sha256"], model["size"])
        run_model(model_id, model, engine, rows, work / "audio", output, dataset_id, dataset["language"])

    manifest = {
        "created_at_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "dataset": {
            "name": "google/fleurs",
            "config": dataset_id,
            "split": "test",
            "revision": FLEURS_REVISION,
            "license": "cc-by-4.0",
            "tsv_sha256": tsv_sha,
            "audio_archive_sha256": dataset["audio_sha256"],
            "audio_archive_size": dataset["audio_size"],
            "selection": "first N TSV rows (the full split when --clips=0)",
            "clips": clip_count,
        },
        "engine": {"url": ENGINE_URL, "sha256": ENGINE_SHA256},
        "models": [{"id": model_id, **{k: v for k, v in MODELS[model_id].items() if k != "path"}} for model_id in model_ids],
    }
    (output / "manifest.json").write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    failed = []
    comparison = {}
    for model_id in model_ids:
        runtime = json.loads((output / model_id / "runtime.json").read_text())
        scored = json.loads((output / model_id / "output.json").read_text())
        comparison[model_id] = {
            "aggregate": scored["aggregate"],
            "runtime": {key: value for key, value in runtime.items() if key != "rows"},
        }
        if runtime["failed_clips"]:
            failed.append((model_id, runtime["failed_clips"]))
    (output / "comparison.json").write_text(
        json.dumps(comparison, ensure_ascii=False, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )
    if failed:
        print("ASR run completed with failures: %s" % failed, file=sys.stderr)
        return 1
    print("ASR run completed successfully for %d %s clip(s) per model" % (clip_count, dataset_id))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
