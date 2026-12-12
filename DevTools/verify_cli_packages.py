#!/usr/bin/env python3
"""
verify_cli_packages.py

Read-only verification of the nupkgs produced by the CLI packaging steps in
.github/workflows/test.yml.

Usage:
    python DevTools/verify_cli_packages.py --pack-dir <dir> --version <x.y.z> [--protocol-version <x.y.z>]

Checks:
  1. VeloxDev.Cli.<version>.nupkg is a DotnetTool whose tools/ payload carries
     veloxdev.dll and a DotnetToolSettings.xml exposing the veloxdev command;
     VeloxDev.Cli.Protocol is either bundled there or declared as a dependency
     (the tool must not silently drop it in either shape);
  2. VeloxDev.Cli.Protocol.<protocol-version>.nupkg has the expected id, version,
     README, icon and both lib/ assets. The Protocol package versions independently
     of the CLI, so --protocol-version defaults to --version only when omitted.

Exit codes:
    0  both packages match the contract
    1  a package is missing or does not match the contract
    2  usage error
"""

from __future__ import annotations

import argparse
import sys
import zipfile
from pathlib import Path
from xml.etree import ElementTree


def local_name(tag: str) -> str:
    """Drop the nuspec XML namespace from an element tag."""
    return tag.rsplit("}", 1)[-1]


class PackageError(RuntimeError):
    """The archive cannot be read as a NuGet package."""


def read_metadata(archive: zipfile.ZipFile) -> ElementTree.Element:
    nuspecs = [name for name in archive.namelist() if name.endswith(".nuspec")]
    if len(nuspecs) != 1:
        raise PackageError(f"expected one .nuspec, found {nuspecs}")
    try:
        root = ElementTree.fromstring(archive.read(nuspecs[0]))
    except ElementTree.ParseError as exc:
        raise PackageError(f"{nuspecs[0]} is not valid XML: {exc}") from exc
    for element in root:
        if local_name(element.tag) == "metadata":
            return element
    raise PackageError(f"{nuspecs[0]} has no <metadata>")


def text_of(metadata: ElementTree.Element, name: str) -> str:
    for element in metadata:
        if local_name(element.tag) == name:
            return (element.text or "").strip()
    return ""


def dependency_ids(metadata: ElementTree.Element) -> set[str]:
    return {
        element.get("id", "")
        for element in metadata.iter()
        if local_name(element.tag) == "dependency"
    }


def is_dotnet_tool(metadata: ElementTree.Element) -> bool:
    return any(
        local_name(element.tag) == "packageType"
        and element.get("name") == "DotnetTool"
        for element in metadata.iter()
    )


def check_cli(path: Path, version: str) -> tuple[list[str], str]:
    problems: list[str] = []
    try:
        with zipfile.ZipFile(path) as archive:
            names = set(archive.namelist())
            metadata = read_metadata(archive)

            if text_of(metadata, "id") != "VeloxDev.Cli":
                problems.append(f"id is {text_of(metadata, 'id')!r}, expected 'VeloxDev.Cli'")
            if text_of(metadata, "version") != version:
                problems.append(
                    f"version is {text_of(metadata, 'version')!r}, expected {version!r}"
                )
            if not is_dotnet_tool(metadata):
                problems.append("package type is not DotnetTool")

            entry = "tools/net10.0/any/veloxdev.dll"
            settings = "tools/net10.0/any/DotnetToolSettings.xml"
            for required in (entry, settings):
                if required not in names:
                    problems.append(f"missing {required}")

            command = ""
            if settings in names:
                try:
                    root = ElementTree.fromstring(
                        archive.read(settings).decode("utf-8-sig")
                    )
                    command_names = [
                        element.get("Name", "")
                        for element in root.iter()
                        if local_name(element.tag) == "Command"
                    ]
                    command = command_names[0] if command_names else ""
                    if "veloxdev" not in command_names:
                        problems.append(
                            f"DotnetToolSettings commands are {command_names}, "
                            "expected 'veloxdev'"
                        )
                except ElementTree.ParseError as exc:
                    problems.append(f"{settings} is not valid XML: {exc}")

            bundled = any(
                name.startswith("tools/")
                and name.endswith("/VeloxDev.Cli.Protocol.dll")
                for name in names
            )
            declared = "VeloxDev.Cli.Protocol" in dependency_ids(metadata)
            if not bundled and not declared:
                problems.append(
                    "VeloxDev.Cli.Protocol is neither bundled in tools/ nor "
                    "declared as a dependency"
                )

            detail = (
                f"command={command or '?'}, protocol="
                + ("bundled in tools/" if bundled else "NuGet dependency")
            )
            return problems, detail
    except (OSError, zipfile.BadZipFile, PackageError) as exc:
        return [str(exc)], ""


def check_protocol(path: Path, version: str) -> tuple[list[str], str]:
    problems: list[str] = []
    try:
        with zipfile.ZipFile(path) as archive:
            names = set(archive.namelist())
            metadata = read_metadata(archive)

            for field, expected in (
                ("id", "VeloxDev.Cli.Protocol"),
                ("version", version),
                ("readme", "README.md"),
                ("icon", "veloxdev-logo.png"),
            ):
                actual = text_of(metadata, field)
                if actual != expected:
                    problems.append(f"{field} is {actual!r}, expected {expected!r}")

            readme = text_of(metadata, "readme")
            if readme and readme not in names:
                problems.append(f"readme file {readme!r} is missing from the package")
            icon = text_of(metadata, "icon")
            if icon and icon not in names:
                problems.append(f"icon file {icon!r} is missing from the package")

            # The protocol package ships the netstandard2.0 contract; the CLI
            # bundles the same assembly under tools/net10.0/any.
            asset = "lib/netstandard2.0/VeloxDev.Cli.Protocol.dll"
            if asset not in names:
                problems.append(f"missing {asset}")

            return problems, "id/version/readme/icon plus lib assets"
    except (OSError, zipfile.BadZipFile, PackageError) as exc:
        return [str(exc)], ""


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Verify the packed CLI tool and protocol packages."
    )
    parser.add_argument(
        "--pack-dir",
        required=True,
        help="directory holding the nupkgs produced by the pack steps",
    )
    parser.add_argument(
        "--version",
        required=True,
        help="version the CLI package must carry (e.g. 14.2.0)",
    )
    parser.add_argument(
        "--protocol-version",
        default=None,
        help="version the Protocol package must carry; defaults to --version",
    )
    args = parser.parse_args()
    protocol_version = args.protocol_version or args.version

    pack_dir = Path(args.pack_dir)
    if not pack_dir.is_dir():
        print(f"error: {pack_dir} is not a directory", file=sys.stderr)
        return 2

    checks = (
        ("VeloxDev.Cli", check_cli),
        ("VeloxDev.Cli.Protocol", check_protocol),
    )
    failed = False
    for package_id, check in checks:
        version = protocol_version if package_id == "VeloxDev.Cli.Protocol" else args.version
        path = pack_dir / f"{package_id}.{version}.nupkg"
        print(f"{package_id} {version}")
        if not path.is_file():
            print(f"  x missing {path}")
            failed = True
            continue
        problems, detail = check(path, version)
        for problem in problems:
            print(f"  x {problem}")
        if problems:
            failed = True
        else:
            print(f"  ok {detail}")

    print()
    print("verdict: FAILED" if failed else "verdict: OK")
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
