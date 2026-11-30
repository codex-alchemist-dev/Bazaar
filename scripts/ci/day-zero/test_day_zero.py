"""Unit tests for the day-zero pipeline scripts. Offline: network calls are replaced with fixtures.

Run: python3 -m unittest discover -s scripts/ci/day-zero
"""
import importlib.util
import os
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))


def load(name):
    spec = importlib.util.spec_from_file_location(name, os.path.join(HERE, name + ".py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


common = load("common")
nextdn = load("next_dotnet_preview")
ext = load("external_versions_check")
pkgs = load("preview_packages")
scope = load("projects_for_package")


class VersionOrdering(unittest.TestCase):
    def test_prerelease_sorts_before_release(self):
        self.assertLess(common.parse_version("4.0.0-rc.1"), common.parse_version("4.0.0"))
        self.assertLess(common.parse_version("2.6.0"), common.parse_version("2.6.1-develop.10"))

    def test_numeric_prerelease_parts_compare_numerically(self):
        self.assertLess(common.parse_version("1.0.0-rc.2"), common.parse_version("1.0.0-rc.10"))

    def test_newest_filters_by_kind(self):
        v = ["1.0.0", "1.1.0", "2.0.0-rc1"]
        self.assertEqual(common.newest(v, False), "1.1.0")
        self.assertEqual(common.newest(v, True), "2.0.0-rc1")


class DotnetPreview(unittest.TestCase):
    def test_skips_when_everything_is_ga(self):
        index = {"releases-index": [
            {"channel-version": "11.0", "support-phase": "active", "latest-release": "11.0.0", "latest-sdk": "11.0.100"},
            {"channel-version": "10.0", "support-phase": "active", "latest-release": "10.0.15", "latest-sdk": "10.0.404"}]}
        out = nextdn.pick(index)
        self.assertEqual(out["found"], "false")
        self.assertTrue(out["reason"])

    def test_picks_the_newest_preview_major(self):
        index = {"releases-index": [
            {"channel-version": "11.0", "support-phase": "active", "latest-release": "11.0.0", "latest-sdk": "11.0.100"},
            {"channel-version": "12.0", "support-phase": "preview", "latest-release": "12.0.0-preview.1", "latest-sdk": "12.0.100-preview.1"}]}
        out = nextdn.pick(index)
        self.assertEqual((out["found"], out["channel"], out["sdk"]), ("true", "12.0", "12.0.100-preview.1"))

    def test_unreachable_index_skips(self):
        self.assertEqual(nextdn.pick(None)["found"], "false")


class ExternalVersions(unittest.TestCase):
    def test_classify(self):
        self.assertEqual(ext.classify("50.0.1", "51.0.0", None)[0], "RED")
        self.assertEqual(ext.classify("51.0.0", "51.0.0", "52.0.0-rc1")[0], "YELLOW")
        self.assertEqual(ext.classify("51.0.0", "51.0.0", None)[0], "GREEN")
        self.assertEqual(ext.classify(None, "9.2.1", None)[0], "YELLOW")
        self.assertEqual(ext.classify("1.0.0", None, None)[0], "YELLOW")

    def test_github_source_skips_drafts_and_splits_prereleases(self):
        ext.get_json = lambda url, token=None, timeout=30: [
            {"tag_name": "v51.0.0", "prerelease": False}, {"tag_name": "v50.0.2", "prerelease": False},
            {"tag_name": "v52.0.0-rc1", "prerelease": True}, {"tag_name": "v99.0.0", "draft": True}]
        latest, pre = ext.upstream_github({"repo": "x/y", "tag_regex": r"^v(\d+\.\d+\.\d+(?:-rc\d)?)$"})
        self.assertEqual((latest, pre), ("51.0.0", "52.0.0-rc1"))

    def test_manifest_is_valid_and_pins_resolve(self):
        import json
        root = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
        with open(os.path.join(root, "deps", "external-versions.json"), encoding="utf-8") as fh:
            manifest = json.load(fh)
        ids = [t["id"] for t in manifest["tools"]]
        self.assertEqual(len(ids), len(set(ids)))
        for t in manifest["tools"]:
            self.assertIn(t["upstream"]["type"], ext.FETCH)
            if "pin_from" in t:
                self.assertIsNotNone(ext.read_pin(root, t["pin_from"]), f"pin_from for {t['id']} no longer matches its file")
            else:
                self.assertIn("pinned", t)


class PackageScope(unittest.TestCase):
    def test_finds_referencing_project_and_its_tests(self):
        with tempfile.TemporaryDirectory() as root:
            def write(rel, body):
                path = os.path.join(root, rel)
                os.makedirs(os.path.dirname(path), exist_ok=True)
                with open(path, "w", encoding="utf-8") as fh:
                    fh.write(body)
            write("src/A/A.csproj", '<Project><ItemGroup><PackageReference Include="Foo.Bar" /></ItemGroup></Project>')
            write("src/B/B.csproj", '<Project><ItemGroup><ProjectReference Include="..\\A\\A.csproj" /></ItemGroup></Project>')
            write("tests/B.Tests/B.Tests.csproj", '<Project><ItemGroup><ProjectReference Include="../../src/B/B.csproj" /></ItemGroup></Project>')
            write("tests/C.Tests/C.Tests.csproj", "<Project />")
            import contextlib, io
            buf = io.StringIO()
            with contextlib.redirect_stdout(buf):
                import sys
                old = sys.argv
                sys.argv = ["x", "Foo.Bar", root]
                try:
                    scope.main()
                finally:
                    sys.argv = old
            out = dict(line.split("=", 1) for line in buf.getvalue().splitlines())
            self.assertEqual(out["build"].replace("\\", "/").split(root.replace("\\", "/"))[-1].strip("/"), "src/A/A.csproj")
            self.assertIn("B.Tests", out["test"])
            self.assertNotIn("C.Tests", out["test"])


if __name__ == "__main__":
    unittest.main()
