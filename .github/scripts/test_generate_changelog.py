#!/usr/bin/env python3
"""Unit tests for .github/scripts/generate_changelog.py."""

from __future__ import annotations

import io
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest import mock

import generate_changelog as gc

SAMPLE_COMMITS = [
    gc.CommitRecord(
        sha="1111111aaaaaaa",
        subject="feat(autotype): support custom {DELAY} tokens on macOS",
        body="Allows pacing keystrokes inside multi-step login dialogs.",
    ),
    gc.CommitRecord(
        sha="2222222bbbbbbb",
        subject="fix(pro): simplify unconfigured license card",
        body="Signed-off-by: Dev <dev@example.com>",
    ),
    gc.CommitRecord(
        sha="3333333ccccccc",
        subject="chore: bump workflow action version",
    ),
]

VALID_BILINGUAL_NOTES = """## English

### ✨ New Features
- Added support for custom `{DELAY}` tokens in macOS Auto-Type sequences.

### 🐛 Bug Fixes
- Simplified the Pro license card when verification settings are not configured.

---

## 简体中文

### ✨ 新增功能
- macOS 自动输入序列现已支持自定义 `{DELAY}` 延时标记。

### 🐛 问题修复
- 优化了未配置 Pro 验签信息时的授权卡片展示。
"""


class GenerateChangelogTests(unittest.TestCase):
    def test_default_model_order_prefers_4_hydrogen_then_3_8_flash(self) -> None:
        self.assertEqual(gc.DEFAULT_GEMINI_MODELS, ("gemini-4-hydrogen", "gemini-3.8-flash"))

    def test_parse_models_handles_custom_and_empty_config(self) -> None:
        self.assertEqual(gc.parse_models(""), ("gemini-4-hydrogen", "gemini-3.8-flash"))
        self.assertEqual(gc.parse_models("   "), ("gemini-4-hydrogen", "gemini-3.8-flash"))
        self.assertEqual(
            gc.parse_models(" gemini-4-hydrogen , gemini-3.8-flash , gemini-3.6-flash "),
            ("gemini-4-hydrogen", "gemini-3.8-flash", "gemini-3.6-flash"),
        )

    def test_uses_primary_model_when_successful(self) -> None:
        called: list[str] = []

        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            called.append(model)
            self.assertEqual(api_key, "test-key")
            self.assertIn("v1.4.0", prompt)
            self.assertIn("custom {DELAY}", prompt)
            self.assertNotIn("Signed-off-by", prompt)
            return f"```markdown\n{VALID_BILINGUAL_NOTES}\n```"

        notes = gc.build_release_notes(
            "v1.4.0",
            api_key="\ufefftest-key\n",
            commits=SAMPLE_COMMITS,
            model_invoker=fake_invoker,
        )
        self.assertEqual(called, ["gemini-4-hydrogen"])
        self.assertTrue(notes.startswith("## English\n"))
        self.assertIn("## 简体中文", notes)
        self.assertNotIn("```", notes)

    def test_falls_back_from_4_hydrogen_to_3_8_flash_on_429_or_timeout(self) -> None:
        called: list[str] = []

        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            called.append(model)
            if model == "gemini-4-hydrogen":
                raise RuntimeError("429 RESOURCE_EXHAUSTED: rate limit exceeded")
            return VALID_BILINGUAL_NOTES

        notes = gc.build_release_notes(
            "v1.4.0",
            api_key="test-key",
            commits=SAMPLE_COMMITS,
            model_invoker=fake_invoker,
        )
        self.assertEqual(called, ["gemini-4-hydrogen", "gemini-3.8-flash"])
        self.assertIn("## English", notes)
        self.assertIn("## 简体中文", notes)

    def test_falls_back_from_4_hydrogen_to_3_8_flash_on_invalid_format(self) -> None:
        called: list[str] = []

        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            called.append(model)
            if model == "gemini-4-hydrogen":
                return "## English\n\n### ✨ New Features\n- Only English, missing Chinese."
            return VALID_BILINGUAL_NOTES

        notes = gc.build_release_notes(
            "v1.4.0",
            api_key="test-key",
            commits=SAMPLE_COMMITS,
            retry_rounds=1,
            model_invoker=fake_invoker,
        )
        self.assertEqual(called, ["gemini-4-hydrogen", "gemini-3.8-flash"])
        self.assertIn("## 简体中文", notes)

    def test_retries_transient_errors_across_rounds_with_backoff(self) -> None:
        called: list[str] = []
        sleeps: list[float] = []

        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            called.append(model)
            self.assertEqual(timeout, 120.0)
            if len(called) <= 2:
                raise RuntimeError("503 UNAVAILABLE: high demand")
            return VALID_BILINGUAL_NOTES

        notes = gc.build_release_notes(
            "v1.4.0",
            api_key="test-key",
            commits=SAMPLE_COMMITS,
            model_invoker=fake_invoker,
            sleep_fn=sleeps.append,
        )
        self.assertEqual(called, ["gemini-4-hydrogen", "gemini-3.8-flash", "gemini-4-hydrogen"])
        self.assertEqual(sleeps, [10.0])
        self.assertIn("## 简体中文", notes)

    def test_does_not_retry_rounds_on_non_transient_format_errors(self) -> None:
        called: list[str] = []
        sleeps: list[float] = []

        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            called.append(model)
            return "invalid output without required headings"

        notes = gc.build_release_notes(
            "v1.4.0",
            api_key="test-key",
            commits=SAMPLE_COMMITS,
            model_invoker=fake_invoker,
            sleep_fn=sleeps.append,
        )
        self.assertEqual(called, ["gemini-4-hydrogen", "gemini-3.8-flash"])
        self.assertEqual(sleeps, [])
        self.assertIn("### ✨ Features", notes)

    def test_falls_back_to_conventional_commits_when_all_models_fail(self) -> None:
        called: list[str] = []
        sleeps: list[float] = []

        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            called.append(model)
            raise TimeoutError(f"{model} timed out")

        notes = gc.build_release_notes(
            "v1.4.0",
            api_key="test-key",
            commits=SAMPLE_COMMITS,
            model_invoker=fake_invoker,
            sleep_fn=sleeps.append,
        )
        self.assertEqual(
            called,
            [
                "gemini-4-hydrogen", "gemini-3.8-flash",
                "gemini-4-hydrogen", "gemini-3.8-flash",
                "gemini-4-hydrogen", "gemini-3.8-flash",
            ],
        )
        self.assertEqual(sleeps, [10.0, 20.0])
        self.assertIn("### ✨ Features", notes)
        self.assertIn("**autotype**: support custom {DELAY} tokens on macOS (`1111111`)", notes)
        self.assertIn("### 🐛 Bug Fixes", notes)
        self.assertNotIn("bump workflow action version", notes)

    def test_cli_reads_models_from_environment_variable(self) -> None:
        called: list[str] = []

        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            called.append(model)
            return VALID_BILINGUAL_NOTES

        with mock.patch.dict("os.environ", {"GEMINI_CHANGELOG_MODELS": "custom-primary,custom-fallback"}, clear=False), \
             mock.patch.object(gc, "resolve_rev_range", return_value="v1.0.0..HEAD"), \
             mock.patch.object(gc, "collect_commit_details", return_value=SAMPLE_COMMITS), \
             mock.patch.object(gc, "call_gemini_model", side_effect=fake_invoker):
            buf = io.StringIO()
            with redirect_stdout(buf):
                rc = gc.main(["--tag", "v1.4.0", "--gemini-api-key", "test-key"])
            self.assertEqual(rc, 0)
            self.assertEqual(called, ["custom-primary"])

    def test_require_ai_raises_when_all_models_fail(self) -> None:
        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            raise RuntimeError(f"503 unavailable for key {api_key}")

        with self.assertRaisesRegex(RuntimeError, r"503 unavailable for key \*\*\*") as error:
            gc.build_release_notes(
                "v1.4.0",
                api_key="test-key",
                commits=SAMPLE_COMMITS,
                retry_rounds=1,
                require_ai=True,
                model_invoker=fake_invoker,
            )
        self.assertNotIn("test-key", str(error.exception))

    def test_emits_github_actions_warning_on_fallback(self) -> None:
        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            raise RuntimeError("503 UNAVAILABLE")

        stderr_buf = io.StringIO()
        with mock.patch.dict("os.environ", {"GITHUB_ACTIONS": "true"}, clear=False), \
             mock.patch("sys.stderr", stderr_buf):
            gc.build_release_notes(
                "v1.4.0",
                api_key="test-key",
                commits=SAMPLE_COMMITS,
                retry_rounds=1,
                model_invoker=fake_invoker,
            )
        self.assertIn("::warning title=Bilingual release notes fallback::", stderr_buf.getvalue())

    def test_falls_back_to_conventional_commits_when_key_missing(self) -> None:
        invoked = False

        def fake_invoker(model: str, prompt: str, api_key: str, timeout: float) -> str:
            nonlocal invoked
            invoked = True
            return VALID_BILINGUAL_NOTES

        notes = gc.build_release_notes(
            "v1.4.0",
            api_key="",
            commits=SAMPLE_COMMITS,
            model_invoker=fake_invoker,
        )
        self.assertFalse(invoked)
        self.assertIn("### ✨ Features", notes)
        self.assertIn("### 🐛 Bug Fixes", notes)

    def test_validate_rejects_wrong_language_order(self) -> None:
        swapped = "## 简体中文\n\n- 中文条目\n\n---\n\n## English\n\n- English item\n"
        with self.assertRaises(ValueError):
            gc.normalize_and_validate_ai_notes(swapped)

    def test_validate_rejects_duplicate_or_fenced_headings(self) -> None:
        duplicated = VALID_BILINGUAL_NOTES + "\n## 简体中文\n\n- 重复区块\n"
        with self.assertRaises(ValueError):
            gc.normalize_and_validate_ai_notes(duplicated)

        fenced_only = (
            "```markdown\n## English\n\n- item\n```\n\n"
            "## 简体中文\n\n- 中文条目\n"
        )
        with self.assertRaises(ValueError):
            gc.normalize_and_validate_ai_notes(fenced_only)

    def test_conventional_quiet_and_empty_fallbacks(self) -> None:
        quiet_only = [gc.CommitRecord(sha="aaaaaaa", subject="chore: tidy scripts")]
        quiet_notes = gc.build_conventional_release_notes(quiet_only)
        self.assertIn("### 🔧 Other Changes", quiet_notes)
        self.assertIn("tidy scripts", quiet_notes)

        empty_notes = gc.build_conventional_release_notes([])
        self.assertIn("Maintenance and release packaging updates.", empty_notes)

    def test_cli_print_prompt_and_output_file_without_api(self) -> None:
        with mock.patch.object(gc, "resolve_rev_range", return_value="v1.0.0..HEAD"), \
             mock.patch.object(gc, "collect_commit_details", return_value=SAMPLE_COMMITS):
            buf = io.StringIO()
            with redirect_stdout(buf):
                rc = gc.main(["--tag", "v1.4.0", "--print-prompt"])
            self.assertEqual(rc, 0)
            self.assertIn("WardType (v1.4.0)", buf.getvalue())
            self.assertIn("## English", buf.getvalue())
            self.assertIn("## 简体中文", buf.getvalue())

            with tempfile.TemporaryDirectory() as tmp:
                out_file = Path(tmp) / "notes.md"
                rc = gc.main(["--tag", "v1.4.0", "--no-ai", "--output", str(out_file)])
                self.assertEqual(rc, 0)
                content = out_file.read_text(encoding="utf-8")
                self.assertIn("### ✨ Features", content)

    def test_validate_git_ref_rejects_option_injection(self) -> None:
        self.assertEqual(gc.validate_git_ref("v1.0.0"), "v1.0.0")
        self.assertEqual(gc.validate_git_ref("v1.0.0..HEAD", allow_range=True), "v1.0.0..HEAD")
        for unsafe in ("", "  ", "-x", "--format=%H", "v1.0.0..--exec=evil", "v1.0\nHEAD"):
            with self.assertRaises(ValueError):
                gc.validate_git_ref(unsafe, allow_range=True)
        with self.assertRaises(ValueError):
            gc.collect_commit_details("--output=/tmp/pwn")


if __name__ == "__main__":
    unittest.main()
