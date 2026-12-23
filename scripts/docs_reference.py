"""Reference pages generated from the code, for scripts/build-docs-site.py.

Each function returns one page's Markdown. They're generated on every site build instead
of being committed, so they can't drift from the code:

- config_options_page(): every server configuration key, from the `*Options` classes
  that declare a `SectionName` (key, environment variable, type, default, and the first
  sentence of the property's XML doc summary).
- clickhouse_schema_page(): every ClickHouse table and its columns, by replaying the
  numbered migrations in db/clickhouse/ (CREATE TABLE, then ALTER TABLE ... ADD COLUMN).
- cli_help_page(): `flare --help` and every command's --help, run against a Release
  build of src/Flare.Cli (built on demand).
"""

from __future__ import annotations

import json
import os
import re
import subprocess
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
GITHUB = "https://github.com/aminparsa18/Flare.Net"

# Server projects whose options are bound from the services' configuration (env vars).
SERVER_PROJECTS = ["Flare.Ingest", "Flare.Api", "Flare.AlertWorker", "Flare.Identity", "Flare.ServiceDefaults"]


def front_matter(meta: dict) -> str:
    return "---\n" + "".join(f"{k}: {json.dumps(v, ensure_ascii=False)}\n" for k, v in meta.items()) + "---\n\n"


def cell(s: str) -> str:
    """Text for a Markdown table cell."""
    return s.replace("|", r"\|").replace("\n", " ")


def first_sentence(text: str) -> str:
    text = re.sub(r"\s+", " ", text).strip()
    m = re.search(r"(?<!\be\.g)(?<!\bi\.e)(?<!\betc)(?<!\bvs)\.(\s|$)", text)
    return text[: m.start() + 1] if m else text


# --- configuration options -------------------------------------------------------------

XML_TAG_SUBS = [
    (re.compile(r'<see\s+(?:cref|langword|href)="(?:[A-Za-z]:)?([^"]*)"\s*/>'), lambda m: m.group(1).split(".")[-1]),
    (re.compile(r'<(?:paramref|typeparamref)\s+name="([^"]*)"\s*/>'), lambda m: m.group(1)),
    (re.compile(r"<c>(.*?)</c>", re.S), lambda m: f"`{m.group(1)}`"),
    (re.compile(r"<[^>]+>"), lambda m: ""),
]


def xml_doc_text(lines: list[str]) -> str:
    """The <summary> of a run of /// lines, as plain Markdown text."""
    raw = "\n".join(re.sub(r"^\s*///\s?", "", l) for l in lines)
    m = re.search(r"<summary>(.*?)</summary>", raw, re.S)
    text = m.group(1) if m else ""
    for rx, fn in XML_TAG_SUBS:
        text = rx.sub(fn, text)
    return text.replace("&lt;", "<").replace("&gt;", ">").replace("&amp;", "&").strip()


TIMESPAN_RE = re.compile(r"TimeSpan\.From(Milliseconds|Seconds|Minutes|Hours|Days)\(([\d_.]+)\)")
TIMESPAN_SECONDS = {"Milliseconds": 0.001, "Seconds": 1, "Minutes": 60, "Hours": 3600, "Days": 86400}


def timespan_value(seconds: float) -> str:
    """A TimeSpan as configuration spells it: [d.]hh:mm:ss[.fff]."""
    days, rest = divmod(seconds, 86400)
    h, rest = divmod(rest, 3600)
    m, s = divmod(rest, 60)
    out = f"{int(h):02}:{int(m):02}:{int(s):02}"
    if frac := round(s - int(s), 3):
        out += f"{frac:.3f}"[1:]
    return (f"{int(days)}." if days else "") + out


def default_value(type_: str, expr: str | None, consts: dict[str, str] | None = None) -> str:
    """The default a property starts with, as it would be written in configuration.

    `consts`: the file's own `const` values, so `= DefaultMaxRequestSizeBytes` shows the number.
    """
    if expr is not None and consts and expr.strip() in consts:
        expr = consts[expr.strip()]
    if expr is None:
        base = type_.rstrip("?")
        if type_.endswith("?") or base in {"string", "Uri"}:
            return "(not set)"
        if base == "bool":
            return "`false`"
        if base in {"int", "long", "double", "float", "decimal", "short", "byte", "uint", "ulong"}:
            return "`0`"
        if base == "TimeSpan":
            return "`00:00:00`"
        return ""
    expr = expr.strip()
    if m := TIMESPAN_RE.fullmatch(expr):
        return f"`{timespan_value(float(m.group(2).replace('_', '')) * TIMESPAN_SECONDS[m.group(1)])}`"
    if expr in {"TimeSpan.Zero"}:
        return "`00:00:00`"
    numeric = re.sub(r"(?<=\d)(?:UL|ul|[LlUuDdFfMm])\b", "", expr.replace("_", ""))  # 64L, 0.5d
    if re.fullmatch(r"[\d\s*+.()/-]+", numeric):
        try:
            value = eval(numeric, {"__builtins__": {}})  # digits and operators only
            return f"`{value:g}`" if isinstance(value, float) else f"`{value}`"
        except (SyntaxError, ZeroDivisionError):
            pass
    if m := re.fullmatch(r'\$"(.*)"', expr):  # interpolated: {ConsumerIdentity.Suffix} -> <suffix>
        return "`" + re.sub(r"\{(?:[\w.]*\.)?(\w+)\}", lambda g: f"<{g.group(1).lower()}>", m.group(1)) + "`"
    if m := re.fullmatch(r"\[(.+)\]", expr):  # collection expression
        return ", ".join(default_value(type_.removesuffix("[]"), v) for v in split_top_level(m.group(1)))
    if m := re.fullmatch(r'@?"(.*)"', expr):
        return f"`{m.group(1)}`" if m.group(1) else "(empty)"
    if expr in {"true", "false"}:
        return f"`{expr}`"
    if expr in {"[]", "new()", "new List<string>()", "Array.Empty<string>()", "string.Empty", '""'}:
        return "(empty)"
    if expr == "null" or expr.startswith("null!"):
        return "(not set)"
    if m := re.fullmatch(r"[A-Z]\w*\.([A-Z]\w*)", expr):  # an enum member
        return f"`{m.group(1)}`"
    return f"`{expr}`"


PROP_RE = re.compile(
    r"^\s*public\s+(?:required\s+)?(?P<type>[\w.<>,\[\]? ]+?)\s+(?P<name>\w+)\s*\{\s*get;\s*(?:set|init);\s*\}"
    r"(?:\s*=\s*(?P<default>.+?);)?\s*$")


def parse_options_file(path: Path) -> list[dict]:
    """Every options class in one file that declares a SectionName: [{section, summary, props}]."""
    lines = path.read_text(encoding="utf-8").splitlines()
    classes: list[dict] = []
    consts = {m.group(1): m.group(2) for m in re.finditer(r"\bconst\s+[\w.]+\s+(\w+)\s*=\s*(.+?);", "\n".join(lines))}
    doc: list[str] = []
    current: dict | None = None
    depth = 0
    class_depth = -1
    for line in lines:
        stripped = line.strip()
        if stripped.startswith("///"):
            doc.append(line)
            continue
        if m := re.match(r"\s*(?:public|internal)\s+(?:sealed\s+|static\s+|partial\s+)*(?:class|record)\s+(\w+)", line):
            if depth <= 1:  # top-level classes (file-scoped namespace) only; nested types aren't sections
                current = {"class": m.group(1), "section": None, "summary": first_sentence(xml_doc_text(doc)),
                           "props": []}
                classes.append(current)
                class_depth = depth
        elif current and (m := re.search(r'const\s+string\s+SectionName\s*=\s*"([^"]+)"', line)):
            current["section"] = m.group(1)
        elif current and depth == class_depth + 1 and (m := PROP_RE.match(line)):
            current["props"].append({"name": m.group("name"), "type": m.group("type").strip(),
                                     "default": default_value(m.group("type").strip(), m.group("default"), consts),
                                     "doc": first_sentence(xml_doc_text(doc))})
        if not stripped.startswith(("[", "//")):
            doc = []
        depth += line.count("{") - line.count("}")
        if current and depth > class_depth:
            current["open"] = True
        elif current and current.get("open") and depth <= class_depth:
            current, class_depth = None, -1
    return [c for c in classes if c["section"]]


def friendly_type(t: str) -> str:
    t = t.rstrip("?")
    if m := re.fullmatch(r"(?:I?List|IReadOnlyList|ICollection|IEnumerable|HashSet|ISet)<(.+)>|(.+)\[\]", t):
        return f"list of {friendly_type(m.group(1) or m.group(2))}"
    if m := re.fullmatch(r"(?:I?Dictionary|IReadOnlyDictionary)<\s*string\s*,\s*(.+)>", t):
        return f"map of {friendly_type(m.group(1))}"
    return {"bool": "boolean", "int": "integer", "long": "integer", "double": "number", "float": "number",
            "decimal": "number", "TimeSpan": "duration", "Uri": "URL"}.get(t, t)


def config_options_page() -> str:
    sections: dict[str, dict] = {}
    for project in SERVER_PROJECTS:
        for path in sorted((REPO / "src" / project).rglob("*.cs")):
            if "/obj/" in path.as_posix() or "/bin/" in path.as_posix():
                continue
            text = path.read_text(encoding="utf-8")
            if "SectionName" not in text:
                continue
            for cls in parse_options_file(path):
                sec = sections.setdefault(cls["section"], {"summary": "", "props": {}, "projects": set(), "files": []})
                sec["summary"] = sec["summary"] or cls["summary"]
                sec["projects"].add(project.removeprefix("Flare."))
                sec["files"].append(path.relative_to(REPO).as_posix())
                for p in cls["props"]:
                    entry = sec["props"].setdefault(p["name"], {**p, "projects": set()})
                    entry["projects"].add(project.removeprefix("Flare."))
                    entry["doc"] = entry["doc"] or p["doc"]

    out = [front_matter({"description": "Every Flare server configuration key, generated from the code: "
                                        "its environment variable, type and default."}),
           "# Configuration options\n\n",
           "Every configuration key the Flare services read, generated from the code on each docs build, "
           "so it always matches the source. Set a key as an environment variable "
           "(`Section__Key`: two underscores for each `:`) or in `appsettings.json` (`\"Section\": { \"Key\": ... }`). "
           "A list takes one variable per item (`Section__Key__0`, `Section__Key__1`), a map one per entry "
           "(`Section__Key__name`). Durations are `hh:mm:ss`, or `d.hh:mm:ss`.\n\n",
           "**Read by** names the service that binds the section: `Ingest` is flare-ingest, `Api` flare-api, "
           "`AlertWorker` flare-alert-worker, `Identity` both Ingest and Api (the shared user store), "
           "`ServiceDefaults` every service. The task-focused pages explain when to change a key; this page "
           "is the complete list. Connection strings (`ConnectionStrings__*`) aren't options classes, and are "
           "covered in [Run standalone](../how-to/deploy/run-standalone.md).\n",
           ]
    for name in sorted(sections, key=str.lower):
        sec = sections[name]
        out.append(f"\n## {name}\n\n")
        if sec["summary"]:
            out.append(f"{sec['summary']}\n\n")
        files = ", ".join(f"[{Path(f).name}]({GITHUB}/blob/main/{f})" for f in sorted(set(sec["files"])))
        out.append(f"Read by {', '.join(sorted(sec['projects']))}. Source: {files}.\n\n")
        if not sec["props"]:
            out.append("No keys of its own: the section holds nested settings described on the task pages.\n")
            continue
        out.append("| Key | Environment variable | Type | Default | Description |\n|---|---|---|---|---|\n")
        for p in sec["props"].values():
            env = name.replace(":", "__") + "__" + p["name"]
            read_by = "" if p["projects"] == sec["projects"] else f" ({', '.join(sorted(p['projects']))} only)"
            out.append(f"| `{p['name']}` | `{env}` | {cell(friendly_type(p['type']))} | "
                       f"{cell(p['default'])} | {cell(p['doc'] + read_by)} |\n")
    return "".join(out)


# --- ClickHouse schema -----------------------------------------------------------------

def strip_sql_comments(sql: str) -> str:
    return re.sub(r"/\*.*?\*/", "", re.sub(r"--[^\n]*", "", sql), flags=re.S)


def split_top_level(s: str, sep: str = ",") -> list[str]:
    """Split on `sep` outside parentheses and quotes."""
    parts, depth, buf, quote = [], 0, [], ""
    for ch in s:
        if quote:
            quote = "" if ch == quote else quote
        elif ch in "'`\"":
            quote = ch
        elif ch == "(":
            depth += 1
        elif ch == ")":
            depth -= 1
        elif ch == sep and depth == 0:
            parts.append("".join(buf))
            buf = []
            continue
        buf.append(ch)
    parts.append("".join(buf))
    return [p.strip() for p in parts if p.strip()]


def column_type(definition: str) -> str:
    """`Name Type CODEC(...) DEFAULT ...` -> `Type` (the type may itself contain spaces and parentheses)."""
    rest = definition.split(None, 1)[1] if " " in definition.strip() else ""
    depth, i = 0, 0
    while i < len(rest):
        ch = rest[i]
        if ch == "(":
            depth += 1
        elif ch == ")":
            depth -= 1
        elif depth == 0 and re.match(r"\s+(CODEC|DEFAULT|MATERIALIZED|ALIAS|EPHEMERAL|TTL|COMMENT|SETTINGS)\b", rest[i:], re.I):
            break
        i += 1
    return re.sub(r"\(\s+|\s+\)", lambda m: m.group(0).strip(), re.sub(r"\s+", " ", rest[:i])).strip()


def column_kind(definition: str) -> str:
    m = re.search(r"\b(MATERIALIZED|ALIAS|EPHEMERAL)\b", definition, re.I)
    return m.group(1).upper() if m else ""


def clickhouse_schema_page() -> str:
    tables: dict[str, dict] = {}
    for path in sorted((REPO / "db" / "clickhouse").glob("[0-9]*.sql")):
        sql = strip_sql_comments(path.read_text(encoding="utf-8"))
        for stmt in split_top_level(sql, ";"):
            if m := re.match(r"CREATE\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?(?:\w+\.)?(\w+)\s*(?:ON\s+CLUSTER\s+\S+\s*)?\((.*)", stmt, re.S | re.I):
                body = m.group(2)
                depth, end = 1, 0
                for end, ch in enumerate(body):
                    depth += (ch == "(") - (ch == ")")
                    if depth == 0:
                        break
                engine = re.search(r"ENGINE\s*=\s*(\w+)", body[end:], re.I)
                cols = {}
                for item in split_top_level(body[:end]):
                    if re.match(r"(INDEX|PROJECTION|CONSTRAINT|PRIMARY\s+KEY)\b", item, re.I):
                        continue
                    name = item.split()[0].strip("`")
                    cols[name] = (column_type(item), column_kind(item), path.stem[:4])
                tables.setdefault(m.group(1), {"engine": engine.group(1) if engine else "", "since": path.stem[:4],
                                               "columns": cols})
            elif m := re.match(r"ALTER\s+TABLE\s+(?:\w+\.)?(\w+)\s+(?:ON\s+CLUSTER\s+\S+\s+)?(.*)", stmt, re.S | re.I):
                table = tables.get(m.group(1))
                if table is None:
                    continue
                for clause in split_top_level(m.group(2)):
                    if c := re.match(r"ADD\s+COLUMN\s+(?:IF\s+NOT\s+EXISTS\s+)?(.*)", clause, re.S | re.I):
                        definition = c.group(1).strip()
                        place = re.search(r"\s+(?:AFTER\s+(\S+)|(FIRST))\s*$", definition, re.I)
                        if place:
                            definition = definition[:place.start()]
                        name = definition.split()[0].strip("`")
                        if name in table["columns"]:
                            continue
                        new = (column_type(definition), column_kind(definition), path.stem[:4])
                        items = list(table["columns"].items())
                        after = place.group(1).strip("`") if place and place.group(1) else None
                        at = 0 if place and place.group(2) else next(
                            (i + 1 for i, (k, _) in enumerate(items) if k == after), len(items))
                        items.insert(at, (name, new))
                        table["columns"] = dict(items)
                    elif c := re.match(r"MODIFY\s+COLUMN\s+(?:IF\s+EXISTS\s+)?(\S+)\s+(.*)", clause, re.S | re.I):
                        name = c.group(1).strip("`")
                        if name in table["columns"] and (t := column_type(f"{name} {c.group(2)}")):
                            table["columns"][name] = (t, table["columns"][name][1], table["columns"][name][2])
                    elif c := re.match(r"DROP\s+COLUMN\s+(?:IF\s+EXISTS\s+)?(\S+)", clause, re.I):
                        table["columns"].pop(c.group(1).strip("`"), None)

    out = [front_matter({"description": "Every ClickHouse table Flare creates and its columns, generated from "
                                        "the migrations in db/clickhouse."}),
           "# ClickHouse schema\n\n",
           "Every table Flare creates in the `clickhousedb` database, with its columns, generated on each docs build "
           f"by replaying the numbered migrations in [db/clickhouse]({GITHUB}/tree/main/db/clickhouse) in order. "
           "Use it when you query ClickHouse directly or point another tool at it. Each migration's comments "
           "explain the reasoning behind the column choices. **Since** is the migration that added the table "
           "or column. Materialized views and their target tables are listed like any other table: the target "
           "is what you query. Columns marked `MATERIALIZED` or `ALIAS` are computed, so `SELECT *` leaves them "
           "out; name them explicitly. Promoted attribute columns (`attr_*`) are added at runtime from the dashboard, "
           "so they don't appear here.\n",
           ]
    for name in sorted(tables):
        t = tables[name]
        out.append(f"\n## {name}\n\n")
        out.append(f"Engine `{t['engine']}`, since migration {t['since']}.\n\n" if t["engine"] else f"Since migration {t['since']}.\n\n")
        out.append("| Column | Type | Since |\n|---|---|---|\n")
        for col, (type_, kind, since) in t["columns"].items():
            type_cell = f"`{cell(type_)}`" + (f" ({kind})" if kind else "")
            out.append(f"| `{col}` | {type_cell} | {since} |\n")
    return "".join(out)


# --- flare --help ----------------------------------------------------------------------

def cli_dll() -> Path:
    """The Release build of Flare.Cli for the SDK's framework, built if missing."""
    project = REPO / "src" / "Flare.Cli"
    subprocess.run(["dotnet", "build", str(project), "-c", "Release", "-v", "q", "-nologo", "-f", "net11.0"],
                   cwd=REPO, check=True, capture_output=True)
    return project / "bin" / "Release" / "net11.0" / "Flare.Cli.dll"


def cli_help(dll: Path, args: list[str]) -> str:
    env = {"NO_COLOR": "1", "COLUMNS": "100", "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
           "PATH": os.environ.get("PATH", ""), "HOME": os.environ.get("HOME", "")}
    run = subprocess.run(["dotnet", str(dll), *args, "--help"], capture_output=True, text=True, env=env, timeout=60)
    return "\n".join(l.rstrip() for l in run.stdout.strip("\n").splitlines())


def subcommands(help_text: str) -> list[str]:
    """Command names listed under COMMANDS: in a help screen."""
    names, inside = [], False
    for line in help_text.splitlines():
        if line.strip() == "COMMANDS:":
            inside = True
        elif inside and (m := re.match(r"^ {4}([a-z][\w-]*)", line)):
            names.append(m.group(1))
        elif inside and line and not line.startswith(" "):
            inside = False
    return names


def cli_help_page() -> str:
    dll = cli_dll()
    out = [front_matter({"description": "The help text of every flare CLI command, generated from the CLI."}),
           "# flare command help\n\n",
           "The `--help` output of the `flare` CLI and of every command, captured from the current source on each "
           "docs build. For what the commands are for and worked examples, see "
           "[CLI commands](cli-commands.md).\n\n",
           "```text\n", cli_help(dll, []), "\n```\n"]

    def walk(path: list[str], level: int) -> None:
        text = cli_help(dll, path)
        out.append(f"\n{'#' * level} flare {' '.join(path)}\n\n```text\n{text}\n```\n")
        for sub in subcommands(text):
            walk([*path, sub], min(level + 1, 4))

    for name in subcommands(cli_help(dll, [])):
        walk([name], 2)
    return "".join(out)
