"""Prints one version's section of CHANGELOG.md, for use as GitHub release notes.

Usage: changelog_notes.py <version> [CHANGELOG.md]
Prints nothing if the version has no section. Wrapped lines are joined, because GitHub release notes show every
line break inside a paragraph or list item as a visible break.
"""
import re
import sys

version = sys.argv[1]
path = sys.argv[2] if len(sys.argv) > 2 else "CHANGELOG.md"

section, found = [], False
with open(path, encoding="utf-8") as f:
    for line in f.read().splitlines():
        if line.startswith("## ["):
            if found:
                break
            found = line.startswith(f"## [{version}]")
            continue
        if found and not re.match(r"^\[[^\]]+\]: ", line):
            section.append(line)

starts_block = re.compile(r"^(#|[-*+] |\d+\. |>|```|\|)")
out = []
for line in section:
    text = line.strip()
    prev = out[-1] if out else ""
    if text and prev.strip() and not starts_block.match(text) and not prev.strip().startswith("#"):
        out[-1] = prev.rstrip() + " " + text
    else:
        out.append(line)

sys.stdout.reconfigure(encoding="utf-8")
print("\n".join(out).strip())
