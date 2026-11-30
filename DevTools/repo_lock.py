#!/usr/bin/env python3
"""Deprecated: forwards to coord.py.

Kept while live sessions still follow the directory-lease instructions.  The
old ``--root`` flag is translated to a database next to that root.
"""

from __future__ import annotations

import os
import sys
from pathlib import Path


def main() -> int:
    arguments = sys.argv[1:]
    if "--root" in arguments:
        index = arguments.index("--root")
        if index + 1 >= len(arguments):
            sys.stderr.write("--root needs a value\n")
            return 2
        root = arguments[index + 1]
        del arguments[index:index + 2]
        os.environ["VELOXDEV_COORD_DB"] = str(Path(root) / "coord.db")
    target = Path(__file__).with_name("coord.py")
    os.execv(sys.executable, [sys.executable, str(target), *arguments])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
