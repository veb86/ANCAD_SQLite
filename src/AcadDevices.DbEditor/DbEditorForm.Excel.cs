using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using AcadDevices.Core;

namespace AcadDevices.DbEditor
{
    internal sealed partial class DbEditorForm
    {
        private const string ExcelFilter = "Книга Excel (*.xlsx)|*.xlsx";

        private void ApplyPreset()
        {
            RequireSavedEdits();
            using (var dialog = new OpenFileDialog
            {
                Title = "Применить SQL-пресет",
                Filter = "SQL-пресет (*.sql)|*.sql",
                InitialDirectory = Path.Combine(Path.GetDirectoryName(typeof(DbEditorForm).Assembly.Location), "presets")
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                var report = new SqlPresetService(database).ApplyFile(dialog.FileName);
                if (!report.Success)
                {
                    SetStatus($"Строка {report.ErrorLine}: {report.Error}", isError: true);
                    return;
                }
                RebuildNavigation(database.GetTables(), database.GetViews(), showObject: true);
                SetStatus($"Представления: создано {report.Created}, обновлено {report.Updated}");
            }
        }

        private void ExportExcel()
        {
            RequireSavedEdits();
            using (var template = new OpenFileDialog { Title = "Выбрать шаблон Excel", Filter = ExcelFilter })
            using (var output = new SaveFileDialog { Title = "Сохранить отчёт Excel", Filter = ExcelFilter, DefaultExt = "xlsx" })
            {
                if (template.ShowDialog(this) != DialogResult.OK)
                    return;
                output.FileName = Path.GetFileNameWithoutExtension(template.FileName) + "-отчёт.xlsx";
                output.InitialDirectory = Path.GetDirectoryName(database.FilePath);
                if (output.ShowDialog(this) != DialogResult.OK)
                    return;

                SpreadsheetExportResult report;
                using (var session = new SpreadsheetSession())
                    report = session.Worker.Export(database.FilePath, template.FileName, output.FileName);
                var summary = $"Создано листов из шаблонов: {report.GeneratedSheetsCount}. Вставлено строк: {report.InsertedRowsCount}.";
                SetStatus(summary + $" {report.OutputFilePath}");
                using (var dialog = new ExcelExportDialog(report, summary, theme))
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        using (Process.Start(new ProcessStartInfo(report.OutputFilePath) { UseShellExecute = true }))
                        {
                        }
            }
        }

        private void ImportExcel()
        {
            RequireSavedEdits();
            using (var dialog = new OpenFileDialog { Title = "Импорт из Excel", Filter = ExcelFilter })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                var target = table.Data.TableName;
                using (var session = new SpreadsheetSession())
                {
                    var sheets = session.Worker.OpenWorkbook(database.FilePath, dialog.FileName);
                    using (var preview = new ExcelImportDialog(target, sheets,
                        sheet => session.Worker.Preview(target, sheet), theme))
                        if (preview.ShowDialog(this) != DialogResult.OK)
                            return;
                    var report = session.Worker.Apply();
                    if (!report.Success)
                    {
                        SetStatus(string.Join(Environment.NewLine, report.Errors), isError: true);
                        return;
                    }
                    ShowObject(loadedNode, keepFilters: true);
                    SetStatus($"Импорт завершён. Добавлено: {report.Added}. Обновлено: {report.Updated}.");
                }
            }
        }

        private void RequireSavedEdits()
        {
            if (!FinishEdit() || HasTableChanges())
                throw new InvalidOperationException("Сохраните или отмените правки в таблице.");
        }
    }
}
