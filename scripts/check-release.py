#!/usr/bin/env python3
"""Refuse a release whose macOS and Windows assets do not all match VERSION.

Usage: scripts/check-release.py ASSET_DIRECTORY --tag vX.Y.Z
Reads local files only; never uploads or publishes. This compares versions,
checksums and feeds. It does not verify the Sparkle signature itself, which
prepare-update.sh does when it signs the DMG.
"""
import argparse
import hashlib
import json
import plistlib
import re
import sys
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
RELEASES = "https://github.com/Sure-Will/tap-ask/releases/"
SPARKLE = "{http://www.andymatuschak.org/xml-namespaces/sparkle}"
STABLE_DMG = "TapAsk-macOS.dmg"
SETUP = "TapAsk-win-Setup.exe"
PORTABLE = "TapAsk-win-Portable.zip"


class ReleaseError(Exception):
    pass


def require(condition, message):
    if not condition:
        raise ReleaseError(message)


def digest(path, algorithm="sha256"):
    return hashlib.new(algorithm, path.read_bytes()).hexdigest()


def check_checksums(directory, name, expected):
    rows = [line.split() for line in (directory / name).read_text().splitlines() if line.strip()]
    require(all(len(row) == 2 for row in rows), f"{name}: malformed line")
    require(sorted(row[1] for row in rows) == sorted(expected), f"{name}: must list exactly {sorted(expected)}")
    for checksum, filename in rows:
        require(checksum.lower() == digest(directory / filename), f"{name}: checksum mismatch for {filename}")


def packaged_version(path, member):
    with zipfile.ZipFile(path) as archive:
        require(member in archive.namelist(), f"{path.name}: missing {member}")
        return ET.fromstring(archive.read(member)).findtext(".//{*}version")


def check(directory, version, build, tag):
    require(re.fullmatch(r"\d+\.\d+\.\d+", version), f"VERSION is not X.Y.Z: {version!r}")
    require(tag == f"v{version}", f"tag {tag} does not match VERSION {version}")

    dmg = f"TapAsk-{version}-macOS.dmg"
    package = f"TapAsk-{version}-full.nupkg"
    windows_sums = f"TapAsk-{version}-win.sha256"
    expected = {dmg, dmg + ".sha256", STABLE_DMG, "appcast.xml", package, windows_sums,
                SETUP, PORTABLE, "RELEASES", "assets.win.json", "releases.win.json"}
    actual = {path.name for path in directory.iterdir()}
    require(actual == expected,
            f"asset list differs: missing {sorted(expected - actual)}, unexpected {sorted(actual - expected)}")

    # macOS
    check_checksums(directory, dmg + ".sha256", [dmg])
    require(digest(directory / dmg) == digest(directory / STABLE_DMG), f"{STABLE_DMG} is not a copy of {dmg}")
    items = ET.parse(directory / "appcast.xml").findall("channel/item")
    require(len(items) == 1, "appcast.xml: must contain exactly one update")
    item = items[0]
    require(item.findtext(SPARKLE + "shortVersionString") == version, "appcast.xml: version does not match VERSION")
    require(item.findtext(SPARKLE + "version") == build, f"appcast.xml: build does not match Info.plist ({build})")
    require(item.findtext("link") == f"{RELEASES}tag/{tag}", "appcast.xml: wrong release link")
    enclosure = item.find("enclosure")
    require(enclosure is not None, "appcast.xml: missing enclosure")
    require(enclosure.get("url") == f"{RELEASES}download/{tag}/{dmg}", "appcast.xml: wrong download URL")
    require(enclosure.get("length") == str((directory / dmg).stat().st_size), "appcast.xml: wrong DMG size")
    require(enclosure.get(SPARKLE + "edSignature"), "appcast.xml: missing signature")

    # Windows
    check_checksums(directory, windows_sums, [SETUP, PORTABLE, package])
    feed = json.loads((directory / "releases.win.json").read_text(encoding="utf-8-sig"))["Assets"]
    require(len(feed) == 1, "releases.win.json: must contain exactly one package")
    entry = feed[0]
    size, sha1 = (directory / package).stat().st_size, digest(directory / package, "sha1")
    require((entry["PackageId"], entry["Type"]) == ("TapAsk", "Full"), "releases.win.json: wrong package")
    require(entry["Version"] == version, "releases.win.json: version does not match VERSION")
    require(entry["FileName"] == package and entry["Size"] == size, "releases.win.json: wrong file or size")
    require(entry["SHA1"].lower() == sha1 and entry["SHA256"].lower() == digest(directory / package),
            "releases.win.json: checksum mismatch")
    legacy = (directory / "RELEASES").read_text(encoding="utf-8-sig").split()
    require(len(legacy) == 3 and [legacy[0].lower(), *legacy[1:]] == [sha1, package, str(size)],
            "RELEASES: does not match the package")
    listed = json.loads((directory / "assets.win.json").read_text(encoding="utf-8-sig"))
    require({entry["RelativeFileName"] for entry in listed} == {SETUP, PORTABLE, package},
            "assets.win.json: wrong file list")
    require(packaged_version(directory / package, "TapAsk.nuspec") == version, f"{package}: wrong internal version")
    require(packaged_version(directory / PORTABLE, "current/sq.version") == version,
            f"{PORTABLE}: internal version does not match VERSION")
    marker = f"ProductVersion\0{version}\0".encode("utf-16-le")
    require(marker in (directory / SETUP).read_bytes(), f"{SETUP}: version does not match VERSION")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--tag", required=True)
    args = parser.parse_args()
    version = (ROOT / "VERSION").read_text().strip()
    with (ROOT / "macos/Info.plist").open("rb") as source:
        build = plistlib.load(source)["CFBundleVersion"]
    try:
        check(args.directory, version, build, args.tag)
    except (ReleaseError, OSError, ValueError, KeyError, ET.ParseError, zipfile.BadZipFile) as error:
        print(f"Release check failed: {error}", file=sys.stderr)
        return 1
    print(f"Release check passed: macOS and Windows are both {version} (macOS build {build})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
