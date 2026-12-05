using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using AncadXlsx.Core;
using static AcadDevices.Core.SqliteDatabase;

namespace AcadDevices.Core
{
    public sealed class DatabaseExcelExporter
    {
        private readonly SqliteDatabase database;
        private readonly IXlsxTemplateEngine engine;

        public DatabaseExcelExporter(SqliteDatabase database, IXlsxTemplateEngine engine = null)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
            this.engine = engine ?? new XlsxTemplateEngine();
        }

        public ExportReport Export(string templatePath, string outputPath,
            IReadOnlyDictionary<string, object> variables = null, bool includeMetadata = false)
        {
            if (!string.Equals(Path.GetExtension(outputPath), ".xlsx", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFullPath(outputPath), database.FilePath, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Укажите отдельный выходной файл .xlsx.", nameof(outputPath));

            using (var data = new DataSet { Locale = CultureInfo.InvariantCulture })
            {
                var scalars = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                using (var connection = database.OpenConnection())
                using (var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    var tables = GetObjectNames(connection, false, transaction);
                    var views = GetObjectNames(connection, true, transaction);
                    foreach (var name in tables.Where(name => includeMetadata || !IsMetadataTable(name)).Concat(views))
                    {
                        try
                        {
                            data.Tables.Add(ReadObject(transaction, name));
                        }
                        catch (SQLiteException error)
                        {
                            throw new InvalidOperationException($"Не удалось прочитать «{name}» для экспорта: {error.Message}", error);
                        }
                    }

                    if (tables.Contains("_Meta_Info", StringComparer.OrdinalIgnoreCase))
                    {
                        using (var command = new SQLiteCommand("SELECT Key, Value FROM main._Meta_Info ORDER BY Key",
                            connection, transaction))
                        using (var reader = command.ExecuteReader())
                            while (reader.Read())
                                if (!reader.IsDBNull(0))
                                    scalars[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetValue(1);
                    }
                    transaction.Commit();
                }

                if (variables != null)
                    foreach (var pair in variables)
                        scalars[pair.Key] = pair.Value;

                return engine.Render(new TemplateExportRequest(templatePath, outputPath, data, scalars));
            }
        }

        private static DataTable ReadObject(SQLiteTransaction transaction, string name)
        {
            var names = new List<string>();
            using (var command = new SQLiteCommand(
                "SELECT name FROM pragma_table_xinfo(@name, 'main') WHERE hidden <> 1 ORDER BY cid",
                transaction.Connection, transaction))
            {
                command.Parameters.AddWithValue("@name", name);
                using (var reader = command.ExecuteReader())
                    while (reader.Read())
                        names.Add(reader.GetString(0));
            }

            // Preserve SQLite's actual storage classes, including mixed-type columns.
            var projections = string.Join(", ", names.Select(column => "+" + Quote(column)));
            var types = new Type[names.Count];
            var rows = new List<object[]>();
            using (var command = new SQLiteCommand($"SELECT {projections} FROM main.{Quote(name)}",
                transaction.Connection, transaction))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var values = new object[names.Count];
                    reader.GetValues(values);
                    rows.Add(values);
                    for (var index = 0; index < values.Length; index++)
                    {
                        if (values[index] == DBNull.Value)
                            continue;
                        var type = values[index].GetType();
                        var previous = types[index];
                        if (previous == null || previous == type)
                            types[index] = type;
                        else if ((previous == typeof(long) || previous == typeof(double)) &&
                            (type == typeof(long) || type == typeof(double)))
                            types[index] = typeof(double);
                        else
                            types[index] = typeof(object);
                    }
                }
            }

            var table = new DataTable(name) { Locale = CultureInfo.InvariantCulture };
            for (var index = 0; index < names.Count; index++)
                table.Columns.Add(names[index], types[index] ?? typeof(object));
            foreach (var values in rows)
                table.Rows.Add(values);
            return table;
        }
    }
}
