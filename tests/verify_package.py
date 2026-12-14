from pathlib import Path
import struct
import sys
import xml.etree.ElementTree as ET
from zipfile import ZipFile


def verify(archive_path):
    bundle = "ANCAD_SQLite.bundle/"
    x64_binaries = (
        "AcadDevices.DbEditor.dll",
        "AcadDevices.DbEditor.Desktop.exe",
        "AcadDevices.Core.dll",
        "x64/SQLite.Interop.dll",
    )
    managed_dependencies = (
        "System.Data.SQLite.dll",
        "AncadXlsx.Core.dll",
        "ClosedXML.dll",
        "ClosedXML.Parser.dll",
        "DocumentFormat.OpenXml.dll",
        "DocumentFormat.OpenXml.Framework.dll",
        "ExcelNumberFormat.dll",
        "Microsoft.Bcl.HashCode.dll",
        "RBush.dll",
        "SixLabors.Fonts.dll",
        "System.Buffers.dll",
        "System.Memory.dll",
        "System.Numerics.Vectors.dll",
        "System.Runtime.CompilerServices.Unsafe.dll",
    )
    presets = (
        "presets/01_Spec_Summary.sql",
        "presets/02_Cable_Journal.sql",
        "presets/03_Panel_Groups.sql",
    )
    selection_script = "selection/SelectedObjects.sql"
    prefix = bundle + "Contents/Win64/"
    with ZipFile(archive_path) as archive:
        assert archive.testzip() is None
        assert {info.filename for info in archive.infolist() if not info.is_dir()} == {
            "INSTALL.md",
            bundle + "PackageContents.xml",
            prefix + "AcadDevices.DbEditor.Desktop.exe.config",
            prefix + "AcadDevices.Spreadsheet.config",
            prefix + selection_script,
            *(prefix + name for name in (*x64_binaries, *managed_dependencies, *presets)),
        }
        manifest = ET.fromstring(archive.read(bundle + "PackageContents.xml"))
        version = manifest.get("AppVersion")
        assert archive_path.name == f"ANCAD_SQLite-manual-install-v{version}.zip"
        assert manifest.find("./Components/RuntimeRequirements").attrib == {
            "OS": "Win64",
            "Platform": "AutoCAD",
            "SeriesMin": "R23.1",
            "SeriesMax": "R24.3",
        }
        entry = manifest.find("./Components/ComponentEntry")
        assert entry.get("ModuleName") == "./Contents/Win64/AcadDevices.DbEditor.dll"
        assert entry.get("LoadOnCommandInvocation") == "True"
        assert [command.attrib for command in entry.findall("./Commands/Command")] == [
            {"Global": "DB_EDIT", "Local": "DB_EDIT"},
            {"Global": "DB_EXPORT_SELECTION", "Local": "DB_EXPORT_SELECTION"},
        ]
        for binary in (*x64_binaries, *managed_dependencies):
            image = archive.read(prefix + binary)
            pe_offset, = struct.unpack_from("<I", image, 0x3C)
            assert image[pe_offset:pe_offset + 4] == b"PE\0\0", binary
            machine, = struct.unpack_from("<H", image, pe_offset + 4)
            assert machine in ({0x8664} if binary in x64_binaries else {0x14C, 0x8664}), binary

        binding = "{urn:schemas-microsoft-com:asm.v1}"
        spreadsheet_config = ET.fromstring(archive.read(prefix + "AcadDevices.Spreadsheet.config"))
        assert {entry.get("name") for entry in spreadsheet_config.findall(
            f"./runtime/{binding}assemblyBinding/{binding}dependentAssembly/{binding}assemblyIdentity"
        )} == {"System.Buffers", "System.Memory", "System.Numerics.Vectors", "System.Runtime.CompilerServices.Unsafe"}

        for preset in presets:
            assert "CREATE VIEW " in archive.read(prefix + preset).decode("utf-8"), preset
        assert "FROM CAD_OBJECTS" in archive.read(prefix + selection_script).decode("utf-8")

    print(f"Verified {archive_path.name}")


if __name__ == "__main__":
    verify(Path(sys.argv[1]))
