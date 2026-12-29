using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
#if NANOCAD
using System.Text.Json;
#else
using System.Web.Script.Serialization;
#endif

namespace AcadDevices.Core
{
    internal sealed class ModelSchema
    {
        internal sealed class Parameter
        {
            internal string Id { get; set; }
            internal string Kind { get; set; }
            internal string Affinity { get; set; }
            internal object Default { get; set; }
            internal List<Parameter> Fields { get; } = new List<Parameter>();
            internal string Key { get; set; }
            internal string ItemTable => Kind + "_" + Id;

            internal object ConvertValue(object value)
            {
                if (value == null || value == DBNull.Value)
                    return DBNull.Value;
                try
                {
                    if (Kind == "Boolean")
                    {
                        if (value is bool boolean)
                            return boolean ? 1L : 0L;
                        var integer = SqliteValues.Integer(value);
                        if (integer == 0 || integer == 1)
                            return integer;
                        throw new FormatException("Ожидается 0 или 1.");
                    }

                    switch (Affinity)
                    {
                        case "INTEGER":
                            return checked((int)SqliteValues.Integer(value));
                        case "REAL":
                            return SqliteValues.Real(value);
                        default:
                            return value is string text ? text : throw new FormatException("Ожидается строка.");
                    }
                }
                catch (Exception error) when (error is FormatException || error is OverflowException)
                {
                    throw new InvalidDataException($"Параметр «{Id}» ({Kind}): {error.Message}", error);
                }
            }
        }

        internal sealed class Template
        {
            internal string Id { get; set; }
            internal List<Parameter> Parameters { get; } = new List<Parameter>();
            internal Dictionary<string, object> Defaults { get; } =
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }

        private static readonly Regex Identifier = new Regex(@"\A[A-Za-z_][A-Za-z0-9_]{0,63}\z");
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        internal int Version { get; private set; }
        internal Dictionary<string, Template> Templates { get; } = new Dictionary<string, Template>(Names);
        internal IEnumerable<Parameter> Collections { get; private set; }

#if NANOCAD
        private static object ReadValue(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    return value.EnumerateObject().ToDictionary(pair => pair.Name, pair => ReadValue(pair.Value));
                case JsonValueKind.Array: return value.EnumerateArray().Select(ReadValue).ToArray();
                case JsonValueKind.String: return value.GetString();
                case JsonValueKind.Number:
                    if (value.TryGetInt32(out var integer)) return integer;
                    return value.GetDouble();
                case JsonValueKind.Null: return null;
                default: return value.GetBoolean();
            }
        }
#endif

        internal static ModelSchema Parse(string json)
        {
#if NANOCAD
            if (json.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("Слишком большая схема.");
            IDictionary<string, object> root;
            using (var document = JsonDocument.Parse(json.TrimStart('\uFEFF')))
                root = Object(ReadValue(document.RootElement), "schema");
#else
            var root = Object(new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }
                .DeserializeObject(json.TrimStart('\uFEFF')), "schema");
#endif
            if (!Equals(Get(root, "format"), "BobrovXDATA.schema") ||
                !(Get(root, "version") is int version) || version < 1)
                throw new InvalidDataException("Ожидается схема BobrovXDATA с положительным номером версии.");

            var schema = new ModelSchema { Version = version };
            var definitions = new Dictionary<string, IDictionary<string, object>>(Names);
            var parameters = new Dictionary<string, Parameter>(Names);
            foreach (var value in Array(root, "parameters"))
            {
                var definition = Object(value, "parameters");
                var id = Id(Get(definition, "id"));
                if (parameters.ContainsKey(id))
                    throw new InvalidDataException($"Повтор параметра «{id}».");
                var kind = Get(definition, "type") as string;
                string affinity;
                switch (kind)
                {
                    case "String":
                    case "Enum":
                    case "CalculatedString":
                        affinity = "TEXT";
                        break;
                    case "Integer":
                    case "Boolean":
                        affinity = "INTEGER";
                        break;
                    case "Double":
                        affinity = "REAL";
                        break;
                    case "Table":
                    case "Repeat":
                        affinity = null;
                        break;
                    default:
                        throw new InvalidDataException($"Неизвестный тип параметра «{id}»: {kind}.");
                }
                var parameter = new Parameter { Id = id, Kind = kind, Affinity = affinity };
                if (affinity != null)
                    parameter.Default = parameter.ConvertValue(Get(definition, "default"));
                parameters.Add(id, parameter);
                definitions.Add(id, definition);
            }

            var collections = parameters.Values.Where(parameter => parameter.Affinity == null).ToArray();
            foreach (var collection in collections)
            {
                var definition = definitions[collection.Id];
                var fieldIds = collection.Kind == "Repeat"
                    ? Object(Get(definition, "fields"), "fields").Values
                    : Array(definition, "columns").AsEnumerable();
                var fieldNames = new HashSet<string>(new[] { "Id", "Parent_Device_Id", "Item_Index" }, Names);
                foreach (var fieldId in fieldIds)
                {
                    var field = Find(parameters, Id(fieldId));
                    if (field.Affinity == null || !fieldNames.Add(field.Id))
                        throw new InvalidDataException($"Недопустимый столбец «{field.Id}» в «{collection.Id}».");
                    collection.Fields.Add(field);
                }
                if (collection.Fields.Count == 0)
                    throw new InvalidDataException($"У «{collection.Id}» нет полей.");
                if (collection.Kind == "Table" && Get(definition, "key") is string key)
                {
                    collection.Key = collection.Fields.FirstOrDefault(field => Names.Equals(field.Id, key))?.Id
                        ?? throw new InvalidDataException($"Ключ «{key}» отсутствует в «{collection.Id}».");
                }
            }
            schema.Collections = collections;

            var tableNames = new HashSet<string>(collections.Select(parameter => parameter.ItemTable), Names)
            {
                "AllEntities", "_Meta_Info", "_Meta_Schema"
            };
            foreach (var value in Array(root, "templates"))
            {
                var definition = Object(value, "templates");
                var template = new Template { Id = Id(Get(definition, "id")) };
                if (template.Id.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase) ||
                    SqliteDatabase.IsMetadataTable(template.Id) || !tableNames.Add(template.Id))
                    throw new InvalidDataException($"Недопустимое или повторяющееся имя таблицы «{template.Id}».");
                var used = new HashSet<string>(new[] { "Device_Id" }, Names);
                foreach (var reference in Array(definition, "parameters"))
                {
                    var entry = reference as IDictionary<string, object>;
                    var parameter = Find(parameters, Id(entry == null ? reference : Get(entry, "id")));
                    if (!used.Add(parameter.Id))
                        throw new InvalidDataException($"Недопустимый или повторяющийся параметр «{parameter.Id}» в «{template.Id}».");
                    template.Parameters.Add(parameter);
                    if (entry != null && entry.TryGetValue("default", out var valueOverride))
                    {
                        if (parameter.Affinity == null)
                            throw new InvalidDataException($"Параметр «{parameter.Id}» не поддерживает значение по умолчанию.");
                        template.Defaults.Add(parameter.Id, parameter.ConvertValue(valueOverride));
                    }
                }
                schema.Templates.Add(template.Id, template);
            }
            return schema;
        }

        internal static string VersionText(int version) => version.ToString(CultureInfo.InvariantCulture);

        private static Parameter Find(Dictionary<string, Parameter> parameters, string id) =>
            parameters.TryGetValue(id, out var parameter) ? parameter :
                throw new InvalidDataException($"Неизвестный параметр «{id}».");

        private static string Id(object value) =>
            value is string id && Identifier.IsMatch(id) ? id :
                throw new InvalidDataException($"Недопустимый идентификатор BobrovXDATA «{value}».");

        private static IDictionary<string, object> Object(object value, string name) =>
            value as IDictionary<string, object> ?? throw new InvalidDataException($"Ожидается объект JSON «{name}».");

        private static object[] Array(IDictionary<string, object> source, string name)
        {
            var value = Get(source, name);
            return value == null ? System.Array.Empty<object>() : value as object[] ??
                throw new InvalidDataException($"Ожидается массив JSON «{name}».");
        }

        private static object Get(IDictionary<string, object> source, string name) =>
            source.TryGetValue(name, out var value) ? value : null;
    }
}
