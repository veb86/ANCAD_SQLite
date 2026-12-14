using System.Collections.Generic;

namespace AcadDevices.Core
{
    /// <summary>Selected drawing data copied while the source objects are open for read.</summary>
    public sealed class CadObjectSnapshot
    {
        public CadObjectSnapshot(string handle, string entityType, string dxfName, string layer)
        {
            Handle = handle;
            EntityType = entityType;
            DxfName = dxfName;
            Layer = layer;
        }

        public string Handle { get; }
        public string EntityType { get; }
        public string DxfName { get; }
        public string Layer { get; }
        public string BlockName { get; set; }
        public double? Length { get; set; }
        public double? Area { get; set; }
        public CadCoordinates Minimum { get; set; }
        public CadCoordinates Maximum { get; set; }
        public CadCoordinates Origin { get; set; }
        public CadCoordinates Direction { get; set; }
        public IList<CadTypedValue> XData { get; } = new List<CadTypedValue>();
        public IList<CadAttribute> Attributes { get; } = new List<CadAttribute>();
        public IList<CadRecord> Records { get; } = new List<CadRecord>();
        public IList<string> Warnings { get; } = new List<string>();
    }

    public sealed class CadCoordinates
    {
        public CadCoordinates(double x, double y, double? z = null)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }
        public double Y { get; }
        public double? Z { get; }
    }

    public sealed class CadTypedValue
    {
        public CadTypedValue(int typeCode, object value)
        {
            TypeCode = typeCode;
            Value = value;
        }

        public int TypeCode { get; }
        public object Value { get; }
    }

    public sealed class CadAttribute
    {
        public CadAttribute(string tag, string value, bool constant)
        {
            Tag = tag;
            Value = value;
            Constant = constant;
        }

        public string Tag { get; }
        public string Value { get; }
        public bool Constant { get; }
    }

    public sealed class CadRecord
    {
        public CadRecord(string path, string name, IReadOnlyList<CadTypedValue> values)
        {
            Path = path;
            Name = name;
            Values = values;
        }

        public string Path { get; }
        public string Name { get; }
        public IReadOnlyList<CadTypedValue> Values { get; }
    }
}
