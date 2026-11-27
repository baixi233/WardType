#!/usr/bin/env python3
"""Generate categorized Markdown release notes from Conventional Commits."""

from __future__ import annotations

import argparse
import re
import subprocess
import sys
from pathlib import Path

COMMIT_PATTERN = re.compile(
    r"^(?P<type>[a-zA-Z]+)(?:\((?P<scope>[^)]+)\))?(?P<breaking>!)?:\s*(?P<desc>.+)$"
)

SECTION_ORDER = [
    ("breaking", "### ⚠️ Breaking Changes"),
    ("feat", "### ✨ Features"),
    ("fix", "### 🐛 Bug Fixes"),
    ("improve", "### ♻️ Improvements & Refactors"),
    ("docs_build", "### 📦 Build, CI & Docs"),
    ("other", "### 🔧 Other Changes"),
]

TYPE_TO_SECTION = {
    "feat": "feat",
    "fix": "fix",
    "refactor": "improve",
    "perf": "improve",
    "docs": "docs_build",
    "build": "docs_build",
    "ci": "docs_build",
    "test": "docs_build",
}

QUIET_TYPES = {"chore", "style"}


def run_git(args: list[str]) -> str:
    """Run a git command and return stripped stdout."""
    result = subprocess.run(
        ["git", *args],
        check=True,
        capture_output=True,
        text=True,
        encoding="utf-8",
    )
    return result.stdout.strip()


def find_previous_tag(current_tag: str | None) -> str | None:
    """Return the latest reachable v* tag older than current_tag, if any."""
    raw = run_git(["tag", "--merged", "HEAD", "--list", "v*", "--sort=-v:refname"])
    for candidate in raw.splitlines():
        tag = candidate.strip()
        if tag and tag != current_tag:
            return tag
    return None


def collect_commits(rev_range: str) -> list[tuple[str, str]]:
    """Collect non-merge (sha, subject) pairs in rev_range."""
    raw = run_git(["log", rev_range, "--no-merges", "--format=%H%x1f%s"])
    commits: list[tuple[str, str]] = []
    for line in raw.splitlines():
        if "\x1f" not in line:
            continue
        sha, subject = line.split("\x1f", 1)
        if sha and subject.strip():
            commits.append((sha.strip(), subject.strip()))
    return commits


def format_bullet(sha: str, scope: str | None, desc: str) -> str:
    """Format one release-note bullet item."""
    short_sha = sha[:7]
    prefix = f"**{scope}**: " if scope else ""
    return f"- {prefix}{desc} (`{short_sha}`)"


def build_release_notes(current_tag: str | None) -> str:
    """Build categorized Markdown release notes for the given tag."""
    prev_tag = find_previous_tag(current_tag)
    rev_range = f"{prev_tag}..HEAD" if prev_tag else "HEAD"
    commits = collect_commits(rev_range)

    buckets: dict[str, list[str]] = {key: [] for key, _ in SECTION_ORDER}
    quiet_entries: list[str] = []

    for sha, subject in commits:
        match = COMMIT_PATTERN.match(subject)
        if not match:
            buckets["other"].append(format_bullet(sha, None, subject))
            continue

        ctype = match.group("type").lower()
        scope = match.group("scope")
        breaking = bool(match.group("breaking"))
        desc = match.group("desc").strip()
        bullet = format_bullet(sha, scope, desc)

        if breaking:
            buckets["breaking"].append(bullet)
        elif ctype in TYPE_TO_SECTION:
            buckets[TYPE_TO_SECTION[ctype]].append(bullet)
        elif ctype in QUIET_TYPES:
            quiet_entries.append(bullet)
        else:
            buckets["other"].append(bullet)

    has_primary = any(buckets.values())
    if not has_primary and quiet_entries:
        buckets["other"].extend(quiet_entries)

    lines: list[str] = []
    for key, heading in SECTION_ORDER:
        items = buckets[key]
        if not items:
            continue
        lines.append(heading)
        lines.extend(items)
        lines.append("")

    if not lines:
        lines.append("### 🔧 Changes")
        lines.append("- Maintenance and release packaging updates.")
        lines.append("")

    return "\n".join(lines).rstrip() + "\n"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tag", default="", help="Current release tag name (e.g. v1.0.0)")
    parser.add_argument("--output", required=True, help="Output Markdown file path")
    args = parser.parse_args()

    notes = build_release_notes(args.tag.strip() or None)
    output_path = Path(args.output)
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(notes, encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
