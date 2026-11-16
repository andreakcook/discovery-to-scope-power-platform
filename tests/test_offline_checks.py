"""Offline checks that run without .NET, Dataverse or Azure (CI runs these beside the C# tests).

1. The solution source matches its spec (tools/generate_solution.py) and every XML and JSON file parses.
2. The Claude assist fixture fits the data model: every value is an allowed choice, keys are unique,
   titles fit the Title column, Out of Scope items carry no hours.
3. The hours in the sample statement of work match the fixture and the effort-size mapping.
4. Copy rules: no em dashes and none of the banned words in anything a reader sees.

Run: python3 -m unittest discover -s tests
"""
import importlib.util
import json
import pathlib
import re
import subprocess
import sys
import unittest
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parents[1]
FIXTURE = ROOT / "src" / "DiscoveryToScope.Assist" / "Fixtures" / "scope-assist-fixture.json"
SAMPLE = ROOT / "docs" / "sample-sow.html"
DECLINED_IN_SEED = json.loads((ROOT / "seed" / "riverbend-session.json").read_text())["review"]["declinedKey"]


def generator():
    spec = importlib.util.spec_from_file_location("generate_solution", ROOT / "tools" / "generate_solution.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def effort_hours():
    source = (ROOT / "src" / "DiscoveryToScope.Core" / "EstimateLineGuard.cs").read_text()
    mapping = re.search(r'Default = Parse\("([^"]+)"\)', source).group(1)
    return {size: float(hours) for size, hours in (pair.split("=") for pair in mapping.split(";"))}


class SolutionSource(unittest.TestCase):
    def test_matches_its_spec(self):
        result = subprocess.run([sys.executable, str(ROOT / "tools" / "generate_solution.py"), "--check"], capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_every_file_parses(self):
        files = list((ROOT / "solution").rglob("*"))
        for path in files:
            if path.suffix == ".xml":
                ET.parse(path)
            elif path.suffix == ".json":
                json.loads(path.read_text())
        self.assertGreater(len(files), 30)


class FixtureMatchesTheDataModel(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.requirements = json.loads(FIXTURE.read_text())["requirements"]
        cls.choices = generator().CHOICES

    def test_counts(self):
        self.assertEqual(len(self.requirements), 15)
        self.assertEqual(sum(len(r["estimates"]) for r in self.requirements), 21)

    def test_keys_are_unique(self):
        keys = [r["key"] for r in self.requirements]
        self.assertEqual(len(keys), len(set(keys)))

    def test_every_value_is_an_allowed_choice(self):
        for requirement in self.requirements:
            for field in ("type", "priority", "fit"):
                self.assertIn(requirement[field], self.choices[field], f"{requirement['key']} {field}")
            for line in requirement["estimates"]:
                self.assertIn(line["phase"], self.choices["phase"], requirement["key"])
                self.assertIn(line["role"], self.choices["role"], requirement["key"])
                self.assertIn(line["size"], self.choices["effortsize"], requirement["key"])

    def test_every_field_the_schema_requires_is_present(self):
        for requirement in self.requirements:
            self.assertEqual(set(requirement), {"key", "title", "description", "type", "priority", "fit", "rationale", "estimates"})
            for line in requirement["estimates"]:
                self.assertEqual(set(line), {"phase", "role", "size", "assumptions"})

    def test_titles_fit_the_title_column(self):
        for requirement in self.requirements:
            self.assertLessEqual(len(requirement["title"]), 80, requirement["key"])

    def test_out_of_scope_carries_no_hours(self):
        for requirement in self.requirements:
            if requirement["fit"] == "Out of Scope":
                self.assertEqual(requirement["estimates"], [], requirement["key"])

    def test_no_salesforce_wording_left(self):
        self.assertNotIn("Salesforce", FIXTURE.read_text())


class SampleStatementOfWork(unittest.TestCase):
    def test_total_hours_match_the_fixture(self):
        hours = effort_hours()
        expected = sum(
            hours[line["size"]]
            for r in json.loads(FIXTURE.read_text())["requirements"]
            if r["key"] != DECLINED_IN_SEED and r["fit"] != "Out of Scope"
            for line in r["estimates"]
        )
        match = re.search(r'Total estimate</td><td class="num">([\d,]+)<', SAMPLE.read_text())
        self.assertIsNotNone(match)
        self.assertEqual(float(match.group(1).replace(",", "")), expected)
        self.assertEqual(expected, 416)

    def test_opens_with_the_question_and_leaves_out_the_declined_item(self):
        html = SAMPLE.read_text()
        self.assertLess(html.index("The question"), html.index("<h2>Scope</h2>"))
        self.assertNotIn("Member self-service mobile app", html)


class CopyRules(unittest.TestCase):
    BANNED = [r"\bfix(es|ed|ing)?\b", r"\beasy\b", r"\beasier\b", r"\broadmap\b", r"\bleverag", r"\binsights?\b",
              r"\bhand ?off\b", r"\bhanded off\b", r"\bsmall\b", r"\bmid-market\b", r"\b2n2\b", r"\bexpert", r"\bseamless"]

    def reader_facing_files(self):
        files = [ROOT / "README.md", FIXTURE, SAMPLE, ROOT / "seed" / "riverbend-session.json"]
        files += sorted((ROOT / "docs").glob("*.md"))
        files += sorted(f for f in (ROOT / "src").rglob("*.cs") if "/obj/" not in str(f) and "/bin/" not in str(f))
        files += sorted((ROOT / "demo").rglob("Program.cs"))
        files += sorted((ROOT / "solution").rglob("*.xml")) + sorted((ROOT / "solution").rglob("*.json"))
        files += [ROOT / "tools" / "generate_solution.py", ROOT / "deploy" / "plugin-steps.json"]
        return [f for f in files if f.exists()]

    def test_no_em_dashes(self):
        for path in self.reader_facing_files():
            self.assertNotIn("—", path.read_text(), path.name)

    def test_no_banned_words(self):
        for path in self.reader_facing_files():
            # "Fixed" is a Dataverse form setting (AutoExpand), not copy a reader sees.
            text = path.read_text().replace("<AutoExpand>Fixed</AutoExpand>", "").lower()
            for pattern in self.BANNED:
                self.assertIsNone(re.search(pattern, text), f"{pattern} in {path.relative_to(ROOT)}")


if __name__ == "__main__":
    unittest.main()
