#!/usr/bin/env python3
"""
JellyRoulette integrity verifier.

Two modes:

  verify.py repo
      Inspects the source tree. Catches the class of errors that don't surface
      until someone tries to install the plugin: BOM in files, mismatched GUID
      across the four places where it must match, embedded resources pointing to
      a missing file, manifests with Markdown syntax in URLs or unknown server
      keys.

  verify.py release --tag v1.0.1 --repo owner/name
      Downloads what CI just published and verifies that A JELLYFIN SERVER WILL
      BE ABLE TO INSTALL IT: every sourceUrl exists, its MD5 matches the
      declared checksum, the zip has the DLL and meta.json at the root, and
      meta.json and the manifest agree.

Exits with code 1 as soon as anything fails, so CI turns red.
"""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import re
import sys
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

# Keys the server accepts when deserializing a repository manifest.
# Source: MediaBrowser.Model/Updates/PackageInfo.cs and VersionInfo.cs
PACKAGE_KEYS = {"name", "description", "overview", "owner", "category", "guid", "versions", "imageUrl"}
VERSION_KEYS = {"version", "changelog", "targetAbi", "sourceUrl", "checksum", "timestamp",
                "repositoryName", "repositoryUrl"}

TEXT_SUFFIXES = {".cs", ".csproj", ".js", ".css", ".html", ".json", ".md", ".yml", ".yaml",
                 ".props", ".slnx", ".ps1", ".winget", ".gitignore", ".gitattributes", ""}

ok_count = 0
fail_count = 0


def ok(msg: str) -> None:
    global ok_count
    ok_count += 1
    print(f"  \033[32mOK\033[0m   {msg}")


def fail(msg: str) -> None:
    global fail_count
    fail_count += 1
    print(f"  \033[31mFAIL\033[0m {msg}")


def check(cond: bool, msg: str, detail: str = "") -> None:
    ok(msg) if cond else fail(f"{msg}" + (f"  → {detail}" if detail else ""))


def tracked_files() -> list[Path]:
    """All files in the tree, except build artifacts and dependencies.

    Does not exclude .vscode/, .config/, tools/, or internal docs: if they are
    here, check_no_private() must see them and warn. That is its exact purpose.
    """
    skip_dirs = {".git", "bin", "obj", "publish", "publish-jf10", "node_modules"}
    out = []
    for p in sorted(ROOT.rglob("*")):
        if not p.is_file():
            continue
        rel = p.relative_to(ROOT)
        if any(part in skip_dirs or part.startswith("publish") for part in rel.parts):
            continue
        out.append(p)
    return out


# ---------------------------------------------------------------------------
# Repo mode
# ---------------------------------------------------------------------------

def expected_guid() -> str | None:
    plugin = ROOT / "Jellyfin.Plugin.JellyRoulette" / "Plugin.cs"
    if not plugin.exists():
        return None
    m = re.search(r'Id\s*=>\s*Guid\.Parse\("([0-9a-fA-F-]{36})"\)', plugin.read_text(encoding="utf-8"))
    return m.group(1).lower() if m else None


def check_bom() -> None:
    print("\n[1] BOM in text files")
    with_bom = []
    for p in tracked_files():
        if p.suffix.lower() not in TEXT_SUFFIXES and p.name != "LICENSE":
            continue
        if p.read_bytes()[:3] == b"\xef\xbb\xbf":
            with_bom.append(str(p.relative_to(ROOT)))
    check(not with_bom, "no file has a BOM", ", ".join(with_bom))


def check_fences() -> None:
    print("\n[2] Closed code fences in .md files")
    for p in tracked_files():
        if p.suffix.lower() != ".md":
            continue
        stack = None
        line_no = 0
        for i, line in enumerate(p.read_text(encoding="utf-8").splitlines(), 1):
            m = re.match(r"^(`{3,})", line.strip())
            if not m:
                continue
            if stack is None:
                stack = (m.group(1), i)
            elif m.group(1) == stack[0]:
                stack = None
            line_no = i
        check(stack is None, f"{p.name}: balanced fences",
              f"unclosed fence on line {stack[1] if stack else '?'} of {line_no}")


def check_guid() -> None:
    print("\n[3] Consistent GUID across all locations")
    guid = expected_guid()
    if not guid:
        fail("Plugin.Id not found in Plugin.cs")
        return
    ok(f"Plugin.cs → {guid}")

    sites = {
        "Properties/AssemblyInfo.cs": r'Guid\("([0-9a-fA-F-]{36})"\)',
        "Jellyfin.Plugin.JellyRoulette.csproj": r"<PluginGuid>([0-9a-fA-F-]{36})</PluginGuid>",
        "Configuration/configPage.html": r"pluginUniqueId:\s*'([0-9a-fA-F-]{36})'",
    }
    base = ROOT / "Jellyfin.Plugin.JellyRoulette"
    for rel, rx in sites.items():
        f = base / rel
        if not f.exists():
            fail(f"{rel} does not exist")
            continue
        m = re.search(rx, f.read_text(encoding="utf-8"))
        check(bool(m) and m.group(1).lower() == guid, f"{rel} matches",
              m.group(1) if m else "not found")

    for mf in ("manifest.json", "manifest-10.11.json"):
        p = ROOT / mf
        if not p.exists():
            continue
        g = json.loads(p.read_text(encoding="utf-8"))[0].get("guid", "").lower()
        check(g == guid, f"{mf} matches", g)


def check_embedded_resources() -> None:
    print("\n[4] Embedded resources declared in .csproj")
    csproj = ROOT / "Jellyfin.Plugin.JellyRoulette" / "Jellyfin.Plugin.JellyRoulette.csproj"
    text = csproj.read_text(encoding="utf-8")
    base = csproj.parent

    # Literal paths
    for m in re.finditer(r'<EmbeddedResource Include="([^"*]+)"\s*/?>', text):
        rel = m.group(1).replace("\\", "/")
        check((base / rel).exists(), f"exists {rel}")

    # Globs: Web/** must yield at least the three frontend files
    if re.search(r'<EmbeddedResource Include="Web\\\*\*\\\*"', text) or \
       re.search(r'<EmbeddedResource Include="Web/\*\*/\*"', text):
        web = sorted(p.name for p in (base / "Web").glob("*") if p.is_file())
        check(set(web) >= {"roulette.css", "roulette.js", "roulette.loader.js"},
              f"Web/ contains frontend: {web}")

    # Logical names used in C# must correspond to real files
    print("\n[5] Resource names referenced from C#")
    sources = list((base / "Controllers").glob("*.cs")) + [base / "Plugin.cs"]
    root_ns = "Jellyfin.Plugin.JellyRoulette"
    for f in sources:
        for m in re.finditer(r'"(Jellyfin\.Plugin\.JellyRoulette\.[A-Za-z0-9_.\-]+)"', f.read_text(encoding="utf-8")):
            name = m.group(1)
            if name == root_ns:
                continue
            # logical name → relative path: strip root namespace and replace dots with slashes
            tail = name[len(root_ns) + 1:]
            candidates = []
            parts = tail.split(".")
            for cut in range(1, len(parts) + 1):
                candidates.append("/".join(parts[:cut]) + ("/" + ".".join(parts[cut:]) if cut < len(parts) else ""))
            exists = any((base / c).exists() for c in candidates)
            check(exists, f"{f.name}: {name}", f"does not match any file (tried: {candidates[:3]})")


def check_manifests() -> None:
    print("\n[6] Manifest schema and URLs")
    guid = expected_guid()
    for mf in ("manifest.json", "manifest-10.11.json"):
        p = ROOT / mf
        if not p.exists():
            fail(f"{mf} does not exist")
            continue
        raw = p.read_bytes()
        check(not raw.startswith(b"\xef\xbb\xbf"), f"{mf}: no BOM")
        try:
            data = json.loads(raw.decode("utf-8"))
        except Exception as e:
            fail(f"{mf}: invalid JSON → {e}")
            continue

        check(isinstance(data, list) and len(data) == 1, f"{mf}: array with one entry")
        pkg = data[0]
        unknown = set(pkg) - PACKAGE_KEYS
        check(not unknown, f"{mf}: server-recognized keys", str(unknown))
        check(pkg.get("guid", "").lower() == guid, f"{mf}: guid = Plugin.Id")

        versions = pkg.get("versions") or []
        check(len(versions) == 1, f"{mf}: exactly one version (one ABI per manifest)",
              f"found {len(versions)}")

        for v in versions:
            unknown_ver = set(v) - VERSION_KEYS
            check(not unknown_ver, f"{mf}: recognized version keys", str(unknown_ver))

            url = v.get("sourceUrl") or ""
            check(url.startswith("https://"), f"{mf}: sourceUrl is https", url[:60])
            check(url.endswith(".zip"), f"{mf}: sourceUrl ends with .zip", url[-24:])
            check(not re.search(r"[][(]", url), f"{mf}: sourceUrl has no Markdown syntax")
            check(bool(re.fullmatch(r"\d+\.\d+(\.\d+){0,2}", v.get("version") or "")),
                  f"{mf}: valid version format", v.get("version", ""))
            check(bool(re.fullmatch(r"\d+\.\d+\.\d+\.\d+", v.get("targetAbi") or "")),
                  f"{mf}: 4-part targetAbi", v.get("targetAbi", ""))
            check(bool(re.fullmatch(r"[0-9a-fA-F]{32}", v.get("checksum") or "")),
                  f"{mf}: 32-hex checksum", v.get("checksum", "")[:40])
            ts = v.get("timestamp")
            check(not ts or re.fullmatch(r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z", ts),
                  f"{mf}: ISO-8601 or empty timestamp", str(ts))

    # The two branches cannot share a targetAbi
    abis = []
    for mf in ("manifest.json", "manifest-10.11.json"):
        p = ROOT / mf
        if p.exists():
            abis.append(json.loads(p.read_text(encoding="utf-8"))[0]["versions"][0]["targetAbi"])
    check(len(abis) == len(set(abis)), "each manifest declares a distinct targetAbi", str(abis))


def check_version_consistency() -> None:
    print("\n[7] Consistent version between props and manifests")
    props = (ROOT / "Directory.Build.props").read_text(encoding="utf-8")
    m = re.search(r"<AssemblyVersion>([^<]+)</AssemblyVersion>", props)
    if not m:
        fail("AssemblyVersion not found in Directory.Build.props")
        return
    ver = m.group(1)
    ok(f"Directory.Build.props → {ver}")
    for mf in ("manifest.json", "manifest-10.11.json"):
        p = ROOT / mf
        if not p.exists():
            continue
        mv = json.loads(p.read_text(encoding="utf-8"))[0]["versions"][0]["version"]
        # Manifest is rewritten by CI on release; before the first tag it may
        # hold a placeholder. Only fail if they differ and neither is all zeros.
        if mv != ver and "00000000" not in json.dumps(json.loads(p.read_text(encoding="utf-8"))):
            fail(f"{mf}: version {mv} ≠ AssemblyVersion {ver}")
        else:
            ok(f"{mf}: version {mv}")


def check_readme_links() -> None:
    print("\n[8] Internal README links")
    readme = ROOT / "README.md"
    if not readme.exists():
        fail("README.md does not exist")
        return
    existing = {str(p.relative_to(ROOT)).replace("\\", "/") for p in tracked_files()}
    code = False
    for line in readme.read_text(encoding="utf-8").splitlines():
        if re.match(r"^`{3,}", line.strip()):
            code = not code
            continue
        if code:
            continue
        for m in re.finditer(r"\]\((?!https?:|#|mailto:)([^)\s]+)\)", line):
            target = m.group(1).split("#")[0]
            if not target or target.startswith("../"):
                continue  # ../../releases is a relative GitHub link, not a file
            check(target in existing, f"README → {target}")


def check_no_private() -> None:
    print("\n[9] Nothing private in the public tree")
    forbidden = ("MEGA-PROMPT", "PLAN-", "GUIA-", "AUDITORIA", "ACTUALIZAR", "deploy.ps1",
                 "configuration.winget", "build.yaml")
    leaked = []
    for p in tracked_files():
        rel = str(p.relative_to(ROOT)).replace("\\", "/")
        if any(x in rel for x in forbidden):
            leaked.append(rel)
    check(not leaked, "no personal docs or tooling", ", ".join(leaked))


def mode_repo() -> int:
    print("=" * 68)
    print(" SOURCE TREE VERIFICATION")
    print("=" * 68)
    check_bom()
    check_fences()
    check_guid()
    check_embedded_resources()
    check_manifests()
    check_version_consistency()
    check_readme_links()
    check_no_private()
    return summary()


# ---------------------------------------------------------------------------
# Release mode
# ---------------------------------------------------------------------------

def download(url: str) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": "JellyRoulette-verify/1.0"})
    with urllib.request.urlopen(req, timeout=90) as r:
        return r.read()


def head_status(url: str) -> int:
    req = urllib.request.Request(url, headers={"User-Agent": "JellyRoulette-verify/1.0"}, method="HEAD")
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            return r.status
    except urllib.error.HTTPError as e:
        return e.code
    except Exception:
        return 0


def mode_release(tag: str, repo: str) -> int:
    print("=" * 68)
    print(f" RELEASE VERIFICATION  ({repo} @ {tag})")
    print("=" * 68)

    base = f"https://github.com/{repo}/releases/download/{tag}"
    raw = f"https://raw.githubusercontent.com/{repo}/main"

    for mf in ("manifest.json", "manifest-10.11.json"):
        print(f"\n--- {mf} ---")

        # 1) The manifest served by raw.githubusercontent (what the user adds)
        url_raw = f"{raw}/{mf}"
        st = head_status(url_raw)
        check(st == 200, f"raw.githubusercontent serves {mf}", f"HTTP {st}")
        if st != 200:
            continue

        # Append a cache-busting parameter: GitHub's CDN can serve a stale
        # copy for a few minutes after CI pushes.
        data = json.loads(download(url_raw + f"?cb={tag}").decode("utf-8"))
        pkg = data[0]
        v = pkg["versions"][0]
        ok(f"version {v['version']} · targetAbi {v['targetAbi']}")

        # 2) Download URL exists
        src = v["sourceUrl"]
        st = head_status(src)
        check(st == 200, "sourceUrl returns 200", f"HTTP {st} → {src}")
        if st != 200:
            continue
        check(src.startswith(base), "sourceUrl points to this release", src)

        # 3) Actual file MD5 matches declared checksum
        blob = download(src)
        real = hashlib.md5(blob).hexdigest()
        check(real.lower() == (v["checksum"] or "").lower(),
              "MD5 checksum matches", f"manifest={v['checksum']} actual={real}")

        # 4) The zip contains the DLL and meta.json AT THE ROOT
        try:
            zf = zipfile.ZipFile(io.BytesIO(blob))
        except Exception as e:
            fail(f"not a valid zip → {e}")
            continue
        names = zf.namelist()
        check("Jellyfin.Plugin.JellyRoulette.dll" in names,
              "zip contains the DLL at the root", str(names))
        check("meta.json" in names, "zip contains meta.json at the root", str(names))
        check(all("/" not in n for n in names),
              "no file is nested inside a subfolder", str(names))
        ok(f"zip: {len(blob):,} bytes · {len(names)} files")

        # 5) meta.json and manifest agree
        meta = json.loads(zf.read("meta.json").decode("utf-8-sig"))
        check(meta.get("id", "").lower() == pkg.get("guid", "").lower(),
              "meta.json id == manifest guid", f"{meta.get('id')} vs {pkg.get('guid')}")
        check(meta.get("version") == v["version"],
              "meta.json version == manifest version", f"{meta.get('version')} vs {v['version']}")
        check(meta.get("targetAbi") == v["targetAbi"],
              "meta.json targetAbi == manifest targetAbi",
              f"{meta.get('targetAbi')} vs {v['targetAbi']}")
        check(meta.get("name") == pkg.get("name"),
              "meta.json name == manifest name", f"{meta.get('name')} vs {pkg.get('name')}")

        # 6) The DLL targets the framework matching that targetAbi
        dll = zf.read("Jellyfin.Plugin.JellyRoulette.dll")
        tfms = sorted(set(m.decode() for m in re.findall(rb"\.NETCoreApp,Version=v(\d+\.\d+)", dll)))
        expected_tfm = "10.0" if v["targetAbi"].startswith("12.") else "9.0"
        check(tfms == [expected_tfm], f"DLL is net{expected_tfm}", f"detected TFM: {tfms}")

    # 7) Published manifest in the release and on main must be identical
    print("\n--- release ↔ main consistency ---")
    for mf in ("manifest.json", "manifest-10.11.json"):
        try:
            a = json.loads(download(f"{raw}/{mf}?cb={tag}").decode("utf-8"))
            b = json.loads(download(f"{base}/{mf}").decode("utf-8"))
            check(a[0]["versions"][0]["checksum"] == b[0]["versions"][0]["checksum"],
                  f"{mf}: same checksum on main and in release")
        except Exception as e:
            fail(f"{mf}: could not compare → {e}")

    return summary()


def summary() -> int:
    print("\n" + "=" * 68)
    total = ok_count + fail_count
    if fail_count:
        print(f" \033[31m{fail_count} FAILURES\033[0m out of {total} checks")
        print("=" * 68)
        return 1
    print(f" \033[32m{total} CHECKS PASSED\033[0m")
    print("=" * 68)
    return 0


def main() -> int:
    ap = argparse.ArgumentParser(description="JellyRoulette integrity verifier")
    ap.add_argument("mode", choices=["repo", "release"])
    ap.add_argument("--tag", default="")
    ap.add_argument("--repo", default="")
    args = ap.parse_args()

    if args.mode == "repo":
        return mode_repo()

    if not args.tag or not args.repo:
        print("Release mode requires --tag and --repo", file=sys.stderr)
        return 2
    return mode_release(args.tag, args.repo)


if __name__ == "__main__":
    sys.exit(main())
