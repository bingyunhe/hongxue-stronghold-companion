import json
import tempfile
import unittest
from pathlib import Path

from check_release_readiness import APP, CREDIT, check_release, check_static


class ReadinessTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def write(self, path, text):
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")


class StaticTests(ReadinessTests):
    def setUp(self):
        super().setUp()
        self.docs = ("CODE_SIGNING_POLICY.md", "README.md", "README.en.md")
        for doc in self.docs:
            self.write(doc, CREDIT)
        self.write(".github/workflows/build.yml",
                   f"- uses: 'actions/cache/save@{'ab' * 20}' # v6\n"
                   "  uses: ./local/action\n  # uses: owner/repo@v1\n# {uses: org/repo@v1}\n")

    def test_static_needs_no_release_files(self):
        self.assertEqual(check_static(self.root), [])

    def test_each_credit_is_required(self):
        for doc in self.docs:
            with self.subTest(doc=doc):
                self.write(doc, "SignPath")
                self.assertIn(doc, check_static(self.root)[0])
                self.write(doc, CREDIT)

    def test_unpinned_steps_and_reusable_workflows(self):
        for line in ("- uses: actions/checkout@v7 # tag",
                     '  "uses": "org/repo/.github/workflows/build.yml@main"',
                     "  uses: org/repo@" + "a" * 39,
                     "  uses: org/repo@" + "a" * 41,
                     "  uses: org/repo@" + "z" * 40,
                     "- {name: Build, uses: org/repo@v1}"):
            with self.subTest(line=line):
                self.write(".github/workflows/other.yml", "steps:\n" + line)
                self.assertIn("other.yml:2", check_static(self.root)[0])


class ReleaseTests(ReadinessTests):
    def setUp(self):
        super().setUp()
        self.write(APP, "<Project><PropertyGroup><Version>1.13.3</Version></PropertyGroup></Project>")
        self.write("src/Core/Core.csproj", "<Project/>")
        self.write("CHANGELOG.md", "## v1.13.3\n")
        self.write("RELEASE_NOTES.md", "# Release v1.13.3\n")
        self.record = {"Version": "v1.13.3", "Highlights": [{"Title": "Feature", "Summary": "Details"}]}

    def check(self):
        self.write("data/update-history.json", json.dumps([{"Version": "v1.13.2"}, self.record]))
        return check_release(self.root, "1.13.3")

    def test_valid_release_and_legacy_history(self):
        self.assertEqual(self.check(), [])
        self.write("CHANGELOG.md", "## 1.13.3 · 2026-12-27")
        self.assertEqual(self.check(), [])

    def test_app_requires_version_and_other_projects_must_agree(self):
        self.write(APP, "<Project/>")
        self.write("src/Core/Core.csproj",
                   "<Project><PropertyGroup><Version>1.13.2</Version></PropertyGroup></Project>")
        errors = "\n".join(self.check())
        self.assertIn(APP.name, errors)
        self.assertIn("Core.csproj", errors)

    def test_version_must_match_exactly(self):
        self.write("CHANGELOG.md", "See v1.13.3\n## v1.13.30")
        self.write("RELEASE_NOTES.md", "v1.13.30")
        self.record["Version"] = "v1.13.30"
        errors = "\n".join(self.check())
        for path in ("CHANGELOG.md", "RELEASE_NOTES.md", "update-history.json"):
            self.assertIn(path, errors)

    def test_empty_or_unfinished_notes(self):
        for notes in ("  ", "v1.13.3 TODO", "v1.13.3 tbd", "v1.13.3 TODO补充"):
            with self.subTest(notes=notes):
                self.write("RELEASE_NOTES.md", notes)
                self.assertIn("RELEASE_NOTES.md", self.check()[0])

    def test_missing_or_empty_highlights(self):
        del self.record["Highlights"]
        self.assertIn("Highlights", self.check()[0])
        self.record["Highlights"] = []
        self.assertIn("Highlights", self.check()[0])

    def test_each_highlight_requires_title_and_summary(self):
        self.record["Highlights"].append({"Title": "  "})
        errors = "\n".join(self.check())
        self.assertIn("highlight 2 needs a non-empty Title", errors)
        self.assertIn("highlight 2 needs a non-empty Summary", errors)


if __name__ == "__main__":
    unittest.main()
