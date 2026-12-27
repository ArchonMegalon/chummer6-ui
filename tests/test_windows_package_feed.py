"""Offline intake checks. No SDK, sibling repository, live network or product build."""
import copy
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import shutil
import stat
import subprocess
import tempfile
import unittest
from unittest import mock
import urllib.request
import warnings
import zipfile


ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location("windows_package_feed", ROOT / "scripts/fetch-windows-package-feed.py")
feed = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(feed)
OWNER_SPEC = importlib.util.spec_from_file_location("owner", ROOT / "scripts/ai/pinned_windows_owner_feed.py")
owner = importlib.util.module_from_spec(OWNER_SPEC)
OWNER_SPEC.loader.exec_module(owner)


def zip_bytes(entries):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as archive:
        with warnings.catch_warnings():
            warnings.simplefilter("ignore", UserWarning)
            for name, content in entries:
                archive.writestr(name, content)
    with zipfile.ZipFile(buffer) as archive:
        stored = [info.orig_filename for info in archive.infolist()]
    for name, seen in zip([name for name, _ in entries], stored):
        wanted = name.filename if isinstance(name, zipfile.ZipInfo) else name
        if wanted != seen:
            raise AssertionError(
                f"fixture fidelity: requested member {wanted!r} but zipfile stored {seen!r}; "
                "zipfile normalized the name. Hostile names must be built with a raw ZipInfo "
                "whose .filename is assigned directly.")
    return buffer.getvalue()


def package_bytes(package_id, version, extra=()):
    xml = (f'<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">'
           f'<metadata><id>{package_id}</id><version>{version}</version></metadata></package>')
    return zip_bytes([(f"{package_id}.nuspec", xml), ("lib/net10.0/fixture.dll", b"fixture"), *extra])


def pin(content):
    return {"sha256": hashlib.sha256(content).hexdigest(), "sizeBytes": len(content)}


class IntakeTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.output = self.root / "feed"
        self.cache = self.root / "cache"
        self.cache.mkdir()
        self.lock_path = self.root / "lock.json"
        self.manifest_path = self.root / "sources.json"
        self.lock, self.packages = {}, {}
        for key, count in feed.FEEDS.items():
            rows = []
            for index in range(count):
                package_id, version = f"Chummer.{key}{index}", "0.1.0-preview"
                filename = f"{package_id}.{version}.nupkg"
                content = package_bytes(package_id, version)
                rows.append({"fileName": filename, "packageId": package_id, "version": version, **pin(content)})
                self.packages[filename] = content
            self.lock[key] = {"packages": rows}
        self.bundle = zip_bytes([(f"packages/{n}", c) for n, c in self.packages.items()])
        self.manifest = {"schemaVersion": 1, "unavailablePackages": [], "assets": [{
            "fileName": "fixture.zip", "kind": "zip",
            "url": "https://github.com/ArchonMegalon/chummer6-core/releases/download/exact/fixture.zip",
            **pin(self.bundle), "members": {n: f"packages/{n}" for n in self.packages}}]}
        (self.cache / "fixture.zip").write_bytes(self.bundle)
        self.save()

    def save(self):
        self.lock_path.write_text(json.dumps(self.lock), encoding="utf-8")
        self.manifest_path.write_text(json.dumps(self.manifest), encoding="utf-8")

    def run_intake(self, **kwargs):
        self.save()
        return feed.materialize(self.lock_path, self.manifest_path, self.output, self.cache, **kwargs)

    def replace_bundle(self, entries):
        self.bundle = zip_bytes(entries)
        self.manifest["assets"][0].update(pin(self.bundle))
        (self.cache / "fixture.zip").write_bytes(self.bundle)

    def assert_no_partial_feed(self):
        self.assertFalse(self.output.exists())
        self.assertFalse(list(self.root.glob(".feed.stage-*")))
        self.assertFalse((self.root / ".feed.intake-lock").exists())

    def test_cold_offline_cached_bundle_and_resume_reverify_every_package(self):
        with mock.patch.object(feed, "download", side_effect=AssertionError("unexpected network")):
            self.assertEqual(self.run_intake(), 14)
            self.assertEqual({p.name for p in self.output.iterdir()}, set(self.packages))
            (self.cache / "fixture.zip").unlink()
            self.assertEqual(self.run_intake(), 14)
            name = next(iter(self.packages))
            (self.output / name).write_bytes(b"corrupt")
            with self.assertRaises(feed.IntakeError):
                self.run_intake(allow_download=True)
            self.assertEqual((self.output / name).read_bytes(), b"corrupt")

    def test_missing_cache_is_offline_by_default(self):
        (self.cache / "fixture.zip").unlink()
        with mock.patch.object(feed, "download", side_effect=AssertionError("unexpected network")):
            with self.assertRaisesRegex(feed.IntakeError, "offline"):
                self.run_intake()
        self.assert_no_partial_feed()

    def test_download_requires_opt_in_and_verifies_bytes_before_publishing(self):
        (self.cache / "fixture.zip").unlink()
        with mock.patch.object(feed, "download", return_value=self.bundle) as download:
            self.assertEqual(self.run_intake(allow_download=True), 14)
            download.assert_called_once()
        self.assertEqual((self.cache / "fixture.zip").read_bytes(), self.bundle)

    def test_corrupt_cache_is_preserved_never_redownloaded(self):
        bad = b"x" * len(self.bundle)
        (self.cache / "fixture.zip").write_bytes(bad)
        with mock.patch.object(feed, "download", side_effect=AssertionError("unexpected network")):
            with self.assertRaisesRegex(feed.IntakeError, "SHA-256"):
                self.run_intake(allow_download=True)
        self.assertEqual((self.cache / "fixture.zip").read_bytes(), bad)
        self.assert_no_partial_feed()

    def test_wrong_nested_package_after_earlier_writes_cleans_staging(self):
        entries = [(f"packages/{n}", c) for n, c in self.packages.items()]
        entries[-1] = (entries[-1][0], b"wrong bytes")
        self.replace_bundle(entries)
        with self.assertRaises(feed.IntakeError):
            self.run_intake()
        self.assert_no_partial_feed()

    def test_missing_selected_member_cleans_staging(self):
        self.replace_bundle([(f"packages/{n}", c) for n, c in list(self.packages.items())[:-1]])
        with self.assertRaises(KeyError):
            self.run_intake()
        self.assert_no_partial_feed()

    def test_existing_incomplete_or_extra_output_is_never_repaired(self):
        self.output.mkdir()
        sentinel = self.output / "unrelated.txt"
        sentinel.write_text("preserve", encoding="utf-8")
        with self.assertRaisesRegex(feed.IntakeError, "incomplete"):
            self.run_intake()
        self.assertEqual(list(self.output.iterdir()), [sentinel])

    def test_missing_owner_sources_fail_before_network_then_verified_local_input_unblocks(self):
        owners = self.lock["uiOwnerFeed"]["packages"] + self.lock["canonicalOwnerFeed"]["packages"]
        for row in owners:
            del self.manifest["assets"][0]["members"][row["fileName"]]
        self.manifest["unavailablePackages"] = [row["fileName"] for row in owners]
        with mock.patch.object(feed, "download", side_effect=AssertionError("unexpected network")):
            with self.assertRaisesRegex(feed.IntakeError, owners[0]["packageId"]):
                self.run_intake(allow_download=True)
        self.assert_no_partial_feed()
        inputs = self.root / "inputs"
        inputs.mkdir()
        for row in owners:
            (inputs / row["fileName"]).write_bytes(self.packages[row["fileName"]])
        self.assertEqual(self.run_intake(input_dir=inputs), 14)

    def test_all_direct_package_release_sources_supported(self):
        assets = []
        for name, row in feed.load_packages(self.lock).items():
            assets.append({"fileName": name, "kind": "nupkg", "url":
                           f"https://github.com/ArchonMegalon/chummer6-ui/releases/download/exact/{name}",
                           **pin(self.packages[name]), "members": {name: name}})
            (self.cache / name).write_bytes(self.packages[name])
        self.manifest["assets"] = assets
        self.assertEqual(self.run_intake(), 14)

    def test_manifest_rejects_unaccounted_unknown_duplicate_and_unpinned_sources(self):
        original = copy.deepcopy(self.manifest)
        cases = []
        missing = copy.deepcopy(original)
        missing["assets"][0]["members"].pop(next(iter(self.packages)))
        cases.append(missing)
        unknown = copy.deepcopy(original)
        unknown["assets"][0]["members"]["Chummer.Other.1.nupkg"] = "packages/other.nupkg"
        cases.append(unknown)
        duplicate = copy.deepcopy(original)
        duplicate["unavailablePackages"] = [next(iter(self.packages))]
        cases.append(duplicate)
        for field, value in (("url", "http://github.com/asset"), ("sha256", "latest"), ("sizeBytes", True)):
            changed = copy.deepcopy(original)
            changed["assets"][0][field] = value
            cases.append(changed)
        for manifest in cases:
            with self.subTest(manifest=manifest), self.assertRaises(feed.IntakeError):
                feed.load_manifest(manifest, feed.load_packages(self.lock))

    def test_nuspec_identity_version_duplicate_and_entities_are_rejected_even_with_matching_hash(self):
        row = next(iter(feed.load_packages(self.lock).values())).copy()
        for content in (package_bytes("Chummer.Wrong", row["version"]),
                        package_bytes(row["packageId"], "9.9.9"),
                        package_bytes(row["packageId"], row["version"], [("second.nuspec", "<package/>")]),
                        zip_bytes([("a.nuspec", '<!DOCTYPE package [<!ENTITY e "bad">]><package/>')])):
            with self.subTest(size=len(content)):
                row.update(pin(content))
                with self.assertRaises(feed.IntakeError):
                    feed.verify_package(content, row)

    def test_unsafe_members_are_rejected_including_unselected_and_nested_package_members(self):
        entries = [(f"packages/{n}", c) for n, c in self.packages.items()]
        link = zipfile.ZipInfo("link")
        link.create_system = 3
        link.external_attr = (stat.S_IFLNK | 0o777) << 16
        backslash = zipfile.ZipInfo("placeholder")  # the constructor normalizes separators
        backslash.filename = "nested\\escape"       # raw assignment stores the name verbatim
        cases = [[("../escape", b"x")], [("/absolute", b"x")], [("C:/escape", b"x")],
                 [(backslash, b"x")], [("NUL.txt", b"x")], [("bad. ", b"x")],
                 [("duplicate", b"1"), ("DUPLICATE", b"2")], [(link, b"destination")],
                 [("parent", b"x"), ("parent/child", b"x")]]
        for extras in cases:
            with self.subTest(extras=extras):
                shutil.rmtree(self.output, ignore_errors=True)  # each subtest starts pristine
                self.assertFalse(self.output.exists())
                self.replace_bundle(entries + extras)
                with self.assertRaises(feed.IntakeError):
                    self.run_intake()
                self.assert_no_partial_feed()
        row = next(iter(feed.load_packages(self.lock).values())).copy()
        content = package_bytes(row["packageId"], row["version"], [("../escape", b"x")])
        row.update(pin(content))
        with self.assertRaises(feed.IntakeError):
            feed.verify_package(content, row)

    def test_decompression_bound_and_bad_zip(self):
        content = zip_bytes([("bomb", b"0" * 4096)])
        with mock.patch.object(feed, "MAX_EXPANDED", 2048):
            with self.assertRaisesRegex(feed.IntakeError, "decompression"):
                with feed.checked_zip(content):
                    pass
        with self.assertRaises(zipfile.BadZipFile):
            with feed.checked_zip(b"not a zip"):
                pass

    def test_redirects_reject_downgrade_credentials_and_untrusted_host(self):
        redirect = feed.PublicRedirect()
        req = urllib.request.Request("https://github.com/asset", headers={"Authorization": "example", "Cookie": "example"})
        for url in ("http://release-assets.githubusercontent.com/a", "https://evil.example/a",
                    "https://user:pass@github.com/a", "https://github.com:444/a"):
            with self.subTest(url=url), self.assertRaises(feed.IntakeError):
                redirect.redirect_request(req, None, 302, "", {}, url)
        result = redirect.redirect_request(req, None, 302, "", {},
                                           "https://release-assets.githubusercontent.com/a?signature=public")
        self.assertNotIn("Authorization", result.headers)
        self.assertNotIn("Cookie", result.headers)

    def test_download_rejects_overlong_or_wrong_response(self):
        response = mock.MagicMock()
        response.__enter__.return_value = response
        response.geturl.return_value = self.manifest["assets"][0]["url"]
        opener = mock.Mock()
        opener.open.return_value = response
        for content in (self.bundle + b"x", b"x" * len(self.bundle)):
            response.read.return_value = content
            with mock.patch.object(feed.urllib.request, "build_opener", return_value=opener):
                with self.assertRaises(feed.IntakeError):
                    feed.download(self.manifest["assets"][0])
            response.read.assert_called_with(len(self.bundle) + 1)

    def test_duplicate_json_key_rejected(self):
        self.manifest_path.write_text('{"schemaVersion":1,"schemaVersion":1}', encoding="utf-8")
        with self.assertRaisesRegex(feed.IntakeError, "duplicate JSON"):
            feed.read_json(self.manifest_path)

    def test_linked_output_rejected(self):
        real = self.root / "real"
        real.mkdir()
        try:
            self.output.symlink_to(real, target_is_directory=True)
        except (NotImplementedError, OSError):
            self.skipTest("host does not permit symlinks")
        with self.assertRaisesRegex(feed.IntakeError, "linked/reparse"):
            self.run_intake()
        self.assertEqual(list(real.iterdir()), [])

    def test_committed_manifest_accounts_for_every_locked_package(self):
        packages = feed.load_packages(feed.read_json(ROOT / "config/package-plane.lock.json"))
        manifest = feed.read_json(ROOT / "config/windows-package-downloads.json")
        assets = feed.load_manifest(manifest, packages)
        self.assertEqual(len(packages), 14)
        self.assertEqual(manifest["unavailablePackages"], [])
        self.assertEqual(manifest["sourceBuildPackages"], {feed.CAMPAIGN: "uiOwnerFeed"})
        sourced = [name for asset in assets for name in asset["members"]]
        self.assertEqual(len(sourced), 13)
        self.assertCountEqual(sourced + list(manifest["sourceBuildPackages"]), packages)
        lock = owner.load_lock()
        self.assertEqual(lock["packages"], lock["uiOwnerFeed"]["packages"])
        for invalid in ({}, {feed.CAMPAIGN: "https://example.invalid"}, {sourced[0]: "uiOwnerFeed"}):
            with self.assertRaises(feed.IntakeError):
                feed.load_manifest({**manifest, "sourceBuildPackages": invalid}, packages)

    def test_selects_only_the_archive_matching_the_lock(self):
        packages = feed.load_packages(feed.read_json(ROOT / owner.PLANE))
        manifest = feed.read_json(ROOT / "config/windows-package-downloads.json")
        version = next(p["version"] for p in packages.values() if p["packageId"] == "Chummer.Engine.Contracts")
        assets = manifest["coreAssets"]
        self.assertEqual(len(assets), 2)
        self.assertEqual(feed.load_manifest(manifest, packages)[0], assets[version])
        selected = assets.pop(version)
        with self.assertRaisesRegex(feed.IntakeError, "missing Core archive"):
            feed.load_manifest(manifest, packages)
        assets[version] = next(iter(assets.values()))
        self.assertNotEqual(selected, assets[version])
        with self.assertRaisesRegex(feed.IntakeError, "unknown or duplicate"):
            feed.load_manifest(manifest, packages)

    def test_seal_requires_reviewed_inputs_and_the_exact_two_lock_child(self):
        self.assert_seal("valid")

    def test_seal_rejects_mixed_marker_and_wrong_recipe(self):
        for fault in ("mixed", "tree", "release"):
            with self.subTest(fault=fault):
                self.assert_seal(fault)

    def assert_seal(self, scenario):
        root = self.root / scenario
        root.mkdir()
        def git(*args):
            return subprocess.check_output(
                ["git", "-c", "user.name=Offline test", "-c", "user.email=offline@example.invalid",
                 "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false", *args],
                cwd=root, text=True).strip()

        git("init", "-q")
        path = root / owner.RECIPE
        path.parent.mkdir(parents=True)
        path.write_bytes(b"fixture")
        git("add", owner.RECIPE)
        git("commit", "-qm", "recipe fixture")
        marker_file = root / owner.MARKER
        marker_file.parent.mkdir()
        record = json.loads((ROOT / owner.MARKER).read_bytes())
        record.update(recipeTree="0" * 40 if scenario == "tree" else git("rev-parse", "HEAD^{tree}"),
                      releaseClaim=scenario == "release")
        marker_file.write_bytes(owner.canonical(record))
        if scenario == "mixed":
            (root / "unexpected.txt").write_bytes(b"unrelated")
            git("add", "unexpected.txt")
        git("add", owner.MARKER)
        git("commit", "-qm", "marker fixture")
        lock = json.loads((ROOT / owner.PLANE).read_bytes())
        producer = json.loads((ROOT / owner.PRODUCER).read_bytes())
        marker = git("rev-parse", "HEAD")
        producer.update(packageRecipeCommit=marker, packageRecipeSha256=pin(b"fixture")["sha256"])
        data = owner.canonical(producer)
        plane = root / owner.PLANE
        (root / owner.PRODUCER).write_bytes(data)
        lock["uiOwnerFeed"].update(packageRecipeCommit=marker, producerLockSha256=pin(data)["sha256"],
                                   packageRecipeSha256=pin(b"fixture")["sha256"])
        lock["consumer"]["sourceFiles"][owner.PRODUCER] = pin(data)["sha256"]
        expected = pin(owner.reviewed_inputs(lock, producer))["sha256"]
        plane.write_bytes(owner.canonical(lock))
        with self.assertRaisesRegex(ValueError, "two-file seal"):
            owner.verify_seal(root, lock, expected)
        git("add", owner.PLANE, owner.PRODUCER)
        git("commit", "-qm", "seal fixture")
        if scenario != "valid":
            with self.assertRaisesRegex(ValueError, "marker"):
                owner.verify_seal(root, lock, expected)
            return
        owner.verify_seal(root, lock, expected)
        for field in ("receiptSha256", "inventorySha256", "packageRecipeCommit", "producerLockSha256"):
            candidate = copy.deepcopy(lock)
            candidate["uiOwnerFeed"][field] = "e" * len(candidate["uiOwnerFeed"][field])
            with self.subTest(field=field), self.assertRaises(ValueError):
                owner.verify_seal(root, candidate, expected)
        lock["packages"][0]["sha256"] = "b" * 64
        with self.assertRaisesRegex(ValueError, "lock inputs"):
            owner.verify_seal(root, lock, expected)

    def test_owner_build_requires_two_opt_ins_and_real_manifest_before_network(self):
        lock = ROOT / "config/package-plane.lock.json"
        manifest = ROOT / "config/windows-package-downloads.json"
        custom = self.root / "other.json"
        shutil.copyfile(lock, custom)
        with mock.patch.object(feed, "download") as download, mock.patch.object(feed, "build_campaign") as build:
            for path, options in [
                (lock, {}), (lock, {"allow_download": True}), (lock, {"owner_sdk": self.root}),
                (custom, {"owner_sdk": self.root, "allow_download": True}),
            ]:
                with self.assertRaises(feed.IntakeError):
                    feed.materialize(path, manifest, self.output, self.cache, **options)
                self.assert_no_partial_feed()
            build.assert_not_called()
            download.assert_not_called()

    def test_changed_lock_or_producer_is_rejected_before_fetching_recipe(self):
        path = self.root / "config"
        path.mkdir()
        lock = owner.load_lock()
        with mock.patch.object(owner, "ROOT", self.root):
            (path / "package-plane.lock.json").write_text(json.dumps(lock), encoding="utf-8")
            (self.root / lock["uiOwnerFeed"]["producerLockPath"]).write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "producer lock"):
                owner.load_lock()
            lock["uiOwnerFeed"]["packageRecipeCommit"] = "0" * 40
            (path / "package-plane.lock.json").write_text(json.dumps(lock), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "^lock"):
                owner.load_lock()

    def test_source_build_checks_recipe_before_loading_code(self):
        # A current seal reads the actual Git ancestry. Authenticate that
        # first, before replacing the separate dotnet version subprocess.
        verified_lock = owner.load_lock()
        with mock.patch.object(owner.Path, "cwd", return_value=self.cache), \
                mock.patch.object(owner.sys, "platform", "linux"), \
                mock.patch.object(owner, "load_lock", return_value=verified_lock), \
                mock.patch.object(owner.subprocess, "run", return_value=mock.Mock(stdout="10.0.103")), \
                mock.patch.object(owner, "prepare_feed"), \
                mock.patch.object(owner, "fetch", return_value=b"unexpected bytes") as fetch, \
                mock.patch.object(owner.runpy, "run_path") as execute:
            (self.cache / "fixture.zip").unlink()
            with self.assertRaisesRegex(ValueError, "owner recipe"):
                owner.build(self.output, self.root)
            fetch.assert_called_once()
            execute.assert_not_called()

    def test_owner_build_rechecks_returned_package_before_rename_and_reuses_verified_output(self):
        name = "Chummer.uiOwnerFeed0.0.1.0-preview.nupkg"
        self.manifest["assets"][0]["members"].pop(name)
        self.manifest.update(schemaVersion=2, sourceBuildPackages={name: "uiOwnerFeed"})
        self.lock_path = self.root / "config/package-plane.lock.json"
        self.lock_path.parent.mkdir()
        self.manifest_path = self.root / "config/windows-package-downloads.json"
        with mock.patch.multiple(feed, ROOT=self.root, CAMPAIGN=name), \
                mock.patch.object(feed.sys, "platform", "linux"), \
                mock.patch.object(feed.sys, "version_info", (3, 11)), \
                mock.patch.object(feed, "build_campaign", side_effect=[b"incorrect", self.packages[name]]) as build:
            with self.assertRaises(feed.IntakeError):
                self.run_intake(owner_sdk=self.root, allow_download=True)
            self.assert_no_partial_feed()
            self.assertEqual(14, self.run_intake(owner_sdk=self.root, allow_download=True))
            self.assertEqual(14, self.run_intake())
            self.assertEqual(2, build.call_count)


if __name__ == "__main__":
    unittest.main()
