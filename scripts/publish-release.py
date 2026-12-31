import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
from urllib.request import Request, urlopen


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def merge_feed(directory, version, feed):
    package = directory / f"CurtainPrivacy-{version}-full.nupkg"
    assets = json.loads((directory / "releases.win.json").read_text("utf-8-sig"))["Assets"]
    entry, = [item for item in assets if item["FileName"] == package.name]
    if (entry["Version"] != version or entry["PackageId"] != "CurtainPrivacy"
            or entry["Type"] != "Full" or entry["Size"] != package.stat().st_size
            or entry["SHA256"].lower() != sha256(package)):
        raise ValueError("Update package does not match its manifest")

    current = tuple(map(int, version.split(".")))
    for old in feed["Assets"]:
        if old["FileName"] == package.name and old != entry:
            raise ValueError("Published package differs from build")
        if re.fullmatch(r"\d+\.\d+\.\d+", old["Version"]):
            if tuple(map(int, old["Version"].split("."))) > current:
                raise ValueError("Refusing to roll back the update feed")
    if entry not in feed["Assets"]:
        feed["Assets"].insert(0, entry)
    return package


def command(*args):
    return subprocess.check_output(args, text=True, encoding="utf-8").strip()


def publish(tag, directory, version, installer, digest, notes):
    for name in ("R2_ACCOUNT_ID", "AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY"):
        if not os.environ.get(name):
            raise ValueError(f"Missing {name}")
    endpoint = f"https://{os.environ['R2_ACCOUNT_ID']}.r2.cloudflarestorage.com"

    def storage(operation, filename, *args):
        return command("aws", "--endpoint-url", endpoint, "s3api", operation,
                       "--bucket", "curtain-releases", "--key", f"beta/{filename}", *args)

    index = directory / "merged.json"
    key = "releases.win.json"
    etag = json.loads(storage("get-object", key, index))["ETag"]
    feed = json.loads(index.read_text("utf-8-sig"))
    package = merge_feed(directory, version, feed)
    index.write_text(json.dumps(feed, ensure_ascii=False), encoding="utf-8")

    releases = json.loads(command("gh", "release", "list", "--limit", "100",
                                  "--json", "tagName,isDraft"))
    release = next((item for item in releases if item["tagName"] == tag), None)
    if not release:
        command("gh", "release", "create", tag, "--verify-tag", "--draft",
                "--title", f"Curtain {version}", "--notes-file", notes)
    if not release or release["isDraft"]:
        command("gh", "release", "upload", tag, installer, "--clobber")
    mirror = directory / "mirror"
    command("gh", "release", "download", tag, "--pattern", installer.name,
            "--dir", mirror, "--clobber")
    if sha256(mirror / installer.name) != digest:
        raise ValueError("GitHub installer mismatch")

    existing = json.loads(command("aws", "--endpoint-url", endpoint, "s3api",
                                  "list-objects-v2", "--bucket", "curtain-releases",
                                  "--prefix", f"beta/CurtainPrivacy-{version}-"))
    keys = {item["Key"] for item in existing.get("Contents", [])}
    for path in (installer, package):
        if f"beta/{path.name}" not in keys:
            storage("put-object", path.name, "--body", path, "--if-none-match", "*")
        copy = directory / "verified.bin"
        storage("get-object", path.name, copy)
        if sha256(copy) != sha256(path):
            raise ValueError(f"R2 mismatch for {path.name}")
    if not release or release["isDraft"]:
        command("gh", "release", "edit", tag, "--draft=false", "--latest")
    storage("put-object", key, "--body", index, "--content-type", "application/json",
            "--cache-control", "no-cache", "--if-match", etag)
    request = Request(f"https://curtain-updates.cheneylab.cn/beta/{key}?v={version}",
                      headers={"User-Agent": f"Curtain-Release/{version}"})
    with urlopen(request, timeout=30) as response:
        if json.load(response) != feed:
            raise ValueError("Public update feed mismatch")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("tag")
    parser.add_argument("directory", type=Path)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--publish", action="store_true")
    mode.add_argument("--check-feed", type=Path)
    args = parser.parse_args()
    if not re.fullmatch(r"v\d+\.\d+\.\d+", args.tag):
        parser.error("Expected a stable vX.Y.Z tag")
    version = args.tag[1:]
    installer = args.directory / f"CurtainPrivacy-{version}-Setup.exe"
    digest = sha256(installer)
    source = Path(f"release/RELEASE-NOTES-{version}.md").read_text("utf-8-sig")
    if args.check_feed:
        feed = json.loads(args.check_feed.read_text("utf-8-sig"))
        merge_feed(args.directory, version, feed)
        print(version, digest, len(feed["Assets"]))
        return
    notes = args.directory / "notes.md"
    notes.write_text(f"{source.rstrip()}\n\nSource commit `{os.environ['GITHUB_SHA']}`"
                     f"\n\nInstaller SHA-256 `{digest}`\n", encoding="utf-8")
    publish(args.tag, args.directory, version, installer, digest, notes)


if __name__ == "__main__":
    main()
