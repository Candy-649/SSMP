import json
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path


def git_diff(*args):
    return subprocess.check_output([
        "git", "diff", "--no-color", "--no-ext-diff", "--no-textconv", *args,
    ])


def get_changed_lines(base):
    changes = git_diff(
        "--find-renames", "--diff-filter=AMR", "--name-status", "-z",
        base, "HEAD", "--", "*.cs",
    )
    entries = iter(os.fsdecode(changes).split("\0")[:-1])
    files = {}
    for status in entries:
        original = next(entries)
        renamed = status.startswith("R")
        filename = next(entries) if renamed else original
        paths = [original, filename] if renamed else [filename]
        patch = git_diff(
            "--find-renames", "--unified=0", base, "HEAD", "--",
            *(f":(literal){path}" for path in paths),
        )
        hunks = re.findall(rb"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", patch, re.MULTILINE)
        lines = [range(int(start), int(start) + int(count or b"1")) for start, count in hunks]
        if any(lines):
            files[filename] = lines
    return files


def main(base):
    files = get_changed_lines(base)
    if not files:
        print("No added or modified C# lines.")
        return 0

    with tempfile.TemporaryDirectory() as report_dir:
        result = subprocess.run([
            "dotnet", "format", "whitespace", ".", "--folder", "--verify-no-changes",
            "--verbosity", "quiet", "--report", report_dir,
            "--include", *(f"./{name}" for name in files),
        ])
        if result.returncode != 2:
            return result.returncode
        report = Path(report_dir, "format-report.json")
        changes = json.loads(report.read_text(encoding="utf-8-sig"))

    failed = False
    for file in changes:
        filename = Path(file["FilePath"]).relative_to(Path.cwd()).as_posix()
        for change in file["FileChanges"]:
            line = change["LineNumber"]
            if any(line in lines for lines in files.get(filename, ())):
                print(f"{filename}:{line}:{change['CharNumber']}: {change['FormatDescription']}")
                failed = True
    return int(failed)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
