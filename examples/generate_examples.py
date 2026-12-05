"""Regenerate drawing-model.db and spec-template.xlsx next to this script."""

from pathlib import Path
import sqlite3

import xlsxwriter


def write_database(path):
    schema = path.with_name("schema.json").read_text(encoding="utf-8")
    panel, first, second, cable = (f"00112233-4455-6677-8899-AABBCCDDEE0{i}" for i in range(1, 5))
    path.unlink(missing_ok=True)
    with sqlite3.connect(path) as db:
        db.executescript(
            """
            PRAGMA foreign_keys = ON;
            CREATE TABLE AllEntities (
                Device_Id TEXT PRIMARY KEY NOT NULL, Handle TEXT NOT NULL, EntityType TEXT NOT NULL,
                Template TEXT, SystemType TEXT, Layer TEXT, BlockName TEXT, PosX REAL, PosY REAL, PosZ REAL
            );
            CREATE TABLE Panels (
                Device_Id TEXT PRIMARY KEY NOT NULL REFERENCES AllEntities(Device_Id) ON DELETE CASCADE,
                Name TEXT
            );
            CREATE TABLE Devices (
                Device_Id TEXT PRIMARY KEY NOT NULL REFERENCES AllEntities(Device_Id) ON DELETE CASCADE,
                Name TEXT, Panel_Device_Id TEXT
            );
            CREATE TABLE Cables (
                Device_Id TEXT PRIMARY KEY NOT NULL REFERENCES AllEntities(Device_Id) ON DELETE CASCADE,
                Mark TEXT, Length REAL, Start_Device_Id TEXT, End_Device_Id TEXT
            );
            CREATE TABLE Repeat_Spec (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Parent_Device_Id TEXT NOT NULL REFERENCES AllEntities(Device_Id) ON DELETE CASCADE,
                Item_Index INTEGER NOT NULL CHECK (Item_Index > 0),
                Spec_Pos TEXT, Spec_Name TEXT, Spec_Count REAL, UNIQUE (Parent_Device_Id, Item_Index)
            );
            CREATE TABLE _Meta_Info (Key TEXT PRIMARY KEY NOT NULL, Value TEXT);
            CREATE TABLE _Meta_Schema (SchemaJson TEXT NOT NULL);
            """
        )
        db.executemany("INSERT INTO AllEntities VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)", [
            (panel, "101", "BlockReference", "Panels", "Освещение", "Щиты", "ЩО-1", 0, 0, 0),
            (first, "102", "BlockReference", "Devices", "Освещение", "Приборы", "Блок A", 5, 0, 0),
            (second, "103", "BlockReference", "Devices", "Освещение", "Приборы", "Блок Б", 10, 0, 0),
            (cable, "104", "Polyline", "Cables", "Освещение", "Кабели", None, 0, 0, 0),
        ])
        db.execute("INSERT INTO Panels VALUES (?, 'ЩО-1')", (panel,))
        db.executemany("INSERT INTO Devices VALUES (?, ?, ?)", [(first, "Светильник А", panel), (second, "Светильник Б", panel)])
        db.execute("INSERT INTO Cables VALUES (?, 'ВВГнг 3×1,5', 12.5, ?, ?)", (cable, panel, first))
        db.executemany("INSERT INTO Repeat_Spec (Parent_Device_Id, Item_Index, Spec_Pos, Spec_Name, Spec_Count) VALUES (?, ?, ?, ?, ?)", [
            (first, 1, "QF-1", "Автомат", 2),
            (second, 1, "QF-1", "Автомат", 3),
            (second, 2, "K-1", "Контактор", 1),
        ])
        db.executemany("INSERT INTO _Meta_Info VALUES (?, ?)", [
            ("DrawingName", "Освещение.dwg"),
            ("ExportedAt", "2026-01-01T00:00:00.0000000+00:00"),
            ("SchemaVersion", "1"),
        ])
        db.execute("INSERT INTO _Meta_Schema VALUES (?)", (schema,))


def write_template(path):
    with xlsxwriter.Workbook(path) as workbook:
        sheet = workbook.add_worksheet("Спецификация")
        header = workbook.add_format({"bold": True, "bg_color": "#e9eef5"})
        sheet.set_column("A:A", 4)
        sheet.set_column("B:B", 14)
        sheet.set_column("C:C", 26)
        sheet.set_column("D:E", 16)
        sheet.set_column("F:F", 4)
        sheet.write("B1", "Чертёж: {{DrawingName}}", header)
        sheet.write("B2", "Выгрузка: {{ExportedAt}}")
        sheet.write_row("B4", ["Позиция", "Наименование", "Количество", "Комплект × 2"], header)
        sheet.write_row("A5", ['<zquery source="Spec_Summary" sort="Spec_Pos">', "Spec_Pos", "Spec_Name", "Total_Count"])
        sheet.write_string("E5", "=D{row}*2")
        sheet.write_string("F5", "</zquery>")
        sheet.write("C6", "Всего", header)
        sheet.write_formula("D6", "=SUM(D5:D5)", header)


if __name__ == "__main__":
    root = Path(__file__).resolve().parent
    write_database(root / "drawing-model.db")
    write_template(root / "spec-template.xlsx")
