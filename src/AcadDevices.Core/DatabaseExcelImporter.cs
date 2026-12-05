using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using AncadXlsx.Core;
using static AcadDevices.Core.SqliteDatabase;

namespace AcadDevices.Core
{
    [Serializable]
    public sealed class ExcelImportReport
    {
        internal ExcelImportReport(int added, int updated, List<string> errors)
        {
            Added = added;
            Updated = updated;
            Errors = errors.AsReadOnly();
        }

        public int Added { get; }
        public int Updated { get; }
        public IReadOnlyList<string> Errors { get; }
        public bool Success => Errors.Count == 0;
    }

    /// <summary>A checked import plan. The preview has no persistent database effects.</summary>
    public sealed class ExcelImportPreview
    {
        internal ExcelImportPreview(DatabaseExcelImporter owner, string table)
        {
            Owner = owner;
            Table = table;
        }

        internal DatabaseExcelImporter Owner { get; }
        internal string Table { get; }
        internal long SchemaVersion { get; set; }
        internal DatabaseExcelImporter.Row[] Rows { get; set; }
        public ExcelImportReport Report { get; internal set; }
    }

    public sealed class DatabaseExcelImporter
    {
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
        private readonly SqliteDatabase database;
        private readonly IXlsxDataReader reader;

        public DatabaseExcelImporter(SqliteDatabase database, IXlsxDataReader reader = null)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
            this.reader = reader ?? new XlsxDataReader();
        }

        public DataSet ReadWorkbook(string path) => reader.ReadToDataSet(path);

        public ExcelImportPreview Preview(string table, string path, string worksheet = null)
        {
            using (var workbook = ReadWorkbook(path))
                return Preview(table, workbook, worksheet);
        }

        public ExcelImportPreview Preview(string table, DataSet workbook, string worksheet = null)
        {
            if (workbook == null)
                throw new ArgumentNullException(nameof(workbook));
            var sheets = workbook.Tables.Cast<DataTable>().ToArray();
            var source = sheets.FirstOrDefault(sheet => Names.Equals(sheet.TableName, worksheet ?? table));
            if (source == null && worksheet == null && sheets.Length == 1)
                source = sheets[0];
            if (source == null)
                throw new ArgumentException(worksheet == null ? "Выберите лист Excel для импорта." :
                    $"Лист Excel «{worksheet}» не найден.", nameof(worksheet));

            var preview = new ExcelImportPreview(this, table);
            var errors = new List<string>(XlsxDataReader.GetWarnings(workbook));
            using (var connection = database.OpenConnection())
            using (var transaction = connection.BeginTransaction())
            {
                preview.SchemaVersion = SchemaVersion(transaction);
                var columns = ReadColumns(transaction, table);
                var rows = ReadRows(source, columns, errors);
                preview.Rows = rows.ToArray();
                var result = Run(transaction, table, columns, preview.Rows, errors, preview: true);
                if (!connection.AutoCommit)
                    transaction.Rollback();
                preview.Report = result;
            }
            return preview;
        }

        /// <summary>Commits the preview if its target rows and schema still match.</summary>
        public ExcelImportReport Apply(ExcelImportPreview preview)
        {
            if (preview == null || preview.Owner != this)
                throw new ArgumentException("Предпросмотр создан другим импортом.", nameof(preview));
            if (!preview.Report.Success)
                return preview.Report;

            var errors = new List<string>();
            using (var connection = database.OpenConnection())
            using (var transaction = connection.BeginTransaction())
            {
                if (SchemaVersion(transaction) != preview.SchemaVersion)
                    return new ExcelImportReport(0, 0, new List<string> { "Схема базы изменилась. Выполните предпросмотр снова." });

                var result = Run(transaction, preview.Table, ReadColumns(transaction, preview.Table), preview.Rows,
                    errors, preview: false);
                if (result.Success)
                {
                    try
                    {
                        transaction.Commit();
                    }
                    catch (SQLiteException error)
                    {
                        errors.Add(error.Message);
                        return new ExcelImportReport(0, 0, errors);
                    }
                    return result;
                }
                if (!connection.AutoCommit)
                    transaction.Rollback();
                return new ExcelImportReport(0, 0, errors);
            }
        }

        internal sealed class Row
        {
            internal int Number { get; set; }
            internal Dictionary<string, object> Values { get; } = new Dictionary<string, object>(Names);
            internal object[] Original { get; set; }
        }

        private sealed class Column
        {
            internal string Name { get; set; }
            internal string Declaration { get; set; }
            internal int Key { get; set; }
            internal bool Writable { get; set; }
        }

        private static long SchemaVersion(SQLiteTransaction transaction)
        {
            using (var command = new SQLiteCommand("PRAGMA main.schema_version", transaction.Connection, transaction))
                return Convert.ToInt64(command.ExecuteScalar(), Culture);
        }

        private static Column[] ReadColumns(SQLiteTransaction transaction, string table)
        {
            if (!GetObjectNames(transaction.Connection, false, transaction).Contains(table, Names))
                throw new InvalidOperationException($"Таблица «{table}» не найдена.");

            var columns = new List<Column>();
            using (var command = new SQLiteCommand(
                "SELECT name, type, pk, hidden FROM pragma_table_xinfo(@table, 'main') WHERE hidden <> 1 ORDER BY cid",
                transaction.Connection, transaction))
            {
                command.Parameters.AddWithValue("@table", table);
                using (var cursor = command.ExecuteReader())
                    while (cursor.Read())
                        columns.Add(new Column
                        {
                            Name = cursor.GetString(0),
                            Declaration = cursor.GetString(1).ToUpperInvariant(),
                            Key = cursor.GetInt32(2),
                            Writable = cursor.GetInt32(3) == 0
                        });
            }
            return columns.ToArray();
        }

        private static List<Row> ReadRows(DataTable source, Column[] columns, List<string> errors)
        {
            var result = new List<Row>();
            var mapping = columns.Where(column => column.Writable).Join(source.Columns.Cast<DataColumn>(),
                column => column.Name, header => header.ColumnName, (column, header) => new { column, header }, Names).ToArray();
            if (mapping.Length == 0 || mapping.Select(pair => pair.column.Name).Distinct(Names).Count() != mapping.Length)
            {
                errors.Add("Заголовки листа должны однозначно соответствовать хотя бы одному редактируемому столбцу SQLite.");
                return result;
            }

            var number = 0;
            foreach (DataRow sourceRow in source.Rows)
            {
                var row = new Row { Number = ++number };
                var errorCount = errors.Count;
                foreach (var pair in mapping)
                {
                    var value = sourceRow[pair.header];
                    try
                    {
                        row.Values[pair.column.Name] = value == DBNull.Value || value is string text && text.Length == 0
                            ? DBNull.Value : ConvertValue(value, pair.column.Declaration);
                    }
                    catch (Exception error) when (error is FormatException || error is OverflowException)
                    {
                        errors.Add($"Строка данных {row.Number}, столбец «{pair.header.ColumnName}»: {error.Message}");
                    }
                }
                if (errors.Count == errorCount)
                    result.Add(row);
            }
            return result;
        }

        private static object ConvertValue(object value, string declaration)
        {
            if (declaration.Contains("INT"))
                return SqliteValues.Integer(value);
            if (declaration.Contains("CHAR") || declaration.Contains("CLOB") || declaration.Contains("TEXT"))
                return Text(value);
            if (declaration.Length == 0 || declaration == "ANY")
                return value is DateTime || value is TimeSpan ? Text(value) : value;
            if (declaration.Contains("BLOB"))
                return value is byte[] bytes ? bytes : Convert.FromBase64String(Text(value));
            if (declaration.Contains("REAL") || declaration.Contains("FLOA") || declaration.Contains("DOUB"))
                return SqliteValues.Real(value);
            if (declaration == "BOOLEAN" || declaration == "BOOL")
            {
                var boolean = SqliteValues.Integer(value);
                if (boolean != 0 && boolean != 1)
                    throw new FormatException("Ожидается логическое значение 0 или 1.");
                return boolean;
            }
            if (declaration == "DATE" || declaration == "DATETIME" || declaration == "TIME")
                return Text(value);

            // Other SQLite declarations have NUMERIC affinity.
            try
            {
                return SqliteValues.Integer(value);
            }
            catch (FormatException)
            {
                return SqliteValues.Real(value);
            }
        }

        private static string Text(object value)
        {
            if (value is DateTime date)
                return date.ToString("O", Culture);
            return Convert.ToString(value, Culture);
        }

        private static ExcelImportReport Run(SQLiteTransaction transaction, string table, Column[] columns, Row[] rows,
            List<string> errors, bool preview)
        {
            var keys = columns.Where(column => column.Key != 0).OrderBy(column => column.Key).ToArray();
            var existingViolations = ForeignKeyViolations(transaction);
            var added = 0;
            var updated = 0;
            foreach (var row in rows)
            {
                var values = keys.Select(column => row.Values.TryGetValue(column.Name, out var value) ? value : DBNull.Value)
                    .ToArray();
                var supplied = values.Count(value => value != DBNull.Value);
                if (supplied != 0 && supplied != keys.Length)
                {
                    errors.Add($"Строка данных {row.Number}: заполните все столбцы составного первичного ключа.");
                    continue;
                }

                Execute(transaction, "SAVEPOINT excel_row");
                try
                {
                    var original = supplied == 0 ? null : ReadOriginal(transaction, table, columns, keys, values);
                    if (preview)
                        row.Original = original;
                    else if (!Same(original, row.Original))
                        throw new DBConcurrencyException("Запись изменилась. Выполните предпросмотр снова.");

                    if (original == null)
                    {
                        Insert(transaction, table, keys, row.Values);
                        added++;
                    }
                    else
                    {
                        Update(transaction, table, keys, values, row.Values);
                        updated++;
                    }
                    Execute(transaction, "RELEASE excel_row");
                }
                catch (Exception error) when (error is SQLiteException || error is DBConcurrencyException)
                {
                    errors.Add($"Строка данных {row.Number}: {error.Message}");
                    // Some constraints and triggers can roll back the whole transaction.
                    if (transaction.Connection.AutoCommit)
                        return new ExcelImportReport(0, 0, errors);
                    try
                    {
                        Execute(transaction, "ROLLBACK TO excel_row");
                        Execute(transaction, "RELEASE excel_row");
                    }
                    catch (SQLiteException)
                    {
                        return new ExcelImportReport(0, 0, errors);
                    }
                }
            }

            foreach (var violation in ForeignKeyViolations(transaction).Except(existingViolations))
                errors.Add("Нарушена внешняя связь: " + violation);
            return new ExcelImportReport(added, updated, errors);
        }

        private static string[] ForeignKeyViolations(SQLiteTransaction transaction)
        {
            var violations = new List<string>();
            using (var command = new SQLiteCommand("PRAGMA main.foreign_key_check", transaction.Connection, transaction))
            using (var cursor = command.ExecuteReader())
                while (cursor.Read())
                    violations.Add($"{cursor[0]} ({cursor[1]}) → {cursor[2]} [{cursor[3]}]");
            return violations.ToArray();
        }

        private static object[] ReadOriginal(SQLiteTransaction transaction, string table, Column[] columns,
            Column[] keys, object[] values)
        {
            using (var command = new SQLiteCommand(transaction.Connection) { Transaction = transaction })
            {
                var selected = string.Join(", ", columns.Select(column => "+" + Quote(column.Name)));
                command.CommandText = $"SELECT {selected} FROM main.{Quote(table)} WHERE {Predicate(command, keys, values)}";
                using (var cursor = command.ExecuteReader())
                {
                    if (!cursor.Read())
                        return null;
                    var row = new object[columns.Length];
                    cursor.GetValues(row);
                    return row;
                }
            }
        }

        private static bool Same(object[] actual, object[] original)
        {
            if (actual == null || original == null)
                return actual == original;
            return actual.Zip(original, (left, right) => left is byte[] bytes && right is byte[] baseline
                ? bytes.SequenceEqual(baseline) : Equals(left, right)).All(equal => equal);
        }

        private static string Predicate(SQLiteCommand command, Column[] keys, object[] values) =>
            string.Join(" AND ", keys.Select((column, index) => $"{Quote(column.Name)} = {Parameter(command, values[index])}"));

        private static void Insert(SQLiteTransaction transaction, string table, Column[] keys, Dictionary<string, object> row)
        {
            var supplied = row.Where(pair => pair.Value != DBNull.Value || !keys.Any(key => Names.Equals(key.Name, pair.Key)))
                .ToArray();
            using (var command = new SQLiteCommand(transaction.Connection) { Transaction = transaction })
            {
                command.CommandText = supplied.Length == 0
                    ? $"INSERT INTO main.{Quote(table)} DEFAULT VALUES"
                    : $"INSERT INTO main.{Quote(table)} ({string.Join(", ", supplied.Select(pair => Quote(pair.Key)))}) " +
                      $"VALUES ({string.Join(", ", supplied.Select(pair => Parameter(command, pair.Value)))})";
                if (command.ExecuteNonQuery() != 1)
                    throw new DBConcurrencyException("SQLite не вставил запись.");
            }
        }

        private static void Update(SQLiteTransaction transaction, string table, Column[] keys, object[] values,
            Dictionary<string, object> row)
        {
            using (var command = new SQLiteCommand(transaction.Connection) { Transaction = transaction })
            {
                var assignments = row.Where(pair => !keys.Any(key => Names.Equals(key.Name, pair.Key)))
                    .Select(pair => $"{Quote(pair.Key)} = {Parameter(command, pair.Value)}").ToArray();
                if (assignments.Length == 0)
                    return;
                command.CommandText = $"UPDATE main.{Quote(table)} SET {string.Join(", ", assignments)} " +
                    "WHERE " + Predicate(command, keys, values);
                if (command.ExecuteNonQuery() != 1)
                    throw new DBConcurrencyException("SQLite не обновил запись.");
            }
        }

        private static void Execute(SQLiteTransaction transaction, string sql)
        {
            using (var command = new SQLiteCommand(sql, transaction.Connection, transaction))
                command.ExecuteNonQuery();
        }
    }
}
