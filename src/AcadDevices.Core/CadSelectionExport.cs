using System;
using System.Collections.Generic;
using System.Data;
using System.IO;

namespace AcadDevices.Core
{
    public sealed class CadExportResult
    {
        internal CadExportResult(string path, int statementsExecuted, DataTable rows)
        {
            Path = path;
            StatementsExecuted = statementsExecuted;
            Rows = rows;
        }

        public string Path { get; }
        public int StatementsExecuted { get; }
        public DataTable Rows { get; }
    }

    public static class CadSelectionExport
    {
        public static CadExportResult Run(string scriptPath, string destination, IReadOnlyList<CadObjectSnapshot> selection)
        {
            if (selection == null)
                throw new ArgumentNullException(nameof(selection));
            if (selection.Count == 0)
                throw new InvalidOperationException("Нет прочитанных объектов для выгрузки.");

            var path = Path.GetFullPath(destination);
            EnsureNewDestination(path);
            var sql = File.ReadAllText(scriptPath);
            var workPath = Path.Combine(Path.GetDirectoryName(path), $".ancad-{Guid.NewGuid():N}.db");
            using (File.Open(workPath, FileMode.CreateNew, FileAccess.Write)) { }

            try
            {
                CadExportResult result;
                using (var connection = new SqliteDatabase(workPath).OpenConnection())
                {
                    CadStagingTables.Load(connection, selection);
                    result = SqliteFileScript.Run(connection, sql, path);
                }

                // Recheck the destination and its sidecars before the atomic, non-overwriting move.
                EnsureNewDestination(path);
                File.Move(workPath, path);
                return result;
            }
            finally
            {
                File.Delete(workPath);
                File.Delete(workPath + "-journal");
                File.Delete(workPath + "-wal");
                File.Delete(workPath + "-shm");
            }
        }

        internal static void EnsureNewDestination(string path)
        {
            if (File.Exists(path) || Directory.Exists(path) || File.Exists(path + "-journal") ||
                File.Exists(path + "-wal") || File.Exists(path + "-shm"))
                throw new IOException("Выберите новое имя базы данных. По указанному пути уже существует файл или каталог.");
        }
    }
}
