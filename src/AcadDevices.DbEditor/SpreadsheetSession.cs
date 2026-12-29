using System;
using System.Data;
using System.IO;
using System.Linq;
using AcadDevices.Core;

namespace AcadDevices.DbEditor
{
    // A CAD plug-in inherits the executable's binding policy. Give the spreadsheet
    // libraries their own policy so loading the plug-in needs no changes to acad.exe.config.
    internal sealed class SpreadsheetSession : IDisposable
    {
#if NANOCAD
        internal SpreadsheetWorker Worker { get; } = new SpreadsheetWorker();

        public void Dispose() => Worker.CloseWorkbook();
#else
        private readonly AppDomain domain;

        internal SpreadsheetSession()
        {
            var directory = Path.GetDirectoryName(typeof(SpreadsheetSession).Assembly.Location);
            var setup = new AppDomainSetup
            {
                ApplicationBase = directory,
                ConfigurationFile = Path.Combine(directory, "AcadDevices.Spreadsheet.config")
            };
            domain = AppDomain.CreateDomain("ANCAD SQLite · Excel", null, setup);
            try
            {
                var type = typeof(SpreadsheetWorker);
                Worker = (SpreadsheetWorker)domain.CreateInstanceAndUnwrap(type.Assembly.FullName, type.FullName);
            }
            catch
            {
                AppDomain.Unload(domain);
                throw;
            }
        }

        internal SpreadsheetWorker Worker { get; }

        public void Dispose()
        {
            AppDomain.Unload(domain);
        }
#endif
    }

    /// <summary>Executes one spreadsheet operation in its configured application domain.</summary>
    public sealed class SpreadsheetWorker : MarshalByRefObject
    {
        private DatabaseExcelImporter importer;
        private DataSet workbook;
        private ExcelImportPreview preview;

#if NANOCAD
        internal void CloseWorkbook() => workbook?.Dispose();
#else
        public override object InitializeLifetimeService() => null;
#endif

        public SpreadsheetExportResult Export(string databaseFile, string template, string output)
        {
            var report = new DatabaseExcelExporter(new SqliteDatabase(databaseFile)).Export(template, output);
            return new SpreadsheetExportResult(report.OutputFilePath, report.GeneratedSheetsCount, report.InsertedRowsCount,
                report.Warnings.ToArray());
        }

        public string[] OpenWorkbook(string databaseFile, string file)
        {
            workbook?.Dispose();
            workbook = null;
            preview = null;
            importer = new DatabaseExcelImporter(new SqliteDatabase(databaseFile));
            workbook = importer.ReadWorkbook(file);
            return workbook.Tables.Cast<DataTable>().Select(table => table.TableName).ToArray();
        }

        public ExcelImportReport Preview(string table, string sheet)
        {
            preview = null;
            preview = importer.Preview(table, workbook, sheet);
            return preview.Report;
        }

        public ExcelImportReport Apply() => importer.Apply(preview);
    }

    [Serializable]
    public sealed class SpreadsheetExportResult
    {
        internal SpreadsheetExportResult(string outputFilePath, int generatedSheetsCount, int insertedRowsCount, string[] warnings)
        {
            OutputFilePath = outputFilePath;
            GeneratedSheetsCount = generatedSheetsCount;
            InsertedRowsCount = insertedRowsCount;
            Warnings = warnings;
        }

        public string OutputFilePath { get; }
        public int GeneratedSheetsCount { get; }
        public int InsertedRowsCount { get; }
        public string[] Warnings { get; }
    }
}
