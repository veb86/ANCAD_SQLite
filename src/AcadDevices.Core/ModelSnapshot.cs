using System;
using System.Collections.Generic;

namespace AcadDevices.Core
{
    /// <summary>A complete drawing export. SchemaJson is the original BobrovXDATA schema.</summary>
    public sealed class ModelSnapshot
    {
        public ModelSnapshot(string drawingName, string schemaJson, IEnumerable<ModelEntity> entities,
            DateTimeOffset exportedAt)
        {
            DrawingName = drawingName;
            SchemaJson = schemaJson ?? throw new ArgumentNullException(nameof(schemaJson));
            Entities = entities ?? throw new ArgumentNullException(nameof(entities));
            ExportedAt = exportedAt;
        }

        public string DrawingName { get; }
        public string SchemaJson { get; }
        public IEnumerable<ModelEntity> Entities { get; }
        public DateTimeOffset ExportedAt { get; }
    }

    /// <summary>Geometry and resolved XDATA values supplied by the drawing exporter.</summary>
    public sealed class ModelEntity
    {
        public ModelEntity(Guid deviceId, string handle, string entityType)
        {
            DeviceId = deviceId;
            Handle = handle;
            EntityType = entityType;
        }

        public Guid DeviceId { get; }
        public string Handle { get; }
        public string EntityType { get; }
        public string Template { get; set; }
        public string SystemType { get; set; }
        public string Layer { get; set; }
        public string BlockName { get; set; }
        public double? PosX { get; set; }
        public double? PosY { get; set; }
        public double? PosZ { get; set; }

        /// <summary>Scalar values by parameter Id, including resolved CalculatedString values.</summary>
        public IDictionary<string, object> Values { get; } =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Repeat and Table values, by parameter Id.</summary>
        public IDictionary<string, IEnumerable<ModelItem>> Items { get; } =
            new Dictionary<string, IEnumerable<ModelItem>>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class ModelItem
    {
        public ModelItem(int index)
        {
            Index = index;
        }

        public int Index { get; }

        /// <summary>Values keyed by the schema's column parameter Id.</summary>
        public IDictionary<string, object> Values { get; } =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
    }
}
