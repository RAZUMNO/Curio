#!/usr/bin/env python3
"""Writes the licence files of the Rust crates that are linked into a shipped program (THIRD-PARTY.md).

Curio builds no Rust: Velopack's Setup.exe and Update.exe and the librsvg inside libvips come ready. This reads their
projects' Cargo.lock, so it needs a checkout of the tag that is used and cargo, which downloads the crates.

    git clone --depth 1 --branch 1.2.161 https://github.com/velopack/velopack <dir>
    python3 -I scripts/rust-licences.py <dir>/Cargo.toml x86_64-pc-windows-msvc velopack_bins \\
        licenses/velopack-crates.txt "Rust crates in Velopack's Setup.exe, Update.exe and start stub" \\
        --features velopack_bins/windows

    (librsvg: its release archive, unpacked)
    python3 -I scripts/rust-licences.py <dir>/Cargo.toml x86_64-pc-windows-gnullvm librsvg-c \\
        licenses/librsvg-crates.txt "Rust crates in librsvg, which is part of libvips-42.dll"

Run it from outside <dir>, so that cargo reads no configuration from there. It prints the crates that carry no
licence file: take theirs from their repositories into licenses/rust-crates-missing.txt.
"""
import json
import os
import re
import subprocess
import sys

manifest, target, root, out, title, *extra = sys.argv[1:]
meta = json.loads(subprocess.check_output(
    ["cargo", "metadata", "--format-version", "1", "--locked", "--filter-platform", target,
     "--manifest-path", manifest, *extra]))
packages = {p["id"]: p for p in meta["packages"]}
nodes = {n["id"]: n for n in meta["resolve"]["nodes"]}

todo = [i for i, p in packages.items() if p["name"] == root]
if not todo:
    sys.exit(f"No package {root}")
seen = set()
while todo:
    i = todo.pop()
    if i in seen:
        continue
    seen.add(i)
    for dep in nodes[i]["deps"]:
        # Only what is linked in: no build or test dependencies, and no macros, which run while compiling.
        macro = any("proc-macro" in t["kind"] for t in packages[dep["pkg"]]["targets"])
        if not macro and any(k["kind"] is None for k in dep["dep_kinds"]):
            todo.append(dep["pkg"])

wanted = re.compile(r"^(LICEN[SC]E|COPYING|COPYRIGHT|NOTICE|UNLICENSE|PATENTS)", re.I)
texts, without, listed = {}, [], []
for i in sorted(seen, key=lambda i: (packages[i]["name"], packages[i]["version"])):
    p = packages[i]
    if p["source"] is None:
        continue  # the project's own crates, whose licence has its own file
    label = f'{p["name"]} {p["version"]}'
    listed.append(f'{label}: {p["license"]}')
    top = os.path.dirname(p["manifest_path"])
    found = False
    for folder, dirs, files in os.walk(top):
        dirs.sort()
        for name in sorted(files):
            if wanted.match(name) and not name.endswith((".rs", ".py", ".sh")):
                path = os.path.join(folder, name)
                with open(path, encoding="utf-8", errors="replace") as f:
                    text = f.read().replace("\r\n", "\n").strip("\n")
                texts.setdefault(text, []).append(f"{label} ({os.path.relpath(path, top)})")
                found = True
    if not found:
        without.append(f'{label}: {p["license"]} ({p["repository"]})')

rule = "=" * 78
with open(out, "w", encoding="utf-8", newline="\n") as f:
    f.write(f"{title}\n\nEach crate is as published on https://crates.io, at the version the project's Cargo.lock pins.\n")
    f.write("A crate offered under a choice of licences is used under any one of them.\n\n")
    f.write("\n".join(listed) + "\n")
    for text, users in texts.items():
        f.write(f"\n{rule}\n" + "\n".join(users) + f"\n{rule}\n\n{text}\n")

print(len(listed), "crates,", len(texts), "texts")
print("Without a licence file:", *without, sep="\n  ")
