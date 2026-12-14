"""
Autonomous Tier-0 (Headless Build + Unit Test + Zero-Cheat Guard) and
Tier-1 (Real Game Boot + Harmony SELF-CHECK PASS + LogOutput.log Error Audit) Verifier
for Regiments Tactical Orders v3.0 and the Winds-of-Change Mod Suite.

Usage:
    python tools/verify_mod_autonomous.py --tier0-only
    python tools/verify_mod_autonomous.py --plugins RegimentsTacticalOrders.dll [--timeout 75]
"""
from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

TOOLS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TOOLS_DIR.parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import playtest_session as ps  # noqa: E402


PLUGIN_LOG_ALIASES: dict[str, tuple[str, ...]] = {
    "regimentstacticalorders.dll": ("regiments tactical orders", "regimentstacticalorders"),
    "regiments.blackboxtacview.dll": ("blackbox", "tacview", "regiments.blackboxtacview"),
    "regiments.redstormradionet.dll": ("redstorm", "red storm", "radionet", "regiments.redstormradionet"),
    "regiments.xodoctrineai.dll": ("xodoctrine", "xo doctrine", "regiments.xodoctrineai", "flank screen", "doctrine ai"),
    "regiments.operationaltheater.dll": ("operationaltheater", "operational theater", "regiments.operationaltheater"),
}


def _is_regiments_running() -> bool:
    if os.name != "nt":
        return False
    res = subprocess.run(
        ["tasklist", "/FI", "IMAGENAME eq Regiments.exe", "/NH"],
        capture_output=True,
        text=True,
        timeout=10,
    )
    return "regiments.exe" in res.stdout.lower()


def _wait_for_regiments_exit(timeout_sec: float = 15.0) -> bool:
    deadline = time.monotonic() + timeout_sec
    while time.monotonic() < deadline:
        if not _is_regiments_running():
            return True
        time.sleep(0.35)
    return not _is_regiments_running()


def _locate_built_plugin_dll(dll_name: str) -> Path | None:
    direct = REPO_ROOT / "bin" / "Release" / "net472" / dll_name
    if direct.is_file():
        return direct

    matches: list[Path] = []
    for candidate in REPO_ROOT.rglob(dll_name):
        rel_parts_low = {p.lower() for p in candidate.relative_to(REPO_ROOT).parts}
        if "obj" in rel_parts_low or "plugin_staging" in rel_parts_low or ".worktrees" in rel_parts_low:
            continue
        if "release" in rel_parts_low:
            matches.append(candidate)
    if matches:
        matches.sort(key=lambda p: p.stat().st_mtime, reverse=True)
        return matches[0]
    return None


def _aliases_for_plugin(dll_name: str) -> tuple[str, ...]:
    low = dll_name.lower()
    if low in PLUGIN_LOG_ALIASES:
        return PLUGIN_LOG_ALIASES[low]
    stem = Path(dll_name).stem.lower()
    short = stem.replace("regiments.", "")
    return (stem, short)


def _audit_log_for_tier1(log_text: str, selected_plugins: list[str]) -> tuple[dict[str, str], list[str], list[str]]:
    matched_self_checks: dict[str, str] = {}
    self_check_fails: list[str] = []
    error_lines: list[str] = []

    for raw_line in log_text.splitlines():
        line = raw_line.strip()
        if not line:
            continue
        low = line.lower()

        if "self-check fail" in low:
            self_check_fails.append(line)

        if (
            "[error" in low
            or "[fatal" in low
            or "exception" in low
            or "missingmethodexception" in low
        ):
            error_lines.append(line)

        if "self-check pass" in low:
            for dll in selected_plugins:
                if dll in matched_self_checks:
                    continue
                if any(alias in low for alias in _aliases_for_plugin(dll)):
                    matched_self_checks[dll] = line

    return matched_self_checks, self_check_fails, error_lines


def run_tier0() -> None:
    print("[Tier-0] Checking Zero-Cheat Guard...")
    ps.assert_clean_playable_mod()

    print("[Tier-0] Building RegimentsTacticalOrders.sln (-c Release -p:DeployToGame=false)...")
    build = subprocess.run(
        [
            "dotnet",
            "build",
            "RegimentsTacticalOrders.sln",
            "-c",
            "Release",
            "-p:DeployToGame=false",
            "--nologo",
        ],
        cwd=str(REPO_ROOT),
        capture_output=True,
        text=True,
        timeout=180,
    )
    sys.stdout.write(build.stdout)
    if build.stderr:
        sys.stderr.write(build.stderr)
    if build.returncode != 0:
        raise RuntimeError(f"Solution build failed with exit code {build.returncode}.")

    suite_exe = (
        REPO_ROOT / "tests" / "RegimentsModSuite.Tests" / "bin" / "Release" / "net472" / "RegimentsModSuite.Tests.exe"
    )
    installer_exe = (
        REPO_ROOT
        / "tests"
        / "RegimentsTacticalOrders.Installer.Tests"
        / "bin"
        / "Release"
        / "net472"
        / "RegimentsTacticalOrders.Installer.Tests.exe"
    )

    for label, exe in (("RegimentsModSuite.Tests", suite_exe), ("RegimentsTacticalOrders.Installer.Tests", installer_exe)):
        if not exe.is_file():
            raise FileNotFoundError(f"Expected test executable missing: {exe}")
        print(f"[Tier-0] Running {label}...")
        res = subprocess.run([str(exe)], cwd=str(REPO_ROOT), capture_output=True, text=True, timeout=60)
        sys.stdout.write(res.stdout)
        if res.stderr:
            sys.stderr.write(res.stderr)
        if res.returncode != 0:
            raise RuntimeError(f"{label} failed with exit code {res.returncode}.")

    print("TIER-0 PASS")


def _launch_regiments(game_dir: Path) -> None:
    if os.name == "nt":
        try:
            os.startfile("steam://rungameid/1109680")  # type: ignore[attr-defined]
            return
        except OSError:
            pass

    env = os.environ.copy()
    env["SteamAppId"] = "1109680"
    env["SteamGameId"] = "1109680"
    creationflags = (subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP) if os.name == "nt" else 0
    subprocess.Popen(
        [str(game_dir / "Regiments.exe")],
        cwd=str(game_dir),
        env=env,
        creationflags=creationflags,
    )


def run_tier1(selected_plugins: list[str], timeout_sec: int = 75, game_dir_override: str | None = None) -> None:
    game_dir = ps.find_game_dir(game_dir_override)
    plugins_dir = game_dir / "BepInEx" / "plugins"
    log_path = game_dir / "BepInEx" / "LogOutput.log"

    staged_records: list[dict[str, str]] = []
    launched_by_tier1 = False

    try:
        if _is_regiments_running():
            print("[Tier-1] Regiments.exe is currently running; restarting cleanly so updated DLLs load...")
            ps._terminate_regiments(None)
            if not _wait_for_regiments_exit(15.0):
                raise RuntimeError("Timed out waiting for existing Regiments.exe instance to exit.")

        plugins_dir.mkdir(parents=True, exist_ok=True)
        staged_records = ps.stage_unselected_suite_plugins(game_dir, selected_plugins)
        if staged_records:
            staged_names = ", ".join(r["dll"] for r in staged_records)
            print(f"[Tier-1] Staged unselected suite plugins to build/plugin_staging/: {staged_names}")

        for dll in selected_plugins:
            built = _locate_built_plugin_dll(dll)
            dst = plugins_dir / dll
            if built is not None:
                shutil.copy2(built, dst)
                print(f"[Tier-1] Deployed {built.name} -> {dst}")
            elif not dst.is_file():
                raise FileNotFoundError(
                    f"Target plugin '{dll}' was neither built in {REPO_ROOT} nor present in {plugins_dir}."
                )

        launch_wall_ts = time.time()
        if log_path.is_file():
            ps.PLUGIN_STAGING_DIR.mkdir(parents=True, exist_ok=True)
            backup_log = ps.PLUGIN_STAGING_DIR / "LogOutput.pre_tier1.log"
            shutil.copy2(log_path, backup_log)
            try:
                log_path.unlink()
            except OSError:
                pass

        print(f"[Tier-1] Launching Regiments via steam://rungameid/1109680 (timeout={timeout_sec}s)...")
        _launch_regiments(game_dir)
        launched_by_tier1 = True

        deadline = time.monotonic() + float(timeout_sec)
        last_matched: dict[str, str] = {}
        while time.monotonic() < deadline:
            if log_path.is_file() and log_path.stat().st_mtime >= (launch_wall_ts - 1.0):
                text = log_path.read_text(encoding="utf-8", errors="ignore")
                matched, fails, errors = _audit_log_for_tier1(text, selected_plugins)
                last_matched = matched

                if fails:
                    raise RuntimeError("SELF-CHECK FAIL detected in LogOutput.log:\n  " + "\n  ".join(fails))
                if errors:
                    raise RuntimeError(
                        "Error/Exception detected in LogOutput.log during Tier-1 boot:\n  " + "\n  ".join(errors[:20])
                    )

                if len(matched) == len(selected_plugins):
                    # Brief settle window to catch any post-Awake Start/OnEnable exception.
                    time.sleep(1.5)
                    settled_text = log_path.read_text(encoding="utf-8", errors="ignore")
                    matched2, fails2, errors2 = _audit_log_for_tier1(settled_text, selected_plugins)
                    if fails2:
                        raise RuntimeError("SELF-CHECK FAIL detected in LogOutput.log:\n  " + "\n  ".join(fails2))
                    if errors2:
                        raise RuntimeError(
                            "Error/Exception detected in LogOutput.log after SELF-CHECK:\n  "
                            + "\n  ".join(errors2[:20])
                        )
                    for dll, line in matched2.items():
                        print(f"[Tier-1] Verified {dll}: {line}")
                    print("TIER-1 PASS")
                    return

            time.sleep(0.5)

        missing = [p for p in selected_plugins if p not in last_matched]
        raise TimeoutError(
            f"Timed out after {timeout_sec}s waiting for SELF-CHECK PASS from: {', '.join(missing)} "
            f"(log_exists={log_path.is_file()})."
        )
    finally:
        if launched_by_tier1 and _is_regiments_running():
            print("[Tier-1] Terminating Regiments.exe...")
            ps._terminate_regiments(None)
            _wait_for_regiments_exit(12.0)

        if staged_records:
            restored = ps.restore_staged_suite_plugins(staged_records)
            if restored:
                print(f"[Tier-1] Restored staged suite plugins: {', '.join(restored)}")


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Autonomous Tier-0 and Tier-1 verifier for Regiments Tactical Orders & Winds-of-Change suite."
    )
    parser.add_argument(
        "--tier0-only",
        action="store_true",
        help="Run Zero-Cheat Guard, solution Release build (-p:DeployToGame=false), and headless test suites only.",
    )
    parser.add_argument(
        "--plugins",
        default=None,
        help="Comma-separated target plugin DLL(s) to verify in Tier-1 (e.g. RegimentsTacticalOrders.dll).",
    )
    parser.add_argument(
        "--timeout",
        type=int,
        default=75,
        help="Maximum seconds to poll BepInEx/LogOutput.log for SELF-CHECK PASS (default: 75).",
    )
    parser.add_argument(
        "--game-dir",
        default=None,
        help="Optional override path to Regiments installation directory.",
    )
    args = parser.parse_args()

    try:
        run_tier0()
        if args.tier0_only:
            return 0

        selected = ps.parse_plugins_arg(args.plugins or "RegimentsTacticalOrders.dll")
        assert selected is not None
        run_tier1(selected_plugins=selected, timeout_sec=args.timeout, game_dir_override=args.game_dir)
        return 0
    except Exception as exc:
        print(f"VERIFICATION FAILED: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
