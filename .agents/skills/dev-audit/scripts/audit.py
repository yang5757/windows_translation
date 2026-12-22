"""Single-writer project audit trail. Run from the target project root."""
import argparse
from datetime import datetime, timezone
import os
from pathlib import Path
import re
import stat
import sys

FIELDS = ("timestamp", "task", "phase", "decision", "reason", "evidence", "result")
HEADER = "\t".join(FIELDS)


def cell(value):
    value = " ".join(value.split())
    if not value or any(ord(ch) < 32 for ch in value):
        raise ValueError("Empty field or control character")
    if value.lstrip("\ufeff").startswith(("=", "+", "-", "@")):
        return "'" + value
    return value


def location(task):
    if not re.fullmatch(r"[a-z0-9][a-z0-9_-]{0,63}", task):
        raise ValueError("Use a short lowercase task ID with digits, hyphens or underscores")
    if re.fullmatch(r"con|prn|aux|nul|(?:com|lpt)[0-9]", task):
        raise ValueError("Reserved task ID")
    root = Path.cwd() / ".agents"
    target = root / "audit" / (task + ".tsv")
    for path in (root, target.parent, target):
        try:
            info = path.lstat()
        except FileNotFoundError:
            continue
        if stat.S_ISLNK(info.st_mode) or (
            getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
        ):
            raise ValueError(f"Refusing linked path: {path}")
        if path == target and (not stat.S_ISREG(info.st_mode) or info.st_nlink > 1):
            raise ValueError("Expected an unshared regular file")
    if not root.is_dir():
        raise ValueError("Run from project root with .agents/")
    return target


def inspect_log(path, task):
    count, last = 0, None
    with path.open(encoding="utf-8") as source:
        if source.readline() != HEADER + "\n":
            raise ValueError("Unexpected TSV header")
        for number, line in enumerate(source, 2):
            row = line.rstrip("\n").split("\t")
            if not line.endswith("\n") or len(row) != len(FIELDS) or row[1] != task:
                raise ValueError(f"Invalid row {number}")
            if any(cell(value) != value for value in row):
                raise ValueError(f"Unsafe field in row {number}")
            stamp = datetime.fromisoformat(row[0].replace("Z", "+00:00"))
            if stamp.tzinfo != timezone.utc:
                raise ValueError(f"Expected UTC in row {number}")
            count += 1
            last = row
    return count, last


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    for action in ("init", "append", "validate", "summary"):
        cmd = commands.add_parser(action)
        cmd.add_argument("task")
        if action == "append":
            for field in FIELDS[2:]:
                cmd.add_argument("--" + field, required=True)
    args = parser.parse_args()
    path = location(args.task)
    if args.action == "append":
        row = [datetime.now(timezone.utc).isoformat(), args.task]
        row.extend(cell(getattr(args, key)) for key in FIELDS[2:])
    if args.action in ("init", "append") and not path.exists():
        path.parent.mkdir(exist_ok=True)
        with path.open("x", encoding="utf-8", newline="\n") as log:
            log.write(HEADER + "\n")
    count, last = inspect_log(path, args.task)
    if args.action == "append":
        with path.open("a", encoding="utf-8", newline="\n") as log:
            log.write("\t".join(row) + "\n")
        count += 1
    print(f"{path.name} | {count} records")
    if args.action == "summary" and last:
        print("Last decision:", last[3])
        print("Result:", last[-1])
        print("Evidence:", last[-2])


if __name__ == "__main__":
    if os.name == "nt" and not os.environ.get("PYTHONIOENCODING"):
        sys.stdout.reconfigure(encoding="utf-8")
    try:
        main()
    except (OSError, ValueError) as error:
        print(f"ERROR: {error}", file=sys.stderr)
        sys.exit(2)
