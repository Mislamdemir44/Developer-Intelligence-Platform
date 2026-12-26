"""Git repository analysis: commits, per-author stats, AI attribution and line ownership (blame).

Only uses the `git` CLI via subprocess so it has no third-party dependencies.
"""
from __future__ import annotations

import base64
import hashlib
import os
from collections import deque
from datetime import datetime, timedelta
import re
import shutil
import subprocess
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field, asdict
from typing import Optional

from . import code_analyzer

# --- AI attribution markers found in commit messages -------------------------------------------
# Each entry: (tool name, compiled regex). Order matters: the first match wins.
AI_MARKERS: list[tuple[str, re.Pattern]] = [
    ("claude-code", re.compile(r"co-authored-by:\s*claude", re.I)),
    ("claude-code", re.compile(r"generated with \[?claude code", re.I)),
    ("claude-code", re.compile(r"claude\.(ai|com)/code", re.I)),
    ("copilot", re.compile(r"co-authored-by:\s*.*copilot", re.I)),
    ("cursor", re.compile(r"co-authored-by:\s*cursor", re.I)),
    ("aider", re.compile(r"^aider:", re.I | re.M)),
    ("ai-generic", re.compile(r"\[(ai|ai-generated|ai-assisted)\]", re.I)),
]

MAX_FILE_BYTES = 200_000
MAX_FILES = 3000
MAX_TOTAL_BYTES = int(os.environ.get("DIP_MAX_TOTAL_SOURCE_BYTES", str(120 * 1024 * 1024)))
FOLLOWUP_WINDOW = 10
CHURN_WINDOW_DAYS = int(os.environ.get("DIP_CHURN_DAYS", "21"))  # GitClear-style: code rewritten within ~3 weeks
BLAME_WORKERS = int(os.environ.get("DIP_BLAME_WORKERS", "8"))  # commits of the same author inspected after an AI commit

COMMIT_SEP = "\x1e"  # record separator
FIELD_SEP = "\x1f"   # unit separator


class GitError(RuntimeError):
    pass


def detect_ai(message: str) -> Optional[str]:
    for tool, rx in AI_MARKERS:
        if rx.search(message):
            return tool
    return None


def is_test_path(path: str) -> bool:
    return code_analyzer.is_test_path(path)


def auth_env(url: Optional[str], token: Optional[str]) -> Optional[dict]:
    """Environment that makes git send an HTTP Authorization header for private repositories.

    The token is passed through GIT_CONFIG_* environment variables (git >= 2.31), never on the command line,
    so it does not appear in process listings, logs or error messages.
    """
    if not token or not url or not url.lower().startswith("https://"):
        return None
    host = url.split("/")[2].lower()
    user = "oauth2" if "gitlab" in host else "x-access-token"
    basic = base64.b64encode(f"{user}:{token}".encode()).decode()
    return {**safe_env(), "GIT_CONFIG_COUNT": "1",
            "GIT_CONFIG_KEY_0": "http.extraHeader", "GIT_CONFIG_VALUE_0": f"Authorization: Basic {basic}"}


def safe_env() -> dict:
    """Environment for every git call: no interactive prompts, network transports limited to https (http only when
    DIP_ALLOW_HTTP=1), no file:// or ext:: transports, no system/global hooks or credential helpers from the user profile."""
    protocols = "https:http" if os.environ.get("DIP_ALLOW_HTTP", "") == "1" else "https"
    return {**os.environ, "GIT_TERMINAL_PROMPT": "0", "GIT_ALLOW_PROTOCOL": protocols, "GIT_PROTOCOL_FROM_USER": "0",
            "GCM_INTERACTIVE": "never", "GIT_ASKPASS": "", "SSH_ASKPASS": ""}


def _redact(text: str, token: Optional[str]) -> str:
    return text.replace(token, "***") if token else text


def _git(repo: str, *args: str, timeout: int = 300, env: Optional[dict] = None) -> str:
    try:
        res = subprocess.run(
            ["git", "-c", "protocol.file.allow=never", "-c", "core.hooksPath=/dev/null", "-c", "core.fsmonitor=false", "-C", repo, *args],
            capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=timeout, env=env or safe_env(),
        )
    except subprocess.TimeoutExpired as ex:  # pragma: no cover
        raise GitError(f"git {' '.join(args)} timed out") from ex
    if res.returncode != 0:
        raise GitError(f"git {' '.join(args)} failed: {res.stderr.strip()[:500]}")
    return res.stdout


# --- data classes -------------------------------------------------------------------------------
@dataclass
class FileChange:
    path: str
    added: int
    deleted: int


@dataclass
class Commit:
    sha: str
    author_email: str
    author_name: str
    date: str
    message: str
    ai_tool: Optional[str]
    lines_added: int = 0
    lines_deleted: int = 0
    files: list[FileChange] = field(default_factory=list)

    @property
    def is_ai_assisted(self) -> bool:
        return self.ai_tool is not None


@dataclass
class AuthorStats:
    email: str
    name: str
    commits: int = 0
    ai_commits: int = 0
    lines_added: int = 0
    lines_deleted: int = 0
    ai_lines_added: int = 0
    test_lines_added: int = 0
    files_touched: int = 0
    ai_commits_followed_up: int = 0
    code_lines_added: int = 0      # lines added to analysable source files
    ai_code_lines_added: int = 0
    churned_lines: int = 0         # of this author's added source lines, rewritten/deleted within CHURN_WINDOW_DAYS
    ai_churned_lines: int = 0      # ... of which were added by AI-assisted commits
    first_commit: Optional[str] = None
    last_commit: Optional[str] = None


@dataclass
class LineRange:
    start: int
    end: int
    email: str
    sha: str = ""


@dataclass
class SourceFile:
    path: str
    content: str
    is_test: bool
    line_authors: list[LineRange]
    language: str = "C#"
    analysis: Optional[dict] = None  # static analysis for non-C# files (C# is analysed with Roslyn by the API)


# --- repository acquisition ---------------------------------------------------------------------
def prepare_repository(url: Optional[str], local_path: Optional[str], branch: Optional[str], work_dir: str,
                       fetch: bool = True, token: Optional[str] = None) -> str:
    """Returns a local path of a git working tree to analyse."""
    if local_path:
        if not os.path.isdir(os.path.join(local_path, ".git")) and not os.path.isdir(local_path):
            raise GitError(f"Local path not found: {local_path}")
        _git(local_path, "rev-parse", "--is-inside-work-tree")
        if branch:
            # Do not touch the user's working tree; analyse the branch via worktree-less commands.
            _git(local_path, "rev-parse", "--verify", branch)
        return local_path

    if not url:
        raise GitError("Either url or local_path is required")

    os.makedirs(work_dir, exist_ok=True)
    key = hashlib.sha1(f"{url}|{branch or ''}".encode()).hexdigest()[:16]
    target = os.path.join(work_dir, key)
    if os.path.isdir(os.path.join(target, ".git")) and not fetch:
        return target
    env = auth_env(url, token)
    if os.path.isdir(os.path.join(target, ".git")):
        try:
            _git(target, "fetch", "--prune", "origin", timeout=900, env=env)
        except GitError as ex:
            raise GitError(_redact(str(ex), token)) from None
        ref = f"origin/{branch}" if branch else "origin/HEAD"
        try:
            _git(target, "reset", "--hard", ref)
        except GitError:
            _git(target, "reset", "--hard", "FETCH_HEAD")
        return target

    if os.path.exists(target):
        shutil.rmtree(target, ignore_errors=True)
    args = ["git", "-c", "protocol.file.allow=never", "-c", "core.hooksPath=/dev/null", "clone", "--no-tags", "--single-branch",
            "--no-recurse-submodules", "-c", "core.symlinks=false"]
    if branch:
        args += ["--branch", branch]
    args += ["--", url, target]
    res = subprocess.run(args, capture_output=True, text=True, timeout=1800, env=env or safe_env())
    if res.returncode != 0:
        raise GitError(_redact(f"git clone failed: {res.stderr.strip()[:500]}", token))
    return target


# --- history --------------------------------------------------------------------------------------
def read_commits(repo: str, branch: Optional[str], max_commits: int) -> list[Commit]:
    fmt = COMMIT_SEP + FIELD_SEP.join(["%H", "%ae", "%an", "%aI", "%B"]) + FIELD_SEP
    rev = [branch] if branch else ["HEAD"]
    out = _git(repo, "log", "--no-merges", f"--max-count={max_commits}", f"--format={fmt}", "--numstat", *rev, timeout=900)
    commits: list[Commit] = []
    for chunk in out.split(COMMIT_SEP):
        if not chunk.strip():
            continue
        parts = chunk.split(FIELD_SEP)
        if len(parts) < 6:
            continue
        sha, email, name, date, message, numstat = parts[0], parts[1], parts[2], parts[3], parts[4], parts[5]
        message = message.strip()
        c = Commit(sha=sha, author_email=email.strip().lower()[:200], author_name=name.strip()[:200], date=date,
                   message=message[:4000], ai_tool=detect_ai(message[:20000]))
        for line in numstat.strip().splitlines():
            cols = line.split("\t")
            if len(cols) != 3:
                continue
            a, d, p = cols
            if a == "-" or d == "-":  # binary
                continue
            p = _normalize_rename(p)
            fc = FileChange(path=p, added=int(a), deleted=int(d))
            c.files.append(fc)
            c.lines_added += fc.added
            c.lines_deleted += fc.deleted
        commits.append(c)
    return commits  # newest first


def _normalize_rename(path: str) -> str:
    # "src/{old => new}/file.cs" or "old.cs => new.cs"
    m = re.match(r"^(.*)\{(.*) => (.*)\}(.*)$", path)
    if m:
        return (m.group(1) + m.group(3) + m.group(4)).replace("//", "/")
    if " => " in path:
        return path.split(" => ", 1)[1]
    return path


def compute_author_stats(commits: list[Commit]) -> list[AuthorStats]:
    stats: dict[str, AuthorStats] = {}
    files_by_author: dict[str, set[str]] = {}
    # chronological order for follow-up detection
    chronological = list(reversed(commits))
    by_author: dict[str, list[Commit]] = {}
    for c in chronological:
        by_author.setdefault(c.author_email, []).append(c)

    for c in chronological:
        s = stats.get(c.author_email)
        if s is None:
            s = stats[c.author_email] = AuthorStats(email=c.author_email, name=c.author_name)
        s.commits += 1
        s.lines_added += c.lines_added
        s.lines_deleted += c.lines_deleted
        s.test_lines_added += sum(f.added for f in c.files if is_test_path(f.path))
        files_by_author.setdefault(c.author_email, set()).update(f.path for f in c.files)
        s.first_commit = s.first_commit or c.date
        s.last_commit = c.date
        if c.is_ai_assisted:
            s.ai_commits += 1
            s.ai_lines_added += c.lines_added

    # Heuristic "review / modification" signal: after an AI-assisted commit, did the same author make a
    # non-AI commit touching at least one of the same files within the next FOLLOWUP_WINDOW commits?
    for email, lst in by_author.items():
        for i, c in enumerate(lst):
            if not c.is_ai_assisted:
                continue
            paths = {f.path for f in c.files}
            for nxt in lst[i + 1:i + 1 + FOLLOWUP_WINDOW]:
                if not nxt.is_ai_assisted and paths.intersection(f.path for f in nxt.files):
                    stats[email].ai_commits_followed_up += 1
                    break

    _compute_churn(chronological, stats)

    for email, s in stats.items():
        s.files_touched = len(files_by_author.get(email, ()))
    return sorted(stats.values(), key=lambda s: -s.commits)


def _parse_date(value: str) -> Optional[datetime]:
    try:
        return datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError:
        return None


CHURN_BULK_LINES = 3000


def _compute_churn(chronological: list[Commit], stats: dict[str, AuthorStats]) -> None:
    """Short-term churn (GitClear definition): source lines deleted or rewritten within CHURN_WINDOW_DAYS of being written.

    numstat has no line identity, so deletions in a file consume the most recent additions to that file (newest first)
    that are still inside the window; the consumed lines are charged to the author (and AI flag) who added them.
    """
    window = timedelta(days=CHURN_WINDOW_DAYS)
    recent: dict[str, deque] = {}
    for c in chronological:
        ts = _parse_date(c.date)
        if ts is None:
            continue
        for f in c.files:
            if not code_analyzer.is_analyzable(f.path) or is_test_path(f.path):
                continue
            if f.added > CHURN_BULK_LINES and f.deleted == 0 and f.path not in recent:
                continue  # a file imported in bulk (copied library, generated code) is not authored code
            q = recent.setdefault(f.path, deque())
            while q and ts - q[0][0] > window:
                q.popleft()
            remaining = f.deleted
            for entry in reversed(q):
                if remaining <= 0:
                    break
                take = min(remaining, entry[3])
                if take <= 0:
                    continue
                entry[3] -= take
                remaining -= take
                owner = stats.get(entry[1])
                if owner:
                    owner.churned_lines += take
                    if entry[2]:
                        owner.ai_churned_lines += take
            if f.added > 0:
                q.append([ts, c.author_email, c.is_ai_assisted, f.added])
                s = stats[c.author_email]
                s.code_lines_added += f.added
                if c.is_ai_assisted:
                    s.ai_code_lines_added += f.added


# --- line ownership -------------------------------------------------------------------------------
def list_source_files(repo: str, rev: str) -> list[tuple[str, int]]:
    """Returns (path, size) of analysable files at `rev` in a single git call."""
    out = _git(repo, "ls-tree", "-r", "-l", rev)
    files: list[tuple[str, int]] = []
    for line in out.splitlines():
        meta, _, path = line.partition("\t")
        parts = meta.split()
        if len(parts) < 4 or parts[1] != "blob":
            continue
        if not code_analyzer.is_analyzable(path):
            continue
        size = int(parts[3]) if parts[3].isdigit() else 0
        files.append((path, size))
    return files[:MAX_FILES]


def blame_file(repo: str, rev: str, path: str) -> list[LineRange]:
    out = _git(repo, "blame", "--line-porcelain", "-w", rev, "--", path)
    ranges: list[LineRange] = []
    current_line = None
    current_sha = ""
    for line in out.splitlines():
        m = re.match(r"^([0-9a-f]{40}) \d+ (\d+)", line)
        if m:
            current_sha, current_line = m.group(1), int(m.group(2))
        elif line.startswith("author-mail ") and current_line is not None:
            email = line[len("author-mail "):].strip().strip("<>").lower()
            last = ranges[-1] if ranges else None
            if last and last.email == email and last.sha == current_sha and last.end == current_line - 1:
                last.end = current_line
            else:
                ranges.append(LineRange(start=current_line, end=current_line, email=email, sha=current_sha))
    return ranges


def _read_one(repo: str, rev: str, path: str) -> Optional[SourceFile]:
    try:
        content = _git(repo, "show", f"{rev}:{path}")
        ranges = blame_file(repo, rev, path)
    except GitError:
        return None
    return SourceFile(path=path, content=content, is_test=is_test_path(path), line_authors=ranges,
                      language=code_analyzer.language_of(path) or "")


def read_source_files(repo: str, rev: str, workers: int = BLAME_WORKERS) -> list[SourceFile]:
    rev_sha = _git(repo, "rev-parse", rev).strip()
    paths = []
    total = 0
    for p, size in list_source_files(repo, rev_sha):
        if size > MAX_FILE_BYTES:
            continue
        total += size
        if total > MAX_TOTAL_BYTES:  # keeps the response (and the API's memory) bounded on huge repositories
            break
        paths.append(p)
    with ThreadPoolExecutor(max_workers=max(1, workers)) as pool:
        results = [r for r in pool.map(lambda p: _read_one(repo, rev_sha, p), paths) if r is not None]
    analyses = code_analyzer.analyze_files((f.path, f.content, f.is_test) for f in results if f.language != "C#")
    for f in results:
        f.analysis = analyses.get(f.path)
        if f.analysis is not None:
            f.is_test = f.analysis["is_test"]
    return results


def analyze_repository(url: Optional[str], local_path: Optional[str], branch: Optional[str],
                       max_commits: int, work_dir: str, include_files: bool = True, token: Optional[str] = None) -> dict:
    repo = prepare_repository(url, local_path, branch, work_dir, token=token)
    rev = branch if (local_path and branch) else "HEAD"
    head = _git(repo, "rev-parse", rev).strip()
    commits = read_commits(repo, rev, max_commits)
    authors = compute_author_stats(commits)
    files = read_source_files(repo, rev) if include_files else []
    return {
        "repository": {"url": url, "local_path": local_path, "branch": branch, "head": head},
        "authors": [asdict(a) for a in authors],
        "commits": [
            {**{k: v for k, v in asdict(c).items() if k != "files"},
             "is_ai_assisted": c.is_ai_assisted,
             "files": [asdict(f) for f in c.files]}
            for c in commits
        ],
        "files": [asdict(f) for f in files],
    }


MAX_VIEW_BYTES = 400_000


def read_file_with_blame(url: Optional[str], local_path: Optional[str], branch: Optional[str], rev: Optional[str],
                         path: str, work_dir: str, token: Optional[str] = None) -> dict:
    """Source of one file at a given commit, with per-line author/commit and commit metadata (for the code viewer)."""
    if not path or path.startswith(("/", "\\")) or ".." in path.replace("\\", "/").split("/"):
        raise GitError("invalid path")
    repo = prepare_repository(url, local_path, branch, work_dir, fetch=False, token=token)
    rev = rev or (branch if local_path and branch else "HEAD")
    try:
        size = int(_git(repo, "cat-file", "-s", f"{rev}:{path}").strip())
    except GitError:
        # the commit may be missing from an old clone -> refresh once
        if url:
            repo = prepare_repository(url, local_path, branch, work_dir, fetch=True, token=token)
            size = int(_git(repo, "cat-file", "-s", f"{rev}:{path}").strip())
        else:
            raise
    if size > MAX_VIEW_BYTES:
        raise GitError("file too large to display")
    content = _git(repo, "show", f"{rev}:{path}")
    ranges = blame_file(repo, rev, path)
    lines = content.split("\n")
    if lines and lines[-1] == "":
        lines.pop()
    owners: dict[int, LineRange] = {}
    for r in ranges:
        for n in range(r.start, r.end + 1):
            owners[n] = r
    commits: dict[str, dict] = {}
    for sha in {r.sha for r in ranges if r.sha}:
        try:
            out = _git(repo, "log", "-1", f"--format=%an{FIELD_SEP}%ae{FIELD_SEP}%aI{FIELD_SEP}%B", sha)
            name, email, date, message = (out.split(FIELD_SEP) + ["", "", "", ""])[:4]
            commits[sha] = {"sha": sha, "author_name": name, "author_email": email.lower(), "date": date,
                            "title": message.strip().splitlines()[0] if message.strip() else "",
                            "ai_tool": detect_ai(message)}
        except GitError:
            continue
    return {
        "path": path,
        "rev": rev,
        "lines": [{"n": i + 1, "text": t.rstrip("\r"),
                   "email": owners[i + 1].email if i + 1 in owners else None,
                   "sha": owners[i + 1].sha if i + 1 in owners else None}
                  for i, t in enumerate(lines)],
        "commits": list(commits.values()),
    }
