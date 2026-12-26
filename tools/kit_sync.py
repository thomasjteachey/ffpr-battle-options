"""plugin/PrKit and the kit tools kit.json lists: copies of ffpr-kit's files at the commit kit.json names.

Extra Options compiles the kit in from plugin/PrKit, and its art tools import a few of the kit's Python tools
(kit.json "tools": {file here: file in the kit}). None of these is edited here: a change to one is a kit change
(a pull request on github.com/thomasjteachey/ffpr-kit), and this repository then syncs to a kit commit.

    python tools/kit_sync.py REF       copy the kit's pr/plugin/PrKit and the listed tools at REF (a commit, branch or
                                       tag) and record the commit in kit.json
    python tools/kit_sync.py --check   they are exactly the pinned kit's (each file as git would commit it):
                                       lists what differs and exits 1 if anything does

--kit DIR: a local ffpr-kit clone to read from. Default: $FFPR_KIT, else ../ffpr-kit beside this repository,
else a fetch of kit.json's url into .git/kit-cache. Only plugin/PrKit/Games.props (this PC's game folders,
written by the kit's tools, ignored by git) and bin/obj are left out.
"""
import argparse
import json
import os
import shutil
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PIN = os.path.join(ROOT, "kit.json")
DEST = "plugin/PrKit"
KIT_PATH = "pr/plugin/PrKit"
KIT_URL = "https://github.com/thomasjteachey/ffpr-kit.git"
LOCAL_ONLY = {"Games.props"}
SKIP_DIRS = {"bin", "obj", ".vs"}


def git(repo, *args, binary=False, stdin=None):
    r = subprocess.run(["git", "-C", repo, *args], capture_output=True, input=stdin, text=not binary)
    if r.returncode:
        err = r.stderr if isinstance(r.stderr, str) else r.stderr.decode(errors="replace")
        raise SystemExit(f"git {' '.join(args)}: {err.strip()}")
    return r.stdout


def read_pin():
    with open(PIN, encoding="utf-8") as f:
        return json.load(f)


def kit_repo(arg, url, want):
    """A git repository holding `want` (a commit or ref): --kit, $FFPR_KIT, ../ffpr-kit, else a fetch into a cache."""
    for d in (arg, os.environ.get("FFPR_KIT"), os.path.join(os.path.dirname(ROOT), "ffpr-kit")):
        if d and os.path.isdir(os.path.join(d, ".git")) or (d and os.path.isfile(os.path.join(d, "HEAD"))):
            if subprocess.run(["git", "-C", d, "rev-parse", "--verify", "--quiet", f"{want}^{{commit}}"],
                              capture_output=True).returncode != 0:
                subprocess.run(["git", "-C", d, "fetch", "--quiet", "origin"], capture_output=True)
            return d
    common = git(ROOT, "rev-parse", "--git-common-dir").strip()       # .git (a worktree's is its main checkout's)
    cache = os.path.join(ROOT, common, "kit-cache")
    if not os.path.isdir(cache):
        subprocess.run(["git", "init", "--quiet", "--bare", cache], check=True)
    if subprocess.run(["git", "-C", cache, "rev-parse", "--verify", "--quiet", f"{want}^{{commit}}"],
                      capture_output=True).returncode != 0:
        git(cache, "fetch", "--quiet", "--depth", "1", url, want)
        want = "FETCH_HEAD" if not all(c in "0123456789abcdef" for c in want.lower()) else want
    return cache


def resolve(repo, ref):
    for cand in (ref, f"origin/{ref}", "FETCH_HEAD"):
        r = subprocess.run(["git", "-C", repo, "rev-parse", "--verify", "--quiet", f"{cand}^{{commit}}"],
                           capture_output=True, text=True)
        if r.returncode == 0:
            return r.stdout.strip()
    raise SystemExit(f"no kit commit {ref} in {repo}")


def kit_files(repo, sha):
    """{path under PrKit: blob id} of the kit's pr/plugin/PrKit at sha."""
    out = {}
    for line in git(repo, "ls-tree", "-r", sha, KIT_PATH + "/").splitlines():
        meta, path = line.split("\t", 1)
        out[path[len(KIT_PATH) + 1:]] = meta.split()[2]
    if not out:
        raise SystemExit(f"the kit at {sha[:7]} has no {KIT_PATH}")
    return out


def local_files():
    """{path under plugin/PrKit: blob id as git would commit the file now} (this checkout's line-ending rules)."""
    base = os.path.join(ROOT, *DEST.split("/"))
    rels = []
    for d, dirs, files in os.walk(base):
        dirs[:] = sorted(x for x in dirs if x not in SKIP_DIRS)
        for f in sorted(files):
            rel = os.path.relpath(os.path.join(d, f), base).replace("\\", "/")
            if rel not in LOCAL_ONLY:
                rels.append(rel)
    if not rels:
        return {}
    paths = "\n".join(f"{DEST}/{r}" for r in rels) + "\n"
    ids = git(ROOT, "hash-object", "--stdin-paths", stdin=paths).split()
    return dict(zip(rels, ids))


def tool_problems(repo, pin):
    """The listed tools that aren't the pinned kit's: [message]."""
    out = []
    for here, there in sorted(pin.get("tools", {}).items()):
        want = git(repo, "rev-parse", f"{pin['commit']}:{there}").strip()
        if not os.path.isfile(os.path.join(ROOT, here)):
            out.append(f"{here}: missing (the kit's {there})")
        elif git(ROOT, "hash-object", here).strip() != want:
            out.append(f"{here}: differs from the kit's {there}")
    return out


def check(args):
    pin = read_pin()
    repo = kit_repo(args.kit, pin.get("url", KIT_URL), pin["commit"])
    want, have = kit_files(repo, pin["commit"]), local_files()
    missing = sorted(set(want) - set(have))
    extra = sorted(set(have) - set(want))
    differ = sorted(p for p in set(want) & set(have) if want[p] != have[p])
    for label, items in (("missing (in the kit, not here)", missing), ("extra (here, not in the kit)", extra),
                         ("differs from the kit", differ)):
        for p in items:
            print(f"{DEST}/{p}: {label}")
    tools = tool_problems(repo, pin)
    for line in tools:
        print(line)
    if missing or extra or differ or tools:
        print(f"{DEST} and the kit tools are not kit {pin['commit'][:7]}: {len(missing)} missing, {len(extra)} extra, "
              f"{len(differ)} differing, {len(tools)} tools. Change the kit with a kit PR, then run tools/kit_sync.py <kit commit>.")
        return 1
    print(f"{DEST} = kit {pin['commit'][:7]} ({len(want)} files, {len(pin.get('tools', {}))} tools)")
    return 0


def sync(args):
    pin = read_pin() if os.path.exists(PIN) else {}
    url, tools = pin.get("url", KIT_URL), pin.get("tools", {})
    repo = kit_repo(args.kit, url, args.ref)
    sha = resolve(repo, args.ref)
    files = kit_files(repo, sha)
    base = os.path.join(ROOT, *DEST.split("/"))
    keep = {n: open(os.path.join(base, n), "rb").read() for n in LOCAL_ONLY if os.path.isfile(os.path.join(base, n))}
    for name in os.listdir(base) if os.path.isdir(base) else []:
        p = os.path.join(base, name)
        if name in SKIP_DIRS or name in LOCAL_ONLY:
            continue
        shutil.rmtree(p) if os.path.isdir(p) else os.remove(p)
    for rel in sorted(files):
        target = os.path.join(base, *rel.split("/"))
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with open(target, "wb") as f:                      # the kit's bytes as committed (no line-ending change)
            f.write(git(repo, "cat-file", "blob", files[rel], binary=True))
    for n, data in keep.items():
        with open(os.path.join(base, n), "wb") as f:
            f.write(data)
    for here, there in tools.items():
        os.makedirs(os.path.dirname(os.path.join(ROOT, here)), exist_ok=True)
        with open(os.path.join(ROOT, here), "wb") as f:
            f.write(git(repo, "cat-file", "blob", f"{sha}:{there}", binary=True))
    subject = git(repo, "log", "-1", "--format=%s", sha).strip()
    with open(PIN, "w", encoding="utf-8", newline="\n") as f:
        json.dump({"url": url, "path": KIT_PATH, "commit": sha, "subject": subject, "tools": tools}, f, indent=2)
        f.write("\n")
    print(f"{DEST} <- kit {sha[:7]} {subject} ({len(files)} files, {len(tools)} tools); kit.json updated")
    return 0


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("ref", nargs="?", help="the kit commit, branch or tag to copy")
    ap.add_argument("--check", action="store_true", help="compare plugin/PrKit and the kit tools with kit.json's commit")
    ap.add_argument("--kit", help="a local ffpr-kit clone")
    args = ap.parse_args(argv)
    if args.check:
        return check(args)
    if not args.ref:
        ap.error("give a kit REF to sync to, or --check")
    return sync(args)


if __name__ == "__main__":
    sys.exit(main())
