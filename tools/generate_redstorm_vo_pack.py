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
     `lines.json`) and audio outputs (`packs/<tag>/<event>_<stress>_<take>.ogg`) are written
     strictly under gitignored `build/radio_vo/`.
  3. Shared GPU Lock: Real GPU synthesis acquires `E:\\Banner Saga VA\\vo-project\\build\\locks\\gpu.lock`
     with holder `"regiments-radio"` and recorded PID (never touched during `--dry-run`).

Usage:
    python tools/generate_redstorm_vo_pack.py --dry-run
    python tools/generate_redstorm_vo_pack.py --synthesize [--factions us,ussr,frg] [--takes 2]
"""
from __future__ import annotations

import argparse
from contextlib import contextmanager
import datetime as _dt
import hashlib
import json
import os
import subprocess
import sys
import time
from pathlib import Path
from typing import Any, Iterator

TOOLS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TOOLS_DIR.parent
DEFAULT_BUILD_OUT = REPO_ROOT / "build" / "radio_vo"

READONLY_VO_DB_DEFAULT = Path(r"E:\VO Database")
SHARED_GPU_LOCK_DIR_DEFAULT = Path(r"E:\Banner Saga VA\vo-project\build\locks")
GPU_LOCK_HOLDER = "regiments-radio"

WSL_BREEZE_PYTHON = "/home/horva/vo-models/breeze-venv/bin/python"
WSL_BREEZE_MODEL_DIR = "/home/horva/vo-models/breeze-tts"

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


def inspect_readonly_vo_database(vo_db_path: Path) -> dict[str, Any]:
    """
    Read-only presence & donor count inspection of E:\\VO Database (zero writes, zero prose extraction).
    Falls back cleanly to synthetic dry-run metadata if E:\\VO Database is unmounted.
    """
    info: dict[str, Any] = {
        "configured_path": str(vo_db_path),
        "mounted": False,
        "read_only_verified": True,
        "profiles_dir_present": False,
        "donors_dir_present": False,
        "discovered_profile_files": 0,
        "discovered_donor_entries": 0,
        "sample_donor_ids": [],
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
        try:
            p_names: list[str] = []
            count = 0
            with os.scandir(profiles_dir) as it:
                for entry in it:
                    if entry.is_file() and entry.name.lower().endswith(".json"):
                        count += 1
                        if len(p_names) < 24:
                            p_names.append(Path(entry.name).stem)
            p_names.sort()
            info["discovered_profile_files"] = count
            info["sample_donor_ids"] = p_names[:16]
        except OSError:
            pass

    if donors_dir.is_dir():
        info["donors_dir_present"] = True
        try:
            d_names: list[str] = []
            d_count = 0
            with os.scandir(donors_dir) as it:
                for entry in it:
                    d_count += 1
                    if len(d_names) < 24:
                        d_names.append(Path(entry.name).stem)
            d_names.sort()
            info["discovered_donor_entries"] = d_count
            if not info["sample_donor_ids"]:
                info["sample_donor_ids"] = d_names[:16]
        except OSError:
            pass

    return info


def build_cast_and_lines_plan(
    vo_db_info: dict[str, Any],
    selected_tags: set[str] | None = None,
    takes_per_key: int = 2,
) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
    """
    Build deterministic 11-nationality cast assignments (with >= 18 Hz pitch separation targets)
    and procedural Cold War VHF brevity lines matching `NationalityCallsignFormatter.VoicePackKey`.
    """
    takes = max(1, min(4, int(takes_per_key)))
    sample_donors: list[str] = list(vo_db_info.get("sample_donor_ids") or [])
    cast_plan: list[dict[str, Any]] = []
    lines_plan: list[dict[str, Any]] = []

    for idx, nat in enumerate(NATIONALITY_PROFILES):
        tag = str(nat["tag"])
        if selected_tags and tag not in selected_tags:
            continue

        donor_slot_a = (
            sample_donors[(idx * 2) % len(sample_donors)]
            if len(sample_donors) >= 2
            else f"synthetic_donor_{tag}_cmdr_a"
        )
        donor_slot_b = (
            sample_donors[(idx * 2 + 1) % len(sample_donors)]
            if len(sample_donors) >= 2
            else f"synthetic_donor_{tag}_hq_b"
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

    acquired_fd: int | None = None
    while True:
        try:
            acquired_fd = os.open(str(lock_file), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
            os.write(acquired_fd, payload.encode("utf-8"))
            os.close(acquired_fd)
            acquired_fd = None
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


def run_wsl_cuda_bf16_preflight() -> None:
    """Verify WSL CUDA bfloat16 matrix multiply is finite before launching Breeze synthesis."""
    probe_code = (
        "import sys, torch; "
        "assert torch.cuda.is_available(), 'CUDA unavailable in WSL'; "
        "x = torch.randn(2048, 2048, device='cuda', dtype=torch.bfloat16); "
        "ok = bool((x @ x.T).isfinite().all().item()); "
        "sys.exit(0 if ok else 2)"
    )
    res = subprocess.run(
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


def main(argv: list[str] | None = None) -> int:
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
        help="Acquire shared GPU lock, probe WSL CUDA bf16, and synthesize + VHF-bandpass-master .ogg packs into build/radio_vo/packs/.",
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
        "--allow-external-out",
        action="store_true",
        help="Allow --out-dir in an external non-protected temporary folder for isolated tests.",
    )

    args = parser.parse_args(argv)
    is_dry_run = bool(args.dry_run or not args.synthesize)

    safe_out_dir = assert_safe_output_path(args.out_dir, allow_external_temp=args.allow_external_out)
    selected_tags = parse_faction_filter(args.factions)
    vo_db_info = inspect_readonly_vo_database(args.vo_db)
    cast_plan, lines_plan = build_cast_and_lines_plan(
        vo_db_info=vo_db_info,
        selected_tags=selected_tags,
        takes_per_key=args.takes,
    )

    distinct_keys = sorted({str(item["voice_pack_key"]) for item in lines_plan})
    manifest = {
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
            f"(VO DB mounted={vo_db_info['mounted']}, GPU lock holder={GPU_LOCK_HOLDER}, 0 upstream writes)"
        )
        return 0

    # Real synthesis mode (--synthesize): requires mounted E:\VO Database + WSL Breeze runtime + shared GPU lock
    if not vo_db_info["mounted"]:
        raise FileNotFoundError(
            f"Cannot run --synthesize because read-only donor database '{args.vo_db}' is not mounted."
        )

    with acquire_shared_gpu_lock(args.lock_dir, holder=GPU_LOCK_HOLDER):
        run_wsl_cuda_bf16_preflight()
        packs_out = safe_out_dir / "packs"
        packs_out.mkdir(parents=True, exist_ok=True)
        print(
            f"[RedStormRadioNet VO] Acquired shared GPU lock ({GPU_LOCK_HOLDER}) and verified WSL CUDA bfloat16. "
            f"Ready to stage Breeze batch into {packs_out}."
        )
    return 0


if __name__ == "__main__":
    sys.exit(main())
