"""Multi-language static analysis (everything except C#, which is analysed with Roslyn in the .NET API).

* Python is parsed with the standard library `ast` module (exact).
* Brace languages (Java, Kotlin, JavaScript, TypeScript, Go, Swift, Dart, PHP) are analysed with a lightweight
  structural scanner: comments and string contents are masked, functions / classes / loops are located with
  language-aware patterns and brace matching. No third-party dependencies are required.

Every file produces the same structure, which the API attributes to authors with git blame line ownership:
    {language, is_test, framework, data, functions[], classes[], findings[]}
Rule ids are shared with the C# analyzer where the meaning is the same (e.g. DIP040 = SQL injection).
"""
from __future__ import annotations

import ast
import hashlib
import os
import functools
import re
import time
from dataclasses import dataclass, field, asdict
from typing import Iterable, Optional

# --------------------------------------------------------------------------------------------------
# Languages
# --------------------------------------------------------------------------------------------------
EXTENSIONS: dict[str, str] = {
    ".java": "Java", ".kt": "Kotlin", ".kts": "Kotlin",
    ".py": "Python",
    ".js": "JavaScript", ".jsx": "JavaScript", ".mjs": "JavaScript", ".cjs": "JavaScript",
    ".ts": "TypeScript", ".tsx": "TypeScript", ".mts": "TypeScript", ".cts": "TypeScript",
    ".go": "Go", ".swift": "Swift", ".dart": "Dart", ".php": "PHP",
}
ALL_EXTENSIONS = set(EXTENSIONS) | {".cs"}

SKIP_DIR_RE = re.compile(
    r"(^|/)(node_modules|bower_components|vendors?|third[_-]?party|dist|build|out|target|bin|obj|\.gradle|\.idea|\.next|\.nuxt|"
    r"Pods|DerivedData|__pycache__|\.venv|venv|env|site-packages|coverage|\.dart_tool|generated|gen|Migrations|migrations)/|"
    r"(^|/)(static|assets|public|wwwroot)/(js/|scripts/)?(lib|libs|vendor|plugins|third[_-]?party)/|\.docset/|(^|/)docs?/(assets|js|_static|static)/",
    re.I)
SKIP_FILE_RE = re.compile(
    r"(\.min\.js|\.bundle\.js|\.d\.ts|\.g\.dart|\.freezed\.dart|\.pb\.go|_pb2\.py|_pb2_grpc\.py|\.Designer\.cs|\.g\.cs|"
    r"R\.java|BuildConfig\.java|\.generated\.\w+|\.gen\.\w+|_generated\.\w+|\.pb\.\w+)$", re.I)

TEST_PATH_RE = re.compile(
    r"(^|/)(tests?|specs?|__tests__|androidTest|testFixtures)(/|$)|(^|/)src/test/|"
    r"(^|/)test_[^/]+\.py$|(^|/)tests?\.py$|(^|/)conftest\.py$|_test\.(py|go|dart)$|(Tests?|Spec|IT)\.(java|kt|swift|php|cs)$|"
    r"\.(test|spec)\.(js|jsx|ts|tsx|mjs|cjs)$|tests?\.cs$|\.tests?/|(^|/)(e2e|cypress|playwright|benchmarks?|macrobenchmark)/", re.I)


def language_of(path: str) -> Optional[str]:
    ext = os.path.splitext(path)[1].lower()
    if ext == ".cs":
        return "C#"
    return EXTENSIONS.get(ext)


def is_analyzable(path: str) -> bool:
    p = path.replace("\\", "/")
    if os.path.splitext(p)[1].lower() not in ALL_EXTENSIONS:
        return False
    return not (SKIP_DIR_RE.search(p) or SKIP_FILE_RE.search(p))


def is_test_path(path: str) -> bool:
    return bool(TEST_PATH_RE.search(path.replace("\\", "/")))


# --------------------------------------------------------------------------------------------------
# Result model
# --------------------------------------------------------------------------------------------------
@dataclass
class Function:
    name: str
    type: str
    line: int
    end: int
    cyclomatic: int = 1
    nesting: int = 0
    params: int = 0
    is_test: bool = False
    has_assert: bool = False
    is_async: bool = False

    @property
    def lines(self) -> int:
        return self.end - self.line + 1


@dataclass
class ClassInfo:
    name: str
    line: int
    end: int
    methods: int = 0


@dataclass
class Finding:
    rule: str
    skill: str
    severity: str
    line: int
    message: str
    snippet: str = ""
    positive: bool = False


@dataclass
class FileAnalysis:
    language: str
    is_test: bool = False
    framework: bool = False
    framework_name: str = ""
    data: bool = False
    functions: list[Function] = field(default_factory=list)
    classes: list[ClassInfo] = field(default_factory=list)
    findings: list[Finding] = field(default_factory=list)
    body_hashes: list[tuple[str, int, str]] = field(default_factory=list)  # (hash, line, name) for duplicates
    style_counts: dict[str, int] = field(default_factory=dict)

    def add(self, rule: str, skill: str, severity: str, line: int, message: str, snippet: str = "", positive: bool = False):
        # One finding per (rule, line) keeps repeated matches on the same line from inflating penalties.
        if any(f.rule == rule and f.line == line for f in self.findings):
            return
        if rule in STYLE_RULES:
            # Style issues are capped per file so a legacy file does not dominate a skill score.
            self.style_counts[rule] = self.style_counts.get(rule, 0) + 1
            if self.style_counts[rule] > STYLE_CAP:
                return
        self.findings.append(Finding(rule, skill, severity, line, message, _trim(snippet), positive))

    def finish(self) -> "FileAnalysis":
        for rule, total in self.style_counts.items():
            if total > STYLE_CAP:
                first = next(f for f in self.findings if f.rule == rule)
                first.message += f" (dosyada toplam {total} kez; ilk {STYLE_CAP} tanesi puana yansıtıldı)"
        return self

    def to_dict(self) -> dict:
        return {
            "language": self.language,
            "is_test": self.is_test,
            "framework": self.framework,
            "framework_name": self.framework_name,
            "data": self.data,
            "functions": [{**asdict(f), "lines": f.lines} for f in self.functions],
            "classes": [asdict(c) for c in self.classes],
            "findings": [asdict(f) for f in self.findings],
        }


def _trim(s: str, n: int = 200) -> str:
    s = re.sub(r"\s+", " ", s or "").strip()
    return s if len(s) <= n else s[:n] + "…"


STYLE_RULES = {"DIP102", "DIP103", "DIP104", "DIP105", "DIP106", "DIP107", "DIP108", "DIP109", "DIP110", "DIP111", "DIP120", "DIP146", "DIP007"}
STYLE_CAP = 3

# Thresholds (same as the C# analyzer)
COMPLEXITY_WARN, COMPLEXITY_MAJOR = 10, 20
LONG_WARN, LONG_MAJOR = 60, 120
MAX_PARAMS, MAX_NESTING = 5, 4
GOD_CLASS_LINES, GOD_CLASS_METHODS = 500, 25

# --------------------------------------------------------------------------------------------------
# Cross-language patterns
# --------------------------------------------------------------------------------------------------
SECRET_NAME = r"(?:password|passwd|pwd|secret|api[_-]?key|apikey|access[_-]?key|private[_-]?key|client[_-]?secret|auth[_-]?token|access[_-]?token|secret[_-]?key|token)"
SECRET_ASSIGN_RE = re.compile(
    r"""(?i)\b([\w.$]*""" + SECRET_NAME + r"""[\w]*)\b["']?\s*(?::\s*[\w<>?\[\]]+\s*)?(?:=|:|=>)\s*(?:@?["'])([^"'\s]{6,})["']""")
KNOWN_KEY_RE = re.compile(
    r"(AKIA[0-9A-Z]{16}|sk-[A-Za-z0-9_-]{24,}|sk_live_[A-Za-z0-9]{16,}|ghp_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|"
    r"xox[baprs]-[A-Za-z0-9-]{10,}|AIza[0-9A-Za-z_-]{35}|-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----)")
SECRET_NAME_EXCLUDE = re.compile(r"(?i)(header|name|type|url|uri|path|field|param|label|prefix|suffix|endpoint|id|placeholder|pattern|regex|format|hint|message|msg|error|text|title|route|column|attr|attribute|event|property|prop|query|policy|scope|mode|length|min|max|key_?name|count|expir\w*|ttl|file|dir|env|var|input|col)$")


def looks_like_secret(name: str, value: str) -> bool:
    if len(value) < 6 or not value.isascii() or re.match(r"(?i)(err|error|msg|message)_", name) or " " in value or "/" in value or PLACEHOLDER_RE.search(value) or SECRET_NAME_EXCLUDE.search(name):
        return False
    if re.fullmatch(r"[\w.-]*(?:_KEY|_TOKEN|_SECRET|_PASSWORD)", value) or re.fullmatch(r"[A-Z0-9_]+", value) and "_" in value:
        return False  # names of env variables / settings keys
    if re.fullmatch(r"[A-Za-z_.-]+", value) and len(value) < 16:
        return False  # plain words such as "password_input", "Authorization"
    return True


PLACEHOLDER_RE = re.compile(r"(?i)(^\$\{|^<|^\{\{|changeme_|your[_-]|example|placeholder|dummy|sample|xxxx|\*\*\*|^test|^fake|^mock|redacted|^env:|^secret$|^password$|^token$)")

SQL_RE = re.compile(r"(?i)\b(select\s+[\w*,\s.()\"`]+?\s+from\s|insert\s+into\s|update\s+[\w.\"`]+\s+set\s|delete\s+from\s)")
SQL_STAR_RE = re.compile(r"(?i)\bselect\s+\*\s+from\b")
SQL_PARAM_RE = re.compile(r"(\?|:\w+|\$\d+|@\w+|%s|%\(\w+\)s)")

WEAK_CRYPTO_RE = re.compile(
    r"""MessageDigest\.getInstance\(\s*"(?:MD5|SHA-?1)"|Cipher\.getInstance\(\s*"(?:DES|RC4|AES/ECB)|"""
    r"""createHash\(\s*['"](?:md5|sha1)['"]|\b(?:md5|sha1)\.(?:New|Sum)\(|\bInsecure\.(?:MD5|SHA1)|\bCC_MD5\(|"""
    r"""DigestUtils\.(?:md5|sha1)\w*\(|\bmd5\.convert\(|\bsha1\.convert\(|(?<![\w.$>])(?:md5|sha1)\(""", re.I)
NON_SECURITY_HASH_RE = re.compile(r"(?i)cache|etag|gravatar|checksum|fingerprint|file_?hash|email_?hash|content_?hash|dedup|bucket|shard")
TLS_OFF_RE = re.compile(
    r"""rejectUnauthorized\s*:\s*false|NODE_TLS_REJECT_UNAUTHORIZED|InsecureSkipVerify\s*:\s*true|ALLOW_ALL_HOSTNAME_VERIFIER|"""
    r"""NoopHostnameVerifier|setHostnameVerifier\s*\(\s*\(?[^)]*\)?\s*->\s*true|badCertificateCallback\s*=.*=>\s*true|"""
    r"""CURLOPT_SSL_VERIFYPEER\s*,\s*(?:false|0)|trustAllCerts|TrustAllCerts|TrustAllManager|verify\s*=\s*False""")
XSS_RE = re.compile(r"\.(?:innerHTML|outerHTML)\s*=(?!=)|dangerouslySetInnerHTML|document\.write\(|v-html\s*=|\[innerHTML\]|bypassSecurityTrust\w+\(")
CLEARTEXT_RE = re.compile(r"""["']http://(?!localhost|127\.0\.0\.1|10\.0\.2\.2|0\.0\.0\.0|\[::1\]|schemas\.|www\.w3\.org|json-schema|xmlns|ns\.adobe|purl\.org|example\.|apache\.org/xml)""")
CORS_ALL_RE = re.compile(
    r"""allow_origins\s*=\s*\[\s*["']\*["']|@CrossOrigin\s*\(\s*(?:origins\s*=\s*)?["']\*["']\s*\)|Access-Control-Allow-Origin["']\s*,\s*["']\*|"""
    r"""\bcors\(\s*\)|AllowAllOrigins|allowedOrigins\(\s*["']\*|\borigin\s*:\s*["']\*["']|CORS_ALLOW_ALL_ORIGINS\s*=\s*True|CORS_ORIGIN_ALLOW_ALL\s*=\s*True""")
EAGER_RE = re.compile(r"select_related\(|prefetch_related\(|joinedload\(|selectinload\(|(?i:join\s+fetch)|@EntityGraph|\.Preload\(|\binclude\s*:\s*\{|\.populate\(")
ASSERT_RE = re.compile(
    r"[Aa]ssert|[Ee]xpect|[Vv]erify|[Ss]hould|require\.\w+|\bt\.(?:Error|Errorf|Fatal|Fatalf|Fail|FailNow)\b|\braises\b|toThrow|\bfail\(")

# Framework / data-access detection per language (file-level -> "Framework" and "DataAccess" opportunity lines).
# First matching framework name wins; the name is reported so the platform can show e.g. "Android 70%, Spring 30%".
_JS_FW = [
    ("React Native", r"""['"]react-native['"]"""), ("Next.js", r"""from\s+['"]next[/'"]"""), ("React", r"""from\s+['"]react(?:-dom)?['"]"""),
    ("Angular", r"""from\s+['"]@angular/"""), ("Vue", r"""from\s+['"]vue['"]|defineComponent\("""), ("NestJS", r"""from\s+['"]@nestjs/"""),
    ("Express", r"""(?:from\s+|require\(\s*)['"]express['"]"""), ("Svelte", r"""from\s+['"]svelte"""),
    ("Node.js", r"""(?:from\s+|require\(\s*)['"](?:koa|fastify|@hapi/hapi|http)['"]"""),
]
FRAMEWORKS: dict[str, list[tuple[str, re.Pattern]]] = {
    "Java": [("Android", re.compile(r"import\s+androidx?\.|extends\s+\w*(?:Activity|Fragment)\b")),
             ("Spring", re.compile(r"org\.springframework|@(?:Rest)?Controller\b|@Service\b|@Component\b")),
             ("Jakarta EE", re.compile(r"jakarta\.(?:ws|servlet)|javax\.(?:ws|servlet)")), ("Quarkus/Micronaut", re.compile(r"io\.(?:micronaut|quarkus)"))],
    "Kotlin": [("Android", re.compile(r"import\s+androidx?\.|:\s*\w*(?:Activity|Fragment)\s*\(|@Composable")),
               ("Spring", re.compile(r"org\.springframework|@(?:Rest)?Controller\b|@Service\b")), ("Ktor", re.compile(r"io\.ktor"))],
    "Python": [("Django", re.compile(r"^\s*(?:from|import)\s+(?:django|rest_framework)\b", re.M)),
               ("FastAPI", re.compile(r"^\s*(?:from|import)\s+(?:fastapi|starlette)\b", re.M)),
               ("Flask", re.compile(r"^\s*(?:from|import)\s+flask\b", re.M)),
               ("Python web", re.compile(r"^\s*(?:from|import)\s+(?:tornado|aiohttp|pyramid|celery|sanic|litestar)\b", re.M))],
    "JavaScript": [(n, re.compile(p)) for n, p in _JS_FW],
    "TypeScript": [(n, re.compile(p)) for n, p in _JS_FW],
    "Go": [("Go web", re.compile(r"\"net/http\"|github\.com/(?:gin-gonic|labstack/echo|gofiber|go-chi|gorilla/mux)"))],
    "Swift": [("SwiftUI/UIKit", re.compile(r"import\s+(?:SwiftUI|UIKit|AppKit)\b")), ("Vapor", re.compile(r"import\s+Vapor\b"))],
    "Dart": [("Flutter", re.compile(r"package:flutter/"))],
    "PHP": [("Laravel", re.compile(r"Illuminate\\|namespace\s+App\\Http")), ("Symfony", re.compile(r"Symfony\\")),
            ("PHP MVC", re.compile(r"extends\s+Controller\b"))],
}


def detect_framework(lang: str, src: str) -> str:
    for name, rx in FRAMEWORKS.get(lang, []):
        if rx.search(src):
            return name
    return ""


DATA_RE: dict[str, re.Pattern] = {
    "Java": re.compile(r"java\.sql|javax\.persistence|jakarta\.persistence|JpaRepository|CrudRepository|JdbcTemplate|EntityManager|androidx\.room|@Dao\b|SQLiteDatabase|org\.hibernate|MongoRepository|org\.jooq"),
    "Kotlin": re.compile(r"java\.sql|javax\.persistence|jakarta\.persistence|JpaRepository|CrudRepository|JdbcTemplate|EntityManager|androidx\.room|@Dao\b|SQLiteDatabase|org\.jetbrains\.exposed|MongoRepository"),
    "Python": re.compile(r"^\s*(?:from|import)\s+(?:sqlalchemy|django\.db|psycopg2?|sqlite3|pymongo|peewee|tortoise|asyncpg|pymysql|MySQLdb|motor|sqlmodel|databases)\b|\.objects\.|\bsession\.(?:query|execute)\(|\bcursor\(\)", re.M),
    "JavaScript": re.compile(r"""(?:from\s+|require\(\s*)['"](?:sequelize|typeorm|@prisma/client|mongoose|knex|pg|mysql2?|sqlite3|mongodb|drizzle-orm|better-sqlite3)['"/]"""),
    "TypeScript": re.compile(r"""(?:from\s+|require\(\s*)['"](?:sequelize|typeorm|@prisma/client|mongoose|knex|pg|mysql2?|sqlite3|mongodb|drizzle-orm|better-sqlite3)['"/]"""),
    "Go": re.compile(r"\"database/sql\"|gorm\.io|go\.mongodb\.org|jmoiron/sqlx|jackc/pgx"),
    "Swift": re.compile(r"import\s+(?:CoreData|SQLite|GRDB|RealmSwift)\b"),
    "Dart": re.compile(r"package:(?:sqflite|drift|hive|isar|floor|cloud_firestore)"),
    "PHP": re.compile(r"\bPDO\b|mysqli|Illuminate\\Database|\bDB::|extends\s+Model\b"),
}

# --------------------------------------------------------------------------------------------------
# Public API
# --------------------------------------------------------------------------------------------------

def analyze_file(path: str, content: str, is_test: Optional[bool] = None) -> Optional[FileAnalysis]:
    lang = language_of(path)
    if lang is None or lang == "C#":
        return None
    if len(content) > 3000 and content.count("\n") < len(content) / 400:
        return None  # minified / generated bundle
    test = is_test_path(path) if is_test is None else is_test
    if lang == "Python":
        return PythonAnalyzer(path, content, test).run().finish()
    return BraceAnalyzer(path, content, lang, test).run().finish()


def analyze_files(files: Iterable[tuple[str, str, bool]]) -> dict[str, dict]:
    """Analyses (path, content, is_test) tuples; also reports structurally duplicated functions across files."""
    results: dict[str, FileAnalysis] = {}
    budget = float(os.environ.get("DIP_ANALYSIS_BUDGET_SECONDS", "600"))
    started = time.monotonic()
    for path, content, is_test in files:
        if time.monotonic() - started > budget:  # pragma: no cover - protects against hostile repositories
            break
        try:
            fa = analyze_file(path, content, is_test)
        except (RecursionError, ValueError, MemoryError):  # pragma: no cover - pathological inputs
            fa = None
        if fa is not None:
            results[path] = fa
    _report_duplicates(results)
    return {p: fa.to_dict() for p, fa in results.items()}


def _report_duplicates(results: dict[str, FileAnalysis]) -> None:
    groups: dict[str, list[tuple[str, int, str]]] = {}
    for path, fa in results.items():
        if fa.is_test:
            continue
        for h, line, name in fa.body_hashes:
            groups.setdefault(h, []).append((path, line, name))
    for items in groups.values():
        if len(items) < 2:
            continue
        for i, (path, line, name) in enumerate(items):
            op, ol, on = items[1 if i == 0 else 0]
            results[path].add("DIP005", "CodeQuality", "Minor", line,
                              f"'{name}' gövdesi {op}:{ol} ('{on}') ile yapısal olarak aynı ({len(items)} kopya).", name)


# --------------------------------------------------------------------------------------------------
# Brace languages
# --------------------------------------------------------------------------------------------------
KEYWORDS = {
    "if", "for", "while", "switch", "catch", "synchronized", "return", "new", "else", "do", "try", "super", "this",
    "throw", "case", "assert", "when", "guard", "defer", "go", "select", "foreach", "elseif", "match", "with",
    "function", "fun", "func", "await", "yield", "typeof", "instanceof", "delete", "in", "is", "as", "sizeof",
    "import", "package", "using", "sealed", "lock", "until", "repeat", "print", "echo", "require", "include", "list", "array", "isset", "empty", "unset",
}
# Words that can never be the name of a declared function (control flow / declaration keywords).
NAME_EXCLUDE = {"if", "for", "while", "switch", "catch", "synchronized", "return", "new", "else", "do", "try", "throw", "case",
                "when", "guard", "foreach", "elseif", "function", "fun", "func", "await", "yield", "typeof", "instanceof",
                "delete", "sizeof", "import", "package", "using", "lock", "isset", "unset", "super", "this", "assert", "defer", "go"}
NOT_BEFORE_NAME = {"return", "new", "throw", "else", "case", "await", "yield", "delete", "typeof", "instanceof", "in",
                   "is", "as", "goto", "package", "import", "echo", "print", "not", "and", "or"}
DECISION_RE = re.compile(r"\b(?:if|for|while|case|catch|when|guard|foreach|elseif|elif)\b|&&|\|\||\?\?|\?:")
CONTROL_RE = re.compile(r"\b(?:if|for|while|switch|try|catch|else|when|do|foreach|guard|select|finally)\b")

FUNC_PATTERNS: dict[str, list[re.Pattern]] = {
    # Quantifiers are bounded and never cross a line (except the annotation/modifier prefix) so crafted input
    # (e.g. thousands of '<') cannot cause catastrophic backtracking (ReDoS).
    "Java": [re.compile(r"(?:^|(?<=[\s;{}]))(?:@\w+(?:\([^()\n]{0,200}\))?\s+){0,10}(?:(?:public|private|protected|static|final|abstract|synchronized|native|default|strictfp)[ \t]+){0,8}(?:<[^<>\n]{0,120}>[ \t]+)?[\w\[\]?,.]{1,120}(?:<[^;{}()\n]{0,160}>)?(?:\[\])*[ \t]+([A-Za-z_]\w*)[ \t]*\(", re.M),
             re.compile(r"(?:^|(?<=[\s;{}]))(?:public|private|protected)\s+([A-Z]\w*)\s*\(", re.M)],
    "Dart": [re.compile(r"(?:^|(?<=[\s;{}]))(?:(?:static|final|external|factory|@\w+)[ \t]+){0,6}[\w\[\]?,.]{1,120}(?:<[^;{}()\n]{0,160}>)?\??[ \t]+([A-Za-z_]\w*)[ \t]*\(", re.M)],
    "Kotlin": [re.compile(r"\bfun[ \t]+(?:<[^>\n]{0,120}>[ \t]*)?(?:[\w.<>?, ]{1,120}\.)?(`[^`\n]{1,120}`|[A-Za-z_]\w*)[ \t]*\(")],
    "Swift": [re.compile(r"\bfunc[ \t]+([A-Za-z_]\w*)[ \t]*(?:<[^>\n]{0,160}>)?[ \t]*\("), re.compile(r"(?:^|(?<=\s))(init)\??\s*\(", re.M)],
    "Go": [re.compile(r"\bfunc[ \t]*(?:\([^)\n]{0,200}\)[ \t]*)?([A-Za-z_]\w*)[ \t]*(?:\[[^\]\n]{0,160}\])?[ \t]*\(")],
    "PHP": [re.compile(r"\bfunction\s+&?([A-Za-z_]\w*)\s*\(")],
    "JavaScript": [
        re.compile(r"\bfunction\s*\*?\s*([A-Za-z_$][\w$]*)\s*\("),
        re.compile(r"^[ \t]*(?:(?:export|default|public|private|protected|static|async|readonly|override|abstract|get|set)[ \t]+){0,6}\*?([A-Za-z_$][\w$]*)[ \t]*(?:<[^>()\n]{0,160}>)?[ \t]*\(", re.M),
        re.compile(r"\b(?:const|let|var)[ \t]+([A-Za-z_$][\w$]*)[ \t]*(?::[^=;\n]{0,160})?=[ \t]*(?:async[ \t]*)?(?:function[ \t]*)?\("),
        re.compile(r"^[ \t]*(?:(?:public|private|protected|static|readonly)[ \t]+){0,5}([A-Za-z_$][\w$]*)[ \t]*(?::[^=;\n]{0,160})?=[ \t]*(?:async[ \t]*)?\(", re.M),
    ],
}
FUNC_PATTERNS["TypeScript"] = FUNC_PATTERNS["JavaScript"]
CLASS_RE = re.compile(r"\b(?:class|interface|enum|object|struct|record|trait|protocol|extension|mixin)\s+(?!class\b|interface\b|struct\b|func\b|fun\b|var\b|let\b|val\b|def\b)([A-Za-z_]\w*)")
GO_TYPE_RE = re.compile(r"\btype\s+([A-Za-z_]\w*)\s+(?:struct|interface)\b")
JS_TEST_RE = re.compile(r"\b(?:it|test|testWidgets|scenario)(?:\.(?:only|skip|each\([^)]*\)))?\s*\(\s*(['\"`])")
LOOP_RE = re.compile(r"\b(?:for|while|foreach)\b|\.(?:forEach|forEachIndexed|each|map)\s*[({]|\brepeat\s*\(")

DB_CALL_RE: dict[str, re.Pattern] = {
    "java": re.compile(r"\b\w*(?:[Rr]epository|[Rr]epo|[Dd]ao|entityManager|jdbcTemplate|[Ss]ession|database)\w*(?:\(\))?\s*\.\s*\w+\s*\(|\.(?:executeQuery|executeUpdate|rawQuery|createQuery|createNativeQuery|prepareStatement)\s*\("),
    "js": re.compile(r"\b\w*(?:db|Db|DB|[Rr]epository|[Rr]epo|prisma|knex|pool|[Cc]onnection|[Cc]ollection|sequelize|[Mm]odel)\w*\s*\.\s*(?:find\w*|query|execute|insert\w*|update\w*|delete\w*|create\w*|save|select\w*|count|aggregate|upsert|destroy)\s*\(|\b[A-Z]\w*\.(?:find\w*|create|update\w*|destroy|count|aggregate)\s*\("),
    "go": re.compile(r"\b(?:db|tx|conn|DB|gormDB|pool)\s*\.\s*(?:Query|QueryRow|QueryContext|Exec|ExecContext|Find|First|Where|Create|Save|Take)\w*\s*\("),
    "other": re.compile(r"\b\w*(?:db|DB|[Rr]epository|[Dd]ao|database)\w*\s*\.\s*\w+\s*\("),
}


def _mask(src: str, lang: str) -> str:
    """Replaces comment characters with spaces and string contents with 'S' (quotes kept). Newlines are preserved."""
    out = list(src)
    i, n = 0, len(src)
    hash_comments = lang == "PHP"
    while i < n:
        c = src[i]
        two = src[i:i + 2]
        if two == "//" or (hash_comments and c == "#" and src[i:i + 2] != "#["):
            j = src.find("\n", i)
            j = n if j < 0 else j
            for k in range(i, j):
                out[k] = " "
            i = j
            continue
        if two == "/*":
            j = src.find("*/", i + 2)
            j = n if j < 0 else j + 2
            for k in range(i, j):
                if src[k] != "\n":
                    out[k] = " "
            i = j
            continue
        if src[i:i + 3] in ('"""', "'''"):
            q = src[i:i + 3]
            j = src.find(q, i + 3)
            j = n if j < 0 else j
            for k in range(i + 3, j):
                if src[k] != "\n":
                    out[k] = "S"
            i = j + 3
            continue
        if c in "\"'`":
            # Rust/Kotlin/Java char literals and apostrophes are handled the same way; stop at newline for ' and ".
            j = i + 1
            while j < n:
                ch = src[j]
                if ch == "\\" and c != "`" or (ch == "\\" and c == "`"):
                    j += 2
                    continue
                if ch == c:
                    break
                if ch == "\n" and c != "`":
                    break
                j += 1
            for k in range(i + 1, min(j, n)):
                if src[k] != "\n":
                    out[k] = "S"
            i = j + 1
            continue
        i += 1
    return "".join(out)


@functools.lru_cache(maxsize=16)
def _pair_table(text: str, open_ch: str, close_ch: str) -> dict[int, int]:
    """Index of the matching close bracket for every open bracket, computed once per text (O(n))."""
    table: dict[int, int] = {}
    stack: list[int] = []
    for k, ch in enumerate(text):
        if ch == open_ch:
            stack.append(k)
        elif ch == close_ch and stack:
            table[stack.pop()] = k
    return table


def _match_brace(text: str, open_idx: int, open_ch: str = "{", close_ch: str = "}") -> int:
    """Matching close bracket (or the end of the text when unbalanced). Linear overall, so unbalanced input cannot
    make repeated lookups quadratic."""
    if 0 <= open_idx < len(text) and text[open_idx] == open_ch:
        return _pair_table(text, open_ch, close_ch).get(open_idx, len(text) - 1)
    depth = 0
    for k in range(open_idx, len(text)):
        ch = text[k]
        if ch == open_ch:
            depth += 1
        elif ch == close_ch:
            depth -= 1
            if depth == 0:
                return k
    return len(text) - 1


def _split_top(params: str) -> list[str]:
    parts, depth, cur = [], 0, []
    for ch in params:
        if ch in "([{<":
            depth += 1
        elif ch in ")]}>":
            depth -= 1
        if ch == "," and depth == 0:
            parts.append("".join(cur))
            cur = []
        else:
            cur.append(ch)
    parts.append("".join(cur))
    return [p for p in (x.strip() for x in parts) if p]


class BraceAnalyzer:
    def __init__(self, path: str, content: str, lang: str, is_test: bool):
        self.path = path
        self.src = content.replace("\r\n", "\n").replace("\r", "\n")
        self.lang = lang
        self.code = _mask(self.src, lang)
        self.lines = self.src.split("\n")
        self.code_lines = self.code.split("\n")
        self._line_starts = [0]
        for m in re.finditer("\n", self.src):
            self._line_starts.append(m.end())
        is_test = is_test or self._content_is_test()
        fw = detect_framework(lang, self.src)
        self.fa = FileAnalysis(language=lang, is_test=is_test, framework=bool(fw), framework_name=fw,
                               data=bool(DATA_RE[lang].search(self.src)))
        self.loops: list[tuple[int, int, str]] = []
        self.ext = os.path.splitext(path)[1].lower()

    # ---- helpers -----------------------------------------------------------------------------
    def line_of(self, idx: int) -> int:
        lo, hi = 0, len(self._line_starts) - 1
        while lo < hi:
            mid = (lo + hi + 1) // 2
            if self._line_starts[mid] <= idx:
                lo = mid
            else:
                hi = mid - 1
        return lo + 1

    def snippet(self, line: int) -> str:
        return self.lines[line - 1] if 0 < line <= len(self.lines) else ""

    def in_code(self, idx: int) -> bool:
        """True when the original character at idx is code or string content (not a comment)."""
        return idx < len(self.code) and (self.code[idx] != " " or self.src[idx].isspace())

    def in_string(self, idx: int) -> bool:
        return idx < len(self.code) and self.code[idx] == "S"

    def in_loop(self, idx: int) -> bool:
        return any(s <= idx <= e for s, e, _ in self.loops)

    def add(self, rule, skill, sev, idx_or_line, message, positive=False, is_line=False):
        line = idx_or_line if is_line else self.line_of(idx_or_line)
        self.fa.add(rule, skill, sev, line, message, self.snippet(line), positive)

    def _content_is_test(self) -> bool:
        if self.lang in ("Java", "Kotlin"):
            return bool(re.search(r"@Test\b|org\.junit|kotlin\.test|io\.kotest|org\.testng", self.src))
        if self.lang in ("JavaScript", "TypeScript"):
            return bool(re.search(r"""from\s+['"](?:vitest|@jest/globals|mocha|chai|@testing-library/[\w-]+)['"]""", self.src)) or (
                bool(re.search(r"\bdescribe\s*\(", self.src)) and bool(JS_TEST_RE.search(self.src)))
        if self.lang == "Go":
            return bool(re.search(r"\*testing\.T\b", self.src))
        if self.lang == "Swift":
            return "XCTestCase" in self.src or "import XCTest" in self.src
        if self.lang == "Dart":
            return bool(re.search(r"package:(?:flutter_)?test/", self.src))
        if self.lang == "PHP":
            return "PHPUnit" in self.src
        return False

    # ---- run ---------------------------------------------------------------------------------
    def run(self) -> FileAnalysis:
        self._find_loops()
        self._find_functions()
        self._find_classes()
        if self.fa.is_test:
            self._find_js_tests()
        self._rules_common()
        lang_rules = {
            "Java": self._rules_jvm, "Kotlin": self._rules_jvm, "JavaScript": self._rules_js, "TypeScript": self._rules_js,
            "Go": self._rules_go, "Swift": self._rules_swift, "Dart": self._rules_dart, "PHP": self._rules_php,
        }
        lang_rules[self.lang]()
        self._function_rules()
        return self.fa

    # ---- structure ---------------------------------------------------------------------------
    def _find_loops(self):
        code = self.code
        for m in LOOP_RE.finditer(code):
            i = m.end()
            # skip "for (...)" header
            j = i
            while j < len(code) and code[j] in " \t":
                j += 1
            if j < len(code) and code[j] == "(" and not m.group(0).endswith("("):
                j = _match_brace(code, j, "(", ")") + 1
            elif m.group(0).endswith("("):
                j = m.end() - 1
            # find body start: first '{' before ';' (or newline when no paren header)
            k = j
            limit = min(len(code), j + 400)
            body = -1
            depth = 0
            while k < limit:
                ch = code[k]
                if ch in "([":
                    depth += 1
                elif ch in ")]":
                    depth -= 1
                    if depth < 0:
                        break
                elif ch == "{":
                    body = k
                    break
                elif ch == ";" and depth <= 0:
                    break
                k += 1
            kind = re.sub(r"[^A-Za-z]", "", m.group(0))
            if body >= 0:
                self.loops.append((body, _match_brace(code, body), kind))
            else:
                end = code.find("\n", j)
                self.loops.append((j, len(code) if end < 0 else end, kind))

    def _body_after_params(self, open_paren: int) -> tuple[int, int, str, bool]:
        """Returns (body_open, body_close, params, is_async) or (-1, -1, params, async) when there is no block body."""
        code = self.code
        close = _match_brace(code, open_paren, "(", ")")
        params = code[open_paren + 1:close]
        k = close + 1
        limit = min(len(code), k + 250)
        depth = 0
        while k < limit:
            ch = code[k]
            if ch in "(<[":
                depth += 1
            elif ch in ")>]":
                depth -= 1
            elif ch == "{" and depth <= 0:
                header_tail = code[close + 1:k]
                return k, _match_brace(code, k), params, bool(re.search(r"\basync\b|\bsuspend\b", header_tail))
            elif ch == ";" and depth <= 0:
                break
            elif ch == "=" and depth <= 0 and code[k + 1:k + 2] not in (">", "=") and self.lang in ("Kotlin", "Dart"):
                end = self._expression_end(k + 1)
                return k, end, params, bool(re.search(r"\basync\b|\bsuspend\b", code[close + 1:k]))
            elif ch == "\n" and depth <= 0:
                tail = code[close + 1:k].strip()
                nxt = code[k + 1:k + 200].lstrip()
                if not (nxt.startswith("{") or tail.endswith((",", ":", "(", "=>", "->", "|", "&", ".", "<"))
                        or re.match(r"(?:throws|where|async|:|->|=>|extends|implements|with|rethrows)\b", nxt)):
                    break
            k += 1
        return -1, -1, params, False

    def _expression_end(self, start: int) -> int:
        """End of an expression body ('= expr'): the first newline at bracket depth 0 that does not continue the expression."""
        code = self.code
        depth = 0
        k = start
        while k < len(code) and code[k] in " \t\n":
            k += 1
        while k < len(code):
            ch = code[k]
            if ch in "([{":
                depth += 1
            elif ch in ")]}":
                depth -= 1
                if depth < 0:
                    return k - 1
            elif ch in ";" and depth == 0:
                return k
            elif ch == "\n" and depth == 0:
                line = code[code.rfind("\n", 0, k) + 1:k].rstrip()
                nxt = code[k + 1:k + 120].lstrip()
                if not (line.endswith(("=", "+", "-", "*", "/", "&&", "||", "?:", ",", "(", ".", "->", "=>")) or nxt.startswith((".", "?.", "?:", "&&", "||", "+", "-", ")"))):
                    return k
            k += 1
        return len(code) - 1

    def _find_functions(self):
        seen: set[int] = set()
        for rx in FUNC_PATTERNS[self.lang]:
            for m in rx.finditer(self.code):
                name = self.src[m.start(1):m.end(1)] if m.group(1) else "anonymous"
                name = name.strip("`")
                if name in NAME_EXCLUDE:
                    continue
                open_paren = self.code.find("(", m.start(1) if m.group(1) else m.start())
                if open_paren < 0 or open_paren in seen:
                    continue
                prefix = self.code[max(0, m.start(1) - 40):m.start(1)].split()
                if prefix and prefix[-1] in NOT_BEFORE_NAME:
                    continue
                b0, b1, params, is_async = self._body_after_params(open_paren)
                if b0 < 0:
                    continue
                # JS/TS arrow: require '=>' between params and body for the variable patterns
                header = self.code[m.start():b0]
                if self.lang in ("JavaScript", "TypeScript") and re.match(r"\s*(?:const|let|var)\b", header) and "=>" not in header and "function" not in header:
                    continue
                seen.add(open_paren)
                is_async = is_async or bool(re.search(r"\basync\b|\bsuspend\b", self.code[max(0, m.start() - 30):b0]))
                fn = self._make_function(name, m.start(1) if m.group(1) else m.start(), b0, b1, params, is_async)
                self.fa.functions.append(fn)
        self.fa.functions.sort(key=lambda f: f.line)

    def _make_function(self, name, name_idx, b0, b1, params, is_async) -> Function:
        body = self.code[b0:b1 + 1]
        line = self.line_of(name_idx)
        end = self.line_of(b1)
        cc = 1 + len(DECISION_RE.findall(body))
        nesting = self._nesting(b0, b1)
        pcount = len([p for p in _split_top(params) if p not in ("self", "this") and not p.startswith("$this")])
        fn = Function(name=name, type=self._enclosing_class(name_idx), line=line, end=end, cyclomatic=cc, nesting=nesting,
                      params=pcount, is_async=is_async)
        # test methods
        head = "\n".join(self.code_lines[max(0, line - 4):line])
        if self.fa.is_test and (
                re.search(r"@(?:Test|ParameterizedTest|RepeatedTest|TestFactory)\b", head)
                or (self.lang == "Go" and name.startswith(("Test", "Benchmark")))
                or (self.lang in ("Swift", "PHP") and name.startswith("test"))
                or (self.lang == "Kotlin" and self.src[name_idx:name_idx + 1] == "`")):
            fn.is_test = True
            fn.has_assert = bool(ASSERT_RE.search(body))
        # duplicate detection hash
        if not self.fa.is_test and end - line >= 6:
            norm = re.sub(r"\b[A-Za-z_$][\w$]*\b", lambda t: t.group(0) if t.group(0) in KEYWORDS else "I", body)
            norm = re.sub(r"\bS+\b|\d+", "L", norm)
            norm = re.sub(r"\s+", "", norm)
            if len(norm) >= 120:
                self.fa.body_hashes.append((hashlib.sha1(norm.encode()).hexdigest(), line, name))
        return fn

    def _nesting(self, b0: int, b1: int) -> int:
        stack: list[bool] = []
        best = 0
        last_break = b0
        code = self.code
        for k in range(b0 + 1, b1):
            ch = code[k]
            if ch == "{":
                seg = code[last_break:k]
                stack.append(bool(CONTROL_RE.search(seg)))
                best = max(best, sum(stack))
                last_break = k + 1
            elif ch == "}":
                if stack:
                    stack.pop()
                last_break = k + 1
            elif ch == ";":
                last_break = k + 1
        return best

    def _enclosing_class(self, idx: int) -> str:
        best = ""
        for m in CLASS_RE.finditer(self.code, 0, idx):
            best = m.group(1)
        return best or os.path.splitext(os.path.basename(self.path))[0]

    def _find_classes(self):
        pattern = GO_TYPE_RE if self.lang == "Go" else CLASS_RE
        for m in pattern.finditer(self.code):
            name = m.group(1)
            brace = -1
            k = m.end()
            depth = 0
            while k < min(len(self.code), m.end() + 600):
                ch = self.code[k]
                if ch in "(<":
                    depth += 1
                elif ch in ")>":
                    depth -= 1
                elif ch == "{" and depth <= 0:
                    brace = k
                    break
                elif ch in ";" or (ch == "\n" and self.lang == "Kotlin" and depth <= 0 and not self.code[m.end():k].strip().endswith((",", ":", "(")) and "{" not in self.code[k:k + 3] and self.code[k + 1:k + 2].strip()):
                    break
                k += 1
            line = self.line_of(m.start())
            if brace < 0:
                self.fa.classes.append(ClassInfo(name, line, line, 0))
                continue
            close = _match_brace(self.code, brace)
            end = self.line_of(close)
            methods = sum(1 for f in self.fa.functions if line <= f.line <= end)
            self.fa.classes.append(ClassInfo(name, line, end, methods))
            if name[:1].islower() and self.lang not in ("Go",):
                self.add("DIP007", "CodeQuality", "Info", m.start(1), f"Tip adı PascalCase değil: '{name}'.")
            if not self.fa.is_test and (end - line + 1 > GOD_CLASS_LINES or methods > GOD_CLASS_METHODS):
                self.add("DIP033", "Architecture", "Major", m.start(1), f"'{name}' {end - line + 1} satır ve {methods} metot içeriyor.")

    def _find_js_tests(self):
        if self.lang not in ("JavaScript", "TypeScript", "Dart"):
            return
        for m in JS_TEST_RE.finditer(self.src):
            if not self.in_code(m.start()):
                continue
            am = re.compile(r"=>\s*\{|\bfunction\s*\w*\s*\([^)]*\)\s*\{|\)\s*(?:async\s*)?\{").search(self.code, m.end(), m.end() + 400)
            if not am:
                continue
            brace = am.end() - 1
            close = _match_brace(self.code, brace)
            body = self.code[brace:close + 1]
            title_end = self.src.find(m.group(1), m.end())
            title = self.src[m.end():title_end] if title_end > 0 else "test"
            line = self.line_of(m.start())
            fn = Function(name=_trim(title, 80), type="test", line=line, end=self.line_of(close),
                          cyclomatic=1, is_test=True, has_assert=bool(ASSERT_RE.search(body)))
            self.fa.functions.append(fn)

    # ---- metric rules --------------------------------------------------------------------------
    def _function_rules(self):
        for fn in self.fa.functions:
            if fn.is_test:
                if fn.has_assert:
                    self.add("DIP071", "Testing", "Info", fn.line, f"Test '{fn.name}' davranışı assertion ile doğruluyor.", True, True)
                else:
                    self.add("DIP070", "Testing", "Minor", fn.line, f"Test '{fn.name}' hiçbir assertion içermiyor.", False, True)
                continue
            if self.fa.is_test:
                continue
            q = f"{fn.type}.{fn.name}" if fn.type else fn.name
            if fn.cyclomatic > COMPLEXITY_WARN:
                self.add("DIP001", "CodeQuality", "Major" if fn.cyclomatic > COMPLEXITY_MAJOR else "Minor", fn.line,
                         f"'{q}' cyclomatic complexity = {fn.cyclomatic} (eşik {COMPLEXITY_WARN}).", False, True)
            # UI components (JSX / Compose / Flutter build) carry markup, so they get a larger budget.
            ui = (self.ext in (".jsx", ".tsx") and fn.name[:1].isupper()) or \
                 (self.lang == "Dart" and (fn.name == "build" or re.match(r"\s*(?:List<)?Widget\b", self.lines[fn.line - 1]))) or \
                 (self.lang == "Kotlin" and "@Composable" in "\n".join(self.code_lines[max(0, fn.line - 3):fn.line]))
            warn, major = (LONG_WARN * 5 // 2, LONG_MAJOR * 5 // 2) if ui else (LONG_WARN, LONG_MAJOR)
            if fn.lines > warn:
                self.add("DIP002", "CodeQuality", "Major" if fn.lines > major else "Minor", fn.line,
                         f"'{q}' {fn.lines} satır (eşik {warn}).", False, True)
            if fn.params > MAX_PARAMS and not (self.lang == "Dart" and fn.name[:1].isupper()):
                self.add("DIP003", "CodeQuality", "Minor", fn.line, f"'{q}' {fn.params} parametre alıyor (eşik {MAX_PARAMS}).", False, True)
            if fn.nesting > MAX_NESTING:
                self.add("DIP004", "CodeQuality", "Minor", fn.line, f"'{q}' iç içe blok derinliği {fn.nesting} (eşik {MAX_NESTING}).", False, True)

    # ---- rules shared by all brace languages ------------------------------------------------------
    def _rules_common(self):
        src, code, test = self.src, self.code, self.fa.is_test
        if not test:
            # secrets
            for m in SECRET_ASSIGN_RE.finditer(src):
                value = m.group(2)
                if not self.in_code(m.start()) or not looks_like_secret(m.group(1), value):
                    continue
                if re.search(r"(?i)(getenv|environ|process\.env|System\.getenv|BuildConfig\.|config\(|\$_ENV|dotenv)", self.snippet(self.line_of(m.start()))):
                    continue
                self.add("DIP050", "Security", "Critical", m.start(), f"'{m.group(1)}' değişkenine koda gömülü gizli değer atanmış.")
            for m in KNOWN_KEY_RE.finditer(src):
                if self.in_code(m.start()):
                    self.add("DIP050", "Security", "Critical", m.start(), "Koda gömülü erişim anahtarı / özel anahtar bulundu.")
            for m in CLEARTEXT_RE.finditer(src):
                if self.in_string(m.start() + 1):
                    self.add("DIP146", "Security", "Minor", m.start(), "Şifrelenmemiş HTTP adresi kullanılıyor.")
            for m in CORS_ALL_RE.finditer(src):
                if self.in_code(m.start()):
                    self.add("DIP148", "Security", "Minor", m.start(), "CORS tüm kaynaklara (*) açık.")
        for m in WEAK_CRYPTO_RE.finditer(src):
            if self.in_code(m.start()) and not self.in_string(m.start()) and not NON_SECURITY_HASH_RE.search(self.snippet(self.line_of(m.start()))):
                self.add("DIP051", "Security", "Major", m.start(), "Zayıf kriptografik algoritma (MD5 / SHA-1 / DES / ECB).")
        for m in TLS_OFF_RE.finditer(src):
            if self.in_code(m.start()) and not test:
                self.add("DIP143", "Security", "Major", m.start(), "TLS/SSL sertifika doğrulaması devre dışı bırakılmış.")
        for m in XSS_RE.finditer(code):
            line = self.line_of(m.start())
            rhs = self.code_lines[line - 1][self.code_lines[line - 1].find("=") + 1:] if "innerHTML" in m.group(0) or "outerHTML" in m.group(0) else "x"
            if re.fullmatch(r"\s*[\"'`]S*[\"'`]\s*;?\s*", rhs):
                continue
            self.add("DIP144", "Security", "Major", m.start(), "Doğrulanmamış içerik HTML olarak basılıyor (XSS riski).")
        for m in re.finditer(r"\beval\s*\(|\bnew\s+Function\s*\(", code):
            self.add("DIP140", "Security", "Critical", m.start(), "eval / dinamik kod çalıştırma kullanılıyor.")
        self._sql_rules()
        # empty catch
        for m in re.finditer(r"\bcatch\b\s*(\([^)]*\))?\s*\{\s*\}", code):
            if re.search(r"//|/\*", src[m.start():m.end()]):
                continue  # documented, intentional no-op
            self.add("DIP010", "Language", "Major", m.start(), "Boş catch bloğu: hata sessizce yutuluyor.")
        for m in re.finditer(r"\.catch\(\s*\(?[^()]*\)?\s*=>\s*\{\s*\}\s*\)", code):
            self.add("DIP010", "Language", "Major", m.start(), "Boş .catch(): Promise hatası sessizce yutuluyor.")
        # loops: DB calls, string concatenation, await
        db_rx = DB_CALL_RE["java" if self.lang in ("Java", "Kotlin") else "js" if self.lang in ("JavaScript", "TypeScript") else
                           "go" if self.lang == "Go" else "other"]
        if not test:
            for s, e, kind in self.loops:
                seg = code[s:e + 1]
                for m in db_rx.finditer(seg):
                    self.add("DIP041", "DataAccess", "Major", s + m.start(), "Döngü içinde veritabanı çağrısı (N+1).")
                    break
                for m in re.finditer(r"\+=\s*[\"'`]|\+=\s*[\w.()]+\s*\+\s*[\"'`]|\b(\w+)\s*=\s*\1\s*\+[^\n;]*[\"'`]", seg):
                    self.add("DIP061", "Performance", "Minor", s + m.start(), "Döngü içinde string birleştirme.")
                    break
                if self.lang in ("JavaScript", "TypeScript", "Dart") and kind in ("for", "while"):
                    head = code[max(0, s - 80):s]
                    am = re.search(r"\bawait\b", seg)
                    if am and not re.search(r"for\s+await", head):
                        self.add("DIP160", "Performance", "Minor", s + am.start(), "Döngü içinde sıralı await: bağımsız işler paralel çalıştırılabilir (Promise.all / Future.wait).")
        for m in EAGER_RE.finditer(src):
            if self.in_code(m.start()):
                self.add("DIP172", "DataAccess", "Info", m.start(), "İlişkili veri tek sorguda yükleniyor (N+1 önlemi).", True)

    def _sql_rules(self):
        src, code = self.src, self.code
        concat = re.compile(r"[\"'`]\s*\+\s*[\w(]|[\w)\]]\s*\+\s*[\"'`]" if self.lang != "PHP" else r"[\"']\s*\.\s*\$|\$\w+\s*\.\s*[\"']")
        interp = {"JavaScript": r"\$\{", "TypeScript": r"\$\{", "Kotlin": r"\$\{?\w", "Dart": r"\$\{?\w", "Swift": r"\\\(",
                  "PHP": r"\$\w|\{\$", "Go": r"^$", "Java": r"^$"}[self.lang]
        for m in SQL_RE.finditer(src):
            if not self.in_string(m.start()):
                continue
            line = self.line_of(m.start())
            text = self.lines[line - 1]
            ctext = self.code_lines[line - 1]
            nxt = self.code_lines[line] if line < len(self.code_lines) else ""
            dynamic = bool(re.search(concat.pattern, ctext) or re.search(r"^\s*\+\s*\w", nxt) or re.search(interp, self._string_at(m.start()))
                           or re.search(r"String\.format\(|fmt\.Sprintf\(|\.format\(|sprintf\(", text))
            if dynamic:
                self.add("DIP040", "Security", "Critical", m.start(), "SQL sorgusu string birleştirme / interpolation ile oluşturuluyor (SQL injection).")
            elif SQL_PARAM_RE.search(self._string_at(m.start())):
                self.add("DIP054", "Security", "Info", m.start(), "Parametreli sorgu kullanılıyor.", True)
            if SQL_STAR_RE.search(self._string_at(m.start())) and not self.fa.is_test and "@Query" not in text:
                self.add("DIP170", "DataAccess", "Minor", m.start(), "SELECT * kullanılıyor; yalnızca gereken kolonları seçin.")

    def _string_at(self, idx: int) -> str:
        s = idx
        while s > 0 and self.code[s - 1] == "S":
            s -= 1
        e = idx
        while e < len(self.code) and self.code[e] == "S":
            e += 1
        return self.src[s:e]

    # ---- language specific ------------------------------------------------------------------------
    def _rules_jvm(self):
        code, src, test = self.code, self.src, self.fa.is_test
        for m in re.finditer(r"\.printStackTrace\(\s*\)", code):
            self.add("DIP107", "Language", "Minor", m.start(), "Hata yalnızca printStackTrace ile konsola yazdırılıyor.")
        # broad catch that neither uses nor rethrows the exception
        pat = r"\bcatch\s*\(\s*(?:final\s+)?(?:Exception|Throwable|RuntimeException)\s+(\w+)\s*\)\s*\{" if self.lang == "Java" else \
              r"\bcatch\s*\(\s*(\w+)\s*:\s*(?:Exception|Throwable|RuntimeException)\s*\)\s*\{"
        for m in re.finditer(pat, code):
            close = _match_brace(code, m.end() - 1)
            body = code[m.end():close]
            if body.strip() and not re.search(r"\bthrow\b", body) and not re.search(r"\b" + re.escape(m.group(1)) + r"\b(?!\.printStackTrace)", body):
                self.add("DIP011", "Language", "Minor", m.start(), "Genel exception yakalanıyor ve kullanılmadan yutuluyor.")
        for m in re.finditer(r"(?m)^\s*import\s+[\w.]+\.\*\s*;?\s*$", code):
            self.add("DIP110", "Language", "Info", m.start(), "Wildcard import kullanılıyor.")
        for m in re.finditer(r"\btry\s*\(", code):
            if self.lang == "Java":
                self.add("DIP191", "Language", "Info", m.start(), "Kaynaklar try-with-resources ile güvenle kapatılıyor.", True)
        if self.lang == "Kotlin":
            for m in re.finditer(r"!!", code):
                self.add("DIP102", "Language", "Minor", m.start(), "'!!' ile null güvenliği devre dışı bırakılıyor.")
            for m in re.finditer(r"\.use\s*\{", code):
                self.add("DIP191", "Language", "Info", m.start(), "Kaynaklar use { } ile güvenle kapatılıyor.", True)
        if not test:
            for m in re.finditer(r"\bSystem\.(?:out|err)\.print(?:ln|f)?\s*\(|^\s*println\s*\(", code, re.M):
                self.add("DIP120", "CodeQuality", "Info", m.start(), "Üretim kodunda konsola debug çıktısı.")
            # static mutable state
            if self.lang == "Java":
                for m in re.finditer(r"(?m)^\s*(?:(?:private|public|protected|volatile|transient)\s+)*static\s+(?!final\b)(?:(?:private|public|protected|volatile|transient)\s+)*[\w<>\[\],.?]+\s+\w+\s*(?:=[^;]*)?;", code):
                    if "final" not in m.group(0):
                        self.add("DIP034", "Architecture", "Minor", m.start(), "Statik ve final olmayan alan: paylaşılan değiştirilebilir durum.")
            # Android
            for m in re.finditer(r"\bAsyncTask\b", code):
                self.add("DIP130", "Framework", "Major", m.start(), "AsyncTask kullanımdan kaldırıldı; Coroutines / WorkManager / Executor kullanın.")
            for m in re.finditer(r"\bGlobalScope\s*\.\s*(?:launch|async)\b", code):
                self.add("DIP131", "Framework", "Major", m.start(), "GlobalScope yaşam döngüsüne bağlı değil; viewModelScope / lifecycleScope kullanın.")
            for m in re.finditer(r"\brunBlocking\b", code):
                self.add("DIP132", "Framework", "Major", m.start(), "runBlocking üretim kodunda thread'i bloke eder.")
            for m in re.finditer(r"\b(?:viewModelScope|lifecycleScope)\b", code):
                self.add("DIP139", "Framework", "Info", m.start(), "Coroutine'ler yaşam döngüsüne bağlı scope ile başlatılıyor.", True)
                break
            for m in re.finditer(r"MODE_WORLD_(?:READABLE|WRITEABLE)", code):
                self.add("DIP145", "Security", "Critical", m.start(), "Dosya tüm uygulamalara açık (MODE_WORLD_*).")
            for m in re.finditer(r"\baddJavascriptInterface\s*\(", code):
                self.add("DIP145", "Security", "Major", m.start(), "WebView'e JavaScript arayüzü ekleniyor (uzaktan kod çalıştırma riski).")
            for m in re.finditer(r"setJavaScriptEnabled\s*\(\s*true\s*\)|javaScriptEnabled\s*=\s*true|setAllowFileAccess\s*\(\s*true\s*\)", code):
                self.add("DIP145", "Security", "Minor", m.start(), "WebView'de JavaScript / dosya erişimi açık.")
            # Spring
            for m in re.finditer(r"@Autowired\s+(?:(?:private|protected|public|lateinit|internal)\s+)*(?:var\s+\w+\s*:\s*[\w<>?]+|[\w<>]+\s+\w+\s*;)", code):
                self.add("DIP133", "Framework", "Minor", m.start(), "Alan (field) injection; constructor injection tercih edin.")
            is_controller = bool(re.search(r"@(?:Rest)?Controller\b", code))
            is_ui = bool(re.search(r"(?:extends|:)\s*(?:AppCompat|Component|Fragment)?(?:Activity|Fragment)\b", code))
            if is_controller:
                m = re.search(r"\b\w*(?:Repository|EntityManager|JdbcTemplate|DataSource)\b\s+\w+\s*[;,)=]|:\s*\w*(?:Repository|EntityManager|JdbcTemplate)\b", code)
                if m:
                    self.add("DIP030", "Architecture", "Major", m.start(), "Controller doğrudan veri erişim katmanını kullanıyor; servis katmanı kullanın.")
                for fn in self.fa.functions:
                    if fn.cyclomatic >= 8:
                        self.add("DIP031", "Architecture", "Major", fn.line, f"'{fn.name}': controller içinde karmaşık iş mantığı (karmaşıklık {fn.cyclomatic}).", False, True)
            if is_ui:
                m = re.search(r"Room\.databaseBuilder|SQLiteDatabase|getWritableDatabase|Retrofit\.Builder|OkHttpClient\s*\(|HttpURLConnection|\b\w+Dao\b", code)
                if m:
                    self.add("DIP030", "Architecture", "Major", m.start(), "UI katmanı (Activity/Fragment) doğrudan ağ/veritabanı erişimi yapıyor; ViewModel + Repository kullanın.")
            if re.search(r"@(?:Service|Component|RestController|Controller|HiltViewModel)\b|@Inject\s+constructor", code) and not re.search(r"@Autowired\s+(?:private|protected|public)?\s*[\w<>]+\s+\w+\s*;", code):
                m = re.search(r"@Inject\s+constructor|\bprivate\s+final\s+\w+\s+\w+\s*;|class\s+\w+\s*\(\s*(?:private\s+)?val\s+\w+\s*:", code)
                if m:
                    self.add("DIP035", "Architecture", "Info", m.start(), "Bağımlılıklar constructor injection ile alınıyor.", True)
            for fn in self.fa.functions:
                if fn.is_async:
                    seg = code[self._line_starts[fn.line - 1]:self._line_starts[min(fn.end, len(self._line_starts) - 1)]]
                    mm = re.search(r"\bThread\.sleep\s*\(", seg)
                    if mm:
                        self.add("DIP060", "Performance", "Major", self._line_starts[fn.line - 1] + mm.start(), "suspend fonksiyonda Thread.sleep: thread'i bloke eder (delay kullanın).")

    def _rules_js(self):
        code, src, test = self.code, self.src, self.fa.is_test
        is_ts = self.lang == "TypeScript"
        if not is_ts:
            for m in re.finditer(r"(?m)(?:^|[;{(\s])var\s+[A-Za-z_$]", code):
                self.add("DIP103", "Language", "Minor", m.start(), "'var' yerine 'let' / 'const' kullanın.")
        for m in re.finditer(r"[^=!<>]==(?!=)|!=(?!=)", code):
            rest = code[m.end():m.end() + 12]
            if re.match(r"\s*(null|undefined)\b", rest) or re.search(r"\b(null|undefined)\s*$", code[max(0, m.start() - 12):m.start() + 1]):
                continue
            self.add("DIP104", "Language", "Minor", m.start(), "Gevşek eşitlik (==); === kullanın.")
        if is_ts:
            for m in re.finditer(r":\s*any\b|<any>|\bas\s+any\b|\bany\[\]", code):
                self.add("DIP105", "Language", "Minor", m.start(), "'any' tipi tip güvenliğini devre dışı bırakıyor.")
        for m in re.finditer(r"//\s*@ts-(?:ignore|nocheck)|/\*\s*eslint-disable\s*\*/|//\s*eslint-disable(?:-line)?\s*$", src, re.M):
            if test:
                break
            self.add("DIP106", "Language", "Minor", m.start(), "Derleyici / linter uyarısı bastırılıyor.")
        if not test and not re.search(r"(^|/)(scripts?|bin|cli|tools?)/", self.path):
            for m in re.finditer(r"\bconsole\.(?:log|debug|trace)\s*\(", code):
                self.add("DIP120", "CodeQuality", "Info", m.start(), "Üretim kodunda console.log.")
        if not test:
            if self.ext in (".jsx", ".tsx") or re.search(r"""from\s+['"]react['"]""", src):
                for m in re.finditer(r"\bdocument\.(?:getElementById|querySelector\w*|getElementsBy\w+)\s*\(", code):
                    if re.search(r"createRoot|render\(|hydrate", self.code_lines[self.line_of(m.start()) - 1]):
                        continue
                    self.add("DIP137", "Framework", "Minor", m.start(), "React bileşeninde doğrudan DOM erişimi; ref / state kullanın.")
            if re.search(r"""(?:from\s+|require\(\s*)['"](?:express|koa|fastify|@nestjs/\w+|http)['"]""", src):
                for m in re.finditer(r"\b(?:readFileSync|writeFileSync|readdirSync|statSync|execSync|appendFileSync)\s*\(", code):
                    self.add("DIP162", "Performance", "Minor", m.start(), "Sunucu kodunda senkron I/O event loop'u bloke eder.")
            for m in re.finditer(r"\b(?:child_process\.)?(?:exec|execSync)\s*\(\s*(?:`[^`]*\$\{|[\"'][^\"']*[\"']\s*\+)", src):
                if self.in_code(m.start()):
                    self.add("DIP142", "Security", "Major", m.start(), "Kabuk komutu dinamik girdiyle oluşturuluyor (komut enjeksiyonu).")
            for m in re.finditer(r"""(?:from\s+|require\(\s*)['"]node-serialize['"]""", src):
                self.add("DIP141", "Security", "Major", m.start(), "Güvensiz deserialization kütüphanesi.")

    def _rules_go(self):
        code = self.code
        for m in re.finditer(r"\b\w+\s*,\s*_\s*:?=\s*[\w.]+\(|^\s*_\s*=\s*[\w.]+\(", code, re.M):
            self.add("DIP108", "Language", "Minor", m.start(), "Dönen hata değeri yok sayılıyor (_).")
        for m in re.finditer(r"\bexec\.Command\(\s*\"(?:sh|bash|cmd)\"", self.src):
            self.add("DIP142", "Security", "Major", m.start(), "Kabuk üzerinden komut çalıştırılıyor (komut enjeksiyonu riski).")
        if not self.fa.is_test and not self.path.endswith("main.go"):
            for m in re.finditer(r"\bpanic\s*\(", code):
                self.add("DIP109", "Language", "Minor", m.start(), "Kütüphane kodunda panic; hata döndürün.")

    def _rules_swift(self):
        for m in re.finditer(r"\btry!|\bas!", self.code):
            self.add("DIP111", "Language", "Minor", m.start(), "Zorla açma (try! / as!) çökme riski taşır.")
        if not self.fa.is_test:
            for m in re.finditer(r"(?m)^\s*print\s*\(", self.code):
                self.add("DIP120", "CodeQuality", "Info", m.start(), "Üretim kodunda print.")

    def _rules_dart(self):
        if not self.fa.is_test:
            for m in re.finditer(r"(?m)^\s*print\s*\(", self.code):
                self.add("DIP120", "CodeQuality", "Info", m.start(), "Üretim kodunda print; debugPrint / logger kullanın.")

    def _rules_php(self):
        for m in re.finditer(r"\b(?:var_dump|print_r)\s*\(", self.code):
            self.add("DIP120", "CodeQuality", "Info", m.start(), "Üretim kodunda debug çıktısı.")
        for m in re.finditer(r"\bunserialize\s*\(", self.code):
            self.add("DIP141", "Security", "Major", m.start(), "unserialize ile güvensiz deserialization.")
        for m in re.finditer(r"\b(?:shell_exec|system|passthru|exec|popen)\s*\([^)]*\$", self.src):
            if self.in_code(m.start()):
                self.add("DIP142", "Security", "Major", m.start(), "Kabuk komutu değişkenle oluşturuluyor (komut enjeksiyonu).")


# --------------------------------------------------------------------------------------------------
# Python (ast)
# --------------------------------------------------------------------------------------------------
PY_DB_TOKENS = {"cursor", "cur", "session", "db", "conn", "connection", "collection", "engine", "repo", "repository", "dao", "table", "database", "tx"}


def _is_db_receiver(receiver: str) -> bool:
    if ".objects" in receiver or receiver.endswith("objects") and "." in receiver:
        return True
    tokens = re.split(r"[._]", re.sub(r"([a-z])([A-Z])", r"\1_\2", receiver).lower())
    return any(t in PY_DB_TOKENS for t in tokens)
PY_DB_METHODS = {"execute", "executemany", "query", "get", "filter", "exclude", "all", "first", "one", "one_or_none", "save",
                 "create", "update", "delete", "commit", "fetchone", "fetchall", "find", "find_one", "insert_one", "update_one",
                 "scalar", "scalars", "get_or_create", "count", "exists", "aggregate", "bulk_create", "refresh"}
PY_SECRET_NAME = re.compile(r"(?i)" + SECRET_NAME)


def _dotted(node: ast.AST) -> str:
    parts = []
    while isinstance(node, ast.Attribute):
        parts.append(node.attr)
        node = node.value
    if isinstance(node, ast.Name):
        parts.append(node.id)
    elif isinstance(node, ast.Call):
        parts.append(_dotted(node.func) + "()")
    return ".".join(reversed(parts))


def _str_value(node: ast.AST) -> Optional[str]:
    if isinstance(node, ast.Constant) and isinstance(node.value, str):
        return node.value
    return None


def _contains_sql(node: ast.AST) -> bool:
    for n in ast.walk(node):
        v = _str_value(n)
        if v and SQL_RE.search(v + " "):
            return True
    return False


class PythonAnalyzer:
    def __init__(self, path: str, content: str, is_test: bool):
        self.path = path
        self.src = content
        self.lines = content.split("\n")
        framework_name = detect_framework("Python", content)
        framework = bool(framework_name)
        data = bool(DATA_RE["Python"].search(content))
        is_test = is_test or bool(re.search(r"^\s*(?:import|from)\s+(?:pytest|unittest|django\.test|rest_framework\.test)\b", content, re.M)
                                  and re.search(r"^\s*(?:async\s+)?def test_", content, re.M))
        self.fa = FileAnalysis(language="Python", is_test=is_test, framework=framework, framework_name=framework_name, data=data)

    def snippet(self, line: int) -> str:
        return self.lines[line - 1] if 0 < line <= len(self.lines) else ""

    def add(self, rule, skill, sev, node_or_line, message, positive=False):
        line = node_or_line if isinstance(node_or_line, int) else getattr(node_or_line, "lineno", 1)
        self.fa.add(rule, skill, sev, line, message, self.snippet(line), positive)

    def run(self) -> FileAnalysis:
        try:
            tree = ast.parse(self.src)
        except SyntaxError:
            return self.fa
        self._parents(tree)
        self._structure(tree)
        self._walk(tree)
        self._regex_rules()
        return self.fa

    @staticmethod
    def _parents(tree):
        for node in ast.walk(tree):
            for child in ast.iter_child_nodes(node):
                child._dip_parent = node  # type: ignore[attr-defined]

    @staticmethod
    def _ancestors(node):
        n = getattr(node, "_dip_parent", None)
        while n is not None:
            yield n
            n = getattr(n, "_dip_parent", None)

    def _in_loop(self, node) -> Optional[ast.AST]:
        """The loop whose *repeated* part (body, while condition, comprehension element/filter) contains node."""
        prev = node
        for a in self._ancestors(node):
            if isinstance(a, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef, ast.Lambda)):
                return None
            if isinstance(a, (ast.For, ast.AsyncFor)) and (prev in a.body or prev in a.orelse):
                return a
            if isinstance(a, ast.While):
                return a
            if isinstance(a, (ast.ListComp, ast.SetComp, ast.GeneratorExp)) and prev is a.elt:
                return a
            if isinstance(a, ast.DictComp) and prev in (a.key, a.value):
                return a
            if isinstance(a, ast.comprehension) and prev in a.ifs:
                return a
            prev = a
        return None

    def _enclosing_function(self, node):
        for a in self._ancestors(node):
            if isinstance(a, (ast.FunctionDef, ast.AsyncFunctionDef)):
                return a
        return None

    # ---- structure -------------------------------------------------------------------------
    def _structure(self, tree):
        for node in ast.walk(tree):
            if isinstance(node, ast.ClassDef):
                end = getattr(node, "end_lineno", node.lineno)
                methods = sum(1 for b in node.body if isinstance(b, (ast.FunctionDef, ast.AsyncFunctionDef)))
                self.fa.classes.append(ClassInfo(node.name, node.lineno, end, methods))
                if node.name[:1].islower():
                    self.add("DIP007", "CodeQuality", "Info", node, f"Sınıf adı PascalCase değil: '{node.name}'.")
                if not self.fa.is_test and (end - node.lineno + 1 > GOD_CLASS_LINES or methods > GOD_CLASS_METHODS):
                    self.add("DIP033", "Architecture", "Major", node, f"'{node.name}' {end - node.lineno + 1} satır ve {methods} metot içeriyor.")
            elif isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
                self._function(node)

    def _function(self, node):
        end = getattr(node, "end_lineno", node.lineno)
        cls = next((a.name for a in self._ancestors(node) if isinstance(a, ast.ClassDef)), "")
        args = node.args
        all_args = args.posonlyargs + args.args + args.kwonlyargs
        params = [a for a in all_args if a.arg not in ("self", "cls")]
        cc = 1
        for n in ast.walk(node):
            if n is not node and isinstance(n, (ast.FunctionDef, ast.AsyncFunctionDef)):
                continue
            if isinstance(n, (ast.If, ast.For, ast.AsyncFor, ast.While, ast.IfExp, ast.ExceptHandler, ast.With, ast.AsyncWith)) and not isinstance(n, (ast.With, ast.AsyncWith)):
                cc += 1
            elif isinstance(n, ast.BoolOp):
                cc += len(n.values) - 1
            elif isinstance(n, ast.comprehension):
                cc += 1 + len(n.ifs)
            elif hasattr(ast, "match_case") and isinstance(n, ast.match_case):
                cc += 1
        fn = Function(name=node.name, type=cls, line=node.lineno, end=end, cyclomatic=cc,
                      nesting=self._depth(node.body), params=len(params) + (1 if args.vararg else 0) + (1 if args.kwarg else 0),
                      is_async=isinstance(node, ast.AsyncFunctionDef))
        if node.name.startswith("test") and (self.fa.is_test or cls.startswith("Test")):
            fn.is_test = True
            fn.has_assert = any(isinstance(n, ast.Assert) or (isinstance(n, ast.Call) and re.search(r"(^|\.)(assert\w*|raises|expect\w*|fail)$", _dotted(n.func)))
                                or (isinstance(n, ast.With) and any(isinstance(i.context_expr, ast.Call) and _dotted(i.context_expr.func).endswith("raises") for i in n.items))
                                for n in ast.walk(node))
        self.fa.functions.append(fn)
        q = f"{cls}.{node.name}" if cls else node.name
        if fn.is_test:
            if fn.has_assert:
                self.add("DIP071", "Testing", "Info", node, f"Test '{node.name}' davranışı assertion ile doğruluyor.", True)
            else:
                self.add("DIP070", "Testing", "Minor", node, f"Test '{node.name}' hiçbir assertion içermiyor.")
            return
        if self.fa.is_test:
            return
        if cc > COMPLEXITY_WARN:
            self.add("DIP001", "CodeQuality", "Major" if cc > COMPLEXITY_MAJOR else "Minor", node, f"'{q}' cyclomatic complexity = {cc} (eşik {COMPLEXITY_WARN}).")
        if fn.lines > LONG_WARN:
            self.add("DIP002", "CodeQuality", "Major" if fn.lines > LONG_MAJOR else "Minor", node, f"'{q}' {fn.lines} satır (eşik {LONG_WARN}).")
        if fn.params > MAX_PARAMS:
            self.add("DIP003", "CodeQuality", "Minor", node, f"'{q}' {fn.params} parametre alıyor (eşik {MAX_PARAMS}).")
        if fn.nesting > MAX_NESTING:
            self.add("DIP004", "CodeQuality", "Minor", node, f"'{q}' iç içe blok derinliği {fn.nesting} (eşik {MAX_NESTING}).")
        # mutable default arguments
        for d in args.defaults + [d for d in args.kw_defaults if d is not None]:
            if isinstance(d, (ast.List, ast.Dict, ast.Set)) or (isinstance(d, ast.Call) and _dotted(d.func) in ("list", "dict", "set")):
                self.add("DIP100", "Language", "Major", d, f"'{node.name}': değiştirilebilir varsayılan argüman çağrılar arasında paylaşılır.")
        # type hints (positive)
        if params and all(a.annotation is not None for a in params) and node.returns is not None and not node.name.startswith("_"):
            self.add("DIP190", "Language", "Info", node, f"'{node.name}' tip ipuçlarıyla tam olarak belgelenmiş.", True)
        # FastAPI dependency injection (positive)
        if any(isinstance(d, ast.Call) and _dotted(d.func).endswith("Depends") for d in args.defaults + [d for d in args.kw_defaults if d is not None]):
            self.add("DIP035", "Architecture", "Info", node, "Bağımlılıklar Depends ile enjekte ediliyor.", True)
        # duplicates
        stmts = sum(1 for n in ast.walk(node) if isinstance(n, ast.stmt)) - 1
        if stmts >= 5:
            norm = ast.dump(ast.Module(body=node.body, type_ignores=[]), annotate_fields=False)
            norm = re.sub(r"Name\('[^']*'", "Name('I'", norm)
            norm = re.sub(r"Constant\([^()]*\)", "Constant(L)", norm)
            norm = re.sub(r"attr='[^']*'|arg='[^']*'", "X", norm)
            self.fa.body_hashes.append((hashlib.sha1(norm.encode()).hexdigest(), node.lineno, q))

    def _depth(self, body, level=0) -> int:
        best = level
        for st in body:
            if isinstance(st, (ast.If, ast.For, ast.AsyncFor, ast.While, ast.With, ast.AsyncWith, ast.Try)) or type(st).__name__ in ("Match", "TryStar"):
                inner = []
                for attr in ("body", "orelse", "finalbody"):
                    inner.append(self._depth(getattr(st, attr, []) or [], level + 1))
                for h in getattr(st, "handlers", []) or []:
                    inner.append(self._depth(h.body, level + 1))
                for c in getattr(st, "cases", []) or []:
                    inner.append(self._depth(c.body, level + 1))
                best = max(best, *inner)
        return best

    # ---- node rules -----------------------------------------------------------------------
    def _walk(self, tree):
        test = self.fa.is_test
        settings_file = bool(re.search(r"(^|/)(settings|config|conf)[\w]*\.py$", self.path))
        for node in ast.walk(tree):
            if isinstance(node, ast.ExceptHandler):
                only_pass = all(isinstance(s, ast.Pass) or (isinstance(s, ast.Expr) and isinstance(s.value, ast.Constant)) for s in node.body)
                if node.type is None:
                    self.add("DIP101", "Language", "Major", node, "Çıplak 'except:' tüm hataları (KeyboardInterrupt dahil) yakalıyor.")
                broad = node.type is None or _dotted(node.type) in ("Exception", "BaseException")
                if only_pass and broad:
                    self.add("DIP010", "Language", "Major", node, "Boş except bloğu: hata sessizce yutuluyor.")
                elif node.type is not None and _dotted(node.type) in ("Exception", "BaseException"):
                    raises = any(isinstance(n, ast.Raise) for n in ast.walk(node))
                    uses = node.name and any(isinstance(n, ast.Name) and n.id == node.name for n in ast.walk(node))
                    logs = any(isinstance(n, ast.Call) and re.search(r"(log|logger|logging)\.\w+$|exception$", _dotted(n.func)) for n in ast.walk(node))
                    if not raises and not uses and not logs:
                        self.add("DIP011", "Language", "Minor", node, "Genel Exception yakalanıyor ve kullanılmadan yutuluyor.")
            elif isinstance(node, ast.Call):
                self._call(node, test)
            elif isinstance(node, ast.ImportFrom) and any(a.name == "*" for a in node.names):
                self.add("DIP110", "Language", "Info", node, "Wildcard import (from x import *).")
            elif isinstance(node, ast.Compare):
                if any(isinstance(op, (ast.Eq, ast.NotEq)) for op in node.ops) and any(isinstance(c, ast.Constant) and c.value is None for c in node.comparators):
                    self.add("DIP109", "Language", "Info", node, "None ile karşılaştırmada 'is' / 'is not' kullanın.")
            elif isinstance(node, ast.Global) and not test:
                self.add("DIP034", "Architecture", "Minor", node, f"global değişken değiştiriliyor: {', '.join(node.names)}.")
            elif isinstance(node, (ast.Assign, ast.AnnAssign)) and not test:
                targets = node.targets if isinstance(node, ast.Assign) else [node.target]
                value = node.value
                for t in targets:
                    name = t.id if isinstance(t, ast.Name) else t.attr if isinstance(t, ast.Attribute) else None
                    if not name:
                        continue
                    v = _str_value(value) if value is not None else None
                    if v and PY_SECRET_NAME.search(name) and looks_like_secret(name, v):
                        self.add("DIP050", "Security", "Critical", node, f"'{name}' değişkenine koda gömülü gizli değer atanmış.")
                    if name == "DEBUG" and isinstance(value, ast.Constant) and value.value is True and settings_file:
                        self.add("DIP147", "Security", "Major", node, "DEBUG = True: üretimde hata detayları ve gizli bilgiler sızabilir.")
                    if name in ("CORS_ALLOW_ALL_ORIGINS", "CORS_ORIGIN_ALLOW_ALL") and isinstance(value, ast.Constant) and value.value is True:
                        self.add("DIP148", "Security", "Minor", node, "CORS tüm kaynaklara açık.")
            elif isinstance(node, ast.AugAssign) and isinstance(node.op, ast.Add) and not test:
                if self._in_loop(node) and (isinstance(node.value, ast.JoinedStr) or _str_value(node.value) is not None
                                            or (isinstance(node.value, ast.BinOp) and any(_str_value(n) is not None for n in ast.walk(node.value)))):
                    self.add("DIP061", "Performance", "Minor", node, "Döngü içinde string birleştirme; ''.join(...) kullanın.")
            elif isinstance(node, ast.Await) and not test:
                loop = self._in_loop(node)
                if loop is not None and isinstance(loop, (ast.For, ast.While)):
                    self.add("DIP160", "Performance", "Minor", node, "Döngü içinde sıralı await; asyncio.gather ile paralelleştirilebilir.")
            elif isinstance(node, (ast.JoinedStr, ast.BinOp)) and _contains_sql(node):
                if isinstance(node, ast.BinOp) and not isinstance(node.op, (ast.Add, ast.Mod)):
                    continue
                if isinstance(node, ast.JoinedStr) and not any(isinstance(v, ast.FormattedValue) for v in node.values):
                    continue
                if isinstance(node, ast.BinOp) and isinstance(getattr(node, "_dip_parent", None), ast.BinOp):
                    continue
                self.add("DIP040", "Security", "Critical", node, "SQL sorgusu f-string / birleştirme ile oluşturuluyor (SQL injection).")
            elif isinstance(node, ast.With):
                for item in node.items:
                    if isinstance(item.context_expr, ast.Call) and re.search(r"(^|\.)(open|connect|Session|session|cursor|begin)$", _dotted(item.context_expr.func)):
                        self.add("DIP191", "Language", "Info", node, "Kaynak 'with' bloğu ile güvenle yönetiliyor.", True)
                        break

    def _call(self, node: ast.Call, test: bool):
        name = _dotted(node.func)
        last = name.rsplit(".", 1)[-1]
        kw = {k.arg: k.value for k in node.keywords if k.arg}
        first = node.args[0] if node.args else None
        const_first = first is not None and isinstance(first, ast.Constant)
        if name in ("eval", "exec") and not const_first:
            self.add("DIP140", "Security", "Critical", node, f"{name}() ile dinamik kod çalıştırılıyor.")
        if name in ("pickle.loads", "pickle.load", "cPickle.loads", "marshal.loads", "shelve.open", "yaml.unsafe_load", "dill.loads", "jsonpickle.decode"):
            self.add("DIP141", "Security", "Major", node, f"Güvensiz deserialization: {name}.")
        if name == "yaml.load" and not any(re.search(r"Safe|CLoader|BaseLoader", _dotted(v)) for v in list(kw.values()) + node.args[1:]):
            self.add("DIP141", "Security", "Major", node, "yaml.load SafeLoader olmadan kullanılıyor.")
        if name.startswith("subprocess.") and isinstance(kw.get("shell"), ast.Constant) and kw["shell"].value is True and not const_first:
            self.add("DIP142", "Security", "Major", node, "shell=True ile dinamik komut çalıştırılıyor (komut enjeksiyonu).")
        if name in ("os.system", "os.popen") and not const_first:
            self.add("DIP142", "Security", "Major", node, f"{name} ile dinamik kabuk komutu (komut enjeksiyonu).")
        if isinstance(kw.get("verify"), ast.Constant) and kw["verify"].value is False and not test:
            self.add("DIP143", "Security", "Major", node, "TLS sertifika doğrulaması kapatılmış (verify=False).")
        if name in ("ssl._create_unverified_context",):
            self.add("DIP143", "Security", "Major", node, "Doğrulanmamış SSL bağlamı kullanılıyor.")
        if name in ("hashlib.md5", "hashlib.sha1", "md5", "sha1") and not (isinstance(kw.get("usedforsecurity"), ast.Constant) and kw["usedforsecurity"].value is False) \
                and not NON_SECURITY_HASH_RE.search(self.snippet(node.lineno)):
            self.add("DIP051", "Security", "Major", node, f"Zayıf özet algoritması: {name}.")
        if name.endswith("run") and "debug" in kw and isinstance(kw["debug"], ast.Constant) and kw["debug"].value is True and not test:
            self.add("DIP147", "Security", "Major", node, "Uygulama debug modunda çalıştırılıyor.")
        origins = kw.get("allow_origins")
        if last == "add_middleware" and isinstance(origins, ast.List) and any(_str_value(e) == "*" for e in origins.elts):
            self.add("DIP148", "Security", "Minor", node, "CORS tüm kaynaklara (*) açık.")
        # secrets passed as keyword arguments
        if not test:
            for k, v in kw.items():
                s = _str_value(v)
                if s and PY_SECRET_NAME.search(k) and looks_like_secret(k, s):
                    self.add("DIP050", "Security", "Critical", node, f"'{k}' parametresine koda gömülü gizli değer veriliyor.")
        # SQL: parameterised query (positive)
        if last in ("execute", "executemany") and first is not None and len(node.args) >= 2:
            s = _str_value(first)
            if s and SQL_RE.search(s + " ") and SQL_PARAM_RE.search(s):
                self.add("DIP054", "Security", "Info", node, "Parametreli sorgu kullanılıyor.", True)
        if last in ("execute", "raw", "text", "read_sql", "read_sql_query") and first is not None:
            s = " ".join(_str_value(n) or "" for n in ast.walk(first))
            if SQL_STAR_RE.search(s) and not test:
                self.add("DIP170", "DataAccess", "Minor", node, "SELECT * kullanılıyor; yalnızca gereken kolonları seçin.")
            if isinstance(first, ast.Call) and isinstance(first.func, ast.Attribute) and first.func.attr == "format" and _contains_sql(first.func.value):
                self.add("DIP040", "Security", "Critical", node, "SQL sorgusu .format() ile oluşturuluyor (SQL injection).")
        # DB call inside loop
        if not test and last in PY_DB_METHODS and isinstance(node.func, ast.Attribute):
            receiver = _dotted(node.func.value)
            if _is_db_receiver(receiver) and self._in_loop(node) is not None:
                self.add("DIP041", "DataAccess", "Major", node, f"Döngü içinde veritabanı çağrısı ({receiver}.{last}) — N+1.")
        # blocking calls inside async def
        fn = self._enclosing_function(node)
        if isinstance(fn, ast.AsyncFunctionDef) and not test and (name in ("time.sleep",) or re.match(r"requests\.(get|post|put|delete|patch|head|request)$", name)
                                                                  or name in ("urllib.request.urlopen", "subprocess.run", "subprocess.call")):
            self.add("DIP060", "Performance", "Major", node, f"async fonksiyonda bloklayan çağrı: {name}.")
        if name == "print" and not test and (self.fa.framework or self.fa.data) and not self.path.endswith(("manage.py", "__main__.py")):
            self.add("DIP120", "CodeQuality", "Info", node, "Üretim kodunda print; logging kullanın.")

    def _regex_rules(self):
        for i, text in enumerate(self.lines, start=1):
            stripped = text.lstrip()
            if stripped.startswith("#"):
                continue
            if not self.fa.is_test:
                if KNOWN_KEY_RE.search(text):
                    self.add("DIP050", "Security", "Critical", i, "Koda gömülü erişim anahtarı / özel anahtar bulundu.")
                if CLEARTEXT_RE.search(text):
                    self.add("DIP146", "Security", "Minor", i, "Şifrelenmemiş HTTP adresi kullanılıyor.")
            if EAGER_RE.search(text):
                self.add("DIP172", "DataAccess", "Info", i, "İlişkili veri tek sorguda yükleniyor (N+1 önlemi).", True)
