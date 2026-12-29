from configparser import ConfigParser
from io import BytesIO
import json
from pathlib import Path
import struct
import sys
import xml.etree.ElementTree as ET
from zipfile import ZipFile


def verify(path):
    version = ET.parse(Path(__file__).parents[1] / "Directory.Build.props").findtext("PropertyGroup/Version")
    assert path.name == f"ANCAD_SQLite-nanoCAD24-26-v{version}.zip"
    with ZipFile(path) as archive:
        assert archive.testzip() is None
        deps = json.loads(archive.read("AcadDevices.NanoCad.deps.json"))
        target = ".NETCoreApp,Version=v6.0/win-x64"
        libraries = deps["targets"][target]
        assert "AcadDevices.NanoCad/" + version in libraries
        binaries = {Path(file).name for lib in libraries.values()
                    for kind in ("native", "runtime") for file in lib.get(kind, {})}
        assert {"System.Data.SQLite.dll", "SQLite.Interop.dll", "AncadXlsx.Core.dll"} <= binaries
        assert not {"hostmgd.dll", "hostdbmgd.dll", "acmgd.dll", "acdbmgd.dll", "accoremgd.dll"} & {
            name.lower() for name in binaries}
        assert {i.filename for i in archive.infolist() if not i.is_dir()} == binaries | {
            "AcadDevices.NanoCad.deps.json", "AcadDevices.NanoCad.runtimeconfig.json",
            "INSTALL.md", "ANCAD_SQLite.cfg", "ANCAD_SQLite.cuix",
            "presets/01_Spec_Summary.sql", "presets/02_Cable_Journal.sql",
            "presets/03_Panel_Groups.sql", "selection/SelectedObjects.sql",
        }
        for name in ("AcadDevices.NanoCad.dll", "SQLite.Interop.dll"):
            image = archive.read(name)
            offset, = struct.unpack_from("<I", image, 0x3C)
            assert struct.unpack_from("<4sH", image, offset) == (b"PE\0\0", 0x8664)
        cfg = ConfigParser(interpolation=None)
        cfg.read_string(archive.read("ANCAD_SQLite.cfg").decode("utf-8-sig"))
        assert cfg[r"\ribbon\ANCAD_SQLite"]["CUIX"] == r"s%CFG_PATH%\ANCAD_SQLite.cuix"
        with ZipFile(BytesIO(archive.read("ANCAD_SQLite.cuix"))) as menu:
            root = ET.fromstring(menu.read("RibbonRoot.cui"))
        panel = root.find(".//RibbonPanelSource")
        assert root.find(".//RibbonPanelSourceReference").get("PanelId") == panel.attrib["UID"]
        commands = ["DB_EDIT", "DB_EXPORT_SELECTION"]
        assert [b.get("MenuMacroID") for b in panel.findall("RibbonCommandButton")] == commands
        for command in commands:
            for section in (r"\configman\commands", r"\toolbars\ANCAD_SQLite"):
                assert cfg[section + "\\" + command]["Intername"] == "s" + command
    print(f"Verified {path.name}")


if __name__ == "__main__":
    verify(Path(sys.argv[1]))
