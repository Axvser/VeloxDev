#!/usr/bin/env python3
"""
find_test.py

Locate test cases under Src/Test from the test-case memory tables
(memory/modules/<test-module>/test-cases.md) and from test source attributes.

Usage:
    python DevTools/find_test.py --category 基础功能
    python DevTools/find_test.py --symbol ArrangeLayout_AppliesTheRegisteredSolution
    python DevTools/find_test.py --category 异常处理 --symbol Throws
    python DevTools/find_test.py --module VeloxDev.Core.Test
    python DevTools/find_test.py --check
    python DevTools/find_test.py --list-categories

Output (one line per match):
    <path>:<line>\t<Class.Method>\t[<category>]\t<scenario>

Exit codes:
    0  matches found / check passed
    1  --check failed or no match
    2  usage error (for example an unknown category)

The canonical category list and table format live in
memory/specifications/test-case-specifications.md.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from dataclasses import dataclass, field
from pathlib import Path

CATEGORIES = (
    "基础功能",
    "备选流程",
    "分支覆盖",
    "状态同步",
    "边界条件",
    "异常处理",
    "并发竞态",
    "兼容性",
    "性能预算",
    "压力长稳",
    "安全权限",
    "集成验证",
)

TABLE_COLUMNS = ("测试类别", "场景描述", "符号", "输入", "预期")
TEST_ATTR = re.compile(
    r"^\s*\[(?:\s*(?:Microsoft\.VisualStudio\.TestTools\.UnitTesting\.)?)(TestMethod|DataTestMethod|Test|Benchmark)\b"
)
CATEGORY_ATTR = re.compile(r'TestCategory(?:Attribute)?\s*\(\s*"([^"]+)"')
CLASS_DECL = re.compile(
    r"^\s*(?:\[[^\]]*\]\s*)*"
    r"(?:(?:public|private|protected|internal|file|sealed|abstract|static|partial)\s+)*"
    r"(?:class|struct)\s+(\w+)"
)
METHOD_DECL = re.compile(
    r"\b(?:void|Task(?:<[^>]*>)?|ValueTask(?:<[^>]*>)?|string|int|bool|double|float|long|object"
    r"|TreeDefaultViewModel\??|VeloxTree\??|[A-Z][\w.]*(?:<[^>]*>)?\??)"
    r"\s+(\w+)\s*\("
)


@dataclass
class SourceTest:
    path: str
    line: int
    cls: str
    method: str
    categories: list[str] = field(default_factory=list)


@dataclass
class TableRow:
    module: str
    path: str
    line: int
    category: str
    scenario: str
    symbol: str
    input: str
    expected: str


@dataclass
class Match:
    path: str
    line: int
    symbol: str
    category: str
    scenario: str
    module: str
    table_path: str = ""
    table_line: int = 0
    input: str = ""
    expected: str = ""

    def as_dict(self) -> dict:
        return {
            "path": self.path,
            "line": self.line,
            "symbol": self.symbol,
            "category": self.category,
            "scenario": self.scenario,
            "input": self.input,
            "expected": self.expected,
            "module": self.module,
            "table_path": self.table_path,
            "table_line": self.table_line,
        }


def find_repo_root() -> Path:
    here = Path(__file__).resolve().parent
    for candidate in (here.parent, *here.parents):
        if (candidate / "Src" / "Test").is_dir():
            return candidate
    raise SystemExit("cannot locate repository root (Src/Test not found)")


def strip_comment(line: str) -> str:
    return line.split("//", 1)[0]


def parse_sources(root: Path) -> tuple[list[SourceTest], dict[str, list[SourceTest]], dict[str, list[SourceTest]]]:
    tests: list[SourceTest] = []
    test_root = root / "Src" / "Test"
    for path in sorted(test_root.rglob("*.cs")):
        if "bin" in path.parts or "obj" in path.parts:
            continue
        try:
            lines = path.read_text(encoding="utf-8-sig").splitlines()
        except (OSError, UnicodeDecodeError):
            continue
        rel = path.relative_to(root).as_posix()
        class_stack: list[tuple[str, int]] = []
        depth = 0
        class_categories: dict[str, list[str]] = {}
        i = 0
        while i < len(lines):
            raw = lines[i]
            code = strip_comment(raw)
            m_cls = CLASS_DECL.match(code)
            if m_cls:
                name = m_cls.group(1)
                class_stack.append((name, depth + code.count("{") - code.count("}")))
                class_categories.setdefault(name, [])
                for k in range(max(0, i - 8), i):
                    class_categories[name].extend(CATEGORY_ATTR.findall(lines[k]))
            depth += code.count("{") - code.count("}")
            while class_stack and class_stack[-1][1] > depth:
                class_stack.pop()
            cls = class_stack[-1][0] if class_stack else ""

            m_attr = TEST_ATTR.match(raw)
            if m_attr:
                attr_categories: list[str] = []
                # Category attributes may sit on the same line or the lines around the test attribute.
                for k in range(max(0, i - 4), min(len(lines), i + 12)):
                    attr_categories.extend(CATEGORY_ATTR.findall(lines[k]))
                method = None
                method_line = 0
                for j in range(i, min(len(lines), i + 16)):
                    if j > i and TEST_ATTR.match(lines[j]):
                        break
                    m_meth = METHOD_DECL.search(strip_comment(lines[j]))
                    if m_meth and not re.search(r"\bclass\b|\bstruct\b", strip_comment(lines[j])):
                        method = m_meth.group(1)
                        method_line = j + 1
                        break
                if method:
                    cats = attr_categories or list(class_categories.get(cls, []))
                    test = SourceTest(rel, method_line, cls, method, cats)
                    tests.append(test)
                    i += 1
                    continue
            i += 1
    by_symbol: dict[str, list[SourceTest]] = {}
    by_qualified: dict[str, list[SourceTest]] = {}
    for t in tests:
        by_symbol.setdefault(t.method, []).append(t)
        by_qualified.setdefault(f"{t.cls}.{t.method}", []).append(t)
    return tests, by_symbol, by_qualified


def split_row(line: str) -> list[str]:
    stripped = line.strip()
    if not (stripped.startswith("|") and stripped.endswith("|")):
        return []
    return [cell.strip() for cell in stripped.strip("|").split("|")]


def parse_tables(root: Path) -> tuple[list[TableRow], list[str]]:
    rows: list[TableRow] = []
    errors: list[str] = []
    modules_dir = root / "memory" / "modules"
    if not modules_dir.is_dir():
        return rows, errors
    for path in sorted(modules_dir.glob("*/test-cases.md")):
        module = path.parent.name
        rel = path.relative_to(root).as_posix()
        lines = path.read_text(encoding="utf-8-sig").splitlines()
        header_index = None
        for idx, line in enumerate(lines):
            cells = split_row(line)
            if cells and cells[0] == "测试类别" and all(c in cells for c in TABLE_COLUMNS):
                header_index = idx
                break
        if header_index is None:
            errors.append(f"{rel}: missing header with columns {' | '.join(TABLE_COLUMNS)}")
            continue
        header = split_row(lines[header_index])
        positions = {name: header.index(name) for name in TABLE_COLUMNS}
        idx = header_index + 1
        if idx < len(lines) and set(split_row(lines[idx])) <= {"---", ":---", "---:", ":---:"}:
            idx += 1
        while idx < len(lines):
            line = lines[idx]
            idx += 1
            cells = split_row(line)
            if not cells:
                if line.strip() and not line.strip().startswith("<!--"):
                    errors.append(f"{rel}:{idx}: table row is not a pipe-delimited row")
                continue
            if len(cells) < len(header):
                errors.append(f"{rel}:{idx}: expected {len(header)} cells, found {len(cells)}")
                continue
            value = lambda name: cells[positions[name]].replace("`", "").strip()
            rows.append(
                TableRow(
                    module=module,
                    path=rel,
                    line=idx,
                    category=value("测试类别"),
                    scenario=value("场景描述"),
                    symbol=value("符号"),
                    input=value("输入"),
                    expected=value("预期"),
                )
            )
    return rows, errors


def resolve_symbol(
    symbol: str,
    by_symbol: dict[str, list[SourceTest]],
    by_qualified: dict[str, list[SourceTest]],
) -> list[SourceTest]:
    symbol = symbol.strip().strip("`")
    if "." in symbol:
        cls, method = symbol.rsplit(".", 1)
        hits = by_qualified.get(f"{cls}.{method}", [])
        if hits:
            return hits
        symbol = method
    return by_symbol.get(symbol, [])


def source_module(path: str) -> str:
    parts = Path(path).parts
    # Src/Test/Functional/Unit/Core/<Project>/... or Src/Test/Performance/<Area>/<Project>/...
    if len(parts) >= 3:
        return parts[-1].removesuffix(".cs")
    return ""


def build_matches(
    args: argparse.Namespace,
    root: Path,
    rows: list[TableRow],
    by_symbol: dict[str, list[SourceTest]],
    by_qualified: dict[str, list[SourceTest]],
) -> list[Match]:
    category = args.category
    symbol = args.symbol
    module = args.module.lower() if args.module else None
    project = args.project.lower() if args.project else None
    scenario = args.scenario.lower() if args.scenario else None
    input_filter = args.input.lower() if args.input else None

    matches: list[Match] = []
    seen: set[tuple[str, int, str]] = set()

    def add_source(t: SourceTest, row: TableRow | None) -> None:
        key = (t.path, t.line, f"{t.cls}.{t.method}")
        if key in seen:
            return
        seen.add(key)
        matches.append(
            Match(
                path=t.path,
                line=t.line,
                symbol=f"{t.cls}.{t.method}",
                category=(row.category if row else (t.categories[0] if t.categories else "")),
                scenario=(row.scenario if row else ""),
                module=(row.module if row else Path(t.path).parts[4] if len(Path(t.path).parts) > 4 else ""),
                table_path=(row.path if row else ""),
                table_line=(row.line if row else 0),
                input=(row.input if row else ""),
                expected=(row.expected if row else ""),
            )
        )

    for row in rows:
        if category and row.category != category:
            continue
        if module and module not in row.module.lower():
            continue
        if symbol and symbol.lower() not in row.symbol.lower():
            continue
        if scenario and scenario not in (row.scenario + " " + row.expected).lower():
            continue
        if input_filter and input_filter not in row.input.lower():
            continue
        hits = resolve_symbol(row.symbol, by_symbol, by_qualified)
        if project:
            hits = [h for h in hits if project in h.path.lower()]
            if not hits:
                continue
        for hit in hits:
            add_source(hit, row)

    # Symbol search straight from Src/Test covers tests that have no table row yet.
    if symbol:
        candidates = resolve_symbol(symbol, by_symbol, by_qualified)
        for t in candidates:
            if symbol.lower() not in t.method.lower() and symbol.lower() not in f"{t.cls}.{t.method}".lower():
                continue
            if category and category not in t.categories:
                # A table row may still carry the category; already handled above.
                if not any(m.path == t.path and m.line == t.line for m in matches):
                    continue
            if module and module not in t.path.lower():
                continue
            if project and project not in t.path.lower():
                continue
            add_source(t, None)

    matches.sort(key=lambda m: (m.path, m.line, m.symbol))
    return matches


def run_check(
    rows: list[TableRow],
    errors: list[str],
    by_symbol: dict[str, list[SourceTest]],
    by_qualified: dict[str, list[SourceTest]],
) -> int:
    for row in rows:
        if row.category not in CATEGORIES:
            errors.append(
                f"{row.path}:{row.line}: unknown category '{row.category}' "
                f"(expected one of: {', '.join(CATEGORIES)})"
            )
        if not row.symbol:
            errors.append(f"{row.path}:{row.line}: empty symbol")
            continue
        if not resolve_symbol(row.symbol, by_symbol, by_qualified):
            errors.append(f"{row.path}:{row.line}: symbol '{row.symbol}' not found under Src/Test")
        if not row.scenario:
            errors.append(f"{row.path}:{row.line}: empty scenario")
        if not row.expected:
            errors.append(f"{row.path}:{row.line}: empty expected")
    if errors:
        for err in errors:
            print(f"error: {err}", file=sys.stderr)
        print(f"FAILED: {len(errors)} problem(s)", file=sys.stderr)
        return 1
    print(f"ok: {len(rows)} test case row(s) across tables")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Find VeloxDev test cases under Src/Test")
    parser.add_argument("--category", help="standard test category")
    parser.add_argument("--symbol", help="test method name (or Class.Method)")
    parser.add_argument("--module", help="test module name or path fragment")
    parser.add_argument("--project", help="test project name or path fragment")
    parser.add_argument("--scenario", help="substring of scenario or expected text")
    parser.add_argument("--input", help="substring of input text")
    parser.add_argument("--json", action="store_true", help="emit JSON")
    parser.add_argument("--check", action="store_true", help="validate test-case tables")
    parser.add_argument("--list-categories", action="store_true", help="print standard categories")
    args = parser.parse_args()

    if args.list_categories:
        print("\n".join(CATEGORIES))
        return 0
    if args.category and args.category not in CATEGORIES:
        print(
            f"error: unknown category '{args.category}'. Valid categories: {', '.join(CATEGORIES)}",
            file=sys.stderr,
        )
        return 2

    root = find_repo_root()
    _, by_symbol, by_qualified = parse_sources(root)
    rows, table_errors = parse_tables(root)

    if args.check:
        return run_check(rows, table_errors, by_symbol, by_qualified)

    if table_errors and not args.json:
        for err in table_errors:
            print(f"warning: {err}", file=sys.stderr)

    matches = build_matches(args, root, rows, by_symbol, by_qualified)
    if args.json:
        print(json.dumps([m.as_dict() for m in matches], ensure_ascii=False, indent=2))
    else:
        for m in matches:
            tag = f"[{m.category}]" if m.category else ""
            print(f"{m.path}:{m.line}\t{m.symbol}\t{tag}\t{m.scenario}")
    if not matches and not args.check:
        print("no matching test case found", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
