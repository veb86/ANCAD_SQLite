using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using AcadDevices.Core;
using AncadXlsx.Core;
using ClosedXML.Excel;

namespace AcadDevices.Tests
{
    internal static partial class Program
    {
        private static readonly string Examples = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "examples");

        private const string ModelSchema = @"{
          ""format"": ""BobrovXDATA.schema"", ""version"": 1,
          ""parameters"": [
            {""id"":""Rating"",""type"":""Integer"",""default"":5},
            {""id"":""SYSTEMTYPE"",""type"":""String"",""default"":""Lighting""},
            {""id"":""Summary"",""type"":""CalculatedString"",""format"":""@@[Rating]""},
            {""id"":""Grade"",""type"":""Enum"",""enum"":""Grades""},
            {""id"":""Enabled"",""type"":""Boolean"",""default"":true},
            {""id"":""Spec_Name"",""type"":""String""},
            {""id"":""Spec_Count"",""type"":""Double"",""default"":1},
            {""id"":""Spec"",""type"":""Repeat"",""fields"":{""name"":""Spec_Name"",""count"":""Spec_Count""}},
            {""id"":""Materials"",""type"":""Table"",""columns"":[""Spec_Name"",""Spec_Count""],""key"":""Spec_Name""}
          ],
          ""enums"": [{""id"":""Grades"",""items"":[{""key"":""A"",""caption"":""A""}]}],
          ""templates"": [
            {""id"":""Equipment"",""parameters"":[{""id"":""Rating"",""default"":10},""SYSTEMTYPE"",
              ""Summary"",""Grade"",""Enabled"",""Spec"",""Materials""]},
            {""id"":""Obsolete"",""parameters"":[]}
          ]
        }";

        private static readonly Guid ModelDeviceId = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

        private static ModelEntity Equipment(int count)
        {
            var entity = new ModelEntity(ModelDeviceId, "A1", "BlockReference")
            {
                Template = "equipment", Layer = "E-LIGHT", BlockName = "Light", PosX = 12.5
            };
            entity.Values["Summary"] = "Resolved calculation";
            entity.Values["Grade"] = "A";
            var repeat = new ModelItem(1);
            repeat.Values["Spec_Name"] = "Lamp";
            repeat.Values["Spec_Count"] = count;
            entity.Items["spec"] = new[] { repeat };
            var material = new ModelItem(1);
            material.Values["Spec_Name"] = "Glass";
            entity.Items["Materials"] = new[] { material };
            return entity;
        }

        private static ModelSnapshot Snapshot(params ModelEntity[] entities) =>
            new ModelSnapshot("Lights.dwg", ModelSchema, entities, new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));

        private static void CheckModel(string directory)
        {
            var database = SqliteDatabase.CreateNew(Path.Combine(directory, "Model.db"));
            var builder = new ModelDatabaseBuilder(database);
            builder.Sync(Snapshot(Equipment(2)));
            builder.Validate();
            var entity = database.LoadTable("AllEntities").Data.Rows[0];
            Check((string)entity["Device_Id"] == ModelDeviceId.ToString("D").ToUpperInvariant() &&
                (string)entity["Handle"] == "A1" && (string)entity["Template"] == "Equipment" &&
                (string)entity["SystemType"] == "Lighting" && (double)entity["PosX"] == 12.5 && entity.IsNull("PosY"),
                "AllEntities preserves drawing identities, geometry and effective system type.");
            var template = database.LoadTable("Equipment").Data.Rows[0];
            Check((long)template["Rating"] == 10 && (long)template["Enabled"] == 1 &&
                (string)template["Summary"] == "Resolved calculation" && (string)template["Grade"] == "A",
                "The typed template includes calculated values and its default override.");
            Check((double)database.LoadTable("Table_Materials").Data.Rows[0]["Spec_Count"] == 1 &&
                (string)database.LoadTable("_Meta_Schema").Data.Rows[0]["SchemaJson"] == ModelSchema,
                "The table collection uses per-field defaults and metadata keeps the original schema JSON.");

            database.ExecuteSql("CREATE TABLE Notes (Text TEXT); INSERT INTO Notes VALUES ('keep'); " +
                "CREATE VIEW Totals AS SELECT SUM(Spec_Count) AS Count FROM Repeat_Spec; " +
                "CREATE VIEW MyReport AS SELECT Count FROM Totals; " +
                "CREATE VIEW OptionalView AS SELECT * FROM MissingTable");
            var withoutObsolete = ModelSchema.Replace("\r\n", "\n").Replace(",\n            {\"id\":\"Obsolete\",\"parameters\":[]}", "");
            builder.Sync(new ModelSnapshot("Lights.dwg", withoutObsolete, new[]
            {
                Equipment(7), new ModelEntity(Guid.NewGuid(), "A2", "Line")
            }, DateTimeOffset.UtcNow));
            Check(database.GetViews().SequenceEqual(new[] { "MyReport", "OptionalView", "Totals" }),
                "Sync preserves dependent views and pre-existing invalid view definitions.");
            Check((double)database.LoadView("MyReport").Rows[0][0] == 7, "Existing views read the new model rows.");
            Check((string)database.LoadTable("Notes").Data.Rows[0]["Text"] == "keep", "Sync keeps unrelated tables.");
            Check(!database.GetTables().Contains("Obsolete") && database.LoadTable("AllEntities").Data.Rows.Count == 2,
                "Sync removes obsolete model tables and replaces model rows.");
            Throws<SQLiteException>(() => builder.Sync(Snapshot(Equipment(3), Equipment(4))));
            var badViewSchema = withoutObsolete.Replace("Spec_Count", "Spec_Quantity");
            Throws<InvalidDataException>(() => builder.Sync(new ModelSnapshot("Lights.dwg", badViewSchema,
                Array.Empty<ModelEntity>(), DateTimeOffset.UtcNow)));
            Check((double)database.LoadView("MyReport").Rows[0][0] == 7, "Failed sync leaves the old model and views intact.");

            database.ExecuteSql("DELETE FROM AllEntities");
            Check(database.LoadTable("Equipment").Data.Rows.Count == 0 &&
                database.LoadTable("Repeat_Spec").Data.Rows.Count == 0 &&
                database.LoadTable("Table_Materials").Data.Rows.Count == 0, "Cascades remove all dependent model data.");

            database.ExecuteSql("ALTER TABLE Equipment ADD COLUMN Extra TEXT");
            Throws<InvalidDataException>(() => builder.Validate());
        }

        private static void CheckPresets(string directory)
        {
            var database = SqliteDatabase.CreateNew(Path.Combine(directory, "Presets.db"));
            var service = new SqlPresetService(database);
            var first = service.ApplySqlScript("\uFEFF-- comment ;\r\n" +
                "CREATE VIEW main.\"First;View\" AS SELECT 'a'';b' AS Name;\r\n" +
                "/* a multiline ;\r\ncomment */ CREATE VIEW [Second;View] AS SELECT * FROM \"First;View\"");
            Check(first.Success && first.Created == 2 && first.Updated == 0 &&
                (string)database.LoadView("Second;View").Rows[0][0] == "a';b",
                $"A preset accepts SQLite's quoting, statement separators and dependent views. {first.Error}");
            var changed = service.ApplySqlScript("DROP VIEW IF EXISTS \"First;View\"; CREATE VIEW \"First;View\" AS SELECT 'now' AS Name");
            Check(changed.Success && changed.Updated == 1 && changed.Created == 0 &&
                (string)database.LoadView("Second;View").Rows[0][0] == "now", "Reapplying a preset replaces its view.");

            var failed = service.ApplySqlScript("CREATE VIEW \"First;View\" AS SELECT 'bad';\r\n-- comment\r\n" +
                "CREATE VIEW Last AS SELECT FROM Missing");
            Check(!failed.Success && failed.ErrorLine == 3 && failed.Updated == 0 &&
                (string)database.LoadView("Second;View").Rows[0][0] == "now", "SQLite syntax errors give a line and roll back the pack.");
            var invalid = service.ApplySqlScript("CREATE VIEW Invalid AS SELECT * FROM Missing");
            Check(!invalid.Success && invalid.Error.Contains("Missing") &&
                !database.GetViews().Contains("Invalid"), "An unresolved SELECT fails before the preset commits.");
            Check(!service.ApplySqlScript("CREATE VIEW valid AS SELECT 1; COMMIT;").Success &&
                !database.GetViews().Contains("valid"), "A preset cannot end its own transaction.");
            Check(!service.ApplySqlScript("CREATE VIEW bad AS SELECT 'a''").Success, "An unterminated quoted value is rejected.");
        }

        private static SqliteDatabase ExampleDatabase(string target)
        {
            File.Copy(Path.Combine(Examples, "drawing-model.db"), target);
            var database = new SqliteDatabase(target);
            new ModelDatabaseBuilder(database).Validate();
            var service = new SqlPresetService(database);
            foreach (var preset in Directory.GetFiles(Examples, "*.sql"))
            {
                var report = service.ApplyFile(preset);
                Check(report.Success && report.Created == 1, $"{preset} applies to the example model. {report.Error}");
            }
            return database;
        }

        private sealed class InspectExport : IXlsxTemplateEngine
        {
            private readonly bool includeMetadata;

            internal InspectExport(bool includeMetadata)
            {
                this.includeMetadata = includeMetadata;
            }

            public ExportReport Render(TemplateExportRequest request)
            {
                Check(request.Data.Tables.Contains("_Meta_Info") == includeMetadata &&
                    request.Data.Tables.Contains("_Meta_Schema") == includeMetadata &&
                    request.Data.Tables.Contains("AllEntities") && request.Data.Tables.Contains("Spec_Summary") &&
                    request.Data.Tables["Spec_Summary"].Columns.Contains("Total_Count") &&
                    request.Variables.ContainsKey(ModelDatabaseBuilder.ExportedAtKey),
                    "The engine receives named tables, views, metadata variables, and optional metadata tables.");
                return new XlsxTemplateEngine().Render(request);
            }
        }

        private static void CheckHostBindings(string directory)
        {
            var temp = Path.Combine(directory, "XlsxHost");
            Directory.CreateDirectory(temp);
#if NANOCAD
            {
                var check = new SpreadsheetHostCheck();
#else
            var app = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = Path.Combine(temp, "Host.exe.config"),
                DisallowBindingRedirects = true
            };
            File.WriteAllText(app.ConfigurationFile, "<configuration />");
            var domain = AppDomain.CreateDomain("Spreadsheet host", null, app);
            try
            {
                var check = (SpreadsheetHostCheck)domain.CreateInstanceAndUnwrap(
                    typeof(SpreadsheetHostCheck).Assembly.FullName, typeof(SpreadsheetHostCheck).FullName);
#endif
                var database = ExampleDatabase(Path.Combine(temp, "Host.db"));
                var template = Path.Combine(Examples, "spec-template.xlsx");
                var output = Path.Combine(temp, "Host.xlsx");
                var input = Path.Combine(temp, "Device.xlsx");
                var deviceId = (string)database.ExecuteQuery("SELECT Device_Id FROM Devices LIMIT 1").Rows[0][0];
                using (var workbook = new XLWorkbook())
                {
                    var sheet = workbook.AddWorksheet("Devices");
                    sheet.Cell("A1").Value = "Device_Id";
                    sheet.Cell("B1").Value = "Name";
                    sheet.Cell("A2").Value = deviceId;
                    sheet.Cell("B2").Value = "Updated in CAD-style host";
                    workbook.SaveAs(input);
                }
                check.Run(database.FilePath, template, output, input);
                Check(File.Exists(output) && database.ExecuteQuery("SELECT Name FROM Devices WHERE Name = 'Updated in CAD-style host'").Rows.Count == 1,
                    "The CAD-style host produced a workbook and committed the imported change.");
            }
#if !NANOCAD
            finally
            {
                AppDomain.Unload(domain);
            }
#endif
        }

        private static void CheckExport(string directory)
        {
            var database = ExampleDatabase(Path.Combine(directory, "Export.db"));
            var endpoints = database.LoadView("Cable_Journal").Rows[0];
            Check((string)endpoints["Column4"] == "101" && (string)endpoints["Column6"] == "102" &&
                (long)database.LoadView("Panel_Groups").Rows[0]["Column3"] == 2,
                "The sample presets join cable endpoints and group devices by panel.");
            var output = Path.Combine(directory, "Specification.xlsx");
            var template = Path.Combine(Examples, "spec-template.xlsx");
            Throws<ArgumentException>(() => new DatabaseExcelExporter(database).Export(template, database.FilePath));
            var report = new DatabaseExcelExporter(database, new InspectExport(false)).Export(template, output,
                new Dictionary<string, object> { ["drawingname"] = "Проверка.dwg" });
            Check(report.InsertedRowsCount == 2 && report.FormulasRecalculated && report.Warnings.Count == 0,
                $"The engine rendered two rows with recalculation. {string.Join(" | ", report.Warnings)}");

            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            using (var zip = ZipFile.OpenRead(report.OutputFilePath))
            using (var sheet = zip.GetEntry("xl/worksheets/sheet1.xml").Open())
            {
                var cells = XDocument.Load(sheet).Descendants(ns + "c").ToDictionary(cell => (string)cell.Attribute("r"));
                Check((string)cells["E5"].Element(ns + "v") == "2" &&
                    (string)cells["E6"].Element(ns + "v") == "10" &&
                    (string)cells["D7"].Element(ns + "v") == "6" &&
                    cells["D7"].Element(ns + "f") != null && cells["E6"].Element(ns + "f") != null,
                    "Per-row and total formulas have cached values already stored in the .xlsx.");
            }
            using (var result = new XLWorkbook(output))
            {
                var sheet = result.Worksheet(1);
                Check(sheet.Cell("B1").GetString() == "Чертёж: Проверка.dwg" && sheet.Cell("B5").GetString() == "K-1" &&
                    sheet.Cell("D6").GetDouble() == 5 && sheet.Cell("B2").GetString().Contains("2026"),
                    "Values in the output come from the SQLite view and merged metadata/user variables.");
            }
            new DatabaseExcelExporter(database, new InspectExport(true)).Export(template,
                Path.Combine(directory, "Metadata.xlsx"), includeMetadata: true);
        }

        private static void CheckImport(string directory)
        {
            var database = SqliteDatabase.CreateNew(Path.Combine(directory, "Import.db"));
            database.ExecuteSql("CREATE TABLE Items (Id INTEGER PRIMARY KEY AUTOINCREMENT, " +
                "Name TEXT NOT NULL UNIQUE, Amount INTEGER CHECK (Amount > 0), Note TEXT DEFAULT 'default', " +
                "Derived TEXT AS (Name || '!') STORED); INSERT INTO Items (Name, Amount, Note) VALUES ('old', 1, 'old note')");
            var file = Path.Combine(directory, "Edits.xlsx");
            using (var book = new XLWorkbook())
            {
                var sheet = book.AddWorksheet("items");
                WriteHeader(sheet);
                sheet.Cell("A2").Value = 1;
                sheet.Cell("B2").Value = "Update";
                sheet.Cell("C2").Value = 4;
                sheet.Cell("B3").Value = "Insert";
                sheet.Cell("C3").Value = 7;
                sheet.Cell("D3").Value = "New note";
                sheet.Cell("E3").Value = "Ignored generated column";
                book.AddWorksheet("Readme").Cell("A1").Value = "Other sheet";
                book.SaveAs(file);
            }

            var importer = new DatabaseExcelImporter(database);
            var preview = importer.Preview("Items", file);
            Check(preview.Report.Success && preview.Report.Updated == 1 && preview.Report.Added == 1 &&
                (string)database.LoadTable("Items").Data.Rows[0]["Name"] == "old",
                "The workbook preview maps case-insensitive headers and leaves the database unchanged.");
            Check(importer.Apply(preview).Success, "A confirmed preview commits.");
            var rows = database.ExecuteQuery("SELECT * FROM Items ORDER BY Id").Rows;
            Check(rows.Count == 2 && rows[0].IsNull("Note") && (long)rows[1]["Id"] == 2 &&
                (long)rows[1]["Amount"] == 7 && (string)rows[1]["Derived"] == "Insert!",
                "The import writes NULL, generates a blank Id and leaves the generated column to SQLite.");

            using (var book = new XLWorkbook(file))
            {
                var sheet = book.Worksheet("items");
                sheet.Cell("C2").Value = "bad type";
                sheet.Cell("B3").Value = "Update";
                sheet.Cell("C3").Value = -1;
                sheet.Cell("B4").Value = "Valid but rolled back";
                sheet.Cell("C4").Value = 2;
                book.Save();
            }
            var invalid = importer.Preview("Items", file);
            Check(!invalid.Report.Success && invalid.Report.Errors.Count == 2 &&
                invalid.Report.Errors[0].Contains("amount") && !importer.Apply(invalid).Success &&
                database.LoadTable("Items").Data.Rows.Count == 2,
                "Invalid types and SQLite constraints are reported and even valid rows are rolled back.");

            database.ExecuteSql("CREATE TABLE Parents (Id TEXT PRIMARY KEY NOT NULL); INSERT INTO Parents VALUES ('child'); " +
                "CREATE TABLE Links (Device_Id TEXT PRIMARY KEY NOT NULL REFERENCES Parents(Id) DEFERRABLE INITIALLY DEFERRED, Name TEXT)");
            using (var workbook = new DataSet())
            {
                var sheet = workbook.Tables.Add("Links");
                sheet.Columns.Add("DEVICE_ID");
                sheet.Columns.Add("name");
                sheet.Rows.Add("child", "New with text key");
                var newLink = importer.Preview("Links", workbook);
                Check(newLink.Report.Added == 1 && importer.Apply(newLink).Success, "A missing explicit Device_Id is inserted.");
                sheet.Rows[0]["name"] = "Workbook edit";
                var old = importer.Preview("Links", workbook);
                database.ExecuteSql("UPDATE Links SET Name = 'Concurrent edit'");
                Check(old.Report.Updated == 1 && !importer.Apply(old).Success &&
                    (string)database.LoadTable("Links").Data.Rows[0]["Name"] == "Concurrent edit",
                    "Confirm cannot overwrite a row that changed after preview.");
                sheet.Rows.Add("orphan", "Missing parent");
                var deferred = importer.Preview("Links", workbook);
                Check(!deferred.Report.Success && deferred.Report.Errors.Any(error => error.Contains("Parents")),
                    "Preview surfaces deferred foreign-key errors before confirmation.");
            }

            database.ExecuteSql("CREATE TABLE RollbackItems (Id INTEGER PRIMARY KEY, " +
                "Name TEXT UNIQUE ON CONFLICT ROLLBACK); INSERT INTO RollbackItems VALUES (1, 'existing')");
            using (var workbook = new DataSet())
            {
                var sheet = workbook.Tables.Add("RollbackItems");
                sheet.Columns.Add("Name");
                sheet.Rows.Add("first new row");
                sheet.Rows.Add("existing");
                var rollback = importer.Preview("RollbackItems", workbook);
                Check(!rollback.Report.Success && rollback.Report.Errors.Single().Contains("UNIQUE") &&
                    database.LoadTable("RollbackItems").Data.Rows.Count == 1,
                    "ON CONFLICT ROLLBACK preserves the preview error and leaves all rows unchanged.");
            }
        }

        private static void WriteHeader(IXLWorksheet sheet)
        {
            sheet.Cell("A1").Value = "id";
            sheet.Cell("B1").Value = "NAME";
            sheet.Cell("C1").Value = "amount";
            sheet.Cell("D1").Value = "Note";
            sheet.Cell("E1").Value = "Derived";
        }
    }

    public sealed class SpreadsheetHostCheck : MarshalByRefObject
    {
        public void Run(string database, string template, string output, string input)
        {
            using (var session = new AcadDevices.DbEditor.SpreadsheetSession())
            {
                var report = session.Worker.Export(database, template, output);
                if (report.InsertedRowsCount != 2 || report.Warnings.Length != 0)
                    throw new InvalidOperationException("The spreadsheet domain did not export the specification.");
                var sheets = session.Worker.OpenWorkbook(database, output);
                var preview = session.Worker.Preview("Devices", sheets.Single());
                if (preview.Success || preview.Errors.Count == 0)
                    throw new InvalidOperationException("The spreadsheet domain did not return Excel preview diagnostics.");
                sheets = session.Worker.OpenWorkbook(database, input);
                preview = session.Worker.Preview("Devices", sheets.Single());
                if (!preview.Success || preview.Updated != 1 || !session.Worker.Apply().Success)
                    throw new InvalidOperationException("The spreadsheet domain did not apply the Excel import.");
            }
        }
    }
}
