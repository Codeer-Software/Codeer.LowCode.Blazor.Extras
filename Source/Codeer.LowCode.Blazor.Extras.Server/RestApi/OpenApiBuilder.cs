using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Text;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>
    /// レコード API の OpenAPI 3.1 の文書。モジュールごとに具体的な口と、項目の型・必須・長さ・範囲・候補の入ったスキーマを書く。
    /// 元は <see cref="AppMetadataBuilder"/> の説明だけ (設計を直接は見ない) なので、GET modules/{module} と食い違わない。
    /// <para>
    /// スキーマの名前は「モジュール名.用途」。モジュールが互いを指していても、名前で参照するので同じものは 1 度しか作らない。
    /// 読む側のスキーマは型だけを書く (保存済みの値が、今の長さや候補に収まっているとは限らない)。
    /// </para>
    /// </summary>
    internal sealed class OpenApiBuilder(AppMetadataBuilder metadata, RestApiOptions options)
    {
        /// <summary>API の版 (ルートの v1)。</summary>
        public const string ApiVersion = "1";

        //モジュールのスキーマの用途
        const string Record = "Record";             //応答のレコード
        const string Row = "Row";                   //応答の子の行・埋め込み
        const string Fields = "Fields";             //応答の fields
        const string List = "List";                 //一覧の応答
        const string Create = "Create";             //追加の本文
        const string Update = "Update";             //更新の本文
        const string Upsert = "Upsert";             //upsert の本文
        const string NewFields = "NewFields";       //追加で書ける fields (必須は使う側が付ける)
        const string UpdateFields = "UpdateFields"; //更新で書ける fields
        const string UpdateRow = "UpdateRow";       //今ある子の行の更新

        const string TimePattern = @"^\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?$";
        const string DateTimePattern = @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?$";

        readonly Dictionary<string, JsonNode?> _schemas = [];
        readonly JsonObject _paths = [];
        readonly HashSet<string> _operationIds = [];
        readonly Queue<(string Module, string Use)> _queue = new();
        readonly Dictionary<string, ModuleMetadata?> _modules = [];

        /// <param name="modules">口を書くモジュール (使えるものだけ)</param>
        /// <param name="serverUrl">API のルート</param>
        /// <param name="authorizationUrl">認可の口</param>
        /// <param name="tokenUrl">トークンの口</param>
        public async Task<JsonObject> BuildAsync(IReadOnlyList<ModuleMetadata> modules, string serverUrl, string authorizationUrl, string tokenUrl)
        {
            foreach (var module in modules) _modules[module.Name] = module;
            AddCommonPaths(modules.Any(e => e.CanCreate || e.CanUpdate || e.CanDelete));
            foreach (var module in modules) AddModulePaths(module);
            foreach (var (name, schema) in CommonSchemas()) _schemas[name] = schema;

            while (_queue.TryDequeue(out var item))
            {
                var module = await FindAsync(item.Module);
                if (module != null) _schemas[Name(item.Module, item.Use)] = await BuildSchemaAsync(module, item.Use);
            }

            return new JsonObject
            {
                ["openapi"] = "3.1.0",
                ["info"] = new JsonObject { ["title"] = string.IsNullOrEmpty(options.ApplicationName) ? "API" : options.ApplicationName, ["version"] = ApiVersion, ["description"] = Resources.OpenApi_Description },
                ["servers"] = new JsonArray(new JsonObject { ["url"] = serverUrl }),
                ["paths"] = _paths,
                ["components"] = new JsonObject
                {
                    ["schemas"] = new JsonObject(_schemas.OrderBy(e => e.Key, StringComparer.Ordinal)),
                    ["responses"] = Responses(),
                    ["securitySchemes"] = new JsonObject
                    {
                        ["oauth2"] = new JsonObject
                        {
                            ["type"] = "oauth2",
                            ["flows"] = new JsonObject
                            {
                                ["authorizationCode"] = new JsonObject { ["authorizationUrl"] = authorizationUrl, ["tokenUrl"] = tokenUrl, ["refreshUrl"] = tokenUrl, ["scopes"] = Scopes() },
                                ["clientCredentials"] = new JsonObject { ["tokenUrl"] = tokenUrl, ["scopes"] = Scopes() },
                            },
                        },
                    },
                },
            };

            static JsonObject Scopes() => new() { [OAuthScopes.DataRead] = Resources.OpenApi_ScopeRead, [OAuthScopes.DataWrite] = Resources.OpenApi_ScopeWrite };
        }

        async Task<ModuleMetadata?> FindAsync(string name)
        {
            if (!_modules.TryGetValue(name, out var module) || module is { Fields: null }) _modules[name] = module = await metadata.DescribeAsync(name);
            return module;
        }

        #region 名前

        /// <summary>スキーマの名前と operationId に使える文字 (英数字と _) に。違う名前が同じになることは無い。</summary>
        internal static string Ascii(string name)
        {
            var text = new StringBuilder();
            for (var i = 0; i < name.Length; i++)
            {
                var isEscape = name[i] == '_' && i + 1 < name.Length && name[i + 1] == 'x';
                if (!isEscape && (char.IsAsciiLetterOrDigit(name[i]) || name[i] == '_')) text.Append(name[i]);
                else text.Append("_x").Append(((int)name[i]).ToString("X4"));
            }
            return text.ToString();
        }

        static string Name(string module, string use) => Ascii(module) + "." + use;

        //モジュールのスキーマへの参照。まだ無ければ作る順番に入れる
        JsonObject Use(string module, string use)
        {
            var name = Name(module, use);
            if (_schemas.TryAdd(name, null)) _queue.Enqueue((module, use));
            return Ref(name);
        }

        static JsonObject Ref(string name) => new() { ["$ref"] = "#/components/schemas/" + name };

        string OperationId(string name)
        {
            var id = name;
            for (var i = 2; !_operationIds.Add(id); i++) id = name + "_" + i;
            return id;
        }

        #endregion

        #region 口

        void AddCommonPaths(bool canWrite)
        {
            Add("/me", "get", "currentUser", Resources.OpenApi_Me, false, Ok(Ref("api.Me")), errors: [403]);
            Add("/modules", "get", "moduleList", Resources.OpenApi_Modules, false, Ok(Ref("api.ModuleList")), errors: [403]);
            Add("/modules/{module}", "get", "moduleDescription", Resources.OpenApi_Module, false, Ok(Ref("api.Module")), [PathParameter("module", null, String())], errors: [403, 404]);
            Add("/openapi.json", "get", "openApiDocument", Resources.OpenApi_Document, false, Ok(new JsonObject { ["type"] = "object" }),
                [Csv("modules", Resources.OpenApi_DocumentModules)], errors: [403, 404]);
            if (canWrite) Add("/batch", "post", "batch", Resources.OpenApi_Batch, true, Ok(Ref("api.BatchResult")), body: Ref("api.Batch"), errors: [400, 403, 404, 405, 409, 413, 428]);
        }

        void AddModulePaths(ModuleMetadata module)
        {
            var id = Ascii(module.Name);
            var text = module.Title == null ? module.Name : $"{module.Title} ({module.Name})";
            var root = "/records/" + Uri.EscapeDataString(module.Name);
            var hasId = module.IdInput != IdInputs.None;
            var fields = module.Fields!;
            string Summary(string format) => string.Format(format, text);

            if (module.CanRead)
            {
                Add(root, "get", "list" + id, Summary(Resources.OpenApi_List), false, Ok(Use(module.Name, List)),
                    [
                        new JsonObject { ["name"] = "filter", ["in"] = "query", ["description"] = Resources.OpenApi_Filter, ["content"] = Json(Ref("api.Filters")) },
                        Csv("sort", Resources.OpenApi_Sort), Csv("fields", Resources.OpenApi_Fields),
                        Query("limit", string.Format(Resources.OpenApi_Limit, Math.Min(options.MaxLimit, module.MaxReadCount ?? int.MaxValue)), Limit(module)), Query("cursor", Resources.OpenApi_Cursor, String()),
                    ], errors: [400, 403, 404], tag: module.Name);
                Add(root + "/query", "post", "query" + id, Summary(Resources.OpenApi_Query), false, Ok(Use(module.Name, List)), body: Ref("api.Query"), errors: [400, 403, 404, 413], tag: module.Name);
                Add(root + "/aggregate", "post", "aggregate" + id, Summary(Resources.OpenApi_Aggregate), false, Ok(Ref("api.AggregateResult")), body: Ref("api.Aggregate"), errors: [400, 403, 404, 413], tag: module.Name);
                if (hasId) Add(root + "/{id}", "get", "get" + id, Summary(Resources.OpenApi_Get), false, Ok(Use(module.Name, Record), etag: module.Versioned), [Id(), Csv("fields", Resources.OpenApi_Fields)], errors: [400, 403, 404], tag: module.Name);
            }
            if (module.CanCreate)
            {
                var created = Ok(Ref("api.Saved"), etag: module.Versioned, description: Resources.OpenApi_Created);
                created["headers"] ??= new JsonObject();
                created["headers"]!["Location"] = new JsonObject { ["schema"] = String() };
                Add(root, "post", "create" + id, Summary(Resources.OpenApi_Create), true, created, body: Use(module.Name, Create), errors: [400, 403, 404, 409, 413], tag: module.Name, status: "201");
            }
            if (module.CanUpdate)
                Add(root + "/{id}", "patch", "update" + id, Summary(Resources.OpenApi_Update), true, Ok(Ref("api.Saved"), etag: module.Versioned), module.Versioned ? [Id(), IfMatch()] : [Id()],
                    Use(module.Name, Update), [400, 403, 404, 409, 413, .. module.Versioned ? [428] : System.Array.Empty<int>()], module.Name);
            if (module.CanDelete)
                Add(root + "/{id}", "delete", "delete" + id, Summary(Resources.OpenApi_Delete), true, new JsonObject { ["description"] = Resources.OpenApi_Deleted }, module.Versioned ? [Id(), IfMatch()] : [Id()],
                    errors: [403, 404, 409, .. module.Versioned ? [428] : System.Array.Empty<int>()], tag: module.Name, status: "204");

            var keys = fields.Where(IsKey).Select(e => e.Name).ToList();
            if (module.CanRead && module.CanCreate && module.CanUpdate && keys.Count > 0)
            {
                var key = new JsonObject { ["type"] = "string", ["enum"] = Array(keys) };
                Add(root + "/by/{field}/{value}", "put", "upsert" + id, Summary(Resources.OpenApi_Upsert), true, Ok(Ref("api.Saved"), etag: module.Versioned),
                    [PathParameter("field", Resources.OpenApi_KeyField, key), PathParameter("value", Resources.OpenApi_KeyValue, String()), .. module.Versioned ? [IfMatch()] : System.Array.Empty<JsonObject>()],
                    Use(module.Name, Upsert), [400, 403, 404, 409, 413, .. module.Versioned ? [428] : System.Array.Empty<int>()], module.Name);
                var responses = _paths[root + "/by/{field}/{value}"]!["put"]!["responses"]!;
                responses["201"] = Ok(Ref("api.Saved"), etag: module.Versioned, description: Resources.OpenApi_Created);
            }

            foreach (var field in fields.Where(e => e.File != null))
            {
                var path = "/files/" + Uri.EscapeDataString(field.Name);
                var name = field.Label == null ? field.Name : $"{field.Label} ({field.Name})";
                if (!field.ReadOnly && !field.File!.Content && (module.CanCreate || module.CanUpdate))
                {
                    Add(root + path, "post", "upload" + id + "_" + Ascii(field.Name), string.Format(Resources.OpenApi_Upload, text, name), true, Ok(Ref("api.UploadedFile")),
                        [Query("fileName", FileText(field.File), new JsonObject { ["type"] = "string", ["minLength"] = 1 }, required: true)], errors: [400, 403, 404, 413], tag: module.Name);
                    _paths[root + path]!["post"]!["requestBody"] = new JsonObject { ["required"] = true, ["content"] = new JsonObject { ["application/octet-stream"] = new JsonObject() } };
                }
                if (module.CanRead && hasId && field.Readable != false)
                {
                    Add(root + "/{id}" + path, "get", "download" + id + "_" + Ascii(field.Name), string.Format(Resources.OpenApi_Download, text, name), false,
                        new JsonObject { ["description"] = "OK", ["content"] = new JsonObject { ["application/octet-stream"] = new JsonObject() } }, [Id()], errors: [403, 404], tag: module.Name);
                }
            }
        }

        //upsert のキーにできる項目
        static bool IsKey(FieldMetadata field) => field is { Search: true, ReadOnly: false, Type: not FieldTypes.Object };

        void Add(string path, string method, string operationId, string summary, bool isWrite, JsonObject success, JsonObject[]? parameters = null, JsonObject? body = null,
            int[]? errors = null, string? tag = null, string status = "200")
        {
            var responses = new JsonObject { [status] = success };
            foreach (var error in (int[])[.. errors ?? [], 401, 429, 500]) responses[error.ToString()] = new JsonObject { ["$ref"] = "#/components/responses/" + ResponseName(error) };
            var operation = new JsonObject { ["operationId"] = OperationId(operationId), ["summary"] = summary };
            if (tag != null) operation["tags"] = new JsonArray(tag);
            if (parameters?.Length > 0) operation["parameters"] = new JsonArray(parameters);
            if (body != null) operation["requestBody"] = new JsonObject { ["required"] = true, ["content"] = Json(body) };
            operation["responses"] = responses;
            operation["security"] = new JsonArray(new JsonObject { ["oauth2"] = new JsonArray(isWrite ? OAuthScopes.DataWrite : OAuthScopes.DataRead) });
            if (_paths[path] is not JsonObject item) _paths[path] = item = [];
            item[method] = operation;
        }

        static JsonObject Ok(JsonObject schema, bool etag = false, string description = "OK")
        {
            var response = new JsonObject { ["description"] = description, ["content"] = Json(schema) };
            if (etag) response["headers"] = new JsonObject { ["ETag"] = new JsonObject { ["description"] = Resources.OpenApi_Version, ["schema"] = String() } };
            return response;
        }

        static JsonObject Json(JsonObject schema) => new() { ["application/json"] = new JsonObject { ["schema"] = schema } };

        static JsonObject Query(string name, string description, JsonObject schema, bool required = false)
        {
            var parameter = new JsonObject { ["name"] = name, ["in"] = "query", ["description"] = description, ["schema"] = schema };
            if (required) parameter["required"] = true;
            return parameter;
        }

        //「A,B」
        static JsonObject Csv(string name, string description) => new()
        {
            ["name"] = name, ["in"] = "query", ["description"] = description, ["style"] = "form", ["explode"] = false, ["schema"] = new JsonObject { ["type"] = "array", ["items"] = String() },
        };

        static JsonObject PathParameter(string name, string? description, JsonObject schema)
        {
            var parameter = new JsonObject { ["name"] = name, ["in"] = "path", ["required"] = true, ["schema"] = schema };
            if (description != null) parameter["description"] = description;
            return parameter;
        }

        static JsonObject Id() => PathParameter("id", null, String());

        static JsonObject IfMatch() => new() { ["name"] = "If-Match", ["in"] = "header", ["description"] = Resources.OpenApi_IfMatch, ["schema"] = String() };

        JsonObject Limit(ModuleMetadata module)
        {
            var max = Math.Min(options.MaxLimit, module.MaxReadCount ?? int.MaxValue);
            return new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["default"] = Math.Min(options.DefaultLimit, max) };
        }

        static readonly (int Status, string Name)[] ErrorResponses =
        [
            (400, "BadRequest"), (401, "Unauthorized"), (403, "Forbidden"), (404, "NotFound"), (405, "MethodNotAllowed"), (409, "Conflict"),
            (413, "TooLarge"), (428, "VersionRequired"), (429, "TooManyRequests"), (500, "ServerError"),
        ];

        static string ResponseName(int status) => ErrorResponses.First(e => e.Status == status).Name;

        static JsonObject Responses()
        {
            var responses = new JsonObject();
            foreach (var (status, name) in ErrorResponses)
            {
                var response = new JsonObject { ["description"] = Resources.ResourceManager.GetString("OpenApi_Error" + status) };
                if (status == 401) response["headers"] = new JsonObject { ["WWW-Authenticate"] = new JsonObject { ["schema"] = String() } };
                else response["content"] = new JsonObject { ["application/problem+json"] = new JsonObject { ["schema"] = Ref("api.Problem") } };
                if (status == 429) response["headers"] = new JsonObject { ["Retry-After"] = new JsonObject { ["description"] = Resources.OpenApi_RetryAfter, ["schema"] = new JsonObject { ["type"] = "integer" } } };
                responses[name] = response;
            }
            return responses;
        }

        #endregion

        #region モジュールのスキーマ

        async Task<JsonObject> BuildSchemaAsync(ModuleMetadata module, string use)
        {
            var hasId = module.IdInput != IdInputs.None;
            switch (use)
            {
                case List:
                    return Object(new() { ["records"] = ArrayOf(Use(module.Name, Record)), ["nextCursor"] = Nullable("string", Resources.OpenApi_NextCursor), ["totalCount"] = new JsonObject { ["type"] = "integer" } }, "records", "nextCursor", "totalCount");
                case Record or Row:
                {
                    var properties = new JsonObject();
                    if (use == Record) properties["module"] = Const(module.Name);
                    if (hasId) properties["id"] = String();
                    if (module.Versioned) properties["version"] = new JsonObject { ["type"] = "string", ["description"] = Resources.OpenApi_Version };
                    properties["fields"] = Use(module.Name, Fields);
                    if (module.Fields!.Any(e => e.List != null)) properties["incomplete"] = Incomplete();
                    return Object(properties, [.. use == Record ? ["module"] : System.Array.Empty<string>(), .. hasId ? ["id"] : System.Array.Empty<string>(), "fields"]);
                }
                case Fields:
                {
                    var properties = new JsonObject();
                    foreach (var field in module.Fields!.Where(e => e.Name != SystemFieldNames.Id && e.Readable != false)) properties[field.Name] = Read(field);
                    var schema = Object(properties);
                    schema["description"] = Resources.OpenApi_ReadFields;
                    return schema;
                }
                case NewFields:
                {
                    var properties = new JsonObject();
                    foreach (var field in module.Fields!.Where(e => !e.ReadOnly))
                        if (await WriteAsync(module, field, isNew: true) is { } schema) properties[field.Name] = schema;
                    return Closed(Object(properties));
                }
                case UpdateFields:
                {
                    //読んだレコードをそのまま送れるように、書けない項目も入れておく (今と同じ値なら通る)
                    var properties = new JsonObject();
                    foreach (var field in module.Fields!.Where(e => !e.ReadOnly || e.Name != SystemFieldNames.Id && e.Readable != false))
                    {
                        var isReadOnly = field.ReadOnly || field.CreateOnly;
                        var schema = isReadOnly ? field.Readable == false ? null : Read(field) : await WriteAsync(module, field, isNew: false);
                        if (schema == null || isReadOnly && field.Name == SystemFieldNames.Id) continue;
                        if (isReadOnly) schema["readOnly"] = true;
                        properties[field.Name] = schema;
                    }
                    var fields = Object(properties);
                    //読んだリンクの先の項目 (Customer.Name) も、同じ値なら通る
                    fields["patternProperties"] = new JsonObject { ["\\."] = new JsonObject() };
                    return Closed(fields);
                }
                case Create:
                    return Closed(Object(new() { ["module"] = Const(module.Name), ["fields"] = NewFieldsOf(module, []) }, "fields"));
                case Update or UpdateRow:
                {
                    var properties = new JsonObject { ["id"] = String() };
                    if (use == Update) properties["module"] = Const(module.Name);
                    if (module.Versioned) properties["version"] = use == Update ? Version() : Nullable("string", Resources.OpenApi_RowVersion);
                    properties["fields"] = Use(module.Name, UpdateFields);
                    properties["incomplete"] = Incomplete();
                    return Closed(Object(properties, use == Update ? "fields" : "id"));
                }
                default:
                {
                    var properties = new JsonObject { ["module"] = Const(module.Name), ["id"] = String() };
                    if (module.Versioned) properties["version"] = Version();
                    properties["fields"] = AnyOf(Use(module.Name, NewFields), Use(module.Name, UpdateFields));
                    properties["incomplete"] = Incomplete();
                    return Closed(Object(properties, "fields"));
                }
            }
        }

        //追加で書く fields。preset = 書かなければサーバーが入れる項目 (子の一覧の結び付きなど。値を複数持つ項目の一部なら「項目名.名前」)
        JsonObject NewFieldsOf(ModuleMetadata module, IReadOnlyCollection<string> preset)
        {
            var required = module.Fields!.Where(e => e is { Required: true, ReadOnly: false } && !IsPreset(e)).ToList();
            var fields = Use(module.Name, NewFields);
            if (required.Count == 0) return fields;
            var rule = new JsonObject { ["required"] = Array(required.Select(e => e.Name).ToList()) };
            //値を複数持つ項目は、必須の中の値まで (無ければ、どれか 1 つ)
            var members = required.Where(e => e.Members != null).ToList();
            if (members.Count > 0) rule["properties"] = new JsonObject(members.Select(e => KeyValuePair.Create<string, JsonNode?>(e.Name, e.Members!.Any(m => m.Required)
                ? new JsonObject { ["required"] = Array(e.Members!.Where(m => m.Required).Select(m => m.Name).ToList()) } : new JsonObject { ["minProperties"] = 1 })));
            return new JsonObject { ["allOf"] = new JsonArray(fields, rule) };

            //必須の中の値があればそれが、無ければ (どれか 1 つが要る項目) 中の値のどれかが、サーバーで入るか
            bool IsPreset(FieldMetadata field) => preset.Contains(field.Name)
                || field.Members is { } members && (members.Any(e => e.Required) ? members.Where(e => e.Required) : members).Any(e => preset.Contains(field.Name + "." + e.Name));
        }

        async Task<JsonObject> NewRowAsync(string name, IReadOnlyCollection<string> preset)
        {
            var module = (await FindAsync(name))!;
            var fields = NewFieldsOf(module, preset);
            return Closed(Object(new() { ["fields"] = fields }, fields.ContainsKey("allOf") ? ["fields"] : []));
        }

        //読む値
        JsonObject Read(FieldMetadata field)
        {
            var schema = field.Type switch
            {
                FieldTypes.List when field.List!.Fields != null => ArrayOf(OwnedRow(field.List.Fields, isRead: true)),
                FieldTypes.List => ArrayOf(Use(field.List!.Module!, Row)),
                FieldTypes.Module => AnyOf(Use(field.Module!, Row), Null()),
                FieldTypes.File => AnyOf(Ref("api.File"), Null()),
                //キーに合わない内容・JSON でない文字が入っていることもある
                FieldTypes.Json => [],
                FieldTypes.Object => Members(field, isRequired: false, needsRequired: false, isRead: true),
                _ => Value(field, isRequired: false, isRead: true),
            };
            return Describe(schema, field, isRead: true);
        }

        //書く値。追加で書ける形が無いもの (行を追加できない一覧など) は null
        async Task<JsonObject?> WriteAsync(ModuleMetadata owner, FieldMetadata field, bool isNew)
        {
            JsonObject schema;
            switch (field.Type)
            {
                case FieldTypes.List when field.List!.Fields != null:
                    schema = ArrayOf(OwnedRow(field.List.Fields, isRead: false));
                    break;
                case FieldTypes.List:
                {
                    var list = field.List!;
                    var rows = new List<JsonObject>();
                    if (list.CanCreate) rows.Add(await NewRowAsync(list.Module!, list.PresetFields ?? []));
                    //変えない行も、そのまま送ってよい
                    if (!isNew) rows.Add(Use(list.Module!, UpdateRow));
                    if (!isNew && list.CanDelete) rows.Add(Ref("api.DeleteRow"));
                    if (rows.Count == 0) return null;
                    schema = ArrayOf(AnyOf([.. rows]));
                    break;
                }
                case FieldTypes.Module:
                {
                    var module = (await FindAsync(field.Module!))!;
                    var rows = new List<JsonObject>();
                    if (module.CanCreate) rows.Add(await NewRowAsync(module.Name, []));
                    if (!isNew) rows.Add(EmbeddedUpdate(module));
                    if (rows.Count == 0) return null;
                    schema = AnyOf([.. rows, Null()]);
                    break;
                }
                case FieldTypes.File:
                {
                    var file = Ref(field.File!.Content ? "api.FileContent" : "api.FileToken");
                    var forms = new List<JsonObject> { file };
                    //読んだ値の送り返しは変更なし
                    if (!isNew) forms.Add(Ref("api.File"));
                    if (!field.Required) forms.Add(Null());
                    schema = AnyOf([.. forms]);
                    break;
                }
                case FieldTypes.Json:
                    schema = await JsonFieldAsync(owner, field, isNew);
                    break;
                case FieldTypes.Object:
                    schema = Members(field, field.Required, needsRequired: false, isRead: false);
                    break;
                default:
                    //空のパスワードは保存しない
                    schema = Value(field, field.Required || field.Type == FieldTypes.Password);
                    AddLimits(schema, field);
                    break;
            }
            return Describe(schema, field, isRead: false);
        }

        //埋め込みの更新は、行の id を省ける
        JsonObject EmbeddedUpdate(ModuleMetadata module)
        {
            var properties = new JsonObject { ["id"] = String() };
            if (module.Versioned) properties["version"] = Nullable("string", Resources.OpenApi_RowVersion);
            properties["fields"] = Use(module.Name, UpdateFields);
            properties["incomplete"] = Incomplete();
            return Closed(Object(properties));
        }

        //JSON の項目。書いたキーは、同じ値を持つ項目に入る
        async Task<JsonObject> JsonFieldAsync(ModuleMetadata owner, FieldMetadata json, bool isNew)
        {
            if (json.Keys == null) return [];
            var properties = new JsonObject();
            foreach (var key in json.Keys)
            {
                //値を複数持つ項目の中の値 (項目名.名前)
                if (owner.Fields!.FirstOrDefault(e => e.Members != null && key.Field.StartsWith(e.Name + ".", StringComparison.Ordinal)) is { } multiple)
                {
                    if (!multiple.ReadOnly && multiple.Members!.FirstOrDefault(e => multiple.Name + "." + e.Name == key.Field) is { } member) properties[key.Key] = Content(member, isRead: false);
                    continue;
                }
                if (owner.Fields!.FirstOrDefault(e => e.Name == key.Field) is { ReadOnly: false } field && await WriteAsync(owner, field, isNew) is { } value) properties[key.Key] = value;
            }
            var schema = Object(properties);
            schema["type"] = new JsonArray("object", "null");
            return schema;
        }

        //値を複数持つ項目
        JsonObject Members(FieldMetadata field, bool isRequired, bool needsRequired, bool isRead)
        {
            var properties = new JsonObject();
            foreach (var member in field.Members!) properties[member.Name] = Content(member, isRead);
            var schema = Object(properties, [.. needsRequired ? field.Members!.Where(e => e.Required).Select(e => e.Name) : []]);
            if (!isRequired) schema["type"] = new JsonArray("object", "null");
            else if (needsRequired && field.Members!.All(e => !e.Required)) schema["minProperties"] = 1;
            return isRead ? schema : Closed(schema);
        }

        JsonObject Content(FieldMetadata member, bool isRead)
        {
            var schema = Value(member, !isRead && member.Required, isRead);
            if (!isRead) AddLimits(schema, member);
            return Describe(schema, member, isRead);
        }

        //列に JSON で持つ一覧の行
        JsonObject OwnedRow(List<FieldMetadata> fields, bool isRead)
        {
            var properties = new JsonObject();
            var required = new List<string>();
            foreach (var field in fields)
            {
                JsonObject schema;
                if (isRead) schema = Read(field);
                else if (field.Type == FieldTypes.Json) schema = Describe(new JsonObject { ["type"] = new JsonArray("object", "null") }, field, isRead: false);
                else
                {
                    if (field.Type == FieldTypes.Object) schema = Members(field, field.Required, needsRequired: true, isRead: false);
                    else AddLimits(schema = Value(field, field.Required), field);
                    schema = Describe(schema, field, isRead: false);
                    if (field.Required) required.Add(field.Name);
                }
                properties[field.Name] = schema;
            }
            var values = Object(properties, [.. isRead || fields.Any(e => e.Type == FieldTypes.Json) ? [] : required]);
            var row = Object(new() { ["id"] = String(), ["fields"] = isRead ? values : Closed(values) }, "fields");
            return isRead ? row : Closed(row);
        }

        static JsonObject Value(FieldMetadata field, bool isRequired, bool isRead = false)
        {
            var type = field.Type switch { FieldTypes.Number when !isRead && field.Decimals == 0 => "integer", FieldTypes.Number => "number", FieldTypes.Boolean => "boolean", _ => "string" };
            var schema = new JsonObject { ["type"] = isRequired ? type : new JsonArray(type, "null") };
            switch (field.Type)
            {
                case FieldTypes.Date: schema["format"] = "date"; break;
                case FieldTypes.DateTimeOffset: schema["format"] = "date-time"; break;
                case FieldTypes.DateTime when field.Utc: schema["format"] = "date-time"; break;
                case FieldTypes.DateTime: schema["pattern"] = DateTimePattern; break;
                case FieldTypes.Time: schema["pattern"] = TimePattern; break;
                case FieldTypes.Password: schema["format"] = "password"; break;
                case FieldTypes.Html: schema["contentMediaType"] = "text/html"; break;
                case FieldTypes.Markdown: schema["contentMediaType"] = "text/markdown"; break;
            }
            return schema;
        }

        static void AddLimits(JsonObject schema, FieldMetadata field)
        {
            if (field.MaxLength is { } length) schema["maxLength"] = length;
            if (field.Candidates == null && schema["type"]?.GetValueKind() == System.Text.Json.JsonValueKind.String && (string?)schema["type"] == "string") schema["minLength"] = 1;
            if (field.Min is { } min) schema["minimum"] = min;
            if (field.Max is { } max) schema["maximum"] = max;
            if (field.Candidates is { } candidates)
            {
                var values = Array(candidates.Select(e => e.Value));
                if (!field.Required) values.Add(null);
                schema["enum"] = values;
            }
        }

        JsonObject Describe(JsonObject schema, FieldMetadata field, bool isRead)
        {
            var texts = new List<string>();
            if (field.Candidates is { } candidates && candidates.Any(e => e.Text != e.Value)) texts.Add(string.Join(", ", candidates.Select(e => e.Text == e.Value ? e.Value : $"{e.Value} = {e.Text}")));
            if (field.Link is { } link) texts.Add(link.ValueField == null ? string.Format(Resources.OpenApi_LinkModule, link.Module) : string.Format(Resources.OpenApi_Link, link.Module, link.ValueField));
            if (field is { Type: FieldTypes.Time, Utc: true }) texts.Add("UTC");
            if (!isRead)
            {
                if (field.Type == FieldTypes.DateTime && !field.Utc) texts.Add(Resources.OpenApi_LocalTime);
                //multipleOf では書かない (浮動小数で計算する検査が、正しい値を断る)
                if (field.Decimals is > 0 and var decimals) texts.Add(string.Format(Resources.OpenApi_Decimals, decimals));
                if (field.CreateOnly) texts.Add(Resources.OpenApi_CreateOnly);
                if (field.File is { } file) texts.Add(FileText(file));
                if (field.Type == FieldTypes.Json) texts.Add(Resources.OpenApi_Json);
                if (field.Type == FieldTypes.Object) texts.Add(Resources.OpenApi_Members);
                if (field.List is { } list) texts.Add(list.WholeReplace ? Resources.OpenApi_WholeReplace : Resources.OpenApi_Rows);
            }
            if (field.Conditional) texts.Add(Resources.OpenApi_Conditional);
            if (field.Label != null) schema["title"] = field.Label;
            if (texts.Count > 0) schema["description"] = string.Join(" / ", texts);
            return schema;
        }

        static string FileText(FileMetadata file)
            => string.Format(file.Extensions == null ? Resources.OpenApi_FileSize : Resources.OpenApi_FileSizeAndExtensions, file.MaxSize, string.Join(", ", file.Extensions ?? []));

        static JsonObject String() => new() { ["type"] = "string" };
        static JsonObject Null() => new() { ["type"] = "null" };
        static JsonObject Nullable(string type, string description) => new() { ["type"] = new JsonArray(type, "null"), ["description"] = description };
        static JsonObject Const(string value) => new() { ["type"] = "string", ["const"] = value };
        static JsonObject Version() => Nullable("string", Resources.OpenApi_IfMatch);
        static JsonObject Incomplete() => new() { ["type"] = "array", ["items"] = String(), ["description"] = Resources.OpenApi_Incomplete };
        static JsonObject ArrayOf(JsonObject items) => new() { ["type"] = "array", ["items"] = items };
        static JsonObject AnyOf(params JsonObject[] schemas) => new() { ["anyOf"] = new JsonArray(schemas) };
        static JsonArray Array(IEnumerable<string> values) => new(values.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray());

        static JsonObject Object(JsonObject properties, params string[] required)
        {
            var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
            if (required.Length > 0) schema["required"] = Array(required);
            return schema;
        }

        static JsonObject Closed(JsonObject schema)
        {
            schema["additionalProperties"] = false;
            return schema;
        }

        #endregion

        #region どのモジュールでも同じスキーマ

        IEnumerable<KeyValuePair<string, JsonNode?>> CommonSchemas()
        {
            var schemas = JsonNode.Parse(Common)!.AsObject();
            AddRules(schemas);
            foreach (var name in schemas.Select(e => e.Key).ToList())
            {
                var schema = schemas[name];
                schemas.Remove(name);
                yield return KeyValuePair.Create(name, schema);
            }
        }

        //条件・並び・集計・まとめて書く操作の書き方 (この文書だけで書けるように)
        void AddRules(JsonObject schemas)
        {
            schemas["api.Filter"]!["description"] = Resources.OpenApi_FilterRules;
            Add("api.Filter", ("field", Resources.OpenApi_FilterField), ("comparison", Resources.OpenApi_FilterComparison), ("value", Resources.OpenApi_FilterValue), ("otherField", Resources.OpenApi_FilterOtherField), ("not", Resources.OpenApi_FilterNot));
            Add("api.Query", ("filter", Resources.OpenApi_Filter), ("sort", Resources.OpenApi_SortRules), ("fields", Resources.OpenApi_Fields), ("limit", string.Format(Resources.OpenApi_Limit, options.MaxLimit)), ("cursor", Resources.OpenApi_Cursor));
            Add("api.Aggregate", ("filter", Resources.OpenApi_Filter), ("utcOffsetMinutes", Resources.OpenApi_UtcOffsetMinutes), ("withinGroupsOf", Resources.OpenApi_WithinGroupsOf));
            Add("api.AggregateGroupBy", ("field", Resources.OpenApi_GroupByField), ("dateUnit", Resources.OpenApi_DateUnit), ("fiscalYearStartMonth", Resources.OpenApi_FiscalYearStartMonth));
            Add("api.AggregateMeasures", ("function", Resources.OpenApi_MeasureFunction));
            Add("api.AggregateHaving", ("measureIndex", Resources.OpenApi_MeasureIndex));
            Add("api.AggregateSort", ("index", Resources.OpenApi_SortIndex));
            Add("api.Field", ("search", Resources.OpenApi_FieldSearch));
            schemas["api.Field"]!["properties"]!["list"]!["properties"]!["presetFields"]!["description"] = Resources.OpenApi_PresetFields;
            Add("api.DeleteRow", ("version", Resources.OpenApi_DeleteRowVersion));
            var operations = schemas["api.Batch"]!["properties"]!["operations"]!;
            operations["description"] = Resources.OpenApi_Operations;
            foreach (var (property, text) in new[] { ("id", Resources.OpenApi_OperationId), ("key", Resources.OpenApi_OperationKey), ("version", Resources.OpenApi_OperationVersion), ("ref", Resources.OpenApi_OperationRef), ("fields", Resources.OpenApi_OperationFields) })
                operations["items"]!["properties"]![property]!["description"] = text;

            void Add(string name, params (string Property, string Text)[] texts)
            {
                var properties = (schemas[name]!["properties"] ?? schemas[name]!["items"]!["properties"])!;
                foreach (var (property, text) in texts) properties[property]!["description"] = text;
            }
        }

        const string Common = """
            {
              "api.Problem": {
                "type": "object", "required": ["title", "status", "code"],
                "properties": {
                  "type": { "type": "string" }, "title": { "type": "string" }, "status": { "type": "integer" }, "detail": { "type": "string" },
                  "code": { "type": "string" }, "requestId": { "type": "string" }, "operation": { "type": "integer" },
                  "errors": { "type": "array", "items": { "$ref": "#/components/schemas/api.Error" } },
                  "unreverted": { "type": "array", "items": { "type": "object", "properties": { "module": { "type": "string" }, "id": { "type": "string" }, "kind": { "type": "string" } } } }
                }
              },
              "api.Error": {
                "type": "object", "required": ["path", "code", "message"],
                "properties": { "path": { "type": "string" }, "code": { "type": "string" }, "message": { "type": "string" } }
              },
              "api.Saved": { "type": "object", "required": ["id"], "properties": { "id": { "type": "string" }, "version": { "type": "string" } } },
              "api.File": { "type": "object", "properties": { "fileName": { "type": ["string", "null"] }, "fileSize": { "type": ["number", "null"] } }, "required": ["fileName"], "additionalProperties": false },
              "api.FileToken": { "type": "object", "properties": { "fileToken": { "type": "string" } }, "required": ["fileToken"] },
              "api.FileContent": { "type": "object", "properties": { "fileName": { "type": "string", "minLength": 1 }, "content": { "type": "string", "contentEncoding": "base64" } }, "required": ["fileName", "content"] },
              "api.UploadedFile": { "type": "object", "properties": { "fileToken": { "type": "string" }, "fileName": { "type": "string" }, "fileSize": { "type": "integer" } }, "required": ["fileToken", "fileName", "fileSize"] },
              "api.DeleteRow": { "type": "object", "properties": { "id": { "type": "string" }, "version": { "type": ["string", "null"] }, "delete": { "const": true } }, "required": ["id", "delete"], "additionalProperties": false },
              "api.Filters": { "anyOf": [ { "$ref": "#/components/schemas/api.Filter" }, { "type": "array", "items": { "$ref": "#/components/schemas/api.Filter" } } ] },
              "api.Filter": {
                "type": "object", "additionalProperties": false,
                "properties": {
                  "field": { "type": "string" },
                  "comparison": { "enum": ["equal", "notEqual", "lessThan", "lessThanOrEqual", "greaterThan", "greaterThanOrEqual", "like", "in", "notIn", "containsAll", "exists", "notExists", "similar"], "default": "equal" },
                  "value": {},
                  "otherField": { "type": "string" },
                  "and": { "type": "array", "items": { "$ref": "#/components/schemas/api.Filter" } },
                  "or": { "type": "array", "items": { "$ref": "#/components/schemas/api.Filter" } },
                  "not": { "type": "boolean" }
                },
                "examples": [
                  { "field": "Status", "comparison": "in", "value": ["10", "20"] },
                  { "and": [ { "field": "OrderedOn", "comparison": "greaterThanOrEqual", "value": "2026-04-01" }, { "or": [ { "field": "Status", "comparison": "notEqual", "value": "20" }, { "field": "Status", "value": null } ] } ] },
                  { "field": "Customer.Name", "comparison": "like", "value": "Blue" },
                  { "field": "Items.Product", "value": "Desk", "not": true },
                  { "field": "Items", "comparison": "exists" },
                  { "field": "ShippedOn", "comparison": "greaterThan", "otherField": "DueDate" },
                  { "field": "Items.DeliveredOn", "comparison": "greaterThan", "otherField": "DueDate" }
                ]
              },
              "api.Query": {
                "type": "object", "additionalProperties": false,
                "properties": {
                  "filter": { "$ref": "#/components/schemas/api.Filters" },
                  "sort": { "type": "array", "items": { "type": "string" } }, "fields": { "type": "array", "items": { "type": "string" } },
                  "limit": { "type": "integer", "minimum": 1 }, "cursor": { "type": ["string", "null"] }
                },
                "examples": [ { "filter": { "field": "Amount", "comparison": "greaterThanOrEqual", "value": 1000 }, "sort": ["-OrderedOn", "Customer.Name"], "fields": ["Amount", "Customer.Name", "Items.Product"], "limit": 200 } ]
              },
              "api.Aggregate": {
                "type": "object", "additionalProperties": false, "required": ["measures"],
                "properties": {
                  "filter": { "$ref": "#/components/schemas/api.Filters" },
                  "groupBy": { "$ref": "#/components/schemas/api.AggregateGroupBy" },
                  "measures": { "$ref": "#/components/schemas/api.AggregateMeasures" },
                  "having": { "$ref": "#/components/schemas/api.AggregateHaving" },
                  "sort": { "$ref": "#/components/schemas/api.AggregateSort" },
                  "limit": { "type": "integer", "minimum": 1 },
                  "utcOffsetMinutes": { "type": "integer" },
                  "withinGroupsOf": { "anyOf": [ { "$ref": "#/components/schemas/api.GroupSelection" }, { "type": "null" } ] }
                },
                "examples": [ {
                  "filter": { "field": "Status", "value": "20" },
                  "groupBy": [ { "field": "Customer" }, { "field": "OrderedOn", "dateUnit": "month" } ],
                  "measures": [ { "function": "count" }, { "function": "sum", "field": "Amount" } ],
                  "having": [ { "measureIndex": 1, "comparison": "greaterThan", "value": 10000 } ],
                  "sort": [ { "target": "measure", "index": 1, "descending": true } ],
                  "withinGroupsOf": { "groupBy": [ { "field": "Customer" } ], "measures": [ { "function": "sum", "field": "Amount" } ], "sort": [ { "target": "measure", "index": 0, "descending": true } ], "limit": 10 }
                } ]
              },
              "api.GroupSelection": {
                "type": "object", "additionalProperties": false, "required": ["groupBy", "measures"],
                "properties": {
                  "filter": { "$ref": "#/components/schemas/api.Filters" },
                  "groupBy": { "$ref": "#/components/schemas/api.AggregateGroupBy" },
                  "measures": { "$ref": "#/components/schemas/api.AggregateMeasures" },
                  "having": { "$ref": "#/components/schemas/api.AggregateHaving" },
                  "sort": { "$ref": "#/components/schemas/api.AggregateSort" },
                  "limit": { "type": "integer", "minimum": 1 }
                }
              },
              "api.AggregateGroupBy": { "type": "array", "items": {
                "type": "object", "required": ["field"], "additionalProperties": false,
                "properties": { "field": { "type": "string" }, "dateUnit": { "enum": ["year", "quarter", "month", "week", "day", "hour"] }, "fiscalYearStartMonth": { "type": "integer", "minimum": 1, "maximum": 12 } }
              } },
              "api.AggregateMeasures": { "type": "array", "minItems": 1, "items": {
                "type": "object", "required": ["function"], "additionalProperties": false,
                "properties": { "function": { "enum": ["count", "countDistinct", "sum", "avg", "min", "max"] }, "field": { "type": "string" } }
              } },
              "api.AggregateHaving": { "type": "array", "items": {
                "type": "object", "required": ["measureIndex", "comparison", "value"], "additionalProperties": false,
                "properties": { "measureIndex": { "type": "integer", "minimum": 0 }, "comparison": { "enum": ["equal", "notEqual", "lessThan", "lessThanOrEqual", "greaterThan", "greaterThanOrEqual"] }, "value": { "type": "number" } }
              } },
              "api.AggregateSort": { "type": "array", "items": {
                "type": "object", "required": ["target", "index"], "additionalProperties": false,
                "properties": { "target": { "enum": ["group", "measure"] }, "index": { "type": "integer", "minimum": 0 }, "descending": { "type": "boolean" } }
              } },
              "api.AggregateResult": {
                "type": "object", "required": ["groups", "totalCount", "groupCount", "limited"],
                "properties": {
                  "groups": { "type": "array", "items": {
                    "type": "object", "required": ["key", "values"],
                    "properties": { "key": { "type": "object" }, "text": { "type": "object", "additionalProperties": { "type": "string" } }, "values": { "type": "object" } }
                  } },
                  "totalCount": { "type": "integer" }, "groupCount": { "type": "integer" }, "limited": { "type": "boolean" }
                }
              },
              "api.Batch": {
                "type": "object", "required": ["operations"], "additionalProperties": false,
                "properties": { "operations": { "type": "array", "minItems": 1, "items": {
                  "type": "object", "required": ["method", "module"], "additionalProperties": false,
                  "properties": {
                    "method": { "enum": ["create", "update", "upsert", "delete"] },
                    "module": { "type": "string" },
                    "id": { "anyOf": [ { "type": "string" }, { "$ref": "#/components/schemas/api.Ref" } ] },
                    "key": { "type": "object", "required": ["field", "value"], "properties": { "field": { "type": "string" }, "value": {} } },
                    "version": { "type": ["string", "null"] },
                    "ref": { "type": "string" },
                    "fields": { "type": "object" }
                  }
                } } },
                "examples": [ { "operations": [
                  { "method": "create", "module": "Customer", "ref": "c", "fields": { "Name": "Blue Sky" } },
                  { "method": "create", "module": "Order", "fields": { "Amount": 1000, "Customer": { "ref": "c" } } },
                  { "method": "update", "module": "Order", "id": "8", "version": "*", "fields": { "Amount": 1500 } }
                ] } ]
              },
              "api.Ref": { "type": "object", "required": ["ref"], "properties": { "ref": { "type": "string" } } },
              "api.BatchResult": {
                "type": "object", "required": ["results"],
                "properties": { "results": { "type": "array", "items": {
                  "type": "object", "required": ["id", "status"],
                  "properties": { "id": { "type": "string" }, "version": { "type": "string" }, "status": { "enum": ["created", "updated", "deleted"] } }
                } } }
              },
              "api.Me": {
                "type": "object", "required": ["user", "scopes", "timeZone", "utcOffset", "apiVersion"],
                "properties": {
                  "user": { "type": "object", "required": ["id", "name"], "properties": { "id": { "type": "string" }, "name": { "type": "string" } } },
                  "client": { "type": ["string", "null"] }, "scopes": { "type": "array", "items": { "type": "string" } },
                  "app": { "type": ["string", "null"] }, "timeZone": { "type": "string" }, "utcOffset": { "type": "string" }, "apiVersion": { "type": "string" }
                }
              },
              "api.ModuleList": { "type": "object", "required": ["modules"], "properties": { "modules": { "type": "array", "items": { "$ref": "#/components/schemas/api.Module" } } } },
              "api.Module": {
                "type": "object", "required": ["name", "canRead", "canCreate", "canUpdate", "canDelete", "idInput", "versioned"],
                "properties": {
                  "name": { "type": "string" }, "title": { "type": "string" },
                  "url": { "type": "object", "properties": { "list": { "type": "string" }, "detail": { "type": "string" } } },
                  "canRead": { "type": "boolean" }, "canCreate": { "type": "boolean" }, "canUpdate": { "type": "boolean" }, "canDelete": { "type": "boolean" },
                  "conditional": { "type": "boolean" },
                  "idInput": { "enum": ["auto", "manual", "composite", "none"] }, "idFields": { "type": "array", "items": { "type": "string" } },
                  "versioned": { "type": "boolean" }, "maxReadCount": { "type": "integer" },
                  "fields": { "type": "array", "items": { "$ref": "#/components/schemas/api.Field" } }
                }
              },
              "api.Field": {
                "type": "object", "required": ["name", "type"],
                "properties": {
                  "name": { "type": "string" }, "label": { "type": "string" }, "type": { "type": "string" },
                  "required": { "type": "boolean" }, "readOnly": { "type": "boolean" }, "createOnly": { "type": "boolean" }, "readable": { "type": "boolean" }, "conditional": { "type": "boolean" }, "search": { "type": "boolean" },
                  "maxLength": { "type": "integer" }, "multiline": { "type": "boolean" }, "min": { "type": "number" }, "max": { "type": "number" }, "decimals": { "type": "integer" }, "utc": { "type": "boolean" },
                  "candidates": { "type": "array", "items": { "type": "object", "required": ["value", "text"], "properties": { "value": { "type": "string" }, "text": { "type": "string" } } } },
                  "link": { "type": "object", "required": ["module"], "properties": { "module": { "type": "string" }, "valueField": { "type": "string" }, "displayField": { "type": "string" } } },
                  "list": { "type": "object", "required": ["canCreate", "canUpdate", "canDelete"], "properties": {
                    "module": { "type": "string" }, "canCreate": { "type": "boolean" }, "canUpdate": { "type": "boolean" }, "canDelete": { "type": "boolean" }, "wholeReplace": { "type": "boolean" },
                    "presetFields": { "type": "array", "items": { "type": "string" } }, "fields": { "type": "array", "items": { "$ref": "#/components/schemas/api.Field" } }
                  } },
                  "module": { "type": "string" },
                  "file": { "type": "object", "required": ["maxSize", "content"], "properties": { "maxSize": { "type": "integer" }, "extensions": { "type": "array", "items": { "type": "string" } }, "content": { "type": "boolean" } } },
                  "keys": { "type": "array", "items": { "type": "object", "required": ["key", "field"], "properties": { "key": { "type": "string" }, "field": { "type": "string" } } } },
                  "members": { "type": "array", "items": { "$ref": "#/components/schemas/api.Field" } }
                }
              }
            }
            """;

        #endregion
    }
}
