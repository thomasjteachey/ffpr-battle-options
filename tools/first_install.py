"""The first-install zips: each game's player zip with BepInEx already in it, for players who have no BepInEx yet.

    python tools/first_install.py <folder with the release's player zips> [--bepinex ZIP] [--out DIR]

For every ExtraOptions-PR-<v>.zip (FF VI) and ExtraOptions-FF<n>-PR-<v>.zip in the folder it writes
ExtraOptions-FF<n>-FirstInstall-<v>.zip: BepInEx's own Windows build, unchanged, plus the player zip's files, with
the README's install steps rewritten and BepInEx's license beside them. The player zips are only read.

Always the win-x64 build: on Linux and the Steam Deck the games are Windows programs run by Proton, so BepInEx's
linux-x64 build has nothing to load into (a player took that one, 2026-12-27).

The names must not match what picks the player zips: the FF Mod Launcher's patterns (ExtraOptions[-FFn]-PR-<v>.zip)
and publish-nexus.yml's exact names. .github/workflows/first-install.yml adds them to each GitHub release; they stay off
Nexus, whose workflow needs each page to have exactly one active file.

A release's packer rewrites the player zips' own README with install_steps(text, game, version).
"""
import argparse
import hashlib
import os
import re
import sys
import urllib.request
import zipfile

BUILD = "6.0.0-be.697"
BEPINEX_NAME = "BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.697+5362580.zip"
BEPINEX_URL = "https://builds.bepinex.dev/projects/bepinex_be/697/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.697%2B5362580.zip"
BEPINEX_SHA256 = "616ec7eb06cf11b2a0000e8fcef04d1b12bb58e84a2e0bdac9523234fc193ceb"
RELEASES = "https://github.com/thomasjteachey/ffpr-battle-options/releases"

README = "ExtraOptions-README.txt"
LICENSE = "BepInEx-LICENSE.txt"
DLL = "BepInEx/plugins/BattleOptions/BattleOptions.PR.dll"
LOADER = ("winhttp.dll", "doorstop_config.ini", "dotnet/coreclr.dll", "BepInEx/core/BepInEx.Unity.IL2CPP.dll")
EXE = {1: "FINAL FANTASY", 2: "FINAL FANTASY II", 3: "FINAL FANTASY III", 4: "FINAL FANTASY IV",
       5: "FINAL FANTASY V", 6: "FINAL FANTASY VI"}
PLAYER_ZIP = re.compile(r"^ExtraOptions(?:-FF([1-5]))?-PR-(\d+\.\d+\.\d+)\.zip$")

LAUNCH = """Steam Deck and Linux only: in Steam, right-click the game > Properties > General and put this
   in Launch Options, or BepInEx doesn't start:
     WINEDLLOVERRIDES="winhttp=n,b" %command%"""

STEPS = """Install
-------
No BepInEx in the game folder yet? ExtraOptions-FF{n}-FirstInstall-{v}.zip has it built in:
  {releases}
Otherwise, or to do it by hand:
1. Extract BepInEx 6 into the game folder, the one with {exe}.exe.
   Take the win-x64 build on Steam Deck and Linux too: the game is a Windows program there as well,
   and the linux-x64 build can't load into it. The one this mod is made with ({build}):
   {url}
2. Extract this zip into the same folder, keeping its folders. To update, extract over the old version.
3. {launch}
4. Start the game. The settings are in its Config menu, under Configuration > Extra Options.
   BepInEx's first start takes a few minutes and needs the internet.

Remove the mod by deleting BepInEx/plugins/BattleOptions.
"""

STEPS_FIRST = """Install
-------
This zip has BepInEx {build} built in. If the game folder already has a BepInEx folder with other mods,
use the smaller ExtraOptions zip without it instead:
  {releases}
1. Extract everything into the game folder, the one with {exe}.exe, keeping the folders.
   winhttp.dll, doorstop_config.ini and the dotnet folder must end up right beside {exe}.exe.
2. {launch}
3. Start the game. The settings are in its Config menu, under Configuration > Extra Options.
   The first start takes a few minutes and needs the internet: BepInEx sets itself up.
Later updates only need the smaller zip, extracted over this one.

Remove the mod by deleting BepInEx/plugins/BattleOptions. To remove BepInEx too, delete the BepInEx and
dotnet folders, winhttp.dll, doorstop_config.ini, .doorstop_version, changelog.txt and {license}.
"""

# The install steps the READMEs carried up to 0.5.88, one form per packer, and the ones this file writes.
OLD_STEPS = [
    re.compile(r"Needs, installed in the game folder first \(once\):\n.*?%command%\n", re.S),          # FF VI
    re.compile(r"Install\n-+\n1\. Install BepInEx 6 .*?Remove the mod by deleting [^\n]*\n", re.S),   # FF IV, V
    re.compile(r"Install BepInEx 6 for Unity IL2CPP \(x64\) beside.*?%command%\n", re.S),              # FF I to III
    re.compile(r"Install\n-------\n(?:No BepInEx in|This zip has BepInEx).*?Remove the mod by deleting BepInEx/plugins/BattleOptions\."
               r"(?: To remove BepInEx too.*?BepInEx-LICENSE\.txt\.)?\n", re.S),
]


def install_steps(text, game, version, first_install=False):
    """The README with its install steps replaced (the same text again when they are already these)."""
    new = (STEPS_FIRST if first_install else STEPS).format(
        n=game, v=version, exe=EXE[game], build=BUILD, url=BEPINEX_URL, releases=RELEASES, launch=LAUNCH, license=LICENSE)
    crlf = "\r\n" in text
    text = text.replace("\r\n", "\n")
    found = [m for p in OLD_STEPS for m in p.finditer(text)]
    if len(found) != 1:
        raise SystemExit(f"FF {game}: {len(found)} install sections in the README, expected one")
    text = text[:found[0].start()] + new + text[found[0].end():]
    return text.replace("\n", "\r\n") if crlf else text


def bepinex(path=None):
    """BepInEx's zip, checked against BEPINEX_SHA256; downloaded beside this file's build folder when not given."""
    if not path:
        path = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "bin", BEPINEX_NAME)
        if not os.path.isfile(path):
            os.makedirs(os.path.dirname(path), exist_ok=True)
            # the site answers 403 to Python's default client name
            request = urllib.request.Request(BEPINEX_URL, headers={"User-Agent": "first-install/1.0"})
            with urllib.request.urlopen(request, timeout=120) as r, open(path + ".part", "wb") as f:
                f.write(r.read())
            os.replace(path + ".part", path)
    with open(path, "rb") as f:
        got = hashlib.sha256(f.read()).hexdigest()
    if got != BEPINEX_SHA256:
        raise SystemExit(f"{path}: not {BEPINEX_NAME} (sha256 {got})")
    return path


def make(player_zip, bepinex_zip, out_dir):
    name = PLAYER_ZIP.match(os.path.basename(player_zip))
    game, version = int(name.group(1) or 6), name.group(2)
    out = os.path.join(out_dir, f"ExtraOptions-FF{game}-FirstInstall-{version}.zip")
    with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), LICENSE), "rb") as f:
        license_text = f.read()
    with zipfile.ZipFile(bepinex_zip) as bep, zipfile.ZipFile(player_zip) as mod:
        files = {i.filename: bep.read(i) for i in bep.infolist() if not i.is_dir()}
        for i in mod.infolist():
            if i.is_dir():
                continue
            if i.filename in files:
                raise SystemExit(f"{i.filename} is in both BepInEx and {os.path.basename(player_zip)}")
            files[i.filename] = mod.read(i)
        files[README] = install_steps(files[README].decode("utf-8"), game, version, first_install=True).encode("utf-8")
        files[LICENSE] = license_text
        missing = [f for f in (*LOADER, DLL) if f not in files]
        if missing:
            raise SystemExit(f"{os.path.basename(out)}: missing {', '.join(missing)}")
        with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for n in sorted(files):
                z.writestr(zipfile.ZipInfo(n, (2026, 1, 1, 0, 0, 0)), files[n], zipfile.ZIP_DEFLATED)
    with zipfile.ZipFile(out) as z:
        if z.testzip() is not None:
            raise SystemExit(f"{out}: damaged")
    return out, len(files)


def main():
    p = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    p.add_argument("folder", help="the folder with the release's player zips")
    p.add_argument("--bepinex", help=f"{BEPINEX_NAME} (default: downloaded once)")
    p.add_argument("--out", help="where the zips go (default: the same folder)")
    a = p.parse_args()
    zips = sorted(f for f in os.listdir(a.folder) if PLAYER_ZIP.match(f))
    if not zips:
        raise SystemExit(f"no player zips in {a.folder}")
    source, out_dir = bepinex(a.bepinex), a.out or a.folder
    os.makedirs(out_dir, exist_ok=True)
    for f in zips:
        out, n = make(os.path.join(a.folder, f), source, out_dir)
        with open(out, "rb") as fh:
            digest = hashlib.sha256(fh.read()).hexdigest()
        print(f"{digest}  {os.path.basename(out)}  ({n} files, {os.path.getsize(out) / 2**20:.1f} MB)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
