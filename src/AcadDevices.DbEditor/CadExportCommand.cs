using System;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using AcadDevices.Core;
#if NANOCAD
using HostMgd.EditorInput;
using Teigha.Runtime;
using AcadApplication = HostMgd.ApplicationServices.Application;
#else
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;
#endif

namespace AcadDevices.DbEditor
{
    public sealed class CadExportCommand
    {
        private const int PreviewRows = 10;
        private const int PreviewColumns = 8;

        [CommandMethod("DB_EXPORT_SELECTION", CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void ExportSelection()
        {
            var document = AcadApplication.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;
            var editor = document.Editor;

            try
            {
                var ids = AutoCadSelectionSource.GetSelectedIds(editor);
                if (ids.Length == 0)
                {
                    editor.WriteMessage("\nВыделите объекты перед запуском DB_EXPORT_SELECTION (PICKFIRST).");
                    return;
                }

                editor.WriteMessage($"\nВыделено объектов: {ids.Length}.");
                var script = editor.GetFileNameForOpen(new PromptOpenFileOptions("\nВыберите SQL-сценарий")
                {
                    DialogCaption = "SQL-сценарий для выделенных объектов",
                    Filter = "SQL-сценарии (*.sql)|*.sql"
                });
                if (script.Status != PromptStatus.OK)
                    return;
                var destination = editor.GetFileNameForSave(new PromptSaveFileOptions("\nУкажите имя новой базы SQLite")
                {
                    DialogCaption = "Сохранение базы выделенных объектов",
                    Filter = "База SQLite (*.db)|*.db"
                });
                if (destination.Status != PromptStatus.OK)
                    return;

                var read = AutoCadSelectionSource.Read(document.Database, ids);
                foreach (var error in read.Errors)
                    editor.WriteMessage("\n" + error);
                foreach (var item in read.Objects)
                    foreach (var warning in item.Warnings)
                        editor.WriteMessage($"\n[{item.Handle}] {warning}");
                editor.WriteMessage($"\nПрочитано объектов: {read.Objects.Count} из {ids.Length}. Ошибок: {read.Errors.Count}.");
                if (read.Objects.Count == 0)
                {
                    editor.WriteMessage("\nБаза данных не создана.");
                    return;
                }

                editor.WriteMessage("\nВыполняется SQL-сценарий.");
                var result = CadSelectionExport.Run(script.StringResult, destination.StringResult, read.Objects);
                editor.WriteMessage($"\nБаза данных создана: {result.Path}. Выполнено SQL-команд: {result.StatementsExecuted}.");
                if (result.Rows != null)
                    ShowResults(editor, result.Rows);
            }
            catch (SqliteScriptException error)
            {
                editor.WriteMessage($"\nОшибка сценария в команде со строки {error.Line}: {error.Message}");
                if (!string.IsNullOrEmpty(error.Statement))
                    editor.WriteMessage("\n" + Preview(error.Statement, 300));
            }
            catch (System.Exception error)
            {
                Trace.WriteLine(error, "DB_EXPORT_SELECTION");
                editor.WriteMessage($"\nОшибка выгрузки: {error.Message}");
            }
        }

        private static void ShowResults(Editor editor, DataTable result)
        {
            var columns = Math.Min(PreviewColumns, result.Columns.Count);
            var rows = Math.Min(PreviewRows, result.Rows.Count);
            editor.WriteMessage($"\nПоследний SQL-результат: строк {result.Rows.Count}, столбцов {result.Columns.Count}.");
            if (rows < result.Rows.Count || columns < result.Columns.Count)
                editor.WriteMessage($"\nПоказаны первые {rows} строк и {columns} столбцов.");
            editor.WriteMessage("\n" + string.Join(" | ", result.Columns.Cast<DataColumn>().Take(columns)
                .Select(column => Preview(column.Caption))));
            for (var index = 0; index < rows; index++)
            {
                var row = result.Rows[index];
                editor.WriteMessage("\n" + string.Join(" | ", Enumerable.Range(0, columns)
                    .Select(column => DisplayValue(row[column]))));
            }
        }

        private static string DisplayValue(object value)
        {
            if (value == DBNull.Value)
                return "NULL";
            if (value is byte[] bytes)
                return $"BLOB ({bytes.Length} байт)";
            return Preview(Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static string Preview(string value, int limit = 80)
        {
            var length = Math.Min(value.Length, limit);
            return value.Substring(0, length).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ') +
                (length < value.Length ? "…" : "");
        }
    }
}
