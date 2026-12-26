"""Developer Intelligence Platform - analysis service (FastAPI).

Endpoints
  GET  /health
  POST /git/analyze      -> commits, per-author stats, AI attribution, source files (C#, Java, Kotlin, Python,
                            JS/TS, Go, Swift, Dart, PHP) with line ownership and multi-language static analysis
  POST /claude/parse     -> aggregated, redacted metrics from Claude Code JSONL transcripts
"""
from __future__ import annotations

import hmac
import ipaddress
import os
import re
from typing import Optional
from urllib.parse import urlsplit

from fastapi import Depends, FastAPI, File, Header, HTTPException, UploadFile
from fastapi.concurrency import run_in_threadpool
from pydantic import BaseModel, Field

from .claude_logs import parse_jsonl, summarize
from .git_analyzer import GitError, analyze_repository, read_file_with_blame

WORK_DIR = os.environ.get("DIP_REPO_DIR", "/data/repos")
MAX_UPLOAD_BYTES = int(os.environ.get("DIP_MAX_UPLOAD_BYTES", str(50 * 1024 * 1024)))
ALLOW_HTTP = os.environ.get("DIP_ALLOW_HTTP", "") == "1"
# Local repositories may only be read below these folders (os.pathsep separated). Empty = local paths disabled.
LOCAL_ROOTS = [os.path.realpath(p) for p in os.environ.get("DIP_LOCAL_ROOTS", "").split(os.pathsep) if p.strip()]
WEAK_KEYS = {"", "dev-service-key", "changeme", "change-me"}


def _load_service_key() -> str:
    key = os.environ.get("DIP_SERVICE_KEY", "").strip()
    path = os.environ.get("DIP_SERVICE_KEY_FILE", "").strip()
    if not key and path and os.path.isfile(path):
        with open(path, encoding="utf-8") as fh:
            key = fh.read().strip()
    return key


SERVICE_KEY = _load_service_key()
INSECURE_DEV = os.environ.get("DIP_INSECURE_NO_KEY", "") == "1"

app = FastAPI(title="DIP Analysis Service", version="0.3.0", docs_url=None, redoc_url=None, openapi_url=None)


def require_key(x_service_key: Optional[str] = Header(default=None)) -> None:
    """Service-to-service auth with a shared secret (constant-time comparison). Without a strong key every call is refused,
    unless DIP_INSECURE_NO_KEY=1 is set explicitly for local experiments."""
    if SERVICE_KEY in WEAK_KEYS or len(SERVICE_KEY) < 24:
        if INSECURE_DEV:
            return
        raise HTTPException(status_code=503, detail="service key not configured")
    if not hmac.compare_digest((x_service_key or "").encode(), SERVICE_KEY.encode()):
        raise HTTPException(status_code=401, detail="invalid service key")


BRANCH_RE = re.compile(r"^(?!-)(?!.*\.\.)(?!.*//)(?!.*@\{)[A-Za-z0-9._/\-]{1,200}(?<!\.lock)(?<!/)(?<!\.)$")


def validate_source(url: Optional[str], local_path: Optional[str], branch: Optional[str]) -> None:
    """Defence in depth (the API validates too): https URLs to public hosts only, no options, no credentials in the URL,
    local paths only below DIP_LOCAL_ROOTS."""
    if url:
        if len(url) > 500 or url.startswith("-") or any(c.isspace() for c in url):
            raise HTTPException(status_code=400, detail="invalid repository url")
        parts = urlsplit(url)
        if parts.scheme not in (("https", "http") if ALLOW_HTTP else ("https",)):
            raise HTTPException(status_code=400, detail="only https repository urls are allowed")
        if parts.username or parts.password or "@" in parts.netloc:
            raise HTTPException(status_code=400, detail="credentials in url are not allowed")
        host = (parts.hostname or "").rstrip(".").lower()
        if not host or host == "localhost" or host.endswith((".localhost", ".local", ".internal")):
            raise HTTPException(status_code=400, detail="internal hosts are not allowed")
        try:
            ip = ipaddress.ip_address(host)
            if not ip.is_global:
                raise HTTPException(status_code=400, detail="internal hosts are not allowed")
        except ValueError:
            pass
    if local_path:
        if not LOCAL_ROOTS:
            raise HTTPException(status_code=400, detail="local repositories are disabled (DIP_LOCAL_ROOTS)")
        real = os.path.realpath(local_path)
        if local_path.startswith("-") or not any(real == r or real.startswith(r + os.sep) for r in LOCAL_ROOTS):
            raise HTTPException(status_code=400, detail="local path is outside the allowed folders")
    if branch and not BRANCH_RE.match(branch):
        raise HTTPException(status_code=400, detail="invalid branch name")


class GitAnalyzeRequest(BaseModel):
    url: Optional[str] = Field(default=None, max_length=500)
    local_path: Optional[str] = Field(default=None, max_length=400)
    branch: Optional[str] = Field(default=None, max_length=200)
    max_commits: int = Field(default=2000, ge=1, le=20000)
    include_files: bool = True
    access_token: Optional[str] = Field(default=None, repr=False)  # private repositories (never logged)


@app.get("/health")
def health() -> dict:
    return {"status": "ok"}


@app.post("/git/analyze", dependencies=[Depends(require_key)])
async def git_analyze(req: GitAnalyzeRequest) -> dict:
    if not req.url and not req.local_path:
        raise HTTPException(status_code=400, detail="url or local_path is required")
    validate_source(req.url, req.local_path, req.branch)
    try:
        return await run_in_threadpool(
            analyze_repository, req.url, req.local_path, req.branch, req.max_commits, WORK_DIR, req.include_files,
            req.access_token)
    except GitError as ex:
        raise HTTPException(status_code=422, detail=str(ex))


class GitFileRequest(BaseModel):
    url: Optional[str] = Field(default=None, max_length=500)
    local_path: Optional[str] = Field(default=None, max_length=400)
    branch: Optional[str] = Field(default=None, max_length=200)
    rev: Optional[str] = Field(default=None, max_length=64)
    path: str = Field(max_length=500)
    access_token: Optional[str] = Field(default=None, repr=False)


@app.post("/git/file", dependencies=[Depends(require_key)])
async def git_file(req: GitFileRequest) -> dict:
    if not req.url and not req.local_path:
        raise HTTPException(status_code=400, detail="url or local_path is required")
    validate_source(req.url, req.local_path, req.branch)
    if req.rev and not re.fullmatch(r"[0-9a-fA-F]{7,64}", req.rev):
        raise HTTPException(status_code=400, detail="invalid revision")
    try:
        return await run_in_threadpool(read_file_with_blame, req.url, req.local_path, req.branch, req.rev, req.path, WORK_DIR,
                                     req.access_token)
    except GitError as ex:
        raise HTTPException(status_code=422, detail=str(ex))


@app.post("/claude/parse", dependencies=[Depends(require_key)])
async def claude_parse(files: list[UploadFile] = File(...)) -> dict:
    if len(files) > 200:
        raise HTTPException(status_code=413, detail="too many files")
    all_sessions = []
    total = 0
    for f in files:
        chunks = []
        while True:
            chunk = await f.read(1024 * 1024)
            if not chunk:
                break
            total += len(chunk)
            if total > MAX_UPLOAD_BYTES:
                raise HTTPException(status_code=413, detail="upload too large")
            chunks.append(chunk)
        text = b"".join(chunks).decode("utf-8", errors="replace")
        all_sessions.extend(parse_jsonl(text.splitlines()))
    # merge sessions split across files
    merged = {}
    for s in all_sessions:
        merged.setdefault(s.session_id, s)
    return summarize(list(merged.values()))
