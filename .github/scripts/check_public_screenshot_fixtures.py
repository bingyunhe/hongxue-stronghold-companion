"""Require LocalScreenshot on tests using the repository's private fixture sources."""

import argparse
import re
import subprocess
from pathlib import Path


# These variables configure the test host or its output, rather than supplying inputs.
TEST_SETTINGS = {"ASPASSISTANT_SETTINGS_DIR", "ASPASSISTANT_TEST_RESULTS_DIR",
                 "ASPASSISTANT_EXPORT_TRACKING_PREVIEWS", "ASPASSISTANT_BENCH_OUTPUT",
                 "ASPASSISTANT_SAVE_UI_SHOTS"}
ENV_READ = re.compile(r'GetEnvironmentVariable\(\s*"(ASPASSISTANT_[A-Z_0-9]+)"')
METHOD = re.compile(
    r"^(?P<attributes>(?: {4}\[[^\n]+\]\n)*)"
    r" {4}(?:(?:public|internal|private|protected|static|async|sealed|override|virtual|partial|new) )+"
    r"[^\n=;{}]+?\b(?P<name>\w+)(?:<[^>\n]+>)?\(", re.MULTILINE,
)
REFERENCES = re.compile(r"\b(?:(\w+)\.)?(\w+)\s*(?=\(|,|\))")
TEST = re.compile(r"\[(?:Fact|Theory)\b")
TRAIT = re.compile(r'Trait\(\s*"Category"\s*,\s*"LocalScreenshot"\s*\)')


def check(project):
    repo = project.parent.parent
    fixture_prefix = f"/src/{project.name}/TestData/"
    private_names = set()
    for line in (repo / ".gitignore").read_text(encoding="utf-8").splitlines():
        if line.startswith(fixture_prefix):
            name = Path(line).name
            private_names.add(name)
            if name.endswith(".bmp"):
                private_names.add(Path(name).stem)

    paths = subprocess.check_output(
        ["git", "-C", str(project), "ls-files", "--cached", "--others", "--exclude-standard", "-z", "--", "*.cs"],
    ).decode("utf-8").split("\0")
    methods = []
    fixture_methods = set()
    for relative in sorted(set(paths) - {""}):
        path = project / relative
        source = path.read_text(encoding="utf-8-sig")
        members = list(METHOD.finditer(source))
        for index, member in enumerate(members):
            end = members[index + 1].start() if index + 1 < len(members) else len(source)
            block = source[member.start():end]
            attributes = member["attributes"]
            name = member["name"]
            # The marked reads are conditional extras after the public assertions.
            required = "\n".join(line for line in block.splitlines() if "// Optional screenshot:" not in line)
            env = {match[1] for match in ENV_READ.finditer(required)} - TEST_SETTINGS
            strings = re.findall(r'"([^"\r\n]*)"', required)
            if env or any(value in private_names or value.startswith("data/samples/") for value in strings):
                fixture_methods.add((path.stem, name))
            references = {(owner or path.stem, method) for owner, method in REFERENCES.findall(block)}
            methods.append((path.stem, name, relative, attributes, references))

    while True:
        callers = {(owner, name) for owner, name, _, _, refs in methods if fixture_methods & refs}
        if callers <= fixture_methods:
            break
        fixture_methods.update(callers)

    missing = [f"{relative}: {name}" for owner, name, relative, attrs, _ in methods
               if (owner, name) in fixture_methods and TEST.search(attrs) and not TRAIT.search(attrs)]
    if missing:
        raise SystemExit("Private screenshot tests must declare Category=LocalScreenshot:\n" + "\n".join(missing))
    print("Private screenshot fixture classification passed.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path)
    check(parser.parse_args().project.resolve())
