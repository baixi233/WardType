#!/usr/bin/env python3
"""Generate bilingual (English + Simplified Chinese) release notes with Gemini,
falling back seamlessly to categorized Conventional Commits when unavailable.
"""

from __future__ import annotations

import argparse
import os
import re
import subprocess
import sys
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, Sequence

DEFAULT_GEMINI_MODELS: tuple[str, ...] = (
    "gemini-4-hydrogen",
    "gemini-3.8-flash",
)
MODELS_ENV_VAR = "GEMINI_CHANGELOG_MODELS"
DEFAULT_TIMEOUT_SECONDS = 120.0
DEFAULT_RETRY_ROUNDS = 3
DEFAULT_RETRY_DELAY_SECONDS = 10.0
MAX_COMMIT_BODY_CHARS = 400
MAX_PROMPT_COMMITS = 200

COMMIT_PATTERN = re.compile(
    r"^(?P<type>[a-zA-Z]+)(?:\((?P<scope>[^)]+)\))?(?P<breaking>!)?:\s*(?P<desc>.+)$"
)
ENGLISH_HEADING_PATTERN = re.compile(r"^##\s+English\b", re.MULTILINE | re.IGNORECASE)
CHINESE_HEADING_PATTERN = re.compile(r"^##\s+(?:简体中文|中文)\b", re.MULTILINE)
CJK_PATTERN = re.compile(r"[\u4e00-\u9fff]")
LATIN_PATTERN = re.compile(r"[A-Za-z]")
BULLET_LINE_PATTERN = re.compile(r"^\s*[-*]\s+\S+", re.MULTILINE)
TAG_FENCE_PATTERN = re.compile(r"^```[a-zA-Z0-9_-]*\s*\n(.*?)\n```\s*$", re.DOTALL)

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

BILINGUAL_PROMPT_TEMPLATE = """You are writing GitHub release notes for WardType ({release_label}).

About WardType:
- WardType is a desktop client and Auto-Type utility for Bitwarden and self-hosted Vaultwarden on Windows (x64/ARM64) and macOS (Apple Silicon/Intel), built with .NET 10 and Semi.Avalonia.
- Key areas: Spotlight-style Global Quick Access panel, Shortcut Manager, Drag-to-Detect Window Crosshair, `wardtype://` cross-device synced desktop rules (exact & regex), safe keystroke Auto-Type & custom sequences, Vault Fast Mode (Windows), multi-account vault browsing, Free & Pro editions (offline activation keys), Quick PIN unlock, live 2FA/TOTP & Password Generator, Bitwarden CLI manager, built-in SHA-256 self-updater & changelog, and 4 built-in UI languages (zh-CN, zh-TW, en-US, ja-JP).

Input commits (newest first):
{commit_lines}

Write clean, user-facing bilingual release notes in Markdown: English first, followed by Simplified Chinese.

Strict output requirements:
1. Structure MUST follow this exact two-part layout (omit any empty category subsection):

## English

### ⚠️ Breaking Changes
- ...

### ✨ New Features
- ...

### 🛠️ Improvements
- ...

### 🐛 Bug Fixes
- ...

### 🔒 Security
- ...

---

## 简体中文

### ⚠️ 破坏性变更
- ...

### ✨ 新增功能
- ...

### 🛠️ 优化与改进
- ...

### 🐛 问题修复
- ...

### 🔒 安全更新
- ...

2. Keep the English and Simplified Chinese sections faithfully aligned item for item.
3. Focus on user-visible changes, behavior fixes, security improvements, and meaningful packaging/platform updates. Combine closely related small commits into clear, concise bullet points. Omit pure formatting, trivial chore/CI noise, or internal refactors unless they affect users or installers.
4. Never invent features, platforms, issue numbers, or version numbers that are not supported by the input commits.
5. Formatting compatibility (the desktop app renders these release notes with a lightweight Markdown renderer):
   - Use ONLY `## `, `### `, `---`, and flat `- ` bullet lines.
   - Do NOT wrap the output in Markdown code fences (```).
   - Do NOT use Markdown tables, HTML tags, blockquotes, or nested indented sub-bullets.
   - Do NOT add any preamble, intro sentence, or closing sign-off outside the two language sections.
6. If the input commits contain only minor maintenance or packaging changes, include a single short bullet under Improvements / 优化与改进 in both languages.
"""


@dataclass(frozen=True)
class CommitRecord:
    sha: str
    subject: str
    body: str = ""


def _warn(message: str) -> None:
    print(f"[generate_changelog] {message}", file=sys.stderr)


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


def validate_git_ref(ref: str, *, allow_range: bool = False) -> str:
    """Reject empty refs, whitespace/control chars, or leading '-' that git treats as flags."""
    cleaned = ref.strip()
    if not cleaned:
        raise ValueError("Git ref must not be empty.")
    if cleaned.startswith("-"):
        raise ValueError(f"Unsafe git ref starting with '-': {cleaned!r}")
    if any(ch.isspace() or ord(ch) < 0x20 for ch in cleaned):
        raise ValueError(f"Unsafe whitespace/control characters in git ref: {cleaned!r}")
    if ".." in cleaned:
        if not allow_range:
            raise ValueError(f"Git ref must not contain '..': {cleaned!r}")
        parts = cleaned.split("..")
        if len(parts) != 2 or not parts[0] or not parts[1]:
            raise ValueError(f"Invalid git revision range: {cleaned!r}")
        validate_git_ref(parts[0], allow_range=False)
        validate_git_ref(parts[1], allow_range=False)
    return cleaned


def find_previous_tag(current_tag: str | None, head_ref: str = "HEAD") -> str | None:
    """Return the latest reachable v* tag older than current_tag, if any."""
    safe_head = validate_git_ref(head_ref)
    raw = run_git(["tag", "--merged", safe_head, "--list", "v*", "--sort=-v:refname"])
    for candidate in raw.splitlines():
        tag = candidate.strip()
        if tag and tag != current_tag:
            return tag
    return None


def collect_commits(rev_range: str) -> list[tuple[str, str]]:
    """Collect non-merge (sha, subject) pairs in rev_range."""
    return [(c.sha, c.subject) for c in collect_commit_details(rev_range)]


def collect_commit_details(rev_range: str) -> list[CommitRecord]:
    """Collect non-merge (sha, subject, body) records in rev_range."""
    safe_range = validate_git_ref(rev_range, allow_range=True)
    raw = run_git(["log", safe_range, "--no-merges", "--format=%H%x1f%s%x1f%b%x1e", "--"])
    commits: list[CommitRecord] = []
    for entry in raw.split("\x1e"):
        if not entry.strip() or "\x1f" not in entry:
            continue
        parts = entry.split("\x1f", 2)
        if len(parts) < 2:
            continue
        sha = parts[0].strip()
        subject = parts[1].strip()
        body = parts[2].strip() if len(parts) > 2 else ""
        if sha and subject:
            commits.append(CommitRecord(sha=sha, subject=subject, body=body))
    return commits


def format_bullet(sha: str, scope: str | None, desc: str) -> str:
    """Format one conventional-commit fallback bullet item."""
    short_sha = sha[:7]
    prefix = f"**{scope}**: " if scope else ""
    return f"- {prefix}{desc} (`{short_sha}`)"


def build_conventional_release_notes(commits: Sequence[CommitRecord | tuple[str, str]]) -> str:
    """Build categorized Markdown release notes from Conventional Commits."""
    buckets: dict[str, list[str]] = {key: [] for key, _ in SECTION_ORDER}
    quiet_entries: list[str] = []

    for item in commits:
        if isinstance(item, CommitRecord):
            sha, subject = item.sha, item.subject
        else:
            sha, subject = item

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


def _compact_commit_body(body: str) -> str:
    """Collapse a commit body into a short single-line summary without trailers."""
    if not body:
        return ""
    kept: list[str] = []
    for raw_line in body.splitlines():
        line = raw_line.strip()
        if not line:
            continue
        if re.match(r"^(?:Signed-off-by|Co-authored-by|Reviewed-by|Change-Id):", line, re.IGNORECASE):
            continue
        kept.append(line)
    compact = " ".join(kept)
    if len(compact) > MAX_COMMIT_BODY_CHARS:
        compact = compact[: MAX_COMMIT_BODY_CHARS - 1].rstrip() + "…"
    return compact


def build_prompt(commits: Sequence[CommitRecord], current_tag: str | None) -> str:
    """Build the Gemini prompt from collected commits."""
    release_label = current_tag or "upcoming release"
    lines: list[str] = []
    for commit in commits[:MAX_PROMPT_COMMITS]:
        short_sha = commit.sha[:7]
        line = f"- [{short_sha}] {commit.subject}"
        compact_body = _compact_commit_body(commit.body)
        if compact_body:
            line += f" — {compact_body}"
        lines.append(line)
    if len(commits) > MAX_PROMPT_COMMITS:
        lines.append(f"- ... ({len(commits) - MAX_PROMPT_COMMITS} additional older commits omitted)")
    return BILINGUAL_PROMPT_TEMPLATE.format(
        release_label=release_label,
        commit_lines="\n".join(lines),
    )


def _find_non_fenced_headings(text: str) -> tuple[list[tuple[int, int]], list[tuple[int, int]]]:
    """Locate non-fenced English and Simplified Chinese top-level section headings."""
    en_spans: list[tuple[int, int]] = []
    zh_spans: list[tuple[int, int]] = []
    fence_marker: str | None = None
    offset = 0

    for line in text.splitlines(keepends=True):
        stripped = line.lstrip()
        if fence_marker is None:
            if stripped.startswith("```"):
                fence_marker = "```"
            elif stripped.startswith("~~~"):
                fence_marker = "~~~"
            else:
                trimmed_line = line.rstrip("\r\n")
                if ENGLISH_HEADING_PATTERN.match(trimmed_line):
                    en_spans.append((offset, offset + len(trimmed_line)))
                elif CHINESE_HEADING_PATTERN.match(trimmed_line):
                    zh_spans.append((offset, offset + len(trimmed_line)))
        elif stripped.startswith(fence_marker):
            fence_marker = None
        offset += len(line)

    return en_spans, zh_spans


def normalize_and_validate_ai_notes(raw_text: str) -> str:
    """Clean and validate bilingual Markdown output returned by Gemini."""
    text = (raw_text or "").replace("\r\n", "\n").strip()
    fence_match = TAG_FENCE_PATTERN.match(text)
    if fence_match:
        text = fence_match.group(1).strip()

    if not text:
        raise ValueError("Gemini returned empty release notes.")

    en_spans, zh_spans = _find_non_fenced_headings(text)
    if not en_spans or not zh_spans:
        raise ValueError("Gemini output is missing required '## English' or '## 简体中文' section.")
    if len(en_spans) != 1 or len(zh_spans) != 1:
        raise ValueError("Gemini output must contain exactly one '## English' and one '## 简体中文' section.")

    en_start, en_end = en_spans[0]
    zh_start, zh_end = zh_spans[0]
    if en_start >= zh_start:
        raise ValueError("Gemini output must place the English section before Simplified Chinese.")

    english_part = text[en_end:zh_start]
    chinese_part = text[zh_end:]

    if not LATIN_PATTERN.search(english_part) or not BULLET_LINE_PATTERN.search(english_part):
        raise ValueError("English section has no valid bullet items.")
    if not CJK_PATTERN.search(chinese_part) or not BULLET_LINE_PATTERN.search(chinese_part):
        raise ValueError("Simplified Chinese section has no valid bullet items.")

    return text + "\n"


def call_gemini_model(
    model_name: str,
    prompt: str,
    api_key: str,
    timeout_seconds: float = DEFAULT_TIMEOUT_SECONDS,
) -> str:
    """Invoke a Gemini model via the official google-genai SDK."""
    from google import genai
    from google.genai import types

    timeout_ms = max(1000, int(timeout_seconds * 1000))
    with genai.Client(
        api_key=api_key,
        http_options=types.HttpOptions(timeout=timeout_ms),
    ) as client:
        response = client.models.generate_content(
            model=model_name,
            contents=prompt,
            config=types.GenerateContentConfig(
                response_mime_type="text/plain",
            ),
        )
    return response.text or ""


def is_retryable_error(exc: BaseException) -> bool:
    """Return True for transient Gemini API / network / timeout failures worth retrying."""
    if isinstance(exc, (TimeoutError, ConnectionError)):
        return True
    message = str(exc).upper()
    return any(
        token in message
        for token in (
            "503",
            "504",
            "429",
            "500",
            "502",
            "UNAVAILABLE",
            "DEADLINE_EXCEEDED",
            "RESOURCE_EXHAUSTED",
            "INTERNAL",
            "TIMED OUT",
            "TIMEOUT",
            "HIGH DEMAND",
            "OVERLOADED",
        )
    )


def generate_ai_release_notes(
    commits: Sequence[CommitRecord],
    current_tag: str | None,
    api_key: str,
    models: Sequence[str] = DEFAULT_GEMINI_MODELS,
    timeout_seconds: float = DEFAULT_TIMEOUT_SECONDS,
    retry_rounds: int = DEFAULT_RETRY_ROUNDS,
    retry_delay_seconds: float = DEFAULT_RETRY_DELAY_SECONDS,
    model_invoker: Callable[[str, str, str, float], str] | None = None,
    sleep_fn: Callable[[float], None] = time.sleep,
) -> tuple[str, str]:
    """Try configured Gemini models in order with transient-error retries across rounds."""
    invoker = model_invoker or call_gemini_model
    prompt = build_prompt(commits, current_tag)
    normalized_models = [m.strip() for m in models if m.strip()]
    rounds = max(1, retry_rounds)
    errors: list[str] = []

    for round_index in range(rounds):
        round_had_retryable = False
        for model_index, model_name in enumerate(normalized_models):
            try:
                _warn(
                    f"Generating bilingual release notes with {model_name} "
                    f"(round {round_index + 1}/{rounds}, timeout {int(timeout_seconds)}s)..."
                )
                raw = invoker(model_name, prompt, api_key, timeout_seconds)
                notes = normalize_and_validate_ai_notes(raw)
                _warn(f"Successfully generated release notes with {model_name}.")
                return notes, model_name
            except Exception as exc:  # noqa: BLE001 — intentionally catch SDK, HTTP, 429, timeout & validation errors
                message = str(exc)
                if api_key:
                    message = message.replace(api_key, "***")
                detail = f"round {round_index + 1} {model_name}: {type(exc).__name__}: {message}"
                errors.append(detail)
                if is_retryable_error(exc):
                    round_had_retryable = True
                if model_index + 1 < len(normalized_models):
                    _warn(f"{detail}; falling back to next model...")
                else:
                    _warn(f"{detail}.")

        if round_index + 1 < rounds and round_had_retryable:
            delay = max(0.0, retry_delay_seconds * (round_index + 1))
            _warn(f"All models failed with transient error(s); waiting {delay:.0f}s before round {round_index + 2}/{rounds}...")
            if delay > 0:
                sleep_fn(delay)
        elif not round_had_retryable:
            break

    raise RuntimeError("All Gemini models failed: " + " | ".join(errors))


def resolve_rev_range(
    current_tag: str | None,
    base_ref: str | None = None,
    head_ref: str = "HEAD",
) -> str:
    """Resolve git revision range for release notes."""
    safe_head = validate_git_ref(head_ref)
    prev = validate_git_ref(base_ref) if base_ref else find_previous_tag(current_tag, head_ref=safe_head)
    return f"{prev}..{safe_head}" if prev else safe_head


def build_release_notes(
    current_tag: str | None,
    *,
    base_ref: str | None = None,
    head_ref: str = "HEAD",
    api_key: str | None = None,
    models: Sequence[str] = DEFAULT_GEMINI_MODELS,
    timeout_seconds: float = DEFAULT_TIMEOUT_SECONDS,
    retry_rounds: int = DEFAULT_RETRY_ROUNDS,
    retry_delay_seconds: float = DEFAULT_RETRY_DELAY_SECONDS,
    use_ai: bool = True,
    require_ai: bool = False,
    commits: Sequence[CommitRecord] | None = None,
    model_invoker: Callable[[str, str, str, float], str] | None = None,
    sleep_fn: Callable[[float], None] = time.sleep,
) -> str:
    """Build bilingual AI release notes or fall back to Conventional Commits."""
    commit_records = (
        list(commits)
        if commits is not None
        else collect_commit_details(resolve_rev_range(current_tag, base_ref=base_ref, head_ref=head_ref))
    )

    if not commit_records:
        _warn("No commits found in range; using default maintenance note.")
        return build_conventional_release_notes(commit_records)

    resolved_key = (api_key or "").strip().removeprefix("\ufeff").strip()
    if use_ai and resolved_key:
        try:
            notes, _ = generate_ai_release_notes(
                commit_records,
                current_tag=current_tag,
                api_key=resolved_key,
                models=models,
                timeout_seconds=timeout_seconds,
                retry_rounds=retry_rounds,
                retry_delay_seconds=retry_delay_seconds,
                model_invoker=model_invoker,
                sleep_fn=sleep_fn,
            )
            return notes
        except Exception as exc:  # noqa: BLE001
            if require_ai:
                raise
            warning_msg = f"Falling back to Conventional Commits changelog ({exc})."
            _warn(warning_msg)
            if os.environ.get("GITHUB_ACTIONS") == "true":
                print(
                    "::warning title=Bilingual release notes fallback::"
                    "Gemini failed to generate bilingual release notes; published English Conventional Commits fallback. "
                    "Re-run 'Regenerate Release Notes' workflow to update.",
                    file=sys.stderr,
                )
    elif use_ai:
        if require_ai:
            raise RuntimeError("Gemini API key is not configured (set GEMINI_API_KEY).")
        _warn("Gemini API key not configured; using Conventional Commits changelog.")
        if os.environ.get("GITHUB_ACTIONS") == "true":
            print(
                "::warning title=Bilingual release notes skipped::GEMINI_API_KEY is not configured; using Conventional Commits fallback.",
                file=sys.stderr,
            )

    return build_conventional_release_notes(commit_records)


def parse_models(raw_models: str | None) -> tuple[str, ...]:
    if not raw_models:
        return DEFAULT_GEMINI_MODELS
    parsed = tuple(m.strip() for m in re.split(r"[,;\n]+", raw_models) if m.strip())
    return parsed or DEFAULT_GEMINI_MODELS


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tag", default="", help="Current release tag name (e.g. v1.0.0)")
    parser.add_argument("--base-ref", default="", help="Optional base tag or SHA for git log range")
    parser.add_argument("--head-ref", default="HEAD", help="Head ref for git log range (default: HEAD)")
    parser.add_argument("--output", help="Output Markdown file path (prints to stdout if omitted)")
    parser.add_argument(
        "--gemini-api-key",
        default=os.environ.get("GEMINI_API_KEY", ""),
        help="Gemini Developer API key (defaults to GEMINI_API_KEY)",
    )
    parser.add_argument(
        "--models",
        default=os.environ.get(MODELS_ENV_VAR, ""),
        help="Comma-separated Gemini model fallback order "
        f"(defaults to ${MODELS_ENV_VAR} or {','.join(DEFAULT_GEMINI_MODELS)})",
    )
    parser.add_argument(
        "--timeout",
        type=float,
        default=DEFAULT_TIMEOUT_SECONDS,
        help=f"Per-model request timeout in seconds (default: {int(DEFAULT_TIMEOUT_SECONDS)})",
    )
    parser.add_argument(
        "--retry-rounds",
        type=int,
        default=DEFAULT_RETRY_ROUNDS,
        help=f"Number of rounds to retry all models on transient errors (default: {DEFAULT_RETRY_ROUNDS})",
    )
    parser.add_argument(
        "--retry-delay",
        type=float,
        default=DEFAULT_RETRY_DELAY_SECONDS,
        help=f"Base backoff delay in seconds between retry rounds (default: {int(DEFAULT_RETRY_DELAY_SECONDS)})",
    )
    parser.add_argument(
        "--no-ai",
        action="store_true",
        help="Skip Gemini and always generate Conventional Commits notes",
    )
    parser.add_argument(
        "--require-ai",
        action="store_true",
        help="Exit non-zero if Gemini generation fails instead of falling back",
    )
    parser.add_argument(
        "--print-prompt",
        action="store_true",
        help="Print the generated Gemini prompt and exit without calling the API",
    )
    args = parser.parse_args(argv)

    tag = args.tag.strip() or None
    base_ref = args.base_ref.strip() or None
    head_ref = args.head_ref.strip() or "HEAD"

    if args.print_prompt:
        rev_range = resolve_rev_range(tag, base_ref=base_ref, head_ref=head_ref)
        commits = collect_commit_details(rev_range)
        print(build_prompt(commits, tag))
        return 0

    try:
        notes = build_release_notes(
            tag,
            base_ref=base_ref,
            head_ref=head_ref,
            api_key=args.gemini_api_key,
            models=parse_models(args.models),
            timeout_seconds=args.timeout,
            retry_rounds=args.retry_rounds,
            retry_delay_seconds=args.retry_delay,
            use_ai=not args.no_ai,
            require_ai=args.require_ai,
        )
    except Exception as exc:  # noqa: BLE001
        _warn(f"Failed to generate release notes: {exc}")
        return 1

    if args.output:
        output_path = Path(args.output)
        output_path.parent.mkdir(parents=True, exist_ok=True)
        output_path.write_text(notes, encoding="utf-8")
    else:
        print(notes, end="")
    return 0


if __name__ == "__main__":
    sys.exit(main())
