using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using static AcadDevices.Core.SqliteDatabase;

namespace AcadDevices.Core
{
    /// <summary>Writes drawing snapshots without rebuilding the database file or its views.</summary>
    public sealed class ModelDatabaseBuilder
    {
        public const string DrawingNameKey = "DrawingName";
        public const string ExportedAtKey = "ExportedAt";
        public const string SchemaVersionKey = "SchemaVersion";

        private const string Entities = "AllEntities";
        private const string Info = "_Meta_Info";
        private const string Schema = "_Meta_Schema";
        private const string DeviceId = "Device_Id";
        private const string ParentId = "Parent_Device_Id";
        private const string ItemIndex = "Item_Index";
        private const string Cascade = " REFERENCES AllEntities(Device_Id) ON DELETE CASCADE";
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        private readonly SqliteDatabase database;

        public ModelDatabaseBuilder(SqliteDatabase database)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <summary>
        /// Replaces the complete model atomically. Schema changes which break an existing valid
        /// view are rejected so the old model and the view remain usable.
        /// </summary>
        public void Sync(ModelSnapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            var schema = ModelSchema.Parse(snapshot.SchemaJson);
            var expected = Tables(schema).ToArray();
            using (var connection = database.OpenConnection())
            using (var transaction = connection.BeginTransaction())
            {
                var existing = GetObjectNames(connection, false, transaction);
                var managed = Array.Empty<Table>();
                if (existing.Contains(Schema, Names))
                {
                    managed = Tables(ReadSchema(transaction)).ToArray();
                    foreach (var table in managed)
                        ValidateTable(transaction, table);
                }

                var owned = new HashSet<string>(managed.Select(table => table.Name), Names);
                var collision = expected.FirstOrDefault(table => existing.Contains(table.Name, Names) && !owned.Contains(table.Name));
                if (collision != null)
                    throw new InvalidDataException($"Таблица «{collision.Name}» уже существует вне модели чертежа.");

                GuardExternalRelationships(transaction, existing.Where(name => !owned.Contains(name)), owned);
                var workingViews = GetObjectNames(connection, true, transaction)
                    .Where(view => IsWorkingView(transaction, view)).ToArray();

                foreach (var table in managed.Reverse())
                    Execute(transaction, $"DROP TABLE main.{Quote(table.Name)}");
                foreach (var table in expected)
                    Execute(transaction, table.CreateSql);

                Insert(transaction, Schema, new[] { "SchemaJson" }, new object[] { snapshot.SchemaJson });
                InsertInfo(transaction, DrawingNameKey, snapshot.DrawingName);
                InsertInfo(transaction, ExportedAtKey, snapshot.ExportedAt.ToString("O", CultureInfo.InvariantCulture));
                InsertInfo(transaction, SchemaVersionKey, ModelSchema.VersionText(schema.Version));
                foreach (var entity in snapshot.Entities)
                    InsertEntity(transaction, schema, entity);

                foreach (var view in workingViews)
                {
                    try
                    {
                        ReadView(transaction, view);
                    }
                    catch (SQLiteException error)
                    {
                        throw new InvalidDataException($"Схема модели нарушает представление «{view}»: {error.Message}", error);
                    }
                }
                transaction.Commit();
            }
        }

        /// <summary>Checks an existing model against the BobrovXDATA schema stored in the database.</summary>
        public void Validate()
        {
            using (var connection = database.OpenConnection())
            using (var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                var schema = ReadSchema(transaction);
                foreach (var table in Tables(schema))
                {
                    ValidateTable(transaction, table);
                    using (var command = new SQLiteCommand("SELECT 1 FROM pragma_foreign_key_check(@table, 'main') LIMIT 1",
                        connection, transaction))
                    {
                        command.Parameters.AddWithValue("@table", table.Name);
                        if (command.ExecuteScalar() != null)
                            throw new InvalidDataException($"В таблице «{table.Name}» нарушена внешняя связь.");
                    }
                }
                transaction.Commit();
            }
        }

        private sealed class Table
        {
            internal Table(string name, string[] columns, string parentColumn = null, string unique = null)
            {
                Name = name;
                Columns = columns;
                ParentColumn = parentColumn;
                var constraint = unique == null ? "" : ", " + unique;
                CreateSql = $"CREATE TABLE main.{Quote(name)} ({string.Join(", ", columns)}{constraint})";
            }

            internal string Name { get; }
            internal string[] Columns { get; }
            internal string ParentColumn { get; }
            internal string CreateSql { get; }
        }

        private static IEnumerable<Table> Tables(ModelSchema schema)
        {
            yield return new Table(Entities, new[]
            {
                "Device_Id TEXT PRIMARY KEY NOT NULL", "Handle TEXT NOT NULL", "EntityType TEXT NOT NULL",
                "Template TEXT", "SystemType TEXT", "Layer TEXT", "BlockName TEXT", "PosX REAL", "PosY REAL", "PosZ REAL"
            });
            yield return new Table(Info, new[] { "Key TEXT PRIMARY KEY NOT NULL", "Value TEXT" });
            yield return new Table(Schema, new[] { "SchemaJson TEXT NOT NULL" });
            foreach (var template in schema.Templates.Values)
                yield return new Table(template.Id, new[] { "Device_Id TEXT PRIMARY KEY NOT NULL" + Cascade }
                    .Concat(template.Parameters.Where(parameter => parameter.Affinity != null).Select(Declaration)).ToArray(),
                    DeviceId);
            foreach (var collection in schema.Collections)
            {
                var columns = new[]
                {
                    "Id INTEGER PRIMARY KEY AUTOINCREMENT", ParentId + " TEXT NOT NULL" + Cascade,
                    ItemIndex + " INTEGER NOT NULL CHECK (Item_Index > 0)"
                };
                var constraints = $"UNIQUE ({ParentId}, {ItemIndex})";
                if (collection.Key != null)
                    constraints += $", UNIQUE ({ParentId}, {Quote(collection.Key)})";
                yield return new Table(collection.ItemTable, columns.Concat(collection.Fields.Select(Declaration)).ToArray(),
                    ParentId, constraints);
            }
        }

        private static string Declaration(ModelSchema.Parameter parameter)
        {
            var name = Quote(parameter.Id);
            return name + " " + parameter.Affinity + (parameter.Kind == "Boolean" ? $" CHECK ({name} IN (0, 1))" : "");
        }

        private static ModelSchema ReadSchema(SQLiteTransaction transaction)
        {
            if (!GetObjectNames(transaction.Connection, false, transaction).Contains(Schema, Names))
                throw new InvalidDataException("В базе данных отсутствует таблица _Meta_Schema.");
            using (var command = new SQLiteCommand("SELECT SchemaJson FROM main._Meta_Schema", transaction.Connection, transaction))
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read() || reader.IsDBNull(0))
                    throw new InvalidDataException("В _Meta_Schema отсутствует снимок схемы.");
                var json = reader.GetString(0);
                if (reader.Read())
                    throw new InvalidDataException("В _Meta_Schema ожидается ровно один снимок схемы.");
                return ModelSchema.Parse(json);
            }
        }

        private static void ValidateTable(SQLiteTransaction transaction, Table table)
        {
            using (var command = new SQLiteCommand(
                "SELECT name, type, pk, [notnull], hidden FROM pragma_table_xinfo(@table, 'main')",
                transaction.Connection, transaction))
            {
                command.Parameters.AddWithValue("@table", table.Name);
                using (var reader = command.ExecuteReader())
                {
                    var expected = table.Columns.ToDictionary(column => column.Split(' ')[0].Trim('"'), Names);
                    while (reader.Read())
                    {
                        var name = reader.GetString(0);
                        if (!expected.TryGetValue(name, out var declaration))
                            throw new InvalidDataException($"Лишний столбец «{table.Name}.{name}».");
                        var primary = declaration.Contains(" PRIMARY KEY");
                        var needsNotNull = declaration.Contains(" NOT NULL") && !primary && table.Name != Schema;
                        if (!Names.Equals(reader.GetString(1), declaration.Split(' ')[1]) ||
                            reader.GetInt32(2) != (primary ? 1 : 0) || needsNotNull && reader.GetInt32(3) != 1 ||
                            reader.GetInt32(4) != 0)
                            throw new InvalidDataException($"Столбец «{table.Name}.{name}» не соответствует контракту модели.");
                        expected.Remove(name);
                    }
                    if (expected.Count != 0)
                        throw new InvalidDataException($"В «{table.Name}» отсутствуют столбцы: {string.Join(", ", expected.Keys)}.");
                }
            }

            if (table.Columns.Any(column => column.Contains(" AUTOINCREMENT")))
            {
                using (var command = new SQLiteCommand("SELECT sql FROM main.sqlite_schema WHERE name = @table COLLATE NOCASE",
                    transaction.Connection, transaction))
                {
                    command.Parameters.AddWithValue("@table", table.Name);
                    if (((string)command.ExecuteScalar()).IndexOf("AUTOINCREMENT", StringComparison.OrdinalIgnoreCase) < 0)
                        throw new InvalidDataException($"В «{table.Name}» требуется AUTOINCREMENT.");
                }
            }
            if (table.ParentColumn != null)
            {
                using (var command = new SQLiteCommand(
                    "SELECT [table], [from], [to], on_delete FROM pragma_foreign_key_list(@table, 'main')",
                    transaction.Connection, transaction))
                {
                    command.Parameters.AddWithValue("@table", table.Name);
                    using (var reader = command.ExecuteReader())
                    {
                        if (!reader.Read() || !Names.Equals(reader.GetString(0), Entities) ||
                            !Names.Equals(reader.GetString(1), table.ParentColumn) ||
                            reader.IsDBNull(2) || !Names.Equals(reader.GetString(2), DeviceId) ||
                            reader.GetString(3) != "CASCADE" || reader.Read())
                            throw new InvalidDataException($"В «{table.Name}» требуется ссылка на AllEntities с ON DELETE CASCADE.");
                    }
                }
            }
        }

        private static void GuardExternalRelationships(SQLiteTransaction transaction, IEnumerable<string> outside,
            HashSet<string> owned)
        {
            if (owned.Count == 0)
                return;
            foreach (var table in outside)
            {
                using (var command = new SQLiteCommand(
                    "SELECT [table] FROM pragma_foreign_key_list(@table, 'main')", transaction.Connection, transaction))
                {
                    command.Parameters.AddWithValue("@table", table);
                    using (var reader = command.ExecuteReader())
                        while (reader.Read())
                            if (owned.Contains(reader.GetString(0)))
                                throw new InvalidDataException($"Таблица «{table}» ссылается на модель. Обновление могло бы удалить её данные.");
                }
            }
        }

        private static bool IsWorkingView(SQLiteTransaction transaction, string view)
        {
            try
            {
                ReadView(transaction, view);
                return true;
            }
            catch (SQLiteException error) when (error.ResultCode == SQLiteErrorCode.Error)
            {
                // A previously invalid view is retained and can become valid with the new model.
                return false;
            }
        }

        internal static void ReadView(SQLiteTransaction transaction, string view) =>
            Execute(transaction, $"SELECT * FROM main.{Quote(view)} LIMIT 0");

        private static void InsertEntity(SQLiteTransaction transaction, ModelSchema schema, ModelEntity entity)
        {
            if (entity == null || entity.DeviceId == Guid.Empty || string.IsNullOrWhiteSpace(entity.Handle) ||
                string.IsNullOrWhiteSpace(entity.EntityType))
                throw new InvalidDataException("Для объекта требуются Device_Id, Handle и EntityType.");

            ModelSchema.Template template = null;
            if (!string.IsNullOrEmpty(entity.Template) && !schema.Templates.TryGetValue(entity.Template, out template))
                throw new InvalidDataException($"Объект {entity.Handle}: неизвестный шаблон «{entity.Template}».");

            var scalars = template?.Parameters.Where(parameter => parameter.Affinity != null).ToArray()
                ?? Array.Empty<ModelSchema.Parameter>();
            var collections = template?.Parameters.Where(parameter => parameter.Affinity == null).ToArray()
                ?? Array.Empty<ModelSchema.Parameter>();
            CheckFields(entity.Values.Keys, scalars, entity.Handle);
            CheckFields(entity.Items.Keys, collections, entity.Handle);
            var scalarValues = scalars.Select(parameter =>
            {
                if (entity.Values.TryGetValue(parameter.Id, out var value))
                    return parameter.ConvertValue(value);
                return template.Defaults.TryGetValue(parameter.Id, out value) ? value : parameter.Default;
            }).ToArray();
            var systemType = entity.SystemType;
            if (systemType == null)
            {
                var systemIndex = Array.FindIndex(scalars, parameter => Names.Equals(parameter.Id, "SystemType"));
                if (systemIndex >= 0)
                    systemType = scalarValues[systemIndex] as string;
            }

            var id = entity.DeviceId.ToString("D").ToUpperInvariant();
            Insert(transaction, Entities,
                new[] { DeviceId, "Handle", "EntityType", "Template", "SystemType", "Layer", "BlockName", "PosX", "PosY", "PosZ" },
                new object[] { id, entity.Handle, entity.EntityType, template?.Id, systemType, entity.Layer, entity.BlockName,
                    Coordinate(entity.PosX), Coordinate(entity.PosY), Coordinate(entity.PosZ) });

            if (template != null)
                Insert(transaction, template.Id, new[] { DeviceId }.Concat(scalars.Select(parameter => parameter.Id)),
                    new object[] { id }.Concat(scalarValues));

            foreach (var collection in collections)
            {
                if (!entity.Items.TryGetValue(collection.Id, out var items))
                    continue;
                foreach (var item in items)
                {
                    if (item == null || item.Index < 1)
                        throw new InvalidDataException($"Объект {entity.Handle}: индекс записи «{collection.Id}» должен быть положительным.");
                    CheckFields(item.Values.Keys, collection.Fields, collection.Id);
                    var values = collection.Fields.Select(field => item.Values.TryGetValue(field.Id, out var value)
                        ? field.ConvertValue(value) : field.Default);
                    Insert(transaction, collection.ItemTable,
                        new[] { ParentId, ItemIndex }.Concat(collection.Fields.Select(field => field.Id)),
                        new object[] { id, item.Index }.Concat(values));
                }
            }
        }

        private static object Coordinate(double? number) => number.HasValue ? (object)SqliteValues.Real(number.Value) : DBNull.Value;

        private static void CheckFields(IEnumerable<string> names, IEnumerable<ModelSchema.Parameter> allowed, string context)
        {
            var unknown = names.Except(allowed.Select(parameter => parameter.Id), Names).FirstOrDefault();
            if (unknown != null)
                throw new InvalidDataException($"«{context}»: неизвестный параметр «{unknown}».");
        }

        private static void InsertInfo(SQLiteTransaction transaction, string key, string value) =>
            Insert(transaction, Info, new[] { "Key", "Value" }, new object[] { key, value });

        private static void Insert(SQLiteTransaction transaction, string table, IEnumerable<string> columns, IEnumerable<object> values)
        {
            using (var command = new SQLiteCommand(transaction.Connection) { Transaction = transaction })
            {
                command.CommandText = $"INSERT INTO main.{Quote(table)} ({string.Join(", ", columns.Select(Quote))}) " +
                    $"VALUES ({string.Join(", ", values.Select(value => Parameter(command, value ?? DBNull.Value)))})";
                command.ExecuteNonQuery();
            }
        }

        private static void Execute(SQLiteTransaction transaction, string sql)
        {
            using (var command = new SQLiteCommand(sql, transaction.Connection, transaction))
                command.ExecuteNonQuery();
        }
    }
}
