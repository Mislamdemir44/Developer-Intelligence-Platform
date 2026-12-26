"""Short-term churn and private-repository auth helpers."""
import os
import subprocess
import sys
import tempfile

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from app.git_analyzer import auth_env, compute_author_stats, read_commits  # noqa: E402


def _commit(repo, author, email, date, files, message):
    for path, content in files.items():
        full = os.path.join(repo, path)
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "w", encoding="utf-8", newline="\n") as fh:
            fh.write(content)
        subprocess.run(["git", "-C", repo, "add", path], check=True, capture_output=True)
    env = {**os.environ, "GIT_AUTHOR_NAME": author, "GIT_AUTHOR_EMAIL": email, "GIT_COMMITTER_NAME": author,
           "GIT_COMMITTER_EMAIL": email, "GIT_AUTHOR_DATE": date, "GIT_COMMITTER_DATE": date}
    subprocess.run(["git", "-C", repo, "commit", "-q", "-m", message], check=True, capture_output=True, env=env)


def test_churn_counts_rewrites_inside_window_only():
    with tempfile.TemporaryDirectory() as repo:
        subprocess.run(["git", "init", "-q", "-b", "main", repo], check=True, capture_output=True)
        v1 = "\n".join(f"line {i}" for i in range(20)) + "\n"
        _commit(repo, "Ai", "ai@x.dev", "2026-01-01T10:00:00+00:00", {"src/a.py": v1},
                "feature\n\nCo-Authored-By: Claude <noreply@anthropic.com>")
        # 5 days later: 10 lines rewritten -> churn of the AI author's code
        v2 = "\n".join(f"line {i}" if i >= 10 else f"new {i}" for i in range(20)) + "\n"
        _commit(repo, "Human", "h@x.dev", "2026-01-06T10:00:00+00:00", {"src/a.py": v2}, "rewrite")
        # 60 days later: rewriting old code is maintenance, not churn
        v3 = "\n".join(f"late {i}" if i >= 15 else f"new {i}" for i in range(20)) + "\n"
        _commit(repo, "Human", "h@x.dev", "2026-03-10T10:00:00+00:00", {"src/a.py": v3}, "later")
        stats = {s.email: s for s in compute_author_stats(read_commits(repo, None, 100))}
        ai = stats["ai@x.dev"]
        assert ai.code_lines_added == 20 and ai.ai_code_lines_added == 20
        assert ai.churned_lines == 10 and ai.ai_churned_lines == 10
        assert stats["h@x.dev"].churned_lines == 0


def test_auth_env_uses_config_env_not_argv():
    env = auth_env("https://github.com/org/private.git", "tok123")
    assert env["GIT_CONFIG_KEY_0"] == "http.extraHeader"
    assert env["GIT_CONFIG_VALUE_0"].startswith("Authorization: Basic ")
    assert "tok123" not in env["GIT_CONFIG_VALUE_0"]  # base64 encoded
    assert auth_env("https://github.com/org/x.git", None) is None
    assert auth_env("git@github.com:org/x.git", "tok") is None


def load_tests(loader, tests, pattern):  # noqa: ARG001 - unittest protocol
    """Lets `python -m unittest` run the plain pytest-style test functions of this module."""
    import unittest
    suite = unittest.TestSuite()
    for name, fn in sorted(globals().items()):
        if name.startswith("test_") and callable(fn):
            suite.addTest(unittest.FunctionTestCase(fn, description=name))
    return suite
