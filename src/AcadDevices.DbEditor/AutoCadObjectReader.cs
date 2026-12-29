using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using AcadDevices.Core;
#if NANOCAD
using Teigha.DatabaseServices;
using Teigha.Geometry;
using AcException = Teigha.Runtime.Exception;
#else
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcException = Autodesk.AutoCAD.Runtime.Exception;
#endif

namespace AcadDevices.DbEditor
{
    // The detached buffer, dictionary and constant attribute reading patterns come from
    // acadPaletteSetXDATA/AutoCadDataReader (Unlicense).
    internal sealed class AutoCadObjectReader
    {
        private const int MaxDictionaryDepth = 32;
        private const int MaxDictionaryEntries = 4096;
        private const int MaxRecordValues = 65536;

        private readonly Transaction transaction;
        private readonly Dictionary<Type, (PropertyInfo Length, PropertyInfo Area)> measurements =
            new Dictionary<Type, (PropertyInfo, PropertyInfo)>();
        private readonly Dictionary<ObjectId, List<CadAttribute>> constantAttributes =
            new Dictionary<ObjectId, List<CadAttribute>>();

        internal AutoCadObjectReader(Transaction transaction) => this.transaction = transaction;

        internal CadObjectSnapshot Read(Entity entity)
        {
            var type = entity.GetType();
            var snapshot = new CadObjectSnapshot(entity.Handle.ToString(), type.Name, entity.GetRXClass().DxfName, entity.Layer);
            ReadGeometry(entity, type, snapshot);

            if (entity is BlockReference block)
                ReadAttributes(block, snapshot);

            using (var xdata = entity.XData)
                if (xdata != null)
                    foreach (TypedValue value in xdata)
                        snapshot.XData.Add(Copy(value));

            if (!entity.ExtensionDictionary.IsNull)
            {
                var entries = MaxDictionaryEntries;
                var values = MaxRecordValues;
                ReadDictionary(entity.ExtensionDictionary, "", 0, snapshot, new HashSet<ObjectId>(), ref entries, ref values);
            }
            return snapshot;
        }

        private void ReadGeometry(Entity entity, Type type, CadObjectSnapshot snapshot)
        {
            ReadReferenceGeometry(entity, snapshot);
            if (entity is Ray || entity is Xline)
                return;
            if (!measurements.TryGetValue(type, out var properties))
            {
                properties = (Measurement(type, "Length") ?? Measurement(type, "Perimeter"), Measurement(type, "Area"));
                measurements.Add(type, properties);
            }
            snapshot.Length = Measure(entity, properties.Length);
            if (snapshot.Length == null && entity is Curve curve)
            {
                try
                {
                    snapshot.Length = Finite(curve.GetDistanceAtParameter(curve.EndParam));
                }
                catch (AcException) { } // Some curves have no finite distance.
            }
            if (!(entity is Line))
                snapshot.Area = Measure(entity, properties.Area);
            try
            {
                var extents = entity.GeometricExtents;
                snapshot.Minimum = Coordinates(extents.MinPoint);
                snapshot.Maximum = Coordinates(extents.MaxPoint);
            }
            catch (AcException) { } // Some entities cannot compute drawing extents.
        }

        private static void ReadReferenceGeometry(Entity entity, CadObjectSnapshot snapshot)
        {
            try
            {
                switch (entity)
                {
                    case Ray ray:
                        snapshot.Origin = Coordinates(ray.BasePoint);
                        var rayDirection = ray.UnitDir;
                        snapshot.Direction = new CadCoordinates(rayDirection.X, rayDirection.Y, rayDirection.Z);
                        break;
                    case Xline line:
                        snapshot.Origin = Coordinates(line.BasePoint);
                        var lineDirection = line.UnitDir;
                        snapshot.Direction = new CadCoordinates(lineDirection.X, lineDirection.Y, lineDirection.Z);
                        break;
                    case BlockReference block: snapshot.Origin = Coordinates(block.Position); break;
                    case DBPoint point: snapshot.Origin = Coordinates(point.Position); break;
                    case Line line: snapshot.Origin = Coordinates(line.StartPoint); break;
                    case Circle circle: snapshot.Origin = Coordinates(circle.Center); break;
                    case Arc arc: snapshot.Origin = Coordinates(arc.Center); break;
                    case Ellipse ellipse: snapshot.Origin = Coordinates(ellipse.Center); break;
                }
            }
            catch (AcException) { } // Optional reference geometry can be unavailable.
        }

        private static PropertyInfo Measurement(Type type, string name) =>
            type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public, null, typeof(double), Type.EmptyTypes, null);

        private static double? Measure(Entity entity, PropertyInfo property)
        {
            try
            {
                return property == null ? null : Finite((double)property.GetValue(entity));
            }
            catch (TargetInvocationException error) when (error.InnerException is AcException)
            {
                return null;
            }
        }

        private static double? Finite(double value) => double.IsNaN(value) || double.IsInfinity(value) ? (double?)null : value;

        private static CadCoordinates Coordinates(Point3d point) =>
            Finite(point.X) == null || Finite(point.Y) == null || Finite(point.Z) == null
                ? null : new CadCoordinates(point.X, point.Y, point.Z);

        private void ReadAttributes(BlockReference block, CadObjectSnapshot snapshot)
        {
            var definitionId = block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord;
            var definition = (BlockTableRecord)transaction.GetObject(definitionId, OpenMode.ForRead);
            snapshot.BlockName = definition.Name;

            foreach (ObjectId id in block.AttributeCollection)
            {
                if (Readable(id) && transaction.GetObject(id, OpenMode.ForRead) is AttributeReference attribute)
                {
                    using (var text = attribute.IsMTextAttribute ? attribute.MTextAttribute : null)
                        snapshot.Attributes.Add(new CadAttribute(attribute.Tag, text?.Text ?? attribute.TextString, false));
                }
            }

            if (!constantAttributes.TryGetValue(definitionId, out var constants))
            {
                constants = new List<CadAttribute>();
                if (definition.HasAttributeDefinitions)
                {
                    foreach (ObjectId id in definition)
                    {
                        if (Readable(id) && id.ObjectClass.DxfName == "ATTDEF" &&
                            transaction.GetObject(id, OpenMode.ForRead) is AttributeDefinition attribute && attribute.Constant)
                        {
                            using (var text = attribute.IsMTextAttributeDefinition ? attribute.MTextAttributeDefinition : null)
                                constants.Add(new CadAttribute(attribute.Tag, text?.Text ?? attribute.TextString, true));
                        }
                    }
                }
                constantAttributes.Add(definitionId, constants);
            }

            foreach (var attribute in constants)
                snapshot.Attributes.Add(attribute);
        }

        private void ReadDictionary(ObjectId id, string prefix, int depth, CadObjectSnapshot snapshot,
            HashSet<ObjectId> visited, ref int remainingEntries, ref int remainingValues)
        {
            if (depth > MaxDictionaryDepth || !visited.Add(id))
            {
                snapshot.Warnings.Add($"Пропущен словарь {prefix}: предел вложенности или повторная ссылка.");
                return;
            }

            var dictionary = (DBDictionary)transaction.GetObject(id, OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in dictionary)
            {
                if (remainingEntries == 0 || remainingValues == 0)
                {
                    snapshot.Warnings.Add("Достигнут предел чтения ExtensionDictionary.");
                    return;
                }
                remainingEntries--;
                if (!Readable(entry.Value))
                    continue;

                var path = prefix + entry.Key.Replace("~", "~0").Replace("/", "~1");
                switch (transaction.GetObject(entry.Value, OpenMode.ForRead))
                {
                    case DBDictionary child:
                        ReadDictionary(child.ObjectId, path + "/", depth + 1, snapshot, visited, ref remainingEntries, ref remainingValues);
                        break;
                    case Xrecord record:
                        var values = new List<CadTypedValue>();
                        using (var buffer = record.Data)
                            if (buffer != null)
                                foreach (TypedValue value in buffer)
                                {
                                    if (remainingValues == 0)
                                    {
                                        snapshot.Warnings.Add($"Запись {path} достигла предела чтения значений.");
                                        break;
                                    }
                                    remainingValues--;
                                    values.Add(Copy(value));
                                }
                        snapshot.Records.Add(new CadRecord(path, entry.Key, values));
                        break;
                }
            }
        }

        private static bool Readable(ObjectId id) => !id.IsNull && id.IsValid && !id.IsErased;

        private static CadTypedValue Copy(TypedValue value)
        {
            object detached;
            switch (value.Value)
            {
                case null: detached = null; break;
                case string text: detached = text; break;
                case byte[] bytes: detached = bytes.Clone(); break;
                case Point2d point: detached = new CadCoordinates(point.X, point.Y); break;
                case Point3d point: detached = new CadCoordinates(point.X, point.Y, point.Z); break;
                case Vector2d vector: detached = new CadCoordinates(vector.X, vector.Y); break;
                case Vector3d vector: detached = new CadCoordinates(vector.X, vector.Y, vector.Z); break;
                case Handle handle: detached = handle.ToString(); break;
                case ObjectId id: detached = id.IsNull ? null : id.Handle.ToString(); break;
                case double number: detached = number; break;
                case float number: detached = (double)number; break;
                case bool flag: detached = flag ? 1L : 0L; break;
                case byte _:
                case sbyte _:
                case short _:
                case ushort _:
                case int _:
                case uint _:
                case long _:
                    detached = Convert.ToInt64(value.Value, CultureInfo.InvariantCulture);
                    break;
                default:
                    throw new InvalidOperationException($"Неподдерживаемый тип DXF {value.TypeCode} ({value.Value.GetType().Name}).");
            }
            return new CadTypedValue(value.TypeCode, detached);
        }
    }
}
