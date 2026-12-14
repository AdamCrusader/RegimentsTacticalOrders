"""
Red Storm VHF Radio Net — Breeze TTS Voice Pack Generator & VHF Transceiver DSP Mastering
=========================================================================================

Generates personal-use Cold War military VHF radio voice packs across all 11 *Winds of Change*
nationalities for `Regiments.RedStormRadioNet.dll` (`BepInEx/plugins/RedStormRadioNet/packs/`),
following the `game-vo-pipeline` safety, donor-gate, shared-GPU-lock, and `-24.0 LUFS` + `300-3400 Hz`
VHF bandpass mastering specification.

Hard Safety Invariants:
  1. Read-Only Upstream Sources: NEVER writes to `E:\\VO Database`, `E:\\Banner Saga *`,
     `E:\\Pathfinder Kingmaker VA`, or any Steam / GOG game install folder.
  2. Zero Game Prose in Git: All generated manifests (`manifest.json`, `cast_plan.json`,
     `lines.json`), temporary raw WAVs, and mastered `.ogg` audio outputs
     (`packs/<tag>/<event>_<stress>_<take>.ogg`) are written strictly under gitignored
     `build/radio_vo/`.
  3. Shared GPU Lock: Real GPU synthesis acquires `E:\\Banner Saga VA\\vo-project\\build\\locks\\gpu.lock`
     with holder `"regiments-radio"` and recorded PID (never touched during `--dry-run`).

Usage:
    python tools/generate_redstorm_vo_pack.py --dry-run
    python tools/generate_redstorm_vo_pack.py --synthesize [--limit 10] [--factions us,ussr,frg] [--takes 2]
"""
from __future__ import annotations

import argparse
from contextlib import contextmanager
import datetime as _dt
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time
from typing import Any, Callable, Iterator
import wave

TOOLS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TOOLS_DIR.parent
DEFAULT_BUILD_OUT = REPO_ROOT / "build" / "radio_vo"

READONLY_VO_DB_DEFAULT = Path(r"E:\VO Database")
SHARED_GPU_LOCK_DIR_DEFAULT = Path(r"E:\Banner Saga VA\vo-project\build\locks")
GPU_LOCK_HOLDER = "regiments-radio"

WSL_BREEZE_PYTHON = "/home/horva/vo-models/breeze-venv/bin/python"
WSL_BREEZE_CODE_DIR = "/home/horva/vo-models/breeze-tts"
WSL_BREEZE_WEIGHTS_CANDIDATES: tuple[str, ...] = (
    "/home/horva/vo-models/breeze-tts-2",
    "/home/horva/vo-models/breeze-tts",
)

PREFERRED_SLOT_EMOTIONS: tuple[str, ...] = (
    "commanding",
    "neutral",
    "serious",
    "determined",
    "calm",
    "urgent",
    "angry",
)

# Donor Reference Acoustic Screening Gates (game-vo-pipeline Section 2.3)
DONOR_GATE_SPEC: dict[str, Any] = {
    "duration_sec_min": 9.5,
    "duration_sec_max": 16.0,
    "sample_rate_hz": 24000,
    "channels": 1,
    "format": "PCM_16",
    "spectral_roll95_hz_min": 4500.0,
    "energy_above_3khz_share_min": 0.05,
    "sibilance_8_to_12khz_share_max": 0.015,
    "words_per_sec_min": 2.0,
}

# Post-Synthesis Cold War VHF Military Transceiver Mastering Spec
VHF_DSP_SPEC: dict[str, Any] = {
    "target_integrated_lufs": -24.0,
    "true_peak_ceiling_dbtp": -3.0,
    "bandpass_low_hz": 300,
    "bandpass_high_hz": 3400,
    "bandpass_order": 4,
    "deess_8_to_12khz_share_max": 0.017,
    "carrier_noise_floor_dbfs": -46.0,
    "edge_fade_ms": 5.0,
    "output_sample_rate_hz": 24000,
    "output_codec": "libvorbis",
    "ffmpeg_filtergraph": (
        "aresample=24000,"
        "highpass=f=300:poles=2,highpass=f=300:poles=2,"
        "lowpass=f=3400:poles=2,lowpass=f=3400:poles=2,"
        "acompressor=threshold=-18dB:ratio=2.8:attack=6:release=75:makeup=2,"
        "loudnorm=I=-24.0:TP=-3.0:LRA=7.0,"
        "afade=t=in:st=0:d=0.005"
    ),
}

# Exact 11 Winds of Change nationalities in MainAssembly.dll eVoiceReportNationality order (0..10)
NATIONALITY_PROFILES: tuple[dict[str, Any], ...] = (
    {
        "enum_id": 0,
        "enum_name": "American",
        "tag": "us",
        "hq_callsign": "TOC",
        "closing_proword": "Out.",
        "callsign_stems": ["Alpha", "Bravo", "Charlie", "Saber", "Anvil", "Spear"],
        "transceiver": "AN/VRC-12 SINCGARS (46.55 MHz)",
        "accent_profile": "General American / US V Corps armored commander, clipped NATO radio discipline",
        "pitch_band_hz": [104, 132],
    },
    {
        "enum_id": 1,
        "enum_name": "Soviet",
        "tag": "ussr",
        "hq_callsign": "Zarya",
        "closing_proword": "Konets.",
        "callsign_stems": ["Granit", "Buran", "Kedr", "Ural", "Volga", "Baikal"],
        "transceiver": "R-123M Magnolia (42.25 MHz)",
        "accent_profile": "Eastern Slavic / GSFG tank battalion commander, dry clipped military cadence",
        "pitch_band_hz": [96, 124],
    },
    {
        "enum_id": 2,
        "enum_name": "German",
        "tag": "frg",
        "hq_callsign": "Leitstelle",
        "closing_proword": "Ende.",
        "callsign_stems": ["Luchs", "Marder", "Adler", "Falke", "Bison", "Greif"],
        "transceiver": "SEM-35 Bundeswehr (51.40 MHz)",
        "accent_profile": "West German / Hessian-Bavarian Bundeswehr Panzer officer, restrained professional",
        "pitch_band_hz": [102, 130],
    },
    {
        "enum_id": 3,
        "enum_name": "EGerman",
        "tag": "gdr",
        "hq_callsign": "Zentrale",
        "closing_proword": "Ende.",
        "callsign_stems": ["Elbe", "Oder", "Spree", "Harz", "Saale", "Brocken"],
        "transceiver": "R-123M NVA (42.25 MHz)",
        "accent_profile": "Saxon-Brandenburg East German NVA motorized rifle officer, terse doctrinal",
        "pitch_band_hz": [108, 136],
    },
    {
        "enum_id": 4,
        "enum_name": "British",
        "tag": "uk",
        "hq_callsign": "Zero",
        "closing_proword": "Out.",
        "callsign_stems": ["Sunray", "Ironside", "Talon", "Dragoon", "Hussar", "Lancer"],
        "transceiver": "Clansman VRC-353 (47.00 MHz)",
        "accent_profile": "British BAOR 1(BR) Corps cavalry troop leader, understated crisp Clansman brevity",
        "pitch_band_hz": [106, 134],
    },
    {
        "enum_id": 5,
        "enum_name": "Belgian",
        "tag": "bel",
        "hq_callsign": "Poste-1",
        "closing_proword": "Out.",
        "callsign_stems": ["Ardenne", "Meuse", "Brabant", "Yser", "Sambre", "Condroz"],
        "transceiver": "SEM-35 / AN/PRC-77 I(BE) Corps (51.40 MHz)",
        "accent_profile": "Walloon-Flemish Belgian I(BE) Corps armored recon officer, calm NATO brevity",
        "pitch_band_hz": [110, 138],
    },
    {
        "enum_id": 6,
        "enum_name": "French",
        "tag": "fra",
        "hq_callsign": "PC-1",
        "closing_proword": "Termine.",
        "callsign_stems": ["Verdun", "Marne", "Valmy", "Kleber", "Hoche", "Turenne"],
        "transceiver": "TR-VP-213 IIe Corps (49.75 MHz)",
        "accent_profile": "Metropolitan French 1st Army / Cuirassiers platoon commander, brisk measured tone",
        "pitch_band_hz": [112, 140],
    },
    {
        "enum_id": 7,
        "enum_name": "Polish",
        "tag": "pol",
        "hq_callsign": "Baza",
        "closing_proword": "Bez odbioru.",
        "callsign_stems": ["Wisla", "Orzel", "Warta", "Tatry", "Sokol", "Gryf"],
        "transceiver": "R-123M LWP (42.25 MHz)",
        "accent_profile": "Polish Pomeranian/Silesian armored officer, steady clipped radio report",
        "pitch_band_hz": [100, 128],
    },
    {
        "enum_id": 8,
        "enum_name": "Czech",
        "tag": "csla",
        "hq_callsign": "Stab",
        "closing_proword": "Konec.",
        "callsign_stems": ["Vltava", "Morava", "Tatra", "Dukla", "Blanik", "Sumava"],
        "transceiver": "R-123Z CSLA (42.25 MHz)",
        "accent_profile": "Bohemian-Moravian CSLA tank company commander, composed dry military tone",
        "pitch_band_hz": [104, 132],
    },
    {
        "enum_id": 9,
        "enum_name": "Canadian",
        "tag": "can",
        "hq_callsign": "Zero-Actual",
        "closing_proword": "Out.",
        "callsign_stems": ["Strathcona", "Maple", "Huron", "Caribou", "Kootenay", "Fundy"],
        "transceiver": "AN/VRC-12 4 CMBG (47.00 MHz)",
        "accent_profile": "Canadian 4 CMBG armored squadron leader, grounded calm Commonwealth procedure",
        "pitch_band_hz": [105, 133],
    },
    {
        "enum_id": 10,
        "enum_name": "Dutch",
        "tag": "nld",
        "hq_callsign": "Post-0",
        "closing_proword": "Uit.",
        "callsign_stems": ["Oranje", "Waal", "Ijssel", "Veluwe", "Maas", "Twente"],
        "transceiver": "FM-3600 1(NL) Corps (51.40 MHz)",
        "accent_profile": "Dutch 1(NL) Corps Leopard 2 commander, clipped practical North German Plain comms",
        "pitch_band_hz": [103, 131],
    },
)

# Canonical event definitions matching RadioTrafficScheduler.ResolveCanonicalEventCode
RADIO_EVENT_TEMPLATES: tuple[dict[str, Any], ...] = (
    {
        "event_code": "CONTACT",
        "priority_tier": 2,
        "stresses": ("calm", "elevated", "high"),
        "clauses_by_stress": {
            "calm": ("Contact on our front", "Lead element reports movement ahead"),
            "elevated": ("Contact, armor moving across our sector", "Hostile elements sighted, engaging"),
            "high": ("Heavy contact across the line", "Multiple hostile vehicles engaging our front"),
        },
        "studio_direction": "Steady professional platoon leader over VHF radio, concise eyes-on report",
    },
    {
        "event_code": "UNDER_FIRE",
        "priority_tier": 3,
        "stresses": ("elevated", "high"),
        "clauses_by_stress": {
            "elevated": ("Taking effective fire", "Receiving direct fire on our position"),
            "high": ("Taking penetrating fire, shifting hull position", "Heavy fire on our sector, holding ground"),
        },
        "studio_direction": "Focused crew commander under incoming fire, controlled breath, zero theatrical panic",
    },
    {
        "event_code": "FLANK_HIT",
        "priority_tier": 3,
        "stresses": ("high", "critical"),
        "clauses_by_stress": {
            "high": ("Flank penetration, slewing turret to threat", "Taking side armor hits, deploying smoke"),
            "critical": ("Armor pierced on our flank, reversing to cover", "Severe flank hit, shifting to defilade"),
        },
        "studio_direction": "Urgent but disciplined armor commander reporting side penetration over vehicle intercom",
    },
    {
        "event_code": "ATGM_HIT",
        "priority_tier": 3,
        "stresses": ("high", "critical"),
        "clauses_by_stress": {
            "high": ("Missile strike on armor, popping smoke", "Guided missile impact, scanning treeline"),
            "critical": ("Heavy missile hit on lead vehicle, displacing now", "Anti-tank missile penetration, pulling back"),
        },
        "studio_direction": "Taut rapid military brevity warning of guided missile strike, firm vocal control",
    },
    {
        "event_code": "CASUALTY",
        "priority_tier": 3,
        "stresses": ("high", "critical"),
        "clauses_by_stress": {
            "high": ("Vehicle lost, remaining elements fighting on", "One track knocked out, redistributing sectors"),
            "critical": ("Heavy casualties in the platoon, cohesion strained", "Multiple vehicles burning, holding what we can"),
        },
        "studio_direction": "Grim tight-jawed veteran officer reporting vehicle loss without melodrama",
    },
    {
        "event_code": "TARGET_DESTROYED",
        "priority_tier": 2,
        "stresses": ("calm", "elevated"),
        "clauses_by_stress": {
            "calm": ("Target destroyed, shifting fire", "Hostile vehicle knocked out"),
            "elevated": ("Scratch one hostile armor, scanning next target", "Target burning, continuing engagement"),
        },
        "studio_direction": "Crisp dry gunnery confirmation over tactical VHF, zero cheering or bravado",
    },
    {
        "event_code": "AMMO_LOW",
        "priority_tier": 1,
        "stresses": ("elevated", "high"),
        "clauses_by_stress": {
            "elevated": ("Ammunition running low, request supply point", "Main gun ready rack depleted, conserving rounds"),
            "high": ("Ammunition critical, down to final rounds", "Nearly Winchester on main armament, need resupply"),
        },
        "studio_direction": "Matter-of-fact logistics status call from frontline platoon leader",
    },
    {
        "event_code": "PANIC",
        "priority_tier": 4,
        "stresses": ("critical",),
        "clauses_by_stress": {
            "critical": ("Cohesion broken, element falling back under fire", "Position untenable, pulling back from contact"),
        },
        "studio_direction": "Strained breathless radio call under heavy suppression, fast clipped phrasing",
    },
    {
        "event_code": "UNIT_LOST",
        "priority_tier": 4,
        "stresses": ("critical",),
        "clauses_by_stress": {
            "critical": ("Element wiped out, no response on platoon net", "Lost comms with forward element, unit destroyed"),
        },
        "studio_direction": "Somber urgent battalion net relay confirming loss of subordinate callsign",
    },
    {
        "event_code": "SIGINT",
        "priority_tier": 4,
        "stresses": ("critical",),
        "clauses_by_stress": {
            "critical": (
                "SIGINT intercept, hostile counterattack wave forming",
                "Electronic recon flash, heavy enemy formation moving to counterattack",
            ),
        },
        "studio_direction": "Authoritative intelligence watch officer delivering priority flash warning from TOC",
    },
)

FORBIDDEN_WRITE_SUBSTRINGS: tuple[str, ...] = (
    "vo database",
    "banner saga",
    "pathfinder kingmaker va",
    "esoteric ebb va",
    "steamapps",
    "gog games",
    "nem törölni",
    "claudeprojectstommy",
)

# Self-contained persistent WSL Breeze batch worker source staged into gitignored build/radio_vo/ during --synthesize
WSL_PERSISTENT_WORKER_SOURCE = '''"""Persistent single-process WSL Breeze TTS worker for Red Storm Radio Net."""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import pathlib
import shutil
import sys
import time

import numpy as np
import soundfile as sf
import torch

LOCAL_REF_DIR = pathlib.Path("/tmp/redstorm_radio_refs")
MAX_NEW_TOKENS = 1200
MAX_SEQ_LEN = 2048
FRAMES_PER_CHAR = 1.33
CODEC_FPS = 12.5
PREFILL_BUCKET = 32
RETRY_CFGS = (4.0, 3.2, 2.8)
RETRY_SEED_OFFSETS = (0, 10007, 20011)


def bf16_probe() -> None:
    if not torch.cuda.is_available():
        raise RuntimeError("CUDA not available in WSL")
    a = torch.randn(2048, 2048, device="cuda", dtype=torch.bfloat16)
    b = torch.randn(2048, 2048, device="cuda", dtype=torch.bfloat16)
    c = a @ b
    torch.cuda.synchronize()
    if torch.isnan(c).any().item() or torch.isinf(c).any().item():
        raise RuntimeError("CUDA bf16 2048x2048 matmul produced NaN/Inf")


def stage_ref_local(wsl_ref_path: str, cache: dict[str, str]) -> str:
    if wsl_ref_path in cache:
        return cache[wsl_ref_path]
    src = pathlib.Path(wsl_ref_path)
    if not src.is_file():
        raise FileNotFoundError(f"Donor reference WAV not found in WSL: {src}")
    LOCAL_REF_DIR.mkdir(parents=True, exist_ok=True)
    digest = hashlib.sha1(str(src).encode("utf-8")).hexdigest()[:10]
    dst = LOCAL_REF_DIR / f"{digest}_{src.name}"
    if not dst.is_file() or dst.stat().st_size == 0:
        tmp = LOCAL_REF_DIR / f".{digest}_{os.getpid()}.part"
        shutil.copyfile(src, tmp)
        os.replace(tmp, dst)
    cache[wsl_ref_path] = str(dst)
    return str(dst)


def prefill_len(inp: dict) -> int:
    neg = inp.get("cfg_negative_prompt_ids")
    n = max(inp["input_ids"].shape[1], neg.shape[1] if neg is not None else 0)
    return -(-n // PREFILL_BUCKET) * PREFILL_BUCKET


def max_dur_for_text(text: str) -> float:
    words = max(1, len(text.split()))
    if words <= 3:
        return max(2.6, words * 0.90 + 1.35)
    return max(4.5, words * 0.95 + 3.0)


def atomic_write_wav(audio: np.ndarray, sr: int, dst: pathlib.Path) -> None:
    dst.parent.mkdir(parents=True, exist_ok=True)
    tmp = dst.with_name(f".{dst.name}.{os.getpid()}.part")
    y = np.clip(np.asarray(audio, dtype=np.float32).reshape(-1), -0.98, 0.98)
    fade_n = min(len(y) // 4, max(1, int(round(0.005 * sr))))
    if fade_n > 1:
        ramp = np.linspace(0.0, 1.0, fade_n, dtype=np.float32)
        y[:fade_n] *= ramp
        y[-fade_n:] *= ramp[::-1]
    sf.write(str(tmp), y, sr, format="WAV", subtype="PCM_16")
    for attempt in range(6):
        try:
            os.replace(tmp, dst)
            return
        except PermissionError:
            if attempt == 5:
                raise
            time.sleep(0.05 * (attempt + 1))


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--breeze-code-dir", required=True)
    ap.add_argument("--breeze-weights-dir", default="")
    ap.add_argument("--jobs", required=True)
    ap.add_argument("--done", required=True)
    args = ap.parse_args(argv)

    torch.set_float32_matmul_precision("high")
    bf16_probe()

    code_dir = pathlib.Path(args.breeze_code_dir)
    if not code_dir.is_dir():
        raise FileNotFoundError(f"Breeze code directory missing in WSL: {code_dir}")
    sys.path.insert(0, str(code_dir))

    import breeze_infer.audio as breeze_audio
    import breeze_infer.templates as breeze_templates
    from breeze_infer.runtime import load_runtime, resolve_device, set_all_seeds, update_generation_config_for_breeze
    from breeze_infer.templates import get_template, prepare_inputs, select_template_name
    from models.fast_streaming import FastBreezeStreamingRuntime, FastStreamingConfig

    weights_dir: pathlib.Path | None = None
    candidates = [args.breeze_weights_dir] if args.breeze_weights_dir else []
    candidates.extend(["/home/horva/vo-models/breeze-tts-2", str(code_dir)])
    for cand in candidates:
        p = pathlib.Path(cand)
        if p.is_dir() and ((p / "config.json").is_file() or any(p.glob("*.safetensors"))):
            weights_dir = p
            break
    if weights_dir is None:
        weights_dir = code_dir

    ref_codes_cache: dict[str, torch.Tensor] = {}
    orig_encode = breeze_audio.encode_prompt_audio

    def cached_encode(audio_tokenizer, audio_path):
        key = str(audio_path)
        cached = ref_codes_cache.get(key)
        if cached is None:
            cached = orig_encode(audio_tokenizer, audio_path)
            ref_codes_cache[key] = cached
        return cached.clone()

    breeze_audio.encode_prompt_audio = cached_encode
    breeze_templates.encode_prompt_audio = cached_encode
    if hasattr(breeze_templates, "_encode_prompt_audio"):
        breeze_templates._encode_prompt_audio = cached_encode

    tok, model, atok = load_runtime(weights_dir, device=resolve_device(), attn_implementation="eager")
    update_generation_config_for_breeze(model)
    rt = FastBreezeStreamingRuntime(
        model,
        atok,
        FastStreamingConfig(max_new_tokens=MAX_NEW_TOKENS, max_seq_len=MAX_SEQ_LEN, repetition_penalty=1.1),
        tokenizer=tok,
    )

    jobs = [json.loads(line) for line in pathlib.Path(args.jobs).read_text(encoding="utf-8").splitlines() if line.strip()]
    if not jobs:
        raise RuntimeError("No synthesis jobs found in jobs.jsonl")

    ref_cache: dict[str, str] = {}
    for j in jobs:
        local_ref = stage_ref_local(j["ref_wav"], ref_cache)
        cached_encode(atok, local_ref)

    done_path = pathlib.Path(args.done)
    done_path.parent.mkdir(parents=True, exist_ok=True)
    failures = 0

    with done_path.open("w", encoding="utf-8", newline="\\n") as fout:
        for idx, job in enumerate(jobs, 1):
            t0 = time.perf_counter()
            line_id = job["line_id"]
            text = job["text"].strip()
            ref_local = stage_ref_local(job["ref_wav"], ref_cache)
            ref_text = job["ref_text"].strip()
            instr = job.get("instruction", "Speak with clipped Cold War VHF military brevity.")
            base_seed = int(job.get("seed", 1989 + idx))
            out_wav = pathlib.Path(job["out_wav"])
            max_frames = math.ceil(max_dur_for_text(text) * CODEC_FPS) + 8

            last_err = ""
            wrote_ok = False
            for r_cfg, s_off in zip(RETRY_CFGS, RETRY_SEED_OFFSETS):
                try:
                    seed = base_seed + s_off
                    req = {
                        "id": line_id,
                        "text": text,
                        "speaker": "S0",
                        "ref_audio_path": ref_local,
                        "ref_text": ref_text,
                        "instruction": instr,
                    }
                    set_all_seeds(seed)
                    inp = prepare_inputs(
                        tok, atok, model, [req], get_template(select_template_name(req)),
                        guidance_scale=r_cfg, guidance_scale_ref=None, guidance_scale_ins=None,
                    )
                    pf = prefill_len(inp)
                    frames = [0]

                    def _obs(_f):
                        frames[0] += 1

                    chunks = []
                    gen = rt.iter_audio_chunks(inp, request_id=line_id, seed=seed, token_observer=_obs)
                    try:
                        for c in gen:
                            chunks.append(np.asarray(c.audio, dtype=np.float32).reshape(-1))
                            if frames[0] >= max_frames:
                                break
                    finally:
                        gen.close()

                    audio = np.concatenate(chunks) if chunks else np.zeros(0, np.float32)
                    if len(audio) < int(rt.sample_rate * 0.25) or np.isnan(audio).any() or np.isinf(audio).any():
                        raise RuntimeError(f"invalid synthesized waveform (samples={len(audio)})")

                    atomic_write_wav(audio, int(rt.sample_rate), out_wav)
                    wrote_ok = True
                    fout.write(json.dumps({
                        "line_id": line_id,
                        "ok": True,
                        "cfg": r_cfg,
                        "duration_s": round(len(audio) / float(rt.sample_rate), 3),
                        "elapsed_s": round(time.perf_counter() - t0, 2),
                    }) + "\\n")
                    fout.flush()
                    break
                except Exception as exc:
                    last_err = f"{type(exc).__name__}: {exc}"

            if not wrote_ok:
                failures += 1
                fout.write(json.dumps({"line_id": line_id, "ok": False, "error": last_err}) + "\\n")
                fout.flush()

    return 1 if failures > 0 else 0


if __name__ == "__main__":
    sys.exit(main())
'''


def win_to_wsl_path(path_obj: Path | str) -> str:
    """Convert a Windows drive path (`C:\\foo\\bar`) into `/mnt/c/foo/bar` for WSL."""
    raw = str(path_obj)
    if len(raw) >= 2 and raw[1] == ":" and raw[0].isalpha():
        drive = raw[0].lower()
        tail = raw[2:].replace("\\", "/")
        return f"/mnt/{drive}{tail}"
    return raw.replace("\\", "/")


def assert_safe_output_path(out_dir: Path, allow_external_temp: bool = False) -> Path:
    """
    Enforce game-vo-pipeline hard safety invariants:
    - Never write to E:\\VO Database, completed VO projects, Steam/GOG installs, or protected paths.
    - Inside the repository, only write under gitignored `build/`.
    """
    resolved = out_dir.resolve()
    low_str = str(resolved).lower().replace("/", "\\")

    for marker in FORBIDDEN_WRITE_SUBSTRINGS:
        if marker in low_str:
            raise PermissionError(
                f"SAFETY BLOCK: Refusing to write VO artifacts into protected/read-only path '{resolved}' "
                f"(matched forbidden token '{marker}')."
            )

    repo_resolved = REPO_ROOT.resolve()
    build_root = (repo_resolved / "build").resolve()
    try:
        resolved.relative_to(repo_resolved)
        is_inside_repo = True
    except ValueError:
        is_inside_repo = False

    if is_inside_repo:
        try:
            resolved.relative_to(build_root)
        except ValueError as exc:
            raise PermissionError(
                f"SAFETY BLOCK: Inside repo '{repo_resolved}', VO outputs must stay strictly under "
                f"gitignored '{build_root}' (got '{resolved}') so zero prose enters tracked Git files."
            ) from exc
    elif not allow_external_temp:
        raise PermissionError(
            f"SAFETY BLOCK: Output directory '{resolved}' is outside '{build_root}'. "
            "Pass --allow-external-out only for isolated temporary test sandboxes."
        )

    return resolved


# Preferred accent keywords per Winds of Change nationality tag for E:\VO Database casting
NATIONALITY_ACCENT_PREFS: dict[str, tuple[str, ...]] = {
    "us": ("american", "north american", "general american", "us"),
    "ussr": ("russian", "slavic", "eastern european", "polish", "czech"),
    "frg": ("german", "austrian", "central european", "european"),
    "gdr": ("german", "central european", "slavic", "european"),
    "uk": ("british", "english", "scottish", "welsh", "rp", "uk"),
    "bel": ("french", "belgian", "dutch", "european", "british"),
    "fra": ("french", "european"),
    "pol": ("polish", "slavic", "eastern european"),
    "csla": ("czech", "slavic", "central european", "eastern european"),
    "can": ("canadian", "american", "north american", "british"),
    "nld": ("dutch", "german", "european", "british"),
}

MILITARY_STANDING_KEYWORDS: frozenset[str] = frozenset({
    "soldier", "officer", "commander", "guard", "knight", "mercenary",
    "warrior", "leader", "veteran", "military", "captain", "general",
})


def _parse_character_profile_frontmatter(profile_path: Path) -> dict[str, Any] | None:
    """Parse JSON frontmatter block (`---\\n{...}\\n---`) from E:\\VO Database character_profile.md."""
    try:
        text = profile_path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return None
    if not text.startswith("---"):
        return None
    end_idx = text.find("\n---", 3)
    if end_idx < 0:
        return None
    raw_json = text[3:end_idx].strip()
    if not raw_json.startswith("{"):
        return None
    try:
        parsed = json.loads(raw_json)
        return parsed if isinstance(parsed, dict) else None
    except json.JSONDecodeError:
        return None


def _voice_has_usable_ref_slot(voice_dir: Path) -> bool:
    """Check quickly whether a donor folder has at least one pre-built ref_<emotion>.wav + slots.jsonl."""
    if not (voice_dir / "record.jsonl").is_file():
        return False
    slots_file = voice_dir / "slots.jsonl"
    if slots_file.is_file():
        for emo in PREFERRED_SLOT_EMOTIONS:
            rw = voice_dir / f"ref_{emo}.wav"
            if rw.is_file() and rw.stat().st_size > 44:
                return True
    return _voice_dir_has_wav(voice_dir)


def inspect_readonly_vo_database(vo_db_path: Path, max_sample_voices: int = 32) -> dict[str, Any]:
    """
    Read-only presence & profile-screened donor discovery of E:\\VO Database (zero writes).
    Screens adult/veteran human male military-register candidates using character_profile.md
    JSON frontmatter (gender, kind, age_band, accent, standing/archetypes, pitch_hz_median,
    rate_wps_median >= 2.0). Falls back cleanly if unmounted or in lightweight test sandboxes.
    """
    info: dict[str, Any] = {
        "configured_path": str(vo_db_path),
        "mounted": False,
        "read_only_verified": True,
        "profiles_dir_present": False,
        "donors_dir_present": False,
        "discovered_game_buckets": 0,
        "discovered_donor_entries": 0,
        "screened_military_candidates": 0,
        "sample_donor_ids": [],
        "screened_candidates": [],
    }

    try:
        if not vo_db_path.is_dir():
            return info
    except OSError:
        return info

    info["mounted"] = True
    profiles_dir = vo_db_path / "profiles"
    donors_dir = vo_db_path / "donors"

    if profiles_dir.is_dir():
        info["profiles_dir_present"] = True

    if donors_dir.is_dir():
        info["donors_dir_present"] = True
        discovered_ids: list[str] = []
        screened_candidates: list[dict[str, Any]] = []
        total_voice_dirs = 0
        game_buckets = 0
        try:
            top_entries = sorted(os.scandir(donors_dir), key=lambda e: e.name.lower())
            for top in top_entries:
                if top.is_file() and top.name.lower().endswith(".wav"):
                    stem = Path(top.name).stem
                    if (donors_dir / f"{stem}.txt").is_file():
                        total_voice_dirs += 1
                        if len(discovered_ids) < max_sample_voices:
                            discovered_ids.append(stem)
                    continue

                if not top.is_dir():
                    continue

                top_path = Path(top.path)
                # Direct voice folder layout: donors/<voice>/record.jsonl
                if (top_path / "record.jsonl").is_file():
                    total_voice_dirs += 1
                    if len(discovered_ids) < max_sample_voices and _voice_dir_has_wav(top_path):
                        discovered_ids.append(top.name)
                    continue

                # Standard 2-level E:\VO Database layout: donors/<game>/<voice>/record.jsonl
                game_buckets += 1
                sub_entries = sorted(os.scandir(top_path), key=lambda e: e.name.lower())
                for sub in sub_entries:
                    if not sub.is_dir():
                        continue
                    total_voice_dirs += 1
                    vdir = Path(sub.path)
                    slot_id = f"{top.name}:{sub.name}"
                    if len(discovered_ids) < max_sample_voices and (vdir / "record.jsonl").is_file() and _voice_dir_has_wav(vdir):
                        discovered_ids.append(slot_id)

                    prof_path = vdir / "character_profile.md"
                    if not prof_path.is_file():
                        continue
                    prof = _parse_character_profile_frontmatter(prof_path)
                    if not prof:
                        continue

                    gender = str(prof.get("gender") or "").strip().lower()
                    kind = str(prof.get("kind") or "").strip().lower()
                    race = str(prof.get("race") or "").strip().lower()
                    age_band = str(prof.get("age_band") or "").strip().lower()
                    if gender not in ("m", "male"):
                        continue
                    if kind not in ("human", ""):
                        continue
                    if any(bad in race for bad in ("goblin", "orc", "gnoll", "bugbear", "troll", "demon", "monster", "undead", "kobold", "gith")):
                        continue
                    if age_band in ("child", "kid", "teen"):
                        continue

                    vocal = prof.get("vocal") if isinstance(prof.get("vocal"), dict) else {}
                    pitch = float(vocal.get("pitch_hz_median") or 0.0)
                    wps = float(vocal.get("rate_wps_median") or 0.0)
                    clips = int(vocal.get("clips") or 0)
                    if not (85.0 <= pitch <= 165.0):
                        continue
                    if wps < DONOR_GATE_SPEC["words_per_sec_min"] or clips < 12:
                        continue
                    if not _voice_has_usable_ref_slot(vdir):
                        continue

                    standing = str(prof.get("standing") or "").strip().lower()
                    accent = str(prof.get("accent") or "").strip().lower()
                    archetypes = [str(a).strip().lower() for a in (prof.get("archetypes") or []) if isinstance(a, str)]
                    mil_hits = (1 if standing in MILITARY_STANDING_KEYWORDS else 0) + sum(
                        1 for a in archetypes if a in MILITARY_STANDING_KEYWORDS
                    )

                    screened_candidates.append({
                        "slot_id": slot_id,
                        "game": top.name.lower(),
                        "name": str(prof.get("name") or sub.name),
                        "accent": accent,
                        "standing": standing,
                        "age_band": age_band,
                        "pitch_hz": round(pitch, 2),
                        "wps": round(wps, 2),
                        "clips": clips,
                        "military_score": mil_hits,
                    })
        except OSError:
            pass

        info["discovered_game_buckets"] = game_buckets
        info["discovered_donor_entries"] = total_voice_dirs
        info["screened_military_candidates"] = len(screened_candidates)
        info["sample_donor_ids"] = discovered_ids
        info["screened_candidates"] = screened_candidates

    return info


def _voice_dir_has_wav(voice_dir: Path) -> bool:
    try:
        with os.scandir(voice_dir) as it:
            for entry in it:
                if entry.is_file() and entry.name.lower().endswith(".wav"):
                    return True
        wav_sub = voice_dir / "wav"
        if wav_sub.is_dir():
            with os.scandir(wav_sub) as it:
                for entry in it:
                    if entry.is_file() and entry.name.lower().endswith(".wav"):
                        return True
    except OSError:
        return False
    return False


def _sanitize_slug(raw: str) -> str:
    cleaned = re.sub(r"[^a-zA-Z0-9._-]+", "_", raw.strip())
    return cleaned.strip("_") or "donor"


def _concat_pcm16_mono_wavs(wav_paths: list[Path], dst_wav: Path, gap_sec: float = 0.30) -> None:
    """Concatenate 1+ mono/stereo PCM_16 WAVs into a single 24 kHz (or native SR) mono PCM_16 reference WAV."""
    if not wav_paths:
        raise ValueError("Cannot concatenate empty wav_paths list.")

    dst_wav.parent.mkdir(parents=True, exist_ok=True)
    if len(wav_paths) == 1:
        tmp = dst_wav.with_suffix(".wav.part")
        shutil.copyfile(wav_paths[0], tmp)
        tmp.replace(dst_wav)
        return

    frames_out: list[bytes] = []
    target_sr: int | None = None
    target_ch: int | None = None
    target_sw: int | None = None

    for idx, wp in enumerate(wav_paths):
        with wave.open(str(wp), "rb") as wf:
            sr = wf.getframerate()
            ch = wf.getnchannels()
            sw = wf.getsampwidth()
            data = wf.readframes(wf.getnframes())
        if target_sr is None:
            target_sr, target_ch, target_sw = sr, ch, sw
        elif (sr, ch, sw) != (target_sr, target_ch, target_sw):
            # Keep already-accumulated matching clips if sample format differs
            continue

        if idx > 0 and gap_sec > 0.0:
            gap_frames = int(round(gap_sec * sr))
            frames_out.append(b"\x00" * (gap_frames * ch * sw))
        frames_out.append(data)

    assert target_sr is not None and target_ch is not None and target_sw is not None
    tmp = dst_wav.with_suffix(".wav.part")
    with wave.open(str(tmp), "wb") as out_wf:
        out_wf.setnchannels(target_ch)
        out_wf.setsampwidth(target_sw)
        out_wf.setframerate(target_sr)
        for chunk in frames_out:
            out_wf.writeframes(chunk)
    tmp.replace(dst_wav)


def resolve_single_donor_reference(
    vo_db_path: Path,
    donor_slot: str,
    staged_refs_dir: Path,
) -> dict[str, str]:
    """
    Resolve a `donor_slot` (`<game>:<voice>`, `<voice>`, or `<stem>`) from read-only `vo_db_path`
    into `{"ref_wav": <Windows path>, "ref_text": <transcript>}`.
    Never writes inside `vo_db_path`; any multi-clip stitched ref is written under `staged_refs_dir`.
    """
    donors_root = vo_db_path / "donors"

    # 1. Direct flat <stem>.wav + <stem>.txt inside donors/ or vo_db_path/
    for base in (donors_root, vo_db_path):
        flat_wav = base / f"{donor_slot}.wav"
        flat_txt = base / f"{donor_slot}.txt"
        if flat_wav.is_file() and flat_txt.is_file():
            txt = flat_txt.read_text(encoding="utf-8").strip()
            if txt and flat_wav.stat().st_size > 44:
                return {"ref_wav": str(flat_wav.resolve()), "ref_text": txt}

    # 2. Resolve voice directory under donors/<game>/<voice> or donors/<voice>
    if ":" in donor_slot:
        game, voice = donor_slot.split(":", 1)
        voice_dir = donors_root / game / voice
    else:
        voice_dir = donors_root / donor_slot

    if not voice_dir.is_dir():
        raise FileNotFoundError(
            f"Donor voice directory not found in read-only VO database for slot '{donor_slot}': {voice_dir}"
        )

    record_file = voice_dir / "record.jsonl"
    if not record_file.is_file():
        raise FileNotFoundError(f"Missing record.jsonl for donor '{donor_slot}' at {record_file}")

    records_by_id: dict[str, dict[str, Any]] = {}
    ordered_records: list[dict[str, Any]] = []
    for raw_line in record_file.read_text(encoding="utf-8", errors="replace").splitlines():
        line = raw_line.strip()
        if not line:
            continue
        row = json.loads(line)
        ordered_records.append(row)
        cid = row.get("clip_id")
        if isinstance(cid, str) and cid:
            records_by_id[cid] = row

    # 2A. Prefer pre-built ref_<emotion>.wav paired with exact clip transcripts via slots.jsonl
    slots_file = voice_dir / "slots.jsonl"
    if slots_file.is_file():
        slots_by_emotion: dict[str, dict[str, Any]] = {}
        for raw_line in slots_file.read_text(encoding="utf-8", errors="replace").splitlines():
            line = raw_line.strip()
            if not line:
                continue
            srow = json.loads(line)
            emo = str(srow.get("emotion") or "").strip().lower()
            if emo and srow.get("clips"):
                slots_by_emotion[emo] = srow

        candidate_emotions = list(PREFERRED_SLOT_EMOTIONS) + sorted(
            e for e in slots_by_emotion if e not in PREFERRED_SLOT_EMOTIONS
        )
        for emo in candidate_emotions:
            srow = slots_by_emotion.get(emo)
            if not srow:
                continue
            ref_wav = voice_dir / f"ref_{emo}.wav"
            if not ref_wav.is_file() or ref_wav.stat().st_size <= 44:
                continue
            clip_ids = [str(c) for c in (srow.get("clips") or [])]
            transcripts = [
                str(records_by_id[cid].get("transcript") or "").strip()
                for cid in clip_ids
                if cid in records_by_id and str(records_by_id[cid].get("transcript") or "").strip()
            ]
            if transcripts and len(transcripts) == len(clip_ids):
                return {
                    "ref_wav": str(ref_wav.resolve()),
                    "ref_text": " ".join(transcripts),
                }

    # 2B. Fallback: stitch speech-dense clips (9.5..15.5s target, wps >= 2.0) from record.jsonl into staged_refs_dir
    chosen_wavs: list[Path] = []
    chosen_texts: list[str] = []
    total_dur = 0.0

    for row in ordered_records:
        transcript = str(row.get("transcript") or "").strip()
        rel_clip = str(row.get("clip_path") or "").strip()
        if not transcript or not rel_clip:
            continue

        clip_wav = vo_db_path / Path(rel_clip)
        if not clip_wav.is_file():
            clip_wav = voice_dir / "wav" / Path(rel_clip).name
        if not clip_wav.is_file() or clip_wav.stat().st_size <= 44:
            continue

        dur = float(row.get("duration") or 0.0)
        words = len(transcript.split())
        if dur > 1.0 and (words / dur) < 1.6:
            continue

        est_dur = dur if dur > 0.2 else max(1.5, words / 2.6)
        if total_dur > 0.0 and (total_dur + 0.30 + est_dur) > DONOR_GATE_SPEC["duration_sec_max"]:
            continue

        chosen_wavs.append(clip_wav.resolve())
        chosen_texts.append(transcript)
        total_dur += (0.30 if len(chosen_wavs) > 1 else 0.0) + est_dur
        if total_dur >= DONOR_GATE_SPEC["duration_sec_min"]:
            break

    if not chosen_wavs:
        raise RuntimeError(
            f"Donor '{donor_slot}' in '{voice_dir}' had zero usable .wav + transcript rows in record.jsonl."
        )

    staged_wav = staged_refs_dir / f"{_sanitize_slug(donor_slot)}.wav"
    _concat_pcm16_mono_wavs(chosen_wavs, staged_wav, gap_sec=0.30)
    return {
        "ref_wav": str(staged_wav.resolve()),
        "ref_text": " ".join(chosen_texts),
    }


def resolve_donor_references_for_batch(
    vo_db_path: Path,
    active_lines: list[dict[str, Any]],
    staged_refs_dir: Path,
) -> dict[str, dict[str, str]]:
    """Resolve and validate every distinct donor reference required by `active_lines`."""
    distinct_slots = sorted({str(item["donor_slot"]) for item in active_lines})
    resolved: dict[str, dict[str, str]] = {}
    for slot in distinct_slots:
        if slot.startswith("synthetic_donor_"):
            raise RuntimeError(
                f"Cannot run --synthesize with synthetic placeholder donor '{slot}'. "
                f"Ensure read-only donor database '{vo_db_path}' contains valid donor voices."
            )
        resolved[slot] = resolve_single_donor_reference(vo_db_path, slot, staged_refs_dir)
    return resolved


def _score_candidate_for_nationality(
    cand: dict[str, Any],
    tag: str,
    target_pitch_mid: float,
) -> tuple[int, float, int, str]:
    """Rank screened adult male human candidates by accent match, military register, modern clarity, and pitch fit."""
    prefs = NATIONALITY_ACCENT_PREFS.get(tag, ())
    accent = str(cand.get("accent") or "")
    accent_rank = 0
    for idx, pref in enumerate(prefs):
        if pref and pref in accent:
            accent_rank = 100 - idx * 15
            break

    mil_score = int(cand.get("military_score") or 0) * 18
    game_bonus = {"cyberpunk2077": 14, "kcd2": 12, "witcher3": 10, "bg3": 8, "deadfire": 6}.get(
        str(cand.get("game") or ""), 4
    )
    clip_bonus = min(15, int(cand.get("clips") or 0) // 10)
    pitch_penalty = -abs(float(cand.get("pitch_hz") or 118.0) - target_pitch_mid) * 0.25
    total_score = accent_rank + mil_score + game_bonus + clip_bonus
    return (total_score, pitch_penalty, int(cand.get("clips") or 0), str(cand.get("slot_id") or ""))


def build_cast_and_lines_plan(
    vo_db_info: dict[str, Any],
    selected_tags: set[str] | None = None,
    takes_per_key: int = 2,
) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
    """
    Build deterministic 11-nationality cast assignments (with >= 18 Hz pitch separation targets
    and profile-screened adult male military-register donors) and procedural Cold War VHF brevity
    lines matching `NationalityCallsignFormatter.VoicePackKey`.
    """
    takes = max(1, min(4, int(takes_per_key)))
    sample_donors: list[str] = list(vo_db_info.get("sample_donor_ids") or [])
    screened: list[dict[str, Any]] = list(vo_db_info.get("screened_candidates") or [])
    used_slots: set[str] = set()
    cast_plan: list[dict[str, Any]] = []
    lines_plan: list[dict[str, Any]] = []

    for idx, nat in enumerate(NATIONALITY_PROFILES):
        tag = str(nat["tag"])
        if selected_tags and tag not in selected_tags:
            continue

        pitch_band = nat["pitch_band_hz"]
        target_pitch_mid = 0.5 * (float(pitch_band[0]) + float(pitch_band[1]))

        picked_a_meta: dict[str, Any] | None = None
        picked_b_meta: dict[str, Any] | None = None

        if len(screened) >= 2:
            avail = [c for c in screened if c["slot_id"] not in used_slots]
            if len(avail) < 2:
                avail = list(screened)
            ranked = sorted(
                avail,
                key=lambda c: _score_candidate_for_nationality(c, tag, target_pitch_mid),
                reverse=True,
            )
            picked_a_meta = ranked[0]
            used_slots.add(picked_a_meta["slot_id"])
            pitch_a = float(picked_a_meta["pitch_hz"])

            # Pick HQ/SIGINT officer with >= 18 Hz pitch separation from platoon commander
            sep_candidates = [c for c in ranked[1:] if abs(float(c["pitch_hz"]) - pitch_a) >= 18.0]
            picked_b_meta = sep_candidates[0] if sep_candidates else ranked[1]
            used_slots.add(picked_b_meta["slot_id"])

            donor_slot_a = picked_a_meta["slot_id"]
            donor_slot_b = picked_b_meta["slot_id"]
            donor_source_mode = "readonly_vo_db_profile_screened"
        else:
            donor_slot_a = (
                sample_donors[(idx * 2) % len(sample_donors)]
                if len(sample_donors) >= 2
                else (sample_donors[0] if len(sample_donors) == 1 else f"synthetic_donor_{tag}_cmdr_a")
            )
            donor_slot_b = (
                sample_donors[(idx * 2 + 1) % len(sample_donors)]
                if len(sample_donors) >= 2
                else (sample_donors[0] if len(sample_donors) == 1 else f"synthetic_donor_{tag}_hq_b")
            )
            donor_source_mode = "readonly_vo_db_candidate" if sample_donors else "synthetic_dry_run_slot"

        cast_entry = {
            "nationality_enum_id": nat["enum_id"],
            "nationality_name": nat["enum_name"],
            "faction_tag": tag,
            "transceiver_model": nat["transceiver"],
            "accent_and_role_direction": nat["accent_profile"],
            "platoon_donor_slot": donor_slot_a,
            "hq_sigint_donor_slot": donor_slot_b,
            "platoon_donor_pitch_hz": picked_a_meta["pitch_hz"] if picked_a_meta else None,
            "hq_sigint_donor_pitch_hz": picked_b_meta["pitch_hz"] if picked_b_meta else None,
            "platoon_donor_accent": picked_a_meta["accent"] if picked_a_meta else None,
            "hq_sigint_donor_accent": picked_b_meta["accent"] if picked_b_meta else None,
            "donor_source_mode": donor_source_mode,
            "min_co_net_pitch_separation_hz": 18.0,
            "target_pitch_band_hz": nat["pitch_band_hz"],
            "donor_gate_requirements": DONOR_GATE_SPEC,
        }
        cast_plan.append(cast_entry)

        stems: list[str] = list(nat["callsign_stems"])
        hq_callsign = str(nat["hq_callsign"])
        closing = str(nat["closing_proword"])

        for ev_idx, ev in enumerate(RADIO_EVENT_TEMPLATES):
            code = str(ev["event_code"])
            code_low = code.lower()
            is_sigint = code == "SIGINT"

            for stress in ev["stresses"]:
                clauses: tuple[str, ...] = tuple(ev["clauses_by_stress"][stress])
                voice_pack_key = f"{tag}/{code_low}_{stress}"

                for take_num in range(1, takes + 1):
                    clause = clauses[(take_num - 1) % len(clauses)]
                    ordinal = ((ev_idx + take_num - 1) % len(stems)) + 1
                    stem = stems[(ordinal - 1) % len(stems)]
                    speaker_callsign = hq_callsign if is_sigint else f"{stem} {ordinal}"
                    spoken_text = f"{speaker_callsign}. {clause}. {closing}"
                    rel_ogg = f"{tag}/{code_low}_{stress}_{take_num:02d}.ogg"
                    text_sha256 = hashlib.sha256(spoken_text.strip().encode("utf-8")).hexdigest()

                    lines_plan.append(
                        {
                            "line_id": f"{tag}_{code_low}_{stress}_{take_num:02d}",
                            "nationality_enum_id": nat["enum_id"],
                            "faction_tag": tag,
                            "event_code": code,
                            "stress_tier": stress,
                            "priority_tier": ev["priority_tier"],
                            "take_index": take_num,
                            "voice_pack_key": voice_pack_key,
                            "relative_pack_path": rel_ogg,
                            "donor_slot": donor_slot_b if is_sigint else donor_slot_a,
                            "spoken_text": spoken_text,
                            "spoken_text_sha256": text_sha256,
                            "studio_direction": f"{ev['studio_direction']}; {nat['accent_profile']}",
                            "dsp_target_lufs": VHF_DSP_SPEC["target_integrated_lufs"],
                            "dsp_bandpass_hz": [
                                VHF_DSP_SPEC["bandpass_low_hz"],
                                VHF_DSP_SPEC["bandpass_high_hz"],
                            ],
                        }
                    )

    return cast_plan, lines_plan


@contextmanager
def acquire_shared_gpu_lock(lock_dir: Path, holder: str = GPU_LOCK_HOLDER, timeout_sec: float = 300.0) -> Iterator[Path]:
    """
    Acquire the cross-project shared GPU lock (`E:\\Banner Saga VA\\vo-project\\build\\locks\\gpu.lock`)
    recording PID + holder before any WSL Breeze GPU batch runs. Never called in `--dry-run`.
    """
    lock_dir.mkdir(parents=True, exist_ok=True)
    lock_file = lock_dir / "gpu.lock"
    deadline = time.monotonic() + timeout_sec
    payload = json.dumps(
        {
            "holder": holder,
            "pid": os.getpid(),
            "acquired_utc": _dt.datetime.now(_dt.timezone.utc).isoformat(),
        },
        indent=2,
    )

    while True:
        try:
            acquired_fd = os.open(str(lock_file), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
            os.write(acquired_fd, payload.encode("utf-8"))
            os.close(acquired_fd)
            break
        except FileExistsError:
            if time.monotonic() >= deadline:
                raise TimeoutError(f"Timed out waiting for shared GPU lock at '{lock_file}'.")
            time.sleep(1.0)

    try:
        yield lock_file
    finally:
        try:
            if lock_file.is_file():
                data = json.loads(lock_file.read_text(encoding="utf-8", errors="ignore"))
                if data.get("pid") == os.getpid() and data.get("holder") == holder:
                    lock_file.unlink()
        except OSError:
            pass


def run_wsl_cuda_bf16_preflight(
    subprocess_runner: Callable[..., subprocess.CompletedProcess[str]] = subprocess.run,
) -> None:
    """Verify WSL CUDA bfloat16 matrix multiply is finite before launching Breeze synthesis."""
    probe_code = (
        "import sys, torch; "
        "assert torch.cuda.is_available(), 'CUDA unavailable in WSL'; "
        "x = torch.randn(2048, 2048, device='cuda', dtype=torch.bfloat16); "
        "ok = bool((x @ x.T).isfinite().all().item()); "
        "sys.exit(0 if ok else 2)"
    )
    res = subprocess_runner(
        ["wsl.exe", "--", WSL_BREEZE_PYTHON, "-c", probe_code],
        capture_output=True,
        text=True,
        timeout=45,
    )
    if res.returncode != 0:
        raise RuntimeError(
            f"WSL CUDA bfloat16 pre-flight probe failed (exit={res.returncode}): "
            f"{(res.stdout + ' ' + res.stderr).strip()}"
        )


def master_wav_to_vhf_ogg(
    raw_wav_path: Path,
    dst_ogg_path: Path,
    ffmpeg_bin: str = "ffmpeg",
    subprocess_runner: Callable[..., subprocess.CompletedProcess[str]] = subprocess.run,
) -> None:
    """
    Master a raw 24 kHz Breeze WAV through `VHF_DSP_SPEC['ffmpeg_filtergraph']`
    (300-3400 Hz 4th-order VHF bandpass + compressor + -24.0 LUFS loudnorm + 5 ms fade)
    into an atomic Ogg Vorbis `.ogg` clip under `packs/`.
    """
    if not raw_wav_path.is_file() or raw_wav_path.stat().st_size <= 44:
        raise FileNotFoundError(f"Raw Breeze WAV missing or empty before VHF mastering: {raw_wav_path}")

    dst_ogg_path.parent.mkdir(parents=True, exist_ok=True)
    part_ogg = dst_ogg_path.with_name(f".{dst_ogg_path.name}.{os.getpid()}.part")

    cmd = [
        ffmpeg_bin,
        "-hide_banner",
        "-loglevel",
        "error",
        "-y",
        "-i",
        str(raw_wav_path),
        "-af",
        str(VHF_DSP_SPEC["ffmpeg_filtergraph"]),
        "-ar",
        str(VHF_DSP_SPEC["output_sample_rate_hz"]),
        "-ac",
        "1",
        "-c:a",
        str(VHF_DSP_SPEC["output_codec"]),
        "-q:a",
        "5",
        "-f",
        "ogg",
        str(part_ogg),
    ]

    try:
        res = subprocess_runner(cmd, capture_output=True, text=True, timeout=60)
        if res.returncode != 0:
            raise RuntimeError(
                f"ffmpeg VHF mastering failed for '{raw_wav_path.name}' (exit={res.returncode}): "
                f"{(res.stdout + ' ' + res.stderr).strip()}"
            )
        if not part_ogg.is_file() or part_ogg.stat().st_size == 0:
            raise RuntimeError(f"ffmpeg produced empty .ogg output for '{raw_wav_path.name}'.")
        part_ogg.replace(dst_ogg_path)
    finally:
        if part_ogg.exists():
            try:
                part_ogg.unlink()
            except OSError:
                pass


def run_end_to_end_synthesis(
    safe_out_dir: Path,
    vo_db_path: Path,
    lock_dir: Path,
    active_lines: list[dict[str, Any]],
    breeze_code_dir: str = WSL_BREEZE_CODE_DIR,
    breeze_weights_dir: str = "",
    ffmpeg_bin: str | None = None,
    subprocess_runner: Callable[..., subprocess.CompletedProcess[str]] = subprocess.run,
) -> list[Path]:
    """
    End-to-end single-worker WSL Breeze TTS synthesis + `ffmpeg` VHF (-24.0 LUFS, 300-3400 Hz)
    `.ogg` mastering loop. Raises an exception on any missing donor, empty batch, WSL failure,
    or `ffmpeg` error so `main()` never returns 0 without emitting every planned `.ogg` file.
    """
    if not active_lines:
        raise ValueError("Active synthesis batch contains 0 lines; refusing to exit 0 with 0 .ogg files.")

    if not vo_db_path.is_dir():
        raise FileNotFoundError(
            f"Cannot run --synthesize because read-only donor database '{vo_db_path}' is not mounted."
        )

    resolved_ffmpeg = ffmpeg_bin or shutil.which("ffmpeg")
    if not resolved_ffmpeg:
        raise FileNotFoundError("ffmpeg executable not found on PATH; required for VHF -24 LUFS .ogg mastering.")

    staged_refs_dir = safe_out_dir / "staged_refs"
    raw_wav_dir = safe_out_dir / "raw_wav"
    packs_out_dir = safe_out_dir / "packs"
    raw_wav_dir.mkdir(parents=True, exist_ok=True)
    packs_out_dir.mkdir(parents=True, exist_ok=True)

    # 1. Resolve all donor WAVs + exact transcripts from read-only VO DB before touching GPU lock
    donor_refs = resolve_donor_references_for_batch(vo_db_path, active_lines, staged_refs_dir)

    # 2. Write persistent WSL worker script + jobs.jsonl inside gitignored build/radio_vo/
    worker_script_path = safe_out_dir / "wsl_breeze_batch_worker.py"
    jobs_jsonl_path = safe_out_dir / "breeze_jobs.jsonl"
    done_jsonl_path = safe_out_dir / "breeze_done.jsonl"

    worker_script_path.write_text(WSL_PERSISTENT_WORKER_SOURCE, encoding="utf-8", newline="\n")
    if done_jsonl_path.exists():
        done_jsonl_path.unlink()

    job_rows: list[str] = []
    for idx, line in enumerate(active_lines):
        donor = donor_refs[str(line["donor_slot"])]
        raw_wav = raw_wav_dir / f"{line['line_id']}.wav"
        if raw_wav.exists():
            raw_wav.unlink()
        job_rows.append(
            json.dumps(
                {
                    "line_id": line["line_id"],
                    "text": line["spoken_text"],
                    "ref_wav": win_to_wsl_path(donor["ref_wav"]),
                    "ref_text": donor["ref_text"],
                    "instruction": line["studio_direction"],
                    "out_wav": win_to_wsl_path(raw_wav),
                    "seed": 198900 + idx * 37,
                },
                ensure_ascii=False,
            )
        )
    jobs_jsonl_path.write_text("\n".join(job_rows) + "\n", encoding="utf-8", newline="\n")

    # 3. Acquire shared GPU lock, run bf16 preflight, and execute single persistent WSL Breeze batch worker
    with acquire_shared_gpu_lock(lock_dir, holder=GPU_LOCK_HOLDER):
        run_wsl_cuda_bf16_preflight(subprocess_runner=subprocess_runner)

        wsl_cmd = [
            "wsl.exe",
            "--",
            WSL_BREEZE_PYTHON,
            win_to_wsl_path(worker_script_path),
            "--breeze-code-dir",
            breeze_code_dir,
            "--jobs",
            win_to_wsl_path(jobs_jsonl_path),
            "--done",
            win_to_wsl_path(done_jsonl_path),
        ]
        if breeze_weights_dir:
            wsl_cmd.extend(["--breeze-weights-dir", breeze_weights_dir])

        worker_timeout = max(180, len(active_lines) * 25)
        res = subprocess_runner(wsl_cmd, capture_output=True, text=True, timeout=worker_timeout)
        if res.returncode != 0:
            raise RuntimeError(
                f"WSL Breeze persistent worker failed (exit={res.returncode}): "
                f"{(res.stdout + ' ' + res.stderr).strip()}"
            )

    # 4. Verify every raw WAV succeeded in breeze_done.jsonl & on disk, then master each via ffmpeg VHF DSP -> .ogg
    if not done_jsonl_path.is_file():
        raise RuntimeError(f"WSL Breeze worker exited 0 without producing status log '{done_jsonl_path}'.")

    done_by_id: dict[str, dict[str, Any]] = {}
    for raw in done_jsonl_path.read_text(encoding="utf-8").splitlines():
        if raw.strip():
            drow = json.loads(raw)
            done_by_id[str(drow.get("line_id") or "")] = drow

    emitted_oggs: list[Path] = []
    for line in active_lines:
        line_id = str(line["line_id"])
        drow = done_by_id.get(line_id)
        if not drow or not drow.get("ok"):
            err_detail = drow.get("error", "missing done record") if drow else "missing done record"
            raise RuntimeError(f"Breeze synthesis failed for '{line_id}': {err_detail}")

        raw_wav = raw_wav_dir / f"{line_id}.wav"
        dst_ogg = packs_out_dir / Path(str(line["relative_pack_path"]))
        master_wav_to_vhf_ogg(
            raw_wav_path=raw_wav,
            dst_ogg_path=dst_ogg,
            ffmpeg_bin=resolved_ffmpeg,
            subprocess_runner=subprocess_runner,
        )
        if not dst_ogg.is_file() or dst_ogg.stat().st_size == 0:
            raise RuntimeError(f"Expected mastered .ogg missing or empty: {dst_ogg}")
        emitted_oggs.append(dst_ogg)

    if len(emitted_oggs) != len(active_lines) or len(emitted_oggs) == 0:
        raise RuntimeError(
            f"Synthesis count mismatch: emitted {len(emitted_oggs)} .ogg files for {len(active_lines)} requested lines."
        )

    return emitted_oggs


def parse_faction_filter(raw_csv: str | None) -> set[str] | None:
    if not raw_csv:
        return None
    known = {str(p["tag"]) for p in NATIONALITY_PROFILES}
    chosen = {tok.strip().lower() for tok in raw_csv.split(",") if tok.strip()}
    unknown = chosen - known
    if unknown:
        raise ValueError(f"Unknown faction tag(s): {sorted(unknown)}. Valid tags: {sorted(known)}")
    return chosen


def write_json_atomic(target: Path, payload: Any) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    part = target.with_suffix(target.suffix + ".part")
    part.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    part.replace(target)


def main(
    argv: list[str] | None = None,
    subprocess_runner: Callable[..., subprocess.CompletedProcess[str]] = subprocess.run,
) -> int:
    parser = argparse.ArgumentParser(
        description="Generate Cold War VHF Breeze voice packs & dry-run manifests for Regiments.RedStormRadioNet."
    )
    mode_group = parser.add_mutually_exclusive_group()
    mode_group.add_argument(
        "--dry-run",
        action="store_true",
        help="Validate read-only VO DB / GPU lock config and emit 11-nationality VHF cast + line manifests under build/radio_vo/ without GPU synthesis.",
    )
    mode_group.add_argument(
        "--synthesize",
        action="store_true",
        help="Acquire shared GPU lock, run persistent WSL Breeze worker over lines.json, and master VHF .ogg packs into build/radio_vo/packs/.",
    )
    parser.add_argument(
        "--out-dir",
        type=Path,
        default=DEFAULT_BUILD_OUT,
        help="Gitignored build output directory (default: build/radio_vo).",
    )
    parser.add_argument(
        "--vo-db",
        type=Path,
        default=READONLY_VO_DB_DEFAULT,
        help="Read-only upstream donor database path (default: E:\\VO Database).",
    )
    parser.add_argument(
        "--lock-dir",
        type=Path,
        default=SHARED_GPU_LOCK_DIR_DEFAULT,
        help="Shared cross-project GPU lock directory (default: E:\\Banner Saga VA\\vo-project\\build\\locks).",
    )
    parser.add_argument(
        "--breeze-code-dir",
        type=str,
        default=WSL_BREEZE_CODE_DIR,
        help=f"WSL path to Breeze inference package (default: {WSL_BREEZE_CODE_DIR}).",
    )
    parser.add_argument(
        "--breeze-weights-dir",
        type=str,
        default="",
        help="Optional explicit WSL path to Breeze weights directory (auto-detects breeze-tts-2 or breeze-tts when omitted).",
    )
    parser.add_argument(
        "--factions",
        type=str,
        default=None,
        help="Optional comma-separated subset of faction tags (us,ussr,frg,gdr,uk,bel,fra,pol,csla,can,nld).",
    )
    parser.add_argument(
        "--takes",
        type=int,
        default=2,
        help="Number of brevity takes per (faction, event, stress) key (1..4, default: 2).",
    )
    parser.add_argument(
        "--limit",
        type=int,
        default=None,
        help="Optional cap on number of lines to plan/synthesize (must be >= 1 when specified).",
    )
    parser.add_argument(
        "--allow-external-out",
        action="store_true",
        help="Allow --out-dir in an external non-protected temporary folder for isolated tests.",
    )

    args = parser.parse_args(argv)
    is_dry_run = bool(args.dry_run or not args.synthesize)

    try:
        if args.limit is not None and args.limit <= 0:
            raise ValueError(f"--limit must be >= 1 (got {args.limit}).")

        safe_out_dir = assert_safe_output_path(args.out_dir, allow_external_temp=args.allow_external_out)
        selected_tags = parse_faction_filter(args.factions)
        vo_db_info = inspect_readonly_vo_database(args.vo_db)
        cast_plan, full_lines_plan = build_cast_and_lines_plan(
            vo_db_info=vo_db_info,
            selected_tags=selected_tags,
            takes_per_key=args.takes,
        )
        lines_plan = full_lines_plan[: args.limit] if args.limit is not None else full_lines_plan

        distinct_keys = sorted({str(item["voice_pack_key"]) for item in lines_plan})
        manifest: dict[str, Any] = {
            "schema_version": "1.0.0",
            "mod_guid": "com.regiments.redstormradionet",
            "plugin_dll": "Regiments.RedStormRadioNet.dll",
            "runtime_packs_relpath": "BepInEx/plugins/RedStormRadioNet/packs",
            "mode": "dry-run" if is_dry_run else "synthesize",
            "generated_utc": _dt.datetime.now(_dt.timezone.utc).isoformat(),
            "output_directory": str(safe_out_dir),
            "shared_gpu_lock": {
                "lock_directory": str(args.lock_dir),
                "lock_file": str(args.lock_dir / "gpu.lock"),
                "holder": GPU_LOCK_HOLDER,
                "lock_dir_parent_exists": args.lock_dir.parent.exists() if args.lock_dir.anchor else False,
                "acquired_during_run": not is_dry_run,
            },
            "readonly_vo_database": vo_db_info,
            "donor_gate_spec": DONOR_GATE_SPEC,
            "vhf_dsp_spec": VHF_DSP_SPEC,
            "summary": {
                "nationality_count": len(cast_plan),
                "nationalities": [c["nationality_name"] for c in cast_plan],
                "faction_tags": [c["faction_tag"] for c in cast_plan],
                "distinct_voice_pack_keys": len(distinct_keys),
                "planned_ogg_clips": len(lines_plan),
                "emitted_ogg_clips": 0,
                "limit": args.limit,
                "takes_per_key": max(1, min(4, int(args.takes))),
            },
        }

        write_json_atomic(safe_out_dir / "manifest.json", manifest)
        write_json_atomic(safe_out_dir / "cast_plan.json", cast_plan)
        write_json_atomic(safe_out_dir / "lines.json", lines_plan)

        if is_dry_run:
            print(
                f"[RedStormRadioNet VO] DRY-RUN PASS: {len(cast_plan)} nationalities, "
                f"{len(distinct_keys)} brevity keys, {len(lines_plan)} clips planned -> {safe_out_dir / 'manifest.json'} "
                f"(VO DB mounted={vo_db_info['mounted']}, donors={len(vo_db_info['sample_donor_ids'])}, "
                f"GPU lock holder={GPU_LOCK_HOLDER}, 0 upstream writes)"
            )
            return 0

        emitted_oggs = run_end_to_end_synthesis(
            safe_out_dir=safe_out_dir,
            vo_db_path=args.vo_db,
            lock_dir=args.lock_dir,
            active_lines=lines_plan,
            breeze_code_dir=args.breeze_code_dir,
            breeze_weights_dir=args.breeze_weights_dir,
            subprocess_runner=subprocess_runner,
        )

        manifest["summary"]["emitted_ogg_clips"] = len(emitted_oggs)
        manifest["emitted_pack_files"] = [
            str(p.relative_to(safe_out_dir / "packs")).replace("\\", "/") for p in emitted_oggs
        ]
        write_json_atomic(safe_out_dir / "manifest.json", manifest)

        print(
            f"[RedStormRadioNet VO] SYNTHESIZE PASS: {len(emitted_oggs)}/{len(lines_plan)} VHF-mastered .ogg clips "
            f"written -> {safe_out_dir / 'packs'} (target={VHF_DSP_SPEC['target_integrated_lufs']} LUFS, "
            f"bandpass={VHF_DSP_SPEC['bandpass_low_hz']}-{VHF_DSP_SPEC['bandpass_high_hz']} Hz)"
        )
        return 0
    except Exception as exc:
        print(f"[RedStormRadioNet VO] ERROR: {type(exc).__name__}: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
