"""Run with: python3 -B -m unittest discover -s scripts"""
import hashlib
import importlib.util
import json
import shutil
import tempfile
import unittest
import zipfile
from pathlib import Path

SPEC = importlib.util.spec_from_file_location("check_release", Path(__file__).with_name("check-release.py"))
release = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(release)


def write_macos(root, version, build="16"):
    dmg = f"TapAsk-{version}-macOS.dmg"
    data = f"dmg {version}".encode()
    (root / dmg).write_bytes(data)
    (root / "TapAsk-macOS.dmg").write_bytes(data)
    (root / f"{dmg}.sha256").write_text(f"{hashlib.sha256(data).hexdigest()}  {dmg}\n")
    base = release.RELEASES
    (root / "appcast.xml").write_text(f"""<rss xmlns:sparkle="{release.SPARKLE[1:-1]}"><channel><item>
<link>{base}tag/v{version}</link><sparkle:version>{build}</sparkle:version>
<sparkle:shortVersionString>{version}</sparkle:shortVersionString>
<enclosure url="{base}download/v{version}/{dmg}" length="{len(data)}" sparkle:edSignature="fixture"/>
</item></channel></rss>""")


def write_windows(root, version):
    package = f"TapAsk-{version}-full.nupkg"
    metadata = f'<package xmlns="urn:fixture"><metadata><version>{version}</version></metadata></package>'
    for name, member in ((package, "TapAsk.nuspec"), (release.PORTABLE, "current/sq.version")):
        with zipfile.ZipFile(root / name, "w") as archive:
            archive.writestr(member, metadata)
    (root / release.SETUP).write_bytes(b"MZ" + f"ProductVersion\0{version}\0".encode("utf-16-le"))
    data = (root / package).read_bytes()
    sha1, sha256 = hashlib.sha1(data).hexdigest().upper(), hashlib.sha256(data).hexdigest().upper()
    (root / "RELEASES").write_text(f"{sha1} {package} {len(data)}", encoding="utf-8-sig")
    (root / "releases.win.json").write_text(json.dumps({"Assets": [{
        "PackageId": "TapAsk", "Version": version, "Type": "Full", "FileName": package,
        "SHA1": sha1, "SHA256": sha256, "Size": len(data)}]}))
    names = [release.SETUP, release.PORTABLE, package]
    (root / "assets.win.json").write_text(json.dumps([{"RelativeFileName": name} for name in names]))
    write_windows_sums(root, version)


def write_windows_sums(root, version):
    names = [release.SETUP, release.PORTABLE, f"TapAsk-{version}-full.nupkg"]
    (root / f"TapAsk-{version}-win.sha256").write_text(
        "".join(f"{release.digest(root / name)}  {name}\n" for name in names))


class CheckReleaseTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root)

    def check(self, tag="v1.2.3", build="16"):
        release.check(self.root, "1.2.3", build, tag)

    def rejects(self, pattern, **kwargs):
        with self.assertRaisesRegex(release.ReleaseError, pattern):
            self.check(**kwargs)

    def write_matching(self):
        write_macos(self.root, "1.2.3")
        write_windows(self.root, "1.2.3")

    def test_matching_release_passes(self):
        self.write_matching()
        self.check()

    def test_carried_over_windows_assets_are_rejected(self):
        write_macos(self.root, "1.2.3")
        write_windows(self.root, "1.2.2")
        self.rejects("asset list differs")

    def test_carried_over_macos_assets_are_rejected(self):
        write_macos(self.root, "1.2.2")
        write_windows(self.root, "1.2.3")
        self.rejects("asset list differs")

    def test_wrong_tag_and_build_are_rejected(self):
        self.write_matching()
        self.rejects("tag v1.2.4", tag="v1.2.4")
        self.rejects("build", build="17")

    def test_stale_unversioned_files_are_rejected(self):
        with tempfile.TemporaryDirectory() as old:
            write_windows(Path(old), "1.2.2")
            for name in (release.SETUP, release.PORTABLE):
                with self.subTest(name):
                    self.write_matching()
                    shutil.copy(Path(old) / name, self.root / name)
                    write_windows_sums(self.root, "1.2.3")
                    self.rejects(name)

    def test_stale_feeds_are_rejected(self):
        with tempfile.TemporaryDirectory() as old:
            write_macos(Path(old), "1.2.2")
            write_windows(Path(old), "1.2.2")
            for name in ("appcast.xml", "releases.win.json", "RELEASES", "assets.win.json"):
                with self.subTest(name):
                    self.write_matching()
                    shutil.copy(Path(old) / name, self.root / name)
                    self.rejects(name)

    def test_changed_downloads_are_rejected(self):
        for name in ("TapAsk-1.2.3-macOS.dmg", "TapAsk-macOS.dmg", release.SETUP):
            with self.subTest(name):
                self.write_matching()
                (self.root / name).write_bytes(b"changed")
                self.rejects("checksum mismatch|not a copy")


if __name__ == "__main__":
    unittest.main()
