"""Parser for Claude Code session transcripts (JSONL files under ~/.claude/projects/<project>/<session>.jsonl).

Only aggregated metrics and redacted prompt previews leave this module: raw prompts and code are not returned.
"""
from __future__ import annotations

import json
import re
from dataclasses import dataclass, field, asdict
from typing import Iterable, Optional

EDIT_TOOLS = {"Edit", "Write", "MultiEdit", "NotebookEdit"}

SECRET_PATTERNS = [
    re.compile(r"sk-[A-Za-z0-9_\-]{16,}"),                       # API keys (OpenAI/Anthropic style)
    re.compile(r"AKIA[0-9A-Z]{16}"),                              # AWS access key
    re.compile(r"gh[pousr]_[A-Za-z0-9]{20,}"),                    # GitHub tokens
    re.compile(r"eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{5,}"),  # JWT
    re.compile(r"(?i)(password|passwd|pwd|secret|api[_-]?key|token)\s*[:=]\s*\S+"),
    re.compile(r"(?i)(Server|Host)=[^;]+;[^\n]*(Password|Pwd)=[^;\s]+"),  # connection strings
    re.compile(r"[\w.+-]+@[\w-]+\.[\w.]+"),                        # e-mail addresses
]
PREVIEW_LEN = 160


def redact(text: str) -> str:
    for rx in SECRET_PATTERNS:
        text = rx.sub("[REDACTED]", text)
    return text


@dataclass
class SessionSummary:
    session_id: str
    started_at: Optional[str] = None
    ended_at: Optional[str] = None
    cwd: Optional[str] = None
    git_branch: Optional[str] = None
    prompts: int = 0
    prompt_chars: int = 0
    assistant_messages: int = 0
    tool_uses: int = 0
    edit_tool_uses: int = 0
    ai_lines_written: int = 0
    files_touched: list[str] = field(default_factory=list)
    input_tokens: int = 0
    output_tokens: int = 0
    prompt_previews: list[str] = field(default_factory=list)


def _count_lines(s: Optional[str]) -> int:
    if not s or not isinstance(s, str):
        return 0
    return s.count("\n") + (0 if s.endswith("\n") else 1)


def _is_real_prompt(content) -> Optional[str]:
    """User messages also carry tool results; only return text for human-written prompts."""
    if isinstance(content, str):
        text = content
    elif isinstance(content, list):
        if any(isinstance(b, dict) and b.get("type") == "tool_result" for b in content):
            return None
        text = "\n".join(b.get("text", "") for b in content if isinstance(b, dict) and b.get("type") == "text")
    else:
        return None
    text = text.strip()
    if not text or text.startswith("<command-") or text.startswith("<local-command") or text.startswith("Caveat:"):
        return None
    return text


MAX_SESSIONS = 5000
MAX_FILES_PER_SESSION = 2000


def _num(value) -> int:
    """Token counts from untrusted input: numbers only, clamped to a sane range."""
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return 0
    return int(min(max(value, 0), 10**12))


def _process_event(ev: dict, sessions: dict, files: dict) -> None:
    sid = ev.get("sessionId")
    etype = ev.get("type")
    if not isinstance(sid, str) or not sid or len(sid) > 200 or etype not in ("user", "assistant"):
        return
    s = sessions.get(sid)
    if s is None:
        if len(sessions) >= MAX_SESSIONS:
            return
        s = sessions[sid] = SessionSummary(session_id=sid)
        files[sid] = set()
    ts = ev.get("timestamp")
    if isinstance(ts, str) and ts:
        s.started_at = min(filter(None, [s.started_at, ts]))
        s.ended_at = max(filter(None, [s.ended_at, ts]))
    cwd = ev.get("cwd")
    branch = ev.get("gitBranch")
    s.cwd = s.cwd or (cwd[:500] if isinstance(cwd, str) else None)
    s.git_branch = s.git_branch or (branch[:200] if isinstance(branch, str) else None)
    msg = ev.get("message")
    if not isinstance(msg, dict):
        msg = {}

    if etype == "user":
        if ev.get("isMeta") or ev.get("isSidechain"):
            return
        text = _is_real_prompt(msg.get("content"))
        if text is not None:
            s.prompts += 1
            s.prompt_chars += len(text)
            if len(s.prompt_previews) < 20:
                s.prompt_previews.append(redact(text)[:PREVIEW_LEN])
    else:
        s.assistant_messages += 1
        usage = msg.get("usage")
        if isinstance(usage, dict):
            s.input_tokens += _num(usage.get("input_tokens"))
            s.output_tokens += _num(usage.get("output_tokens"))
        content = msg.get("content")
        if not isinstance(content, list):
            return
        for block in content:
            if not isinstance(block, dict) or block.get("type") != "tool_use":
                continue
            s.tool_uses += 1
            name = block.get("name")
            if name not in EDIT_TOOLS:
                continue
            s.edit_tool_uses += 1
            inp = block.get("input")
            if not isinstance(inp, dict):
                continue
            path = inp.get("file_path") or inp.get("notebook_path")
            if isinstance(path, str) and path and len(files[sid]) < MAX_FILES_PER_SESSION:
                files[sid].add(path[:500])
            if name == "Write":
                s.ai_lines_written += _count_lines(inp.get("content"))
            elif name == "Edit":
                s.ai_lines_written += _count_lines(inp.get("new_string"))
            elif name == "MultiEdit":
                edits = inp.get("edits")
                for e in edits if isinstance(edits, list) else []:
                    if isinstance(e, dict):
                        s.ai_lines_written += _count_lines(e.get("new_string"))
            elif name == "NotebookEdit":
                s.ai_lines_written += _count_lines(inp.get("new_source"))



def parse_jsonl(lines: Iterable[str]) -> list[SessionSummary]:
    sessions: dict[str, SessionSummary] = {}
    files: dict[str, set[str]] = {}
    for raw in lines:
        raw = raw.strip()
        if not raw:
            continue
        try:
            ev = json.loads(raw)
        except json.JSONDecodeError:
            continue
        if not isinstance(ev, dict):
            continue
        try:
            _process_event(ev, sessions, files)
        except (TypeError, ValueError, AttributeError, OverflowError):
            continue  # malformed event: skip it instead of failing the whole upload

    for sid, s in sessions.items():
        # keep only file names relative to cwd to avoid leaking full machine paths
        cwd = (s.cwd or "").replace("\\", "/").rstrip("/")
        rel = []
        for p in sorted(files[sid]):
            p2 = p.replace("\\", "/")
            if cwd and p2.startswith(cwd + "/"):
                p2 = p2[len(cwd) + 1:]
            rel.append(p2)
        s.files_touched = rel
        s.cwd = cwd.split("/")[-1] if cwd else None
    return [s for s in sessions.values() if s.prompts > 0 or s.assistant_messages > 0]


def summarize(sessions: list[SessionSummary]) -> dict:
    return {
        "sessions": [asdict(s) for s in sessions],
        "totals": {
            "sessions": len(sessions),
            "prompts": sum(s.prompts for s in sessions),
            "edit_tool_uses": sum(s.edit_tool_uses for s in sessions),
            "ai_lines_written": sum(s.ai_lines_written for s in sessions),
            "input_tokens": sum(s.input_tokens for s in sessions),
            "output_tokens": sum(s.output_tokens for s in sessions),
        },
    }
