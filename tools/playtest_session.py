"""
Tier-2 Live Real-Input Playtest Session Controller for Regiments Tactical Orders.

Verifies a strictly CLEAN playable mod build (zero temporary test/diagnostic/showcase
harnesses), deploys to local Steam/GOG Regiments, tracks per-step BepInEx/LogOutput.log
deltas, permanently archives computer-use screenshots outside its 50-frame ring buffer,
and writes build/playtest/<session_id>/summary.json on teardown.

Usage:
    python tools/playtest_session.py lint
    python tools/playtest_session.py prepare [--no-launch] [--skip-build]
    python tools/playtest_session.py checkpoint --label settings_panel --image <path>
    python tools/playtest_session.py teardown [--keep-running]
"""
from __future__ import annotations

import argparse
import datetime as _dt
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parent.parent
PLAYTEST_ROOT = REPO_ROOT / "build" / "playtest"
ACTIVE_SESSION_FILE = PLAYTEST_ROOT / "active_session.json"

# Temporary Tier-1 test/diagnostic/capture files that MUST NEVER exist in a Tier-2 playtest build.
FORBIDDEN_HARNESS_RELPATHS: tuple[str, ...] = (
    "Core/AutomatedInGameVerificationHarness.cs",
    "Core/LivePerfAndUiDiagnosticProbe.cs",
    "Core/ShowcaseScreenshotDirector.cs",
)

CANDIDATE_GAME_DIRS: tuple[str, ...] = (
    r"C:\Program Files (x86)\Steam\steamapps\common\Regiments",
    r"D:\SteamLibrary\steamapps\common\Regiments",
    r"E:\SteamLibrary\steamapps\common\Regiments",
    r"C:\GOG Games\Regiments",
)


def find_game_dir(override: str | None = None) -> Path:
    candidates: list[str] = []
    if override:
        candidates.append(override)
    env_dir = os.environ.get("REGIMENTS_DIR")
    if env_dir:
        candidates.append(env_dir)
    candidates.extend(CANDIDATE_GAME_DIRS)

    for c in candidates:
        p = Path(c)
        if (p / "Regiments.exe").is_file():
            return p
    raise FileNotFoundError(
        "Could not locate Regiments.exe. Pass --game-dir or set REGIMENTS_DIR."
    )


def assert_clean_playable_mod() -> None:
    """Verify no temporary Tier-1 autotest/diagnostic/showcase files or Plugin.cs hooks exist."""
    found: list[str] = []
    for rel in FORBIDDEN_HARNESS_RELPATHS:
        if (REPO_ROOT / rel).exists():
            found.append(rel)

    plugin_cs = REPO_ROOT / "Plugin.cs"
    if plugin_cs.is_file():
        txt = plugin_cs.read_text(encoding="utf-8", errors="ignore")
        for marker in (
            "AutomatedInGameVerificationHarness",
            "LivePerfAndUiDiagnosticProbe",
            "ShowcaseScreenshotDirector",
        ):
            if marker in txt:
                found.append(f"Plugin.cs (references {marker})")

    if found:
        raise RuntimeError(
            "ZERO-CHEAT GUARD FAILED: Temporary test/diagnostic artifacts detected: "
            + ", ".join(sorted(found))
        )


def _git_short_sha() -> str:
    try:
        out = subprocess.check_output(
            ["git", "rev-parse", "--short", "HEAD"],
            cwd=str(REPO_ROOT),
            stderr=subprocess.DEVNULL,
            text=True,
            timeout=5,
        )
        return out.strip()
    except Exception:
        return "unknown"


def _run_cmd(cmd: list[str], cwd: Path = REPO_ROOT, timeout: int = 120) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        cmd,
        cwd=str(cwd),
        capture_output=True,
        text=True,
        timeout=timeout,
    )


def read_log_delta(path: str | Path, offset: int) -> tuple[str, int]:
    p = Path(path)
    if not p.is_file():
        return "", 0
    size = p.stat().st_size
    if size < offset:
        offset = 0
    with p.open("rb") as f:
        f.seek(offset)
        raw = f.read()
        new_offset = f.tell()
    return raw.decode("utf-8", errors="ignore"), new_offset


def parse_bepinex_log_delta(delta: str) -> tuple[list[str], list[str], list[str]]:
    mod_lines: list[str] = []
    warnings: list[str] = []
    errors: list[str] = []
    for line in delta.splitlines():
        s = line.strip()
        if not s:
            continue
        low = s.lower()
        if "[error" in low or "exception" in low or "[fatal" in low:
            errors.append(s)
        elif "[warning" in low:
            warnings.append(s)
        if "regiments tactical orders" in low or "[boundingoverwatch]" in low or "[tacticaltime]" in low:
            mod_lines.append(s)
    return mod_lines, warnings, errors


def run_tier0_lint() -> dict[str, Any]:
    """Run clean zero-cheat guard, Release build (no deploy), and 16/16 installer unit tests."""
    assert_clean_playable_mod()

    build = _run_cmd(
        ["dotnet", "build", "RegimentsTacticalOrders.sln", "-c", "Release", "-p:DeployToGame=false", "--nologo", "-v", "minimal"]
    )
    if build.returncode != 0:
        raise RuntimeError(f"dotnet build failed:\n{build.stdout}\n{build.stderr}")

    test_exe = REPO_ROOT / "tests" / "RegimentsTacticalOrders.Installer.Tests" / "bin" / "Release" / "net472" / "RegimentsTacticalOrders.Installer.Tests.exe"
    tests = _run_cmd([str(test_exe)])
    if tests.returncode != 0:
        raise RuntimeError(f"Installer unit tests failed:\n{tests.stdout}\n{tests.stderr}")

    summary_line = next((l.strip() for l in tests.stdout.splitlines() if l.strip().startswith("Summary:")), "ok")
    return {
        "zero_cheat_guard": "clean",
        "build": "ok",
        "installer_tests": summary_line,
        "git_sha": _git_short_sha(),
    }


def prepare_session(
    skip_build: bool = False,
    no_launch: bool = False,
    game_dir_override: str | None = None,
) -> dict[str, Any]:
    """Verify clean mod, build & deploy DLL into Regiments, and initialize playtest session state."""
    assert_clean_playable_mod()
    game_dir = find_game_dir(game_dir_override)

    if not skip_build:
        build = _run_cmd(
            ["dotnet", "build", "RegimentsTacticalOrders.sln", "-c", "Release", "-p:DeployToGame=true", f"-p:GameDir={game_dir}", "--nologo", "-v", "minimal"]
        )
        if build.returncode != 0:
            raise RuntimeError(f"dotnet build/deploy failed:\n{build.stdout}\n{build.stderr}")

    log_path = game_dir / "BepInEx" / "LogOutput.log"
    session_id = _dt.datetime.now().strftime("%Y%m%d_%H%M%S")
    session_dir = PLAYTEST_ROOT / session_id
    session_dir.mkdir(parents=True, exist_ok=True)

    pid: int | None = None
    if not no_launch:
        env = os.environ.copy()
        env["SteamAppId"] = "1109680"
        env["SteamGameId"] = "1109680"
        creationflags = (subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP) if os.name == "nt" else 0
        proc = subprocess.Popen(
            [str(game_dir / "Regiments.exe")],
            cwd=str(game_dir),
            env=env,
            creationflags=creationflags,
        )
        pid = proc.pid

    state: dict[str, Any] = {
        "session_id": session_id,
        "session_dir": str(session_dir),
        "started_at": _dt.datetime.now().isoformat(timespec="seconds"),
        "git_sha": _git_short_sha(),
        "game_dir": str(game_dir),
        "log_path": str(log_path),
        "log_offset": 0,  # Start at 0 so first checkpoint captures fresh boot lines after Regiments starts
        "pid": pid,
        "checkpoints": [],
    }
    PLAYTEST_ROOT.mkdir(parents=True, exist_ok=True)
    ACTIVE_SESSION_FILE.write_text(json.dumps(state, indent=2), encoding="utf-8")
    (session_dir / "session.json").write_text(json.dumps(state, indent=2), encoding="utf-8")
    return state


def record_checkpoint(
    label: str,
    image_path: str | None = None,
    note: str | None = None,
) -> dict[str, Any]:
    if not ACTIVE_SESSION_FILE.is_file():
        raise FileNotFoundError(f"No active playtest session at {ACTIVE_SESSION_FILE}. Run `prepare` first.")

    state = json.loads(ACTIVE_SESSION_FILE.read_text(encoding="utf-8"))
    session_dir = Path(state["session_dir"])
    session_dir.mkdir(parents=True, exist_ok=True)

    delta, new_off = read_log_delta(state["log_path"], int(state.get("log_offset", 0)))
    mod_lines, warnings, errors = parse_bepinex_log_delta(delta)

    idx = len(state.get("checkpoints", [])) + 1
    safe_label = "".join(c if (c.isalnum() or c in ("-", "_")) else "_" for c in label).strip("_") or f"step_{idx}"

    archived_image: str | None = None
    if image_path:
        src = Path(image_path)
        if not src.is_file():
            raise FileNotFoundError(f"Screenshot not found: {src}")
        ext = src.suffix or ".jpg"
        dst = session_dir / f"{idx:02d}_{safe_label}{ext}"
        shutil.copy2(src, dst)
        archived_image = str(dst)

    cp: dict[str, Any] = {
        "index": idx,
        "label": label,
        "timestamp": _dt.datetime.now().isoformat(timespec="seconds"),
        "note": note,
        "archived_image": archived_image,
        "new_mod_lines": mod_lines,
        "new_warnings": warnings,
        "new_errors": errors,
    }
    state["log_offset"] = new_off
    state.setdefault("checkpoints", []).append(cp)

    ACTIVE_SESSION_FILE.write_text(json.dumps(state, indent=2), encoding="utf-8")
    (session_dir / "session.json").write_text(json.dumps(state, indent=2), encoding="utf-8")
    return cp


def _terminate_regiments(pid: int | None) -> bool:
    if os.name == "nt":
        target = ["/PID", str(pid)] if pid else ["/IM", "Regiments.exe"]
        res = subprocess.run(["taskkill", *target, "/T"], capture_output=True, text=True, timeout=10)
        if res.returncode == 0:
            time.sleep(1.0)
            return True
        res2 = subprocess.run(["taskkill", *target, "/T", "/F"], capture_output=True, text=True, timeout=10)
        return res2.returncode == 0
    return False


def teardown_session(kill_process: bool = True) -> dict[str, Any]:
    if not ACTIVE_SESSION_FILE.is_file():
        raise FileNotFoundError(f"No active playtest session at {ACTIVE_SESSION_FILE}.")

    state = json.loads(ACTIVE_SESSION_FILE.read_text(encoding="utf-8"))
    session_dir = Path(state["session_dir"])
    session_dir.mkdir(parents=True, exist_ok=True)

    log_path = Path(state["log_path"])
    full_log = log_path.read_text(encoding="utf-8", errors="ignore") if log_path.is_file() else ""
    all_mod_lines, all_warnings, all_errors = parse_bepinex_log_delta(full_log)

    terminated = _terminate_regiments(state.get("pid")) if kill_process else False

    summary: dict[str, Any] = {
        "session_id": state["session_id"],
        "session_dir": str(session_dir),
        "started_at": state["started_at"],
        "ended_at": _dt.datetime.now().isoformat(timespec="seconds"),
        "git_sha": state.get("git_sha"),
        "process_terminated": terminated,
        "checkpoint_count": len(state.get("checkpoints", [])),
        "checkpoints": state.get("checkpoints", []),
        "total_mod_log_lines": len(all_mod_lines),
        "total_warnings": len(all_warnings),
        "total_errors": len(all_errors),
        "errors": all_errors[:50],
    }

    (session_dir / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    try:
        ACTIVE_SESSION_FILE.unlink()
    except OSError:
        pass
    return summary


def main() -> None:
    parser = argparse.ArgumentParser(description="Tier-2 Live Real-Input Regiments Playtest Session Controller.")
    sub = parser.add_subparsers(dest="cmd", required=True)

    sub.add_parser("lint", help="Run zero-cheat guard, Release build, and 16/16 installer unit tests.")

    p_prep = sub.add_parser("prepare", help="Deploy clean mod, verify zero test harnesses, and init playtest session.")
    p_prep.add_argument("--skip-build", action="store_true")
    p_prep.add_argument("--no-launch", action="store_true")
    p_prep.add_argument("--game-dir", default=None)

    p_cp = sub.add_parser("checkpoint", help="Record BepInEx log delta and archive a computer-use screenshot.")
    p_cp.add_argument("--label", required=True)
    p_cp.add_argument("--image", default=None)
    p_cp.add_argument("--note", default=None)

    p_td = sub.add_parser("teardown", help="Capture final BepInEx logs, optionally close Regiments.exe, and write summary.json.")
    p_td.add_argument("--keep-running", action="store_true")

    args = parser.parse_args()

    if args.cmd == "lint":
        print(json.dumps(run_tier0_lint(), indent=2))
        return
    if args.cmd == "prepare":
        print(json.dumps(prepare_session(skip_build=args.skip_build, no_launch=args.no_launch, game_dir_override=args.game_dir), indent=2))
        return
    if args.cmd == "checkpoint":
        print(json.dumps(record_checkpoint(label=args.label, image_path=args.image, note=args.note), indent=2))
        return
    if args.cmd == "teardown":
        print(json.dumps(teardown_session(kill_process=not args.keep_running), indent=2))
        return


if __name__ == "__main__":
    main()
