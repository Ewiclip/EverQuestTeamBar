"""Build the bundled EverQuest Live icon archive without changing atlas pixels."""

from __future__ import annotations

import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import tempfile
import xml.etree.ElementTree as ET
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


MANIFEST_LIMIT = 8 * 1024 * 1024
SHEET_LIMIT = 2 * 1024 * 1024
SPELL_LIMIT = 128 * 1024 * 1024
FIELD_COUNT = 166
ICON_COLUMN = 75


def read_bounded(path: Path, limit: int) -> bytes:
    if not path.is_file() or path.is_symlink():
        raise ValueError(f"Expected a regular file: {path.name}")
    with path.open("rb") as source:
        before = os.fstat(source.fileno())
        if before.st_size > limit:
            raise ValueError(f"File is too large: {path.name}")
        data = source.read(limit + 1)
        after = os.fstat(source.fileno())
    if len(data) > limit or (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
        raise ValueError(f"File changed during packaging: {path.name}")
    return data


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def decode_text(data: bytes) -> str:
    if data.startswith((b"\xff\xfe\x00\x00", b"\x00\x00\xfe\xff")):
        return data.decode("utf-32")
    if data.startswith((b"\xff\xfe", b"\xfe\xff")):
        return data.decode("utf-16")
    return data.decode("utf-8-sig")


def validate_live(directory: Path) -> bytes:
    if os.name != "nt" or not directory.is_absolute() or not re.match(r"^[A-Za-z]:[\\/]", str(directory)):
        raise ValueError("Choose an absolute EverQuest installation on a local Windows drive.")
    if ctypes.windll.kernel32.GetDriveTypeW(directory.anchor) == 4:
        raise ValueError("Choose an EverQuest installation on a local drive.")
    executable = directory / "eqgame.exe"
    if not executable.is_file():
        raise ValueError("The installation is missing eqgame.exe.")
    launcher = read_bounded(directory / "LaunchPad.ini", 65536)
    fields: dict[str, str] = {}
    settings = False
    for raw in decode_text(launcher).splitlines():
        line = raw.strip()
        if not line or line.startswith((";", "#")):
            continue
        if line.startswith("["):
            if not line.endswith("]"):
                raise ValueError("LaunchPad.ini contains a malformed section.")
            settings = line.casefold() == "[settings]"
            continue
        if not settings:
            continue
        if "=" not in line or line.startswith("=") or "\x00" in line:
            raise ValueError("LaunchPad.ini contains a malformed setting.")
        key, value = (part.strip() for part in line.split("=", 1))
        key = key.casefold()
        if key not in {"id", "appname", "environment"}:
            continue
        if key in fields:
            raise ValueError("LaunchPad.ini contains duplicate game or channel settings.")
        fields[key] = value.casefold()
    if fields.get("id") != "eq" or fields.get("appname") != "everquest" or fields.get("environment", "live") != "live":
        raise ValueError("The icon pack requires an EverQuest Live installation.")
    return launcher


def validate_sheet(name: str, data: bytes) -> None:
    if name.lower().endswith(".tga"):
        if len(data) < 18 or data[1] != 0 or data[2] != 2 or data[16] not in (24, 32) or data[17] & 0xC0:
            raise ValueError(f"Unsupported TGA sheet: {name}")
        width, height = struct.unpack_from("<HH", data, 12)
        if (width, height) != (256, 256) or len(data) < 18 + data[0] + width * height * (data[16] // 8):
            raise ValueError(f"Truncated or incorrectly sized TGA sheet: {name}")
        return
    if len(data) < 128 or data[:4] != b"DDS " or struct.unpack_from("<I", data, 4)[0] != 124:
        raise ValueError(f"Invalid DDS sheet: {name}")
    if struct.unpack_from("<II", data, 12) != (256, 256) or struct.unpack_from("<I", data, 76)[0] != 32:
        raise ValueError(f"Incorrectly sized DDS sheet: {name}")
    compression = data[84:88]
    if compression not in (b"\0\0\0\0", b"DXT1", b"DXT3", b"DXT5"):
        raise ValueError(f"Unsupported DDS compression: {name}")
    minimum = 128 + (32768 if compression == b"DXT1" else 65536)
    if compression == b"\0\0\0\0":
        expected = (0x41, 0, 32, 0xFF0000, 0xFF00, 0xFF, 0xFF000000)
        if struct.unpack_from("<7I", data, 80) != expected:
            raise ValueError(f"Unsupported raw DDS pixel layout: {name}")
        minimum = 128 + 256 * 256 * 4
    if len(data) < minimum:
        raise ValueError(f"Truncated DDS sheet: {name}")


def add_manifest(ui: Path, filename: str, animation_name: str, texture_pattern: str,
                 entries: dict[str, bytes], sources: dict[str, dict[str, str | int]]) -> int:
    data = read_bounded(ui / filename, MANIFEST_LIMIT)
    if re.search(br"<!\s*(DOCTYPE|ENTITY)\b", data, re.I):
        raise ValueError(f"XML entities are not allowed: {filename}")
    root = ET.fromstring(data)
    animations = [node for node in root.findall("Ui2DAnimation") if node.get("item") == animation_name]
    if len(animations) != 1:
        raise ValueError(f"Expected exactly one {animation_name} animation.")
    animation = animations[0]
    vertical = animation.findtext("Vertical", "").strip().lower()
    if (animation.findtext("Grid") != "true" or vertical not in {"true", "false"}
            or animation.findtext("CellWidth") != "40" or animation.findtext("CellHeight") != "40"):
        raise ValueError(f"Unsupported icon grid: {filename}")
    frames = animation.findall("Frames")
    if not 1 <= len(frames) <= 1024:
        raise ValueError(f"Unsupported frame count: {filename}")
    output = ET.Element("XML")
    target = ET.SubElement(output, "Ui2DAnimation", item=animation_name)
    for name, value in (("Grid", "true"), ("Vertical", vertical), ("CellWidth", "40"), ("CellHeight", "40")):
        ET.SubElement(target, name).text = value
    known_names = {name.casefold(): name for name in entries}
    for frame in frames:
        name = frame.findtext("Texture", "")
        if (not re.fullmatch(texture_pattern, name, re.I)
                or frame.findtext("Location/X") != "0" or frame.findtext("Location/Y") != "0"
                or frame.findtext("Size/CX") != "256" or frame.findtext("Size/CY") != "256"):
            raise ValueError(f"Invalid texture reference in {filename}: {name}")
        if name.casefold() in known_names and known_names[name.casefold()] != name:
            raise ValueError(f"Ambiguous texture filename: {name}")
        if name not in entries:
            sheet = read_bounded(ui / name, SHEET_LIMIT)
            validate_sheet(name, sheet)
            entries[name] = sheet
            sources[name] = {"sha256": sha256(sheet), "bytes": len(sheet)}
            known_names[name.casefold()] = name
        copied = ET.SubElement(target, "Frames")
        ET.SubElement(copied, "Texture").text = name
        location = ET.SubElement(copied, "Location")
        ET.SubElement(location, "X").text = "0"
        ET.SubElement(location, "Y").text = "0"
        size = ET.SubElement(copied, "Size")
        ET.SubElement(size, "CX").text = "256"
        ET.SubElement(size, "CY").text = "256"
    entries[filename] = ET.tostring(output, encoding="utf-8", xml_declaration=True)
    sources[filename] = {"sha256": sha256(data), "bytes": len(data)}
    return len(frames)


def spell_names(data: bytes, spell_cells: int) -> tuple[bytes, int]:
    names: set[tuple[int, str]] = set()
    lines = decode_text(data).splitlines()
    if len(lines) > 250000:
        raise ValueError("The spell-name source has too many rows.")
    for line in lines:
        if len(line) > 65536:
            raise ValueError("The spell-name source has an oversized row.")
        fields = line.split("^")
        if len(fields) != FIELD_COUNT:
            raise ValueError("The spell-name source no longer has the validated field layout.")
        name = fields[1]
        if (not fields[0].isdigit() or int(fields[0]) <= 0 or not fields[ICON_COLUMN].isdigit()
                or not 1 <= len(name) <= 255 or any(char in name for char in "\t\r\n\0")):
            continue
        icon = int(fields[ICON_COLUMN])
        if icon < spell_cells:
            names.add((icon, name))
    if not names:
        raise ValueError("No usable spell icon names were found.")
    text = "".join(f"{icon}\t{name}\n" for icon, name in sorted(names, key=lambda pair: (pair[0], pair[1].casefold(), pair[1])))
    return text.encode("utf-8"), len(names)


def build(directory: Path, output: Path, replace: bool) -> dict[str, str | int]:
    directory = directory.absolute()
    output = output.absolute()
    if output.exists() and not replace:
        raise ValueError("The output already exists; use --replace to regenerate it explicitly.")
    if output.is_dir() or output.is_symlink() or not output.parent.is_dir():
        raise ValueError("Choose an archive file under an existing output directory.")
    launcher = validate_live(directory)
    entries: dict[str, bytes] = {}
    sources: dict[str, dict[str, str | int]] = {
        "LaunchPad.ini": {"sha256": sha256(launcher), "bytes": len(launcher)}
    }
    ui = directory / "uifiles" / "default"
    item_frames = add_manifest(ui, "EQUI_DragItems.xml", "A_DragItem", r"dragitem[0-9]{1,4}\.(dds|tga)", entries, sources)
    spell_frames = add_manifest(ui, "EQUI_SpellIcons.xml", "A_SpellIcons", r"spells[0-9]{1,4}\.(dds|tga)", entries, sources)
    spell_source = read_bounded(directory / "spells_us.txt", SPELL_LIMIT)
    entries["spell-names.tsv"], name_count = spell_names(spell_source, spell_frames * 36)
    sources["spells_us.txt"] = {"sha256": sha256(spell_source), "bytes": len(spell_source)}
    manifest = {
        "schemaVersion": 1,
        "source": "EverQuest Live",
        "counts": {"itemFrames": item_frames, "spellFrames": spell_frames,
                   "itemCells": item_frames * 36, "spellCells": spell_frames * 36,
                   "spellNamePairs": name_count, "archiveFiles": len(entries) + 1},
        "sourceFiles": sources,
        "files": {name: {"sha256": sha256(data), "bytes": len(data)} for name, data in entries.items()},
    }
    entries["manifest.json"] = (json.dumps(manifest, ensure_ascii=False, sort_keys=True, indent=2) + "\n").encode("utf-8")
    fd, temporary_name = tempfile.mkstemp(prefix=".eq-icons-", suffix=".zip", dir=output.parent)
    temporary = Path(temporary_name)
    try:
        with os.fdopen(fd, "w+b") as file, ZipFile(file, "w", compression=ZIP_DEFLATED, compresslevel=9) as archive:
            for name, data in sorted(entries.items(), key=lambda pair: (pair[0].casefold(), pair[0])):
                info = ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
                info.compress_type = ZIP_DEFLATED
                info.external_attr = 0o100644 << 16
                archive.writestr(info, data, compresslevel=9)
        with ZipFile(temporary) as archive:
            if archive.testzip() is not None or len(archive.infolist()) != len(entries):
                raise ValueError("Generated icon archive failed its integrity check.")
            for name, data in entries.items():
                if archive.read(name) != data:
                    raise ValueError(f"Generated icon archive changed an entry: {name}")
        if replace:
            os.replace(temporary, output)
        else:
            # Windows rename refuses to overwrite a file created since preflight.
            os.rename(temporary, output)
    finally:
        if temporary.exists():
            temporary.unlink()
    with output.open("rb") as archive_file:
        archive_hash = hashlib.file_digest(archive_file, "sha256").hexdigest()
    return {"files": len(entries), "itemFrames": item_frames, "spellFrames": spell_frames,
            "spellNamePairs": name_count, "bytes": output.stat().st_size,
            "sha256": archive_hash}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game-directory", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--replace", action="store_true", help="replace an existing pack only after the new archive validates")
    args = parser.parse_args()
    try:
        result = build(args.game_directory, args.output, args.replace)
    except (OSError, ValueError, ET.ParseError) as error:
        parser.exit(1, f"Icon packaging failed: {error}\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
