"""The paired Windows preview and Android Internal share a single public issuer."""
import base64
import hashlib
import re
import unittest
from pathlib import Path
from xml.etree import ElementTree

APP = Path(__file__).resolve().parents[1] / "Chummer.Avalonia"


class WorkspaceOriginPreviewTests(unittest.TestCase):
    def test_registration_is_compiled_only_for_the_selected_preview(self):
        items = ElementTree.parse(APP / "Chummer.Avalonia.csproj").findall("ItemGroup/Compile")
        item = "App.WorkspaceOrigin.cs"
        rows = [node for node in items if item in (node.get("Include"), node.get("Remove"))]
        self.assertEqual(len(rows), 2)
        self.assertEqual(rows[0].attrib, {"Remove": item})
        self.assertEqual(rows[1].get("Include"), item)
        self.assertEqual(rows[1].get("Condition").split(" and "), [
            "'$(ChummerPairedWorkspaceOrigin)' == 'true'",
            "'$(RuntimeIdentifier)' == 'win-x64'",
            "'$(Configuration)' == 'Release'",
            "'$(ChummerDesktopReleaseChannel)' == 'preview'",
        ])
        bootstrap = (APP / "App.axaml.cs").read_text(encoding="utf-8")
        self.assertEqual(bootstrap.count("RegisterWorkspaceOrigin(services);"), 1)
        self.assertLess(bootstrap.index("RegisterWorkspaceOrigin(services);"),
                        bootstrap.index("services.AddChummerLocalRuntimeClient("))

    def test_embedded_public_identity_matches_the_android_internal_pin(self):
        code = (APP / "App.WorkspaceOrigin.cs").read_text(encoding="utf-8")
        self.assertIn("if (OperatingSystem.IsWindows())", code)
        match = re.search(
            r'services\.AddSingleton\(new WorkspaceOriginTrustConfiguration\(\s*'
            r'"([^"]+)",\s*"([^"]+)"\)\);', code)
        self.assertIsNotNone(match)
        self.assertEqual(match.group(1), "chummer-run-workspace-origin-20261124")
        public_key = base64.b64decode(match.group(2), validate=True)
        self.assertEqual(hashlib.sha256(public_key).hexdigest(),
                         "9ded2e1a05f40ecdce0cf070429b0b1f340f46549c93da9fc600b02af0e8c148")
