using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using System.Globalization;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>要求の JSON を読む。知らないプロパティは誤りにする (書き間違いを黙って捨てない)。</summary>
    internal static class RecordRequests
    {
        static readonly JsonDocumentOptions _document = new() { AllowDuplicateProperties = false };

        /// <summary>一覧の指定 (GET のクエリ文字列と POST query の本文)。</summary>
        internal sealed record Query(RecordQuery.Filter[] Filters, List<RecordQuery.Sort> Sort, List<string>? Fields, int? Limit, string? Cursor, string FilterText);

        /// <summary>集計の指定 (POST aggregate の本文)。</summary>
        internal sealed class Aggregate
        {
            public JsonElement Filter { get; set; }
            public RecordQuery.GroupBy[]? GroupBy { get; set; }
            public RecordQuery.Measure[]? Measures { get; set; }
            public RecordQuery.Having[]? Having { get; set; }
            public RecordQuery.AggregateOrder[]? Sort { get; set; }
            public int? Limit { get; set; }
            public int? UtcOffsetMinutes { get; set; }
            public GroupSelection? WithinGroupsOf { get; set; }
        }

        /// <summary>集計する行を選ぶ集計 (withinGroupsOf)。</summary>
        internal sealed class GroupSelection
        {
            public JsonElement Filter { get; set; }
            public RecordQuery.GroupBy[]? GroupBy { get; set; }
            public RecordQuery.Measure[]? Measures { get; set; }
            public RecordQuery.Having[]? Having { get; set; }
            public RecordQuery.AggregateOrder[]? Sort { get; set; }
            public int? Limit { get; set; }
        }

        public static RecordQuery.GroupSelection? ParseGroupSelection(GroupSelection? selection) => selection == null ? null : new()
        {
            Filter = ParseFilter(selection.Filter, "withinGroupsOf.filter"), GroupBy = selection.GroupBy, Measures = selection.Measures, Having = selection.Having, Sort = selection.Sort, Limit = selection.Limit,
        };

        public static JsonElement ParseJson(ReadOnlyMemory<byte> json, string? path = null)
        {
            try
            {
                using var document = JsonDocument.Parse(json, _document);
                return document.RootElement.Clone();
            }
            catch (JsonException e)
            {
                throw path == null ? RecordException.InvalidRequest(string.Format(Resources.RestApi_InvalidJson, e.Message)) : RecordException.Invalid(path, RecordErrorCodes.InvalidQuery, string.Format(Resources.RestApi_InvalidJson, e.Message));
            }
        }

        /// <summary>filter: 条件 1 つか、条件の配列 (すべて満たす)。</summary>
        public static RecordQuery.Filter[] ParseFilter(JsonElement json, string path = "filter")
        {
            if (json.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return [];
            return json.ValueKind == JsonValueKind.Array ? Deserialize<RecordQuery.Filter[]>(json, path) : [Deserialize<RecordQuery.Filter>(json, path)];
        }

        public static T Deserialize<T>(JsonElement json, string path)
        {
            try
            {
                return json.Deserialize<T>(RecordValues.JsonOptions) ?? throw new JsonException();
            }
            catch (JsonException e)
            {
                throw RecordException.Invalid(string.IsNullOrEmpty(e.Path) || e.Path == "$" ? path : (path + e.Path[1..]).TrimStart('.'), RecordErrorCodes.InvalidQuery, Resources.RestApi_InvalidShape);
            }
        }

        public static Query ParseQuery(Func<string, string?> parameter)
        {
            var filter = parameter("filter");
            var limit = parameter("limit");
            int? count = null;
            if (!string.IsNullOrEmpty(limit)) count = int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw InvalidLimit();
            var json = string.IsNullOrWhiteSpace(filter) ? default : ParseJson(System.Text.Encoding.UTF8.GetBytes(filter), "filter");
            return Create(json, Split(parameter("sort")), parameter("fields") is { Length: > 0 } fields ? Split(fields) : null, count, parameter("cursor"));
        }

        public static Query ParseQuery(JsonElement body)
        {
            JsonElement filter = default;
            List<string> sort = [];
            List<string>? fields = null;
            int? limit = null;
            string? cursor = null;
            foreach (var property in Object(body))
            {
                var value = property.Value;
                if (value.ValueKind == JsonValueKind.Null) continue;
                switch (property.Name)
                {
                    case "filter": filter = value; break;
                    case "sort": sort = Names(value, "sort"); break;
                    case "fields": fields = Names(value, "fields"); break;
                    case "limit": limit = value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : throw InvalidLimit(); break;
                    case "cursor" when value.ValueKind == JsonValueKind.String: cursor = value.GetString(); break;
                    default: throw RecordException.Invalid(property.Name, RecordErrorCodes.UnknownProperty, string.Format(Resources.RestApi_UnknownProperty, property.Name));
                }
            }
            return Create(filter, sort, fields, limit, cursor);
        }

        static RecordException InvalidLimit() => RecordException.Invalid("limit", RecordErrorCodes.InvalidQuery, string.Format(Resources.RestApi_InvalidType, Resources.RestApi_TypeNumber));

        static Query Create(JsonElement filter, List<string> sort, List<string>? fields, int? limit, string? cursor)
        {
            if (limit is <= 0) throw InvalidLimit();
            return new(ParseFilter(filter), sort.Select(e => e.StartsWith('-') ? new RecordQuery.Sort { Field = e[1..], Descending = true } : new RecordQuery.Sort { Field = e }).ToList(),
                fields, limit, string.IsNullOrEmpty(cursor) ? null : cursor, filter.ValueKind == JsonValueKind.Undefined ? string.Empty : JsonSerializer.Serialize(filter));
        }

        public static List<string> Split(string? text) => (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        //「A,B」か ["A", "B"]
        static List<string> Names(JsonElement json, string path) => json.ValueKind switch
        {
            JsonValueKind.String => Split(json.GetString()),
            JsonValueKind.Array when json.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String) => json.EnumerateArray().Select(e => e.GetString()!.Trim()).Where(e => e.Length > 0).ToList(),
            _ => throw RecordException.Invalid(path, RecordErrorCodes.InvalidQuery, Resources.RestApi_InvalidShape),
        };

        static IEnumerable<JsonProperty> Object(JsonElement json)
            => json.ValueKind == JsonValueKind.Object ? json.EnumerateObject() : throw RecordException.InvalidRequest(string.Format(Resources.RestApi_InvalidType, Resources.RestApi_TypeObject));

        /// <summary>追加・更新の本文 { fields, version }。module・id・incomplete は、読んだレコードをそのまま送り返せるように受け取るだけ (URL と違えば誤り)。</summary>
        public static (JsonElement Fields, string? Version) ParseRecord(JsonElement body, string module, string? id)
        {
            JsonElement fields = default;
            string? version = null;
            foreach (var property in Object(body))
            {
                switch (property.Name)
                {
                    case "fields": fields = property.Value; break;
                    case "version" when property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null: version = property.Value.GetString(); break;
                    case "incomplete": break;
                    case "module" when property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == module: break;
                    case "id" when id != null && property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == id: break;
                    default: throw RecordException.Invalid(property.Name, RecordErrorCodes.UnknownProperty, string.Format(Resources.RestApi_UnknownProperty, property.Name));
                }
            }
            if (fields.ValueKind != JsonValueKind.Object) throw RecordException.Invalid("fields", RecordErrorCodes.Required, Resources.RestApi_Required);
            return (fields, version);
        }

        /// <summary>batch の本文 { operations: [...] }。</summary>
        public static List<RecordOperation> ParseBatch(JsonElement body, int maxOperations)
        {
            JsonElement operations = default;
            foreach (var property in Object(body))
            {
                if (property.Name != "operations") throw RecordException.Invalid(property.Name, RecordErrorCodes.UnknownProperty, string.Format(Resources.RestApi_UnknownProperty, property.Name));
                operations = property.Value;
            }
            if (operations.ValueKind != JsonValueKind.Array || operations.GetArrayLength() == 0) throw RecordException.Invalid("operations", RecordErrorCodes.Required, Resources.RestApi_Required);
            if (operations.GetArrayLength() > maxOperations)
                throw new RecordException(413, RecordErrorCodes.TooLarge, string.Format(Resources.RestApi_TooManyOperations, maxOperations));

            var list = new List<RecordOperation>();
            foreach (var operation in operations.EnumerateArray())
            {
                try
                {
                    list.Add(ParseOperation(operation));
                }
                catch (RecordException e)
                {
                    e.Operation = list.Count;
                    throw;
                }
            }
            return list;
        }

        static RecordOperation ParseOperation(JsonElement json)
        {
            string? method = null, module = null, id = null, idRef = null, version = null, name = null, keyField = null;
            JsonElement fields = default, keyValue = default;
            foreach (var property in Object(json))
            {
                var value = property.Value;
                var isText = value.ValueKind is JsonValueKind.String or JsonValueKind.Null;
                switch (property.Name)
                {
                    case "method" when isText: method = value.GetString(); break;
                    case "module" when isText: module = value.GetString(); break;
                    case "id" when isText: id = value.GetString(); break;
                    case "id" when value.ValueKind == JsonValueKind.Object && value.TryGetProperty("ref", out var target) && target.ValueKind == JsonValueKind.String: idRef = target.GetString(); break;
                    case "version" when isText: version = value.GetString(); break;
                    case "ref" when isText: name = value.GetString(); break;
                    case "fields": fields = value; break;
                    case "key" when value.ValueKind == JsonValueKind.Object && value.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String && value.TryGetProperty("value", out keyValue): keyField = f.GetString(); break;
                    case "method" or "module" or "id" or "version" or "ref" or "key":
                        throw RecordException.Invalid(property.Name, RecordErrorCodes.InvalidType, Resources.RestApi_InvalidShape);
                    default: throw RecordException.Invalid(property.Name, RecordErrorCodes.UnknownProperty, string.Format(Resources.RestApi_UnknownProperty, property.Name));
                }
            }
            var kind = method switch
            {
                "create" => RecordMethod.Create,
                "update" => RecordMethod.Update,
                "upsert" => RecordMethod.Upsert,
                "delete" => RecordMethod.Delete,
                _ => throw RecordException.Invalid("method", RecordErrorCodes.InvalidValue, string.Format(Resources.RestApi_NotInCandidates, method, "create, update, upsert, delete")),
            };
            if (string.IsNullOrEmpty(module)) throw Required("module");
            var usesId = kind is RecordMethod.Update or RecordMethod.Delete;
            if (usesId && string.IsNullOrEmpty(id) && idRef == null) throw Required("id");
            if (!usesId && (id != null || idRef != null)) throw NotUsed("id");
            if (kind == RecordMethod.Upsert && keyField == null) throw Required("key");
            if (kind != RecordMethod.Upsert && keyField != null) throw NotUsed("key");
            if (kind == RecordMethod.Create && version != null) throw NotUsed("version");
            if (kind == RecordMethod.Delete ? fields.ValueKind != JsonValueKind.Undefined : fields.ValueKind != JsonValueKind.Object) throw kind == RecordMethod.Delete ? NotUsed("fields") : Required("fields");
            return new RecordOperation { Method = kind, Module = module, Id = id ?? string.Empty, IdRef = idRef, KeyField = keyField ?? string.Empty, KeyValue = keyValue, Version = version, Fields = fields, Ref = name };

            static RecordException Required(string path) => RecordException.Invalid(path, RecordErrorCodes.Required, Resources.RestApi_Required);
            static RecordException NotUsed(string path) => RecordException.Invalid(path, RecordErrorCodes.UnknownProperty, string.Format(Resources.RestApi_UnknownProperty, path));
        }

        /// <summary>指定の誤りをレコード API の文言で返す。</summary>
        public static RecordException FromQueryError(RecordQueryException e)
        {
            var text = e.Error switch
            {
                RecordQueryError.UnknownField => string.Format(Resources.RestApi_UnknownField, e.Args[1], e.Args[0]),
                RecordQueryError.MemberRequired => string.Format(Resources.RestApi_QueryMemberRequired, e.Args[0]),
                RecordQueryError.AndWithOr => Resources.RestApi_QueryAndWithOr,
                RecordQueryError.EmptyCondition => Resources.RestApi_QueryEmptyCondition,
                RecordQueryError.UnknownComparison => string.Format(Resources.RestApi_QueryUnknownComparison, e.Args[0]),
                RecordQueryError.NotComparable => string.Format(Resources.RestApi_QueryNotComparable, e.Args[0], e.Args[1]),
                RecordQueryError.ValueNotUsed => string.Format(Resources.RestApi_QueryValueNotUsed, e.Args[0]),
                RecordQueryError.OtherFieldComparison => Resources.RestApi_QueryOtherFieldComparison,
                RecordQueryError.OtherFieldType => string.Format(Resources.RestApi_QueryOtherFieldType, e.Args[0], e.Args[1]),
                RecordQueryError.OtherFieldPlace => string.Format(Resources.RestApi_QueryOtherFieldPlace, e.Args[0], e.Args[1]),
                RecordQueryError.SemanticSort => string.Format(Resources.RestApi_QuerySemanticSort, e.Args[0]),
                RecordQueryError.ListRequired => Resources.RestApi_QueryListRequired,
                RecordQueryError.TooManyConditions => string.Format(Resources.RestApi_QueryTooManyConditions, e.Args[0]),
                RecordQueryError.TooManyValues => string.Format(Resources.RestApi_QueryTooManyValues, e.Args[0]),
                RecordQueryError.SemanticLinked or RecordQueryError.SemanticNoColumns or RecordQueryError.SemanticOnlyLike or RecordQueryError.SemanticNoKeywords => string.Format(Resources.RestApi_QuerySemantic, e.Args[0]),
                RecordQueryError.NotSortable => string.Format(Resources.RestApi_QueryNotSortable, e.Args[0]),
                RecordQueryError.UnknownDateUnit or RecordQueryError.InvalidFiscalMonth or RecordQueryError.DateUnitNotDate => Resources.RestApi_QueryDateUnit,
                RecordQueryError.CannotGroup => string.Format(Resources.RestApi_QueryCannotGroup, e.Args[0]),
                RecordQueryError.FieldRequired or RecordQueryError.NoMeasures or RecordQueryError.WithinNoGroups or RecordQueryError.MeasureFieldRequired => Resources.RestApi_Required,
                RecordQueryError.UnknownFunction => string.Format(Resources.RestApi_NotInCandidates, e.Args[0], "count, countDistinct, sum, avg, min, max"),
                RecordQueryError.MeasureNotApplicable => string.Format(Resources.RestApi_QueryMeasureNotApplicable, e.Args[0], e.Args[1]),
                RecordQueryError.HavingComparison => string.Format(Resources.RestApi_QueryUnknownComparison, e.Args[0]),
                RecordQueryError.UnknownSortTarget => string.Format(Resources.RestApi_NotInCandidates, e.Args[0], "group, measure"),
                RecordQueryError.HavingIndex or RecordQueryError.SortIndex => Resources.RestApi_QueryIndex,
                _ => Resources.RestApi_InvalidValue,
            };
            return RecordException.Invalid(e.Path, e.Error == RecordQueryError.UnknownField ? RecordErrorCodes.UnknownField : RecordErrorCodes.InvalidQuery, text);
        }
    }
}
