"""Check the pinned Swift inventory and local source links. This is not a UI or feature test."""
import argparse
import hashlib
from pathlib import Path
import re
import subprocess


VERSION = "532241918aa390b93f94ccc7608ec8f4ce234999"
# Sorted POSIX paths under Sources at the revision above, LF after each.
NAMES_SHA256 = "27fc597de38f745d7251ec05987f1e056ff9f8a51a8d64fc83e9d4a274680d2d"
HERE = Path(__file__).resolve().parents[1]
DIRECTORY = "https://github.com/laogou717/dogsc/tree/" + VERSION + "/Sources/"


def verify(upstream=None):
    names = set()
    local = set()
    groups = 0
    folder = None
    document = (HERE / "对照索引.md").read_text(encoding="utf-8")
    for line in document.splitlines():
        if line.startswith("## "):
            section = re.fullmatch(r"## \[.+?\]\(" + re.escape(DIRECTORY) + r"([\w/]+)\)", line)
            if not section:
                raise ValueError("Incorrect upstream directory: " + line)
            folder = section[1]
        if not line.startswith("| ") or line.startswith(("| 工作流 ", "| --- ")):
            continue
        columns = [part.strip() for part in line.strip("|").split("|")]
        if not folder or len(columns) != 4 or not all(columns):
            raise ValueError("Incomplete map row: " + line)
        groups += 1
        swift = re.findall(r"`([^`]+)`", columns[1])
        paths = re.findall(r"\]\(((?:app|native|qa)/[\w.-]+)\)", columns[2])
        if not swift or not paths:
            raise ValueError("Missing mapping: " + line)
        for name in swift:
            source = folder + "/" + name + ".swift"
            if source in names:
                raise ValueError("Duplicate Swift entry: " + source)
            names.add(source)
        for path in paths:
            if not (HERE / path).is_file():
                raise ValueError("Broken source link: " + path)
            local.add(path)
    if upstream:
        revision = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
        if revision != VERSION:
            raise ValueError(f"Expected {VERSION}, got {revision}")
        root = upstream / "Sources"
        files = {p.relative_to(root).as_posix() for p in root.rglob("*.swift")}
        if files != names:
            raise ValueError(f"Missing {sorted(files - names)}, stale {sorted(names - files)}")
    inventory = "".join(name + "\n" for name in sorted(names)).encode("utf-8")
    if hashlib.sha256(inventory).hexdigest() != NAMES_SHA256:
        raise ValueError("Swift inventory changed. Check with --upstream against the pinned revision.")
    print(f"PASS source inventory {VERSION[:7]}: {len(names)} Swift paths, {groups} rows, {len(local)} Windows source links")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--upstream", type=Path, help="Optional DogSC checkout for an offline comparison")
    verify(parser.parse_args().upstream)
