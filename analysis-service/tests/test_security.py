"""Security hardening: source validation, service key, ReDoS-resistant analysis, robust log parsing."""
import json
import os
import sys
import tempfile
import time
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from fastapi import HTTPException  # noqa: E402

from app import main  # noqa: E402
from app.claude_logs import parse_jsonl, summarize  # noqa: E402
from app.code_analyzer import analyze_file  # noqa: E402
from app.git_analyzer import safe_env  # noqa: E402


class SourceValidationTests(unittest.TestCase):
    def rejects(self, **kw):
        with self.assertRaises(HTTPException):
            main.validate_source(kw.get("url"), kw.get("local_path"), kw.get("branch"))

    def test_public_https_is_allowed(self):
        main.validate_source("https://github.com/a/b.git", None, "main")

    def test_dangerous_urls_are_rejected(self):
        for url in ["file:///etc/passwd", "ext::sh -c id", "http://github.com/a/b", "https://169.254.169.254/x",
                    "https://127.0.0.1/x", "https://localhost/x", "https://user:pw@github.com/a/b", "--upload-pack=x",
                    "https://10.1.2.3/r.git", "https://host.internal/r.git"]:
            self.rejects(url=url)

    def test_bad_branches_are_rejected(self):
        for branch in ["-x", "--upload-pack=y", "a..b", "a b", "x.lock"]:
            self.rejects(url="https://github.com/a/b", branch=branch)

    def test_local_paths_must_be_inside_roots(self):
        with tempfile.TemporaryDirectory() as root:
            old = main.LOCAL_ROOTS
            main.LOCAL_ROOTS = [os.path.realpath(root)]
            try:
                main.validate_source(None, os.path.join(root, "demo"), None)
                self.rejects(local_path=os.path.join(root, "..", "other"))
                self.rejects(local_path=root + "-evil")
            finally:
                main.LOCAL_ROOTS = old

    def test_local_paths_disabled_without_roots(self):
        old = main.LOCAL_ROOTS
        main.LOCAL_ROOTS = []
        try:
            self.rejects(local_path="/tmp")
        finally:
            main.LOCAL_ROOTS = old


class ServiceKeyTests(unittest.TestCase):
    def setUp(self):
        self.old = (main.SERVICE_KEY, main.INSECURE_DEV)

    def tearDown(self):
        main.SERVICE_KEY, main.INSECURE_DEV = self.old

    def test_missing_or_weak_key_refuses_requests(self):
        main.INSECURE_DEV = False
        for key in ["", "dev-service-key", "short"]:
            main.SERVICE_KEY = key
            with self.assertRaises(HTTPException) as ctx:
                main.require_key(key)
            self.assertEqual(ctx.exception.status_code, 503)

    def test_strong_key_is_compared(self):
        main.SERVICE_KEY = "k" * 40
        main.require_key("k" * 40)
        with self.assertRaises(HTTPException) as ctx:
            main.require_key("x" * 40)
        self.assertEqual(ctx.exception.status_code, 401)
        with self.assertRaises(HTTPException):
            main.require_key(None)

    def test_git_environment_blocks_dangerous_transports(self):
        env = safe_env()
        self.assertEqual(env["GIT_ALLOW_PROTOCOL"], "https")
        self.assertEqual(env["GIT_TERMINAL_PROMPT"], "0")


class ReDoSTests(unittest.TestCase):
    """Crafted source files must not make the analyzer hang (they used to take 10+ seconds per file)."""

    def test_pathological_inputs_are_fast(self):
        def lines(unit, per, n):
            return "\n".join([unit * per] * n)
        cases = [("A.java", "class A {\n" + lines("<", 300, 130) + "\n}"),
                 ("a.ts", lines("const a: b ", 30, 300)),
                 ("a.dart", lines("Map<", 80, 150)),
                 ("a.js", lines("List<for (", 20, 400))]
        for path, content in cases:
            start = time.monotonic()
            analyze_file(path, content, False)
            self.assertLess(time.monotonic() - start, 3.0, path)


class ClaudeLogRobustnessTests(unittest.TestCase):
    def test_malformed_events_do_not_crash(self):
        events = [
            {"sessionId": "a", "type": "assistant", "message": "not a dict"},
            {"sessionId": "a", "type": "assistant", "message": {"usage": {"input_tokens": "9" * 40},
                                                                 "content": [{"type": "tool_use", "name": "MultiEdit",
                                                                              "input": {"edits": [1, None, {"new_string": 5}]}}]}},
            {"sessionId": ["x"], "type": "user"},
            {"sessionId": "a", "type": "user", "timestamp": 5, "message": {"content": "merhaba"}},
            {"sessionId": "a", "type": "assistant", "message": {"usage": {"input_tokens": 10 ** 30}}},
        ]
        totals = summarize(parse_jsonl(json.dumps(e) for e in events))["totals"]
        self.assertEqual(totals["sessions"], 1)
        self.assertEqual(totals["prompts"], 1)
        self.assertLessEqual(totals["input_tokens"], 10 ** 12)


if __name__ == "__main__":
    unittest.main()
