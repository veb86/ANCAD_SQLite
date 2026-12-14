using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AcadDevices.Core;
using AcadDevices.DbEditor;

namespace AcadDevices.Tests
{
    internal static partial class Program
    {
        private static void CheckCadSelection(string temp)
        {
            var script = Path.Combine(temp, "selection.sql");
            var first = Path.Combine(temp, "first-selection.db");
            var second = Path.Combine(temp, "second-selection.db");
            File.WriteAllText(script, @"
BEGIN IMMEDIATE;
CREATE TEMP TABLE Scope AS SELECT Handle FROM CAD_OBJECTS;
CREATE TABLE Selected AS SELECT o.* FROM CAD_OBJECTS o JOIN Scope USING (Handle);
CREATE INDEX ByLayer ON Selected(Layer);
CREATE VIEW ByType AS SELECT EntityType, count(*) AS Count FROM Selected GROUP BY EntityType;
CREATE TABLE Log (Value TEXT);
CREATE TRIGGER LogAdded AFTER INSERT ON Selected BEGIN
    INSERT INTO Log VALUES ('line; ''quoted''');
    INSERT INTO Log VALUES (CASE WHEN NEW.Area IS NULL THEN 'none' ELSE 'area' END);
END;
INSERT INTO Selected (Handle, EntityType, DxfName, Layer) VALUES ('COPY', 'Line', 'LINE', 'test');
DELETE FROM Selected WHERE Handle='COPY';
SAVEPOINT cleanup;
DELETE FROM Log;
ROLLBACK TO cleanup;
RELEASE cleanup;
COMMIT;
SELECT 'first';
-- ; inside a comment
WITH totals AS (SELECT count(*) AS n FROM Selected) SELECT n, (SELECT count(*) FROM Log) FROM totals;
DROP TABLE temp.Scope /* ; in a comment */");

            var progress = 0;
            var noSelection = CadSelectionReader.Read(Array.Empty<string>(), id => new CadObjectSnapshot(id, "Line", "LINE", "0"),
                () => progress++);
            Throws<InvalidOperationException>(() => CadSelectionExport.Run(script, first, noSelection.Objects));
            Check(noSelection.Objects.Count == 0 && noSelection.Errors.Count == 0 && progress == 0 && !File.Exists(first),
                "No selection never reads an object or creates an output file.");

            var source = new Dictionary<string, CadObjectSnapshot>
            {
                ["A"] = new CadObjectSnapshot("A", "Line", "LINE", "cable")
                {
                    Length = 2.5, Minimum = new CadCoordinates(1, 2, 3), Maximum = new CadCoordinates(3.5, 2, 3),
                    Origin = new CadCoordinates(1, 2, 3)
                },
                ["B"] = new CadObjectSnapshot("B", "BlockReference", "INSERT", "equipment") { BlockName = "Pump" },
                ["C"] = new CadObjectSnapshot("C", "Circle", "CIRCLE", "different") { Area = 12.5 }
            };
            var block = source["B"];
            foreach (var value in new[]
            {
                new CadTypedValue(1001, "NEW_APP"), new CadTypedValue(1000, "UnknownParameter"),
                new CadTypedValue(1070, 7L), new CadTypedValue(1040, 12.75),
                new CadTypedValue(1004, new byte[] { 0x00, 0xA5, 0xFF }),
                new CadTypedValue(1010, new CadCoordinates(1, 2, 3)), new CadTypedValue(1002, "{"),
                new CadTypedValue(1002, "}"), new CadTypedValue(1001, "ANOTHER_APP"),
                new CadTypedValue(1000, "007"), new CadTypedValue(1005, "1EF")
            })
                block.XData.Add(value);
            block.Attributes.Add(new CadAttribute("TAG", "Pump 1", false));
            block.Attributes.Add(new CadAttribute("MODEL", "A-50", true));
            block.Records.Add(new CadRecord("Nested/Measurements", "Measurements", new[]
            {
                new CadTypedValue(90, 16777217L), new CadTypedValue(40, 4.5),
                new CadTypedValue(310, new byte[] { 0xD0 }), new CadTypedValue(1, null),
                new CadTypedValue(10, new CadCoordinates(4, 5))
            }));
            block.Records.Add(new CadRecord("Nested/Empty", "Empty", Array.Empty<CadTypedValue>()));

            CadObjectSnapshot Read(string id) => source.TryGetValue(id, out var item)
                ? item : throw new InvalidOperationException($"[{id}] Read failed");

            var one = CadSelectionReader.Read(new[] { "A" }, Read);
            var firstResult = CadSelectionExport.Run(script, first, one.Objects);
            Check(firstResult.StatementsExecuted == 17 && (long)firstResult.Rows.Rows[0][0] == 1 &&
                (long)firstResult.Rows.Rows[0][1] == 2, "Script returns its last query after executing all commands, including trigger steps.");

            // Change both the live selection and a source value, using the same read callback on each invocation.
            source["A"] = new CadObjectSnapshot("A", "Line", "LINE", "updated") { Length = 9 };
            var read = CadSelectionReader.Read(new[] { "B", "D", "A" }, Read, () => progress++);
            var secondResult = CadSelectionExport.Run(script, second, read.Objects);
            Check(progress == 3 && read.Objects.Count == 2 && read.Errors.Count == 1 && read.Errors[0].Contains("[D]") &&
                (long)secondResult.Rows.Rows[0][0] == 2, "A failed entity is reported while both preceding and following entities are staged.");
            Check((long)new SqliteDatabase(first).ExecuteQuery("SELECT count(*) FROM Selected WHERE Handle='A' AND Layer='cable' " +
                "AND Length=2.5 AND MinX=1 AND MaxX=3.5 AND OriginZ=3 AND DirectionZ IS NULL").Rows[0][0] == 1,
                "A later export leaves an earlier database intact.");
            var database = new SqliteDatabase(second);
            Check((long)database.ExecuteQuery("SELECT COUNT(*) FROM ByType").Rows[0][0] == 2 &&
                !database.GetTables().Contains("Scope") &&
                (long)database.ExecuteQuery("SELECT COUNT(*) FROM CAD_OBJECTS WHERE Handle = 'A' AND Length=9 AND Area IS NULL").Rows[0][0] == 1 &&
                (long)database.ExecuteQuery("SELECT COUNT(*) FROM CAD_XDATA WHERE Handle <> 'B'").Rows[0][0] == 0,
                "Selection and drawing data are read afresh, and a view can use permanent staging data.");

            var xdata = database.ExecuteQuery("SELECT Application, TypeCode, typeof(Value), quote(Value), ValueX, ValueY, ValueZ " +
                "FROM CAD_XDATA WHERE Handle='B' ORDER BY OrderIndex").Rows;
            Check(xdata.Count == 11 && (string)xdata[0][0] == "NEW_APP" && (long)xdata[0][1] == 1001 &&
                (string)xdata[1][3] == "'UnknownParameter'" && (string)xdata[2][2] == "integer" && (string)xdata[2][3] == "7" &&
                (string)xdata[3][2] == "real" && (string)xdata[3][3] == "12.75" &&
                (string)xdata[4][3] == "X'00A5FF'" && (double)xdata[5][4] == 1 && (double)xdata[5][5] == 2 && (double)xdata[5][6] == 3 &&
                (string)xdata[6][3] == "'{'" && (string)xdata[7][3] == "'}'" &&
                (string)xdata[8][0] == "ANOTHER_APP" && (string)xdata[9][3] == "'007'" && (string)xdata[10][3] == "'1EF'",
                "Unknown RegApps and parameters, ordering, group markers, types and point coordinates survive staging.");

            var records = database.ExecuteQuery("SELECT RecordName, OrderIndex, quote(Value), ValueX, ValueY, ValueZ " +
                "FROM CAD_XRECORDS WHERE Handle='B' ORDER BY RecordPath, OrderIndex").Rows;
            Check(records.Count == 6 && (string)records[0][0] == "Empty" && records[0].IsNull(1) &&
                (string)records[1][0] == "Measurements" && (string)records[1][2] == "16777217" &&
                (string)records[2][2] == "4.5" && (string)records[3][2] == "X'D0'" && (string)records[4][2] == "NULL" &&
                (double)records[5][3] == 4 && (double)records[5][4] == 5 && records[5].IsNull(5),
                "Nested XRecords retain names, paths, positions, types, nulls and even empty records.");
            var tags = database.ExecuteQuery("SELECT Tag, Value, IsConstant FROM CAD_ATTRIBUTES WHERE Handle='B' ORDER BY OrderIndex").Rows;
            Check(tags.Count == 2 && (string)tags[0][0] == "TAG" && (string)tags[0][1] == "Pump 1" && (long)tags[0][2] == 0 &&
                (string)tags[1][0] == "MODEL" && (long)tags[1][2] == 1, "Attribute references and constants retain their order.");
        }

        private static void CheckCadScriptFailure(string temp)
        {
            var script = Path.Combine(temp, "broken-selection.sql");
            var destination = Path.Combine(temp, "failed-selection.db");
            var selection = new[] { new CadObjectSnapshot("A", "Line", "LINE", "0") };
            File.WriteAllText(script, "BEGIN;\r\nCREATE TABLE Output (Name TEXT UNIQUE);\r\n" +
                "INSERT INTO Output VALUES ('first');\r\nCOMMIT;\r\n-- ;\r\n INSERT INTO Output VALUES ('first');");
            var conflict = Throws<SqliteScriptException>(() => CadSelectionExport.Run(script, destination, selection));
            Check(conflict.Line == 6 && conflict.Statement.StartsWith("INSERT") &&
                conflict.Message.IndexOf("UNIQUE", StringComparison.OrdinalIgnoreCase) >= 0 && !File.Exists(destination),
                "An execution error identifies the failing SQL even after earlier commands committed. No output is published.");

            File.WriteAllText(script, "CREATE TABLE Output (Id);\n-- comment\n /* ; */ SELECT FROM Output;");
            var invalid = Throws<SqliteScriptException>(() => CadSelectionExport.Run(script, destination, selection));
            Check(invalid.Line == 3 && invalid.Statement.StartsWith("SELECT") && !File.Exists(destination),
                "The diagnostics point to the failing SQL after comments.");

            File.WriteAllText(script, "\nSAVEPOINT unfinished; CREATE TABLE Pending(Id);");
            var unfinished = Throws<SqliteScriptException>(() => CadSelectionExport.Run(script, destination, selection));
            Check(unfinished.Line == 2 && !File.Exists(destination), "An open transaction cannot publish a misleading database.");

            var external = Path.Combine(temp, "attached.db");
            foreach (var sql in new[] { $"ATTACH '{external}' AS external;", $"VACUUM INTO '{external}';" })
            {
                File.WriteAllText(script, sql.Replace("\\", "/"));
                Throws<SqliteScriptException>(() => CadSelectionExport.Run(script, destination, selection));
                Check(!File.Exists(external) && !File.Exists(destination), "A scenario cannot publish outside the requested database.");
            }
            File.WriteAllText(script, "PRAGMA journal_mode=WAL; VACUUM; CREATE TABLE Output AS SELECT * FROM CAD_OBJECTS;");
            CadSelectionExport.Run(script, destination, selection);
            Check(new SqliteDatabase(destination).GetTables().Contains("Output"), "A closed WAL database publishes its complete contents.");
            Throws<IOException>(() => CadSelectionExport.Run(script, destination, selection));
            Check(new SqliteDatabase(destination).GetTables().Contains("Output") && !Directory.GetFiles(temp, ".ancad-*").Any(),
                "The destination cannot be overwritten and no temporary files survive success or failure.");
        }

        private static void CheckSelectionExample(string temp)
        {
            const int count = 600;
            var selection = Enumerable.Range(1, count).Select(index =>
            {
                var entity = new CadObjectSnapshot(index.ToString("X"), "Circle", "CIRCLE", "fixture") { Area = index };
                entity.XData.Add(new CadTypedValue(1001, "VolumeTest"));
                entity.XData.Add(new CadTypedValue(1000, "Diameter"));
                entity.XData.Add(new CadTypedValue(1040, (double)index));
                return entity;
            }).ToArray();
            var sql = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "examples", "selection", "SelectedObjects.sql");
            var path = Path.Combine(temp, "example-selection.db");
            var time = Stopwatch.StartNew();
            var result = CadSelectionExport.Run(sql, path, selection);
            time.Stop();
            var database = new SqliteDatabase(path);
            Check((long)result.Rows.Rows[0]["Column2"] == count &&
                (long)database.ExecuteQuery("SELECT sum(ValueCount) FROM XDataByApplication").Rows[0][0] == count * 2,
                "The example retains all selected objects and XDATA rows.");
            Console.WriteLine($"Selection staging and script: {count} objects, {count * 3} XDATA rows, {time.ElapsedMilliseconds} ms.");
        }
    }
}
