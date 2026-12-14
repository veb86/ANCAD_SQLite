using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace AcadDevices.Core
{
    internal static class CadStagingTables
    {
        // Value has no declared affinity: keep SQLite's INTEGER, REAL, TEXT, BLOB and NULL storage classes.
        private const string Schema = @"
CREATE TABLE CAD_OBJECTS (
    Handle TEXT PRIMARY KEY NOT NULL, EntityType TEXT NOT NULL, DxfName TEXT, Layer TEXT, BlockName TEXT,
    Length REAL, Area REAL, MinX REAL, MinY REAL, MinZ REAL, MaxX REAL, MaxY REAL, MaxZ REAL,
    OriginX REAL, OriginY REAL, OriginZ REAL, DirectionX REAL, DirectionY REAL, DirectionZ REAL
);
CREATE TABLE CAD_XDATA (
    Id INTEGER PRIMARY KEY, Handle TEXT NOT NULL REFERENCES CAD_OBJECTS(Handle) ON DELETE CASCADE,
    Application TEXT, OrderIndex INTEGER NOT NULL, TypeCode INTEGER NOT NULL, Value,
    ValueX REAL, ValueY REAL, ValueZ REAL, UNIQUE (Handle, OrderIndex)
);
CREATE TABLE CAD_ATTRIBUTES (
    Id INTEGER PRIMARY KEY, Handle TEXT NOT NULL REFERENCES CAD_OBJECTS(Handle) ON DELETE CASCADE,
    Tag TEXT, Value TEXT, OrderIndex INTEGER NOT NULL, IsConstant INTEGER NOT NULL, UNIQUE (Handle, OrderIndex)
);
CREATE TABLE CAD_XRECORDS (
    Id INTEGER PRIMARY KEY, Handle TEXT NOT NULL REFERENCES CAD_OBJECTS(Handle) ON DELETE CASCADE,
    RecordPath TEXT NOT NULL, RecordName TEXT NOT NULL, OrderIndex INTEGER, TypeCode INTEGER, Value,
    ValueX REAL, ValueY REAL, ValueZ REAL, UNIQUE (Handle, RecordPath, OrderIndex)
);";

        internal static void Load(SQLiteConnection connection, IReadOnlyList<CadObjectSnapshot> selection)
        {
            using (var transaction = connection.BeginTransaction())
            {
                using (var schema = new SQLiteCommand(Schema, connection, transaction))
                    schema.ExecuteNonQuery();

                using (var objects = Insert(transaction, "CAD_OBJECTS",
                    "Handle, EntityType, DxfName, Layer, BlockName, Length, Area, MinX, MinY, MinZ, MaxX, MaxY, MaxZ, " +
                    "OriginX, OriginY, OriginZ, DirectionX, DirectionY, DirectionZ", 19))
                using (var xdata = Insert(transaction, "CAD_XDATA",
                    "Handle, Application, OrderIndex, TypeCode, Value, ValueX, ValueY, ValueZ", 8))
                using (var attributes = Insert(transaction, "CAD_ATTRIBUTES", "Handle, Tag, Value, OrderIndex, IsConstant", 5))
                using (var records = Insert(transaction, "CAD_XRECORDS",
                    "Handle, RecordPath, RecordName, OrderIndex, TypeCode, Value, ValueX, ValueY, ValueZ", 9))
                {
                    foreach (var item in selection)
                    {
                        Add(objects, item.Handle, item.EntityType, item.DxfName, item.Layer, item.BlockName,
                            item.Length, item.Area, item.Minimum?.X, item.Minimum?.Y, item.Minimum?.Z,
                            item.Maximum?.X, item.Maximum?.Y, item.Maximum?.Z, item.Origin?.X, item.Origin?.Y, item.Origin?.Z,
                            item.Direction?.X, item.Direction?.Y, item.Direction?.Z);

                        string application = null;
                        for (var index = 0; index < item.XData.Count; index++)
                        {
                            var value = item.XData[index];
                            if (value.TypeCode == 1001) // DXF RegApp group marker
                                application = value.Value as string;
                            var point = value.Value as CadCoordinates;
                            Add(xdata, item.Handle, application, index, value.TypeCode,
                                point == null ? value.Value : null, point?.X, point?.Y, point?.Z);
                        }

                        for (var index = 0; index < item.Attributes.Count; index++)
                        {
                            var attribute = item.Attributes[index];
                            Add(attributes, item.Handle, attribute.Tag, attribute.Value, index, attribute.Constant ? 1 : 0);
                        }

                        foreach (var record in item.Records)
                        {
                            if (record.Values.Count == 0)
                                Add(records, item.Handle, record.Path, record.Name, null, null, null, null, null, null);
                            for (var index = 0; index < record.Values.Count; index++)
                            {
                                var value = record.Values[index];
                                var point = value.Value as CadCoordinates;
                                Add(records, item.Handle, record.Path, record.Name, index, value.TypeCode,
                                    point == null ? value.Value : null, point?.X, point?.Y, point?.Z);
                            }
                        }
                    }
                }
                transaction.Commit();
            }
        }

        private static SQLiteCommand Insert(SQLiteTransaction transaction, string table, string columns, int count)
        {
            var command = new SQLiteCommand(transaction.Connection) { Transaction = transaction };
            var names = new string[count];
            for (var index = 0; index < count; index++)
                names[index] = SqliteDatabase.Parameter(command, DBNull.Value);
            command.CommandText = $"INSERT INTO {table} ({columns}) VALUES ({string.Join(", ", names)})";
            return command;
        }

        private static void Add(SQLiteCommand command, params object[] values)
        {
            for (var index = 0; index < values.Length; index++)
            {
                // System.Data.SQLite remembers the first inferred type on a reused parameter.
                command.Parameters[index].ResetDbType();
                command.Parameters[index].Value = values[index] ?? DBNull.Value;
            }
            command.ExecuteNonQuery();
        }
    }
}
