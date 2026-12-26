import json
import os
import subprocess
import tempfile
import unittest

from app.claude_logs import parse_jsonl, redact, summarize
from app.git_analyzer import GitError, analyze_repository, detect_ai, is_test_path, read_file_with_blame


def git(repo, *args, env=None):
    subprocess.run(["git", "-C", repo, *args], check=True, capture_output=True, env=env)


def commit(repo, email, name, msg, files):
    for path, content in files.items():
        full = os.path.join(repo, path)
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "w", encoding="utf-8") as fh:
            fh.write(content)
        git(repo, "add", path)
    env = {**os.environ, "GIT_AUTHOR_EMAIL": email, "GIT_AUTHOR_NAME": name,
           "GIT_COMMITTER_EMAIL": email, "GIT_COMMITTER_NAME": name}
    git(repo, "commit", "-q", "-m", msg, env=env)


class GitAnalyzerTests(unittest.TestCase):
    def test_detect_ai(self):
        self.assertEqual(detect_ai("feat\n\nCo-Authored-By: Claude Opus <noreply@anthropic.com>"), "claude-code")
        self.assertEqual(detect_ai("x\n🤖 Generated with [Claude Code](https://claude.com/claude-code)"), "claude-code")
        self.assertIsNone(detect_ai("fix typo"))

    def test_is_test_path(self):
        self.assertTrue(is_test_path("tests/Foo.Tests/FooTests.cs"))
        self.assertTrue(is_test_path("src/App.Tests/X.cs"))
        self.assertFalse(is_test_path("src/App/Service.cs"))

    def test_analyze_repository(self):
        with tempfile.TemporaryDirectory() as repo:
            git(repo, "init", "-q")
            commit(repo, "ali@x.com", "Ali", "init", {"src/A.cs": "class A {\n  void M() {}\n}\n"})
            commit(repo, "ayse@x.com", "Ayse", "feat\n\nCo-Authored-By: Claude <noreply@anthropic.com>",
                   {"src/B.cs": "class B {\n}\n", "tests/BTests.cs": "class BTests {}\n"})
            commit(repo, "ayse@x.com", "Ayse", "manual fix", {"src/B.cs": "class B {\n  int x;\n}\n"})
            res = analyze_repository(None, repo, None, 100, tempfile.gettempdir())

            authors = {a["email"]: a for a in res["authors"]}
            self.assertEqual(authors["ayse@x.com"]["commits"], 2)
            self.assertEqual(authors["ayse@x.com"]["ai_commits"], 1)
            self.assertEqual(authors["ayse@x.com"]["ai_commits_followed_up"], 1)
            self.assertEqual(authors["ayse@x.com"]["test_lines_added"], 1)
            self.assertEqual(authors["ali@x.com"]["ai_commits"], 0)

            files = {f["path"]: f for f in res["files"]}
            self.assertEqual(set(files), {"src/A.cs", "src/B.cs", "tests/BTests.cs"})
            self.assertTrue(files["tests/BTests.cs"]["is_test"])
            owners = {r["email"] for r in files["src/B.cs"]["line_authors"]}
            self.assertEqual(owners, {"ayse@x.com"})
            first = files["src/A.cs"]["line_authors"][0]
            self.assertEqual((first["start"], first["end"], first["email"]), (1, 3, "ali@x.com"))
            ai_shas = {c["sha"] for c in res["commits"] if c["is_ai_assisted"]}
            b_ranges = files["src/B.cs"]["line_authors"]
            # line 2 ("int x;") comes from the manual (non-AI) commit, the rest from the AI commit
            self.assertTrue(any(r["sha"] in ai_shas for r in b_ranges))
            self.assertTrue(any(r["sha"] not in ai_shas for r in b_ranges))
            self.assertEqual(len(res["commits"]), 3)
            self.assertTrue(any(c["is_ai_assisted"] for c in res["commits"]))


class FileViewTests(unittest.TestCase):
    def test_read_file_with_blame(self):
        with tempfile.TemporaryDirectory() as repo:
            git(repo, "init", "-q")
            commit(repo, "ali@x.com", "Ali", "init", {"src/A.cs": "class A {\n}\n"})
            commit(repo, "ayse@x.com", "Ayse", "feat\n\nCo-Authored-By: Claude <noreply@anthropic.com>",
                   {"src/A.cs": "class A {\n  int x;\n}\n"})
            head = subprocess.run(["git", "-C", repo, "rev-parse", "HEAD"], capture_output=True, text=True).stdout.strip()
            res = read_file_with_blame(None, repo, None, head, "src/A.cs", tempfile.gettempdir())
            self.assertEqual([l["text"] for l in res["lines"]], ["class A {", "  int x;", "}"])
            self.assertEqual(res["lines"][1]["email"], "ayse@x.com")
            ai = {c["sha"]: c["ai_tool"] for c in res["commits"]}
            self.assertEqual(ai[res["lines"][1]["sha"]], "claude-code")
            self.assertIsNone(ai[res["lines"][0]["sha"]])
            with self.assertRaises(GitError):
                read_file_with_blame(None, repo, None, head, "../etc/passwd", tempfile.gettempdir())


class ClaudeLogTests(unittest.TestCase):
    def test_parse(self):
        events = [
            {"type": "user", "sessionId": "s1", "timestamp": "2026-09-01T10:00:00Z", "cwd": "/home/u/proj",
             "message": {"role": "user", "content": "Add login endpoint, password=hunter2"}},
            {"type": "assistant", "sessionId": "s1", "timestamp": "2026-09-01T10:00:05Z",
             "message": {"role": "assistant", "usage": {"input_tokens": 100, "output_tokens": 50}, "content": [
                 {"type": "text", "text": "ok"},
                 {"type": "tool_use", "name": "Write",
                  "input": {"file_path": "/home/u/proj/src/Auth.cs", "content": "a\nb\nc\n"}},
                 {"type": "tool_use", "name": "Edit",
                  "input": {"file_path": "/home/u/proj/src/Auth.cs", "old_string": "a", "new_string": "x\ny"}},
                 {"type": "tool_use", "name": "Bash", "input": {"command": "ls"}},
             ]}},
            {"type": "user", "sessionId": "s1", "timestamp": "2026-09-01T10:00:06Z",
             "message": {"role": "user", "content": [{"type": "tool_result", "content": "done"}]}},
            "not json",
        ]
        lines = [json.dumps(e) if isinstance(e, dict) else e for e in events]
        sessions = parse_jsonl(lines)
        self.assertEqual(len(sessions), 1)
        s = sessions[0]
        self.assertEqual(s.prompts, 1)
        self.assertEqual(s.tool_uses, 3)
        self.assertEqual(s.edit_tool_uses, 2)
        self.assertEqual(s.ai_lines_written, 5)
        self.assertEqual(s.files_touched, ["src/Auth.cs"])
        self.assertNotIn("hunter2", s.prompt_previews[0])
        self.assertEqual(summarize(sessions)["totals"]["output_tokens"], 50)

    def test_redact(self):
        self.assertNotIn("sk-abcdefghijklmnopqrstu", redact("key sk-abcdefghijklmnopqrstu"))
        self.assertNotIn("me@corp.com", redact("mail me@corp.com"))


if __name__ == "__main__":
    unittest.main()
