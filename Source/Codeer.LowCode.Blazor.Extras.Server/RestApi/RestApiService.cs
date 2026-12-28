using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataLogic;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Data.Common;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>
    /// レコード API。アプリのレコードを、ログインした人の権限で読み書きする REST の口の中身 (docs/RestApi.md)。
    /// ルート・認証・監査の分類はホストの Controller が持ち、各アクションはここのメソッドを 1 つ呼んで結果をそのまま返す。
    /// 本文・状態コード・ヘッダーは、エラー (application/problem+json) を含めて全部ここで決める。例外は投げない。
    /// <para>1 リクエストに 1 つ作る (moduleDataIO はそのリクエストのユーザーの権限を持つもの)。</para>
    /// <para>
    /// 続きの位置 (cursor) と添付の札 (fileToken) の保護に <c>AddDataProtection</c> を使う。
    /// </para>
    /// </summary>
    public sealed class RestApiService
    {
        readonly ModuleDataIO _io;
        readonly TemporaryFileManager _temporaryFiles;
        readonly DesignData _design;
        readonly RestApiOptions _options;
        readonly ILogger? _logger;
        readonly RecordReader _reader;
        readonly IPageLinkUrlResolver? _pageLinkUrlResolver;

        /// <param name="moduleDataIO">現在のユーザーの権限を持つ ModuleDataIO</param>
        /// <param name="temporaryFileManager">添付の置き場所</param>
        /// <param name="design">デザイン定義</param>
        /// <param name="options">上限など</param>
        /// <param name="logger">サーバーの失敗 (500) の原文の出力先。応答の requestId と一緒に書く</param>
        /// <param name="pageLinkUrlResolver">
        /// ページのリンク先を決めるホストの実装 (画面へデザインを送るときと同じもの)。モジュールの呼び名と URL を、現在のユーザーの画面と同じにする。null なら設計のまま
        /// </param>
        public RestApiService(ModuleDataIO moduleDataIO, TemporaryFileManager temporaryFileManager, DesignData design, RestApiOptions options, ILogger<RestApiService>? logger = null,
            IPageLinkUrlResolver? pageLinkUrlResolver = null)
        {
            _io = moduleDataIO;
            _temporaryFiles = temporaryFileManager;
            _design = design;
            _options = options;
            _logger = logger;
            _pageLinkUrlResolver = pageLinkUrlResolver;
            _reader = new RecordReader(moduleDataIO, design, options.MaxChildRecords, options.MaxTotalChildRecords);
        }

        /// <summary>GET me: 現在のユーザー・つないだクライアント・使えるスコープ。</summary>
        public Task<IActionResult> GetMeAsync(HttpContext http) => RunAsync(http, async () =>
        {
            await _io.AuthorizationChecker.CheckAppAccessAsync();
            var id = LoginPrincipal.GetUserId(http.User);
            var name = LoginPrincipal.GetDisplayName(http.User);
            return Metadata(new
            {
                user = new { id, name = string.IsNullOrEmpty(name) ? id : name },
                client = OAuthServer.GetClient(http.User),
                scopes = new[] { OAuthScopes.DataRead, OAuthScopes.DataWrite }.Where(e => OAuthServer.HasScope(http.User, e)),
                app = _options.ApplicationName,
                timeZone = ServerTimeZone.Name,
                utcOffset = ServerTimeZone.Offset,
                apiVersion = OpenApiBuilder.ApiVersion,
            });
        });

        /// <summary>GET modules: 現在のユーザーが使えるモジュールの一覧 (項目は除く)。</summary>
        public Task<IActionResult> GetModulesAsync(HttpContext http)
            => RunAsync(http, async () => Metadata(new { modules = await (await OpenMetadataAsync()).ListAsync() }));

        /// <summary>GET modules/{module}: モジュールの説明 (項目の型・必須・候補など)。</summary>
        public Task<IActionResult> GetModuleAsync(HttpContext http, string module) => RunAsync(http, async () =>
        {
            AuditContext.Current?.AddTarget(module, null, "Read");
            return Metadata(await (await OpenMetadataAsync()).DescribeAsync(module) ?? throw RecordException.ModuleNotFound(module));
        });

        /// <summary>GET openapi.json: OpenAPI 3.1 の文書。クエリ文字列の modules で絞る (省くと使えるモジュールの全部)。</summary>
        public Task<IActionResult> GetOpenApiAsync(HttpContext http) => RunAsync(http, async () =>
        {
            var metadata = await OpenMetadataAsync();
            var names = RecordRequests.Split(string.Join(",", http.Request.Query["modules"].AsEnumerable())).Distinct().ToList();
            var modules = new List<ModuleMetadata>();
            foreach (var name in names.Count > 0 ? names : _design.Modules.GetModuleNames().ToList())
            {
                if (await metadata.DescribeAsync(name) is { } module) modules.Add(module);
                else if (names.Count > 0) throw RecordException.ModuleNotFound(name);
            }
            var path = http.Request.Path.Value ?? string.Empty;
            return Metadata(await new OpenApiBuilder(metadata, _options).BuildAsync(modules, OAuthServer.AppUrl(http.Request, path[..Math.Max(0, path.LastIndexOf('/'))].TrimStart('/')),
                OAuthServer.AppUrl(http.Request, OAuthServer.AuthorizationPath), OAuthServer.AppUrl(http.Request, OAuthServer.TokenPath)));
        });

        static RestApiResult Metadata(object body) => new(StatusCodes.Status200OK, body, isMetadata: true);

        async Task<AppMetadataBuilder> OpenMetadataAsync()
        {
            await _io.AuthorizationChecker.CheckAppAccessAsync();
            var pageFrames = _pageLinkUrlResolver == null ? _design.PageFrames : _design.ResolvePageFrames(_pageLinkUrlResolver, await _io.AuthorizationChecker.GetCurrentUserAsync()).ToPageFrameDesigns();
            return new AppMetadataBuilder(_design, pageFrames, new MetadataAccess(_io.AuthorizationChecker), includesScreens: false);
        }

        /// <summary>GET records/{module}: 一覧。クエリ文字列の filter・sort・fields・limit・cursor。</summary>
        public Task<IActionResult> GetRecordsAsync(HttpContext http, string module)
            => RunAsync(http, () => ReadListAsync(http, module, RecordRequests.ParseQuery(name => http.Request.Query[name].FirstOrDefault())));

        /// <summary>POST records/{module}/query: 一覧。指定は本文に書く。</summary>
        public Task<IActionResult> QueryRecordsAsync(HttpContext http, string module)
            => RunAsync(http, async () => await ReadListAsync(http, module, RecordRequests.ParseQuery(await ReadBodyAsync(http))));

        /// <summary>POST records/{module}/aggregate: 集計。</summary>
        public Task<IActionResult> AggregateAsync(HttpContext http, string module) => RunAsync(http, async () =>
        {
            var design = await _reader.OpenModuleAsync(module);
            var request = RecordRequests.Deserialize<RecordRequests.Aggregate>(await ReadBodyAsync(http), string.Empty);
            if (request.Limit is <= 0) throw RecordException.Invalid("limit", RecordErrorCodes.InvalidQuery, Resources.RestApi_InvalidValue);
            var builder = new RecordQueryBuilder(_design, design, strict: true, _options.MaxFilterConditions, _options.MaxFilterValues);
            var condition = builder.BuildAggregateCondition(RecordRequests.ParseFilter(request.Filter), request.GroupBy, request.Measures,
                request.Having, request.Sort, request.Limit, _options.MaxGroups, _options.FiscalYearStartMonth);
            condition.WithinGroupsOf = builder.BuildGroupSelection(RecordRequests.ParseGroupSelection(request.WithinGroupsOf), _options.FiscalYearStartMonth);
            condition.UtcOffsetMinutes = request.UtcOffsetMinutes;
            var result = await ReadAsync(builder, () => _io.AggregateAsync(condition));
            AuditContext.Current?.AddTarget(design.Name, null, "Read");
            AuditContext.Current?.AddCount("Rows", result.Rows.Count);

            var groupPaths = condition.Groups.Select(e => ModuleDataConverter.FindPath(_design, design, e.Variable)!).ToList();
            var names = groupPaths.Select(e => e.FullName).ToList();
            var measures = condition.Measures.Select(builder.MeasureName).ToList();
            var measurePaths = condition.Measures.Select(e => ModuleDataConverter.FindPath(_design, design, e.Variable)).ToList();
            var groups = result.Rows.Select(row =>
            {
                var key = new Dictionary<string, object?>();
                var text = new Dictionary<string, object?>();
                for (var i = 0; i < names.Count; i++)
                {
                    key[names[i]] = AggregateValue(groupPaths[i], row.Keys[i].Value.GetValue());
                    //表示名は、項目の中心の値のもの
                    if (groupPaths[i].Member is not { Name: not "Value" } && !string.IsNullOrEmpty(row.Keys[i].DisplayText)) text[names[i]] = row.Keys[i].DisplayText;
                }
                var values = new Dictionary<string, object?>();
                for (var i = 0; i < measures.Count; i++)
                    values[measures[i]] = AggregateValue(measurePaths[i], row.Value(i));
                return text.Count == 0 ? new Dictionary<string, object?> { ["key"] = key, ["values"] = values } : new() { ["key"] = key, ["text"] = text, ["values"] = values };
            }).ToList();
            return new RestApiResult(StatusCodes.Status200OK, new { groups, totalCount = result.TotalCount, groupCount = result.GroupCount, limited = result.IsLimited });
        });

        static object? AggregateValue(FieldPath? path, object? value)
        {
            value = ModuleDataConverter.ToTyped(value, path);
            return value is DateTime or DateOnly or TimeOnly or DateTimeOffset && path?.ValueType == value.GetType()
                ? RecordValues.ToJson(value, FieldRules.IsUtc(path.Field, path.ValueType)) : ModuleDataConverter.ToJsonValue(value);
        }

        /// <summary>GET records/{module}/{id}: 1 件と、その子の一覧。クエリ文字列の fields で絞る。</summary>
        public Task<IActionResult> GetRecordAsync(HttpContext http, string module, string id) => RunAsync(http, async () =>
        {
            var design = await _reader.OpenModuleAsync(module);
            id = Unescape(id);
            var fields = RecordRequests.Split(http.Request.Query["fields"].FirstOrDefault());
            var selection = fields.Count == 0 ? RecordSelection.All(_design, design, withRecords: true, withFileContent: true) : RecordSelection.Parse(_design, design, fields);
            AuditContext.Current?.AddTarget(module, id, "Read");
            var record = await _reader.ReadAsync(design, id, selection) ?? throw RecordException.RecordNotFound(module, id);
            return new RestApiResult(StatusCodes.Status200OK, record, record.GetValueOrDefault("version") as string);
        });

        /// <summary>POST records/{module}: 追加。</summary>
        public Task<IActionResult> CreateRecordAsync(HttpContext http, string module) => RunAsync(http, async () =>
        {
            var (fields, _) = RecordRequests.ParseRecord(await ReadBodyAsync(http), module, null);
            var result = await WriteAsync(http, new RecordOperation { Method = RecordMethod.Create, Module = module, Fields = fields });
            return Saved(result, http.Request.PathBase + http.Request.Path);
        });

        /// <summary>PATCH records/{module}/{id}: 書いた項目だけの更新。版は If-Match か本文の version。</summary>
        public Task<IActionResult> UpdateRecordAsync(HttpContext http, string module, string id) => RunAsync(http, async () =>
        {
            CheckCanCompare(http);
            id = Unescape(id);
            var (fields, version) = RecordRequests.ParseRecord(await ReadBodyAsync(http), module, id);
            return Saved(await WriteAsync(http, new RecordOperation { Method = RecordMethod.Update, Module = module, Id = id, Version = Version(http, version), Fields = fields }), null);
        });

        /// <summary>PUT records/{module}/by/{field}/{value}: キーの項目の値で探して、あれば更新・無ければ追加。</summary>
        public Task<IActionResult> UpsertRecordAsync(HttpContext http, string module, string field, string value) => RunAsync(http, async () =>
        {
            CheckCanCompare(http);
            var body = await ReadBodyAsync(http);
            //読んだレコードをそのまま送れるように id も受け取り、キーで見つかったレコードの id かを確かめる
            var id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var sent) && sent.ValueKind == JsonValueKind.String ? sent.GetString()! : string.Empty;
            var (fields, version) = RecordRequests.ParseRecord(body, module, id.Length == 0 ? null : id);
            var result = await WriteAsync(http, new RecordOperation { Method = RecordMethod.Upsert, Module = module, Id = id, KeyField = field, KeyText = Unescape(value), Version = Version(http, version), Fields = fields });
            var path = (http.Request.PathBase + http.Request.Path).Value ?? string.Empty;
            return Saved(result, new PathString(path[..Math.Max(0, path.LastIndexOf("/by/", StringComparison.OrdinalIgnoreCase))]));
        });

        /// <summary>DELETE records/{module}/{id}: 削除。</summary>
        public Task<IActionResult> DeleteRecordAsync(HttpContext http, string module, string id) => RunAsync(http, async () =>
        {
            var version = Version(http, null);
            if (ComparesVersion(version)) CheckCanCompare(http);
            await WriteAsync(http, new RecordOperation { Method = RecordMethod.Delete, Module = module, Id = Unescape(id), Version = version });
            return new RestApiResult(StatusCodes.Status204NoContent, null);
        });

        /// <summary>POST batch: 複数の操作を 1 つのトランザクションで。</summary>
        public Task<IActionResult> BatchAsync(HttpContext http) => RunAsync(http, async () =>
        {
            var operations = RecordRequests.ParseBatch(await ReadBodyAsync(http), _options.MaxBatchOperations);
            //1 つでも断る操作があれば、どれも実行しない
            if (operations.Any(e => e.Method is RecordMethod.Update or RecordMethod.Upsert || ComparesVersion(e.Version))) CheckCanCompare(http);
            var results = await Writer(http).ExecuteAsync(operations, isBatch: true);
            return new RestApiResult(StatusCodes.Status200OK, new { results = results.Select(e => SavedBody(e, withStatus: true)) });
        });

        /// <summary>POST records/{module}/files/{field}: 添付のアップロード。本文がファイルの中身、クエリ文字列の fileName が名前。</summary>
        public Task<IActionResult> UploadFileAsync(HttpContext http, string module, string field) => RunAsync(http, async () =>
        {
            await _reader.OpenModuleAsync(module, forWrite: true);
            var design = FindFile(module, field);
            AuditContext.Current?.AddTarget(module, null, "Upload");
            var fileName = Path.GetFileName((http.Request.Query["fileName"].FirstOrDefault() ?? string.Empty).Trim());
            if (fileName.Length == 0) throw RecordException.Invalid("fileName", RecordErrorCodes.Required, Resources.RestApi_Required);
            var info = await _io.FileFieldDataIO.GetFileSaveInfoAsync(module, field);
            if (FieldRules.IsDbContent(design)) throw RecordException.Invalid(field, RecordErrorCodes.NotAllowed, Resources.RestApi_FileUseContent);
            if (!design.IsAllowedFileName(fileName)) throw RecordException.Invalid("fileName", RecordErrorCodes.InvalidValue, string.Format(Resources.RestApi_FileExtension, design.AllowedExtensions));
            LimitBody(http, info.MaxAllowedSize);

            var file = await _temporaryFiles.AddFileAsync(info, fileName, http.Request.Body);
            var size = (long)(file.FileSize ?? 0);
            //要求の大きさの上限を付けられないサーバー (設定・テスト) でも、上限を超えたファイルの札は渡さない (実体は一時ファイルの掃除で消える)
            if (size > info.MaxAllowedSize) throw TooLarge(info.MaxAllowedSize);
            var token = new RecordFiles(http, _io).CreateToken(module, field, file.FileGuid!.Value, fileName, size);
            return new RestApiResult(StatusCodes.Status200OK, new { fileToken = token, fileName, fileSize = size });
        });

        /// <summary>GET records/{module}/{id}/files/{field}: 添付の中身。</summary>
        public Task<IActionResult> DownloadFileAsync(HttpContext http, string module, string id, string field) => RunAsync(http, async () =>
        {
            var design = await _reader.OpenModuleAsync(module);
            var file = FindFile(module, field);
            id = Unescape(id);
            AuditContext.Current?.AddTarget(module, id, "Download");
            var condition = RecordReader.IdCondition(design, id) ?? throw RecordException.RecordNotFound(module, id);
            var selection = RecordSelection.Parse(_design, design, [field]);
            var row = (await _reader.ReadPageAsync(design, new SearchCondition(module) { Condition = condition, LimitCount = 1 }, 0, selection)).Items.FirstOrDefault() ?? throw RecordException.RecordNotFound(module, id);
            if (row.Fields.GetValueOrDefault(field) is not FileFieldData data || (data.FileGuid == null && data.Content == null))
            {
                if ((await _reader.FindDeniedAsync(design, row, [field])).Count > 0) throw LowCodeAccessDeniedException.Create(string.Format(Resources.RestApi_FieldNotReadable, field));
                throw new RecordException(StatusCodes.Status404NotFound, RecordErrorCodes.RecordNotFound, string.Format(Resources.RestApi_NoFile, field));
            }
            var content = data.Content != null
                ? new MemoryStream(data.Content)
                : await _temporaryFiles.OpenReadAsync(new FileLocation { Guid = data.FileGuid!.Value, StorageName = file.StorageName ?? string.Empty, FileName = data.FileName });
            return RestApiResult.File(http, content, data.FileName, data.FileGuid ?? Guid.Empty);
        });

        //一覧。並びの指定が無ければ Id の順で「Id > 最後の Id」と続ける (途中の追加・削除で行が飛ばない・重ならない)。並びの指定があればページ番号で続ける
        async Task<IActionResult> ReadListAsync(HttpContext http, string module, RecordRequests.Query query)
        {
            var design = await _reader.OpenModuleAsync(module);
            var builder = new RecordQueryBuilder(_design, design, strict: true, _options.MaxFilterConditions, _options.MaxFilterValues);
            var condition = builder.BuildCondition(query.Filters);
            condition.SortConditions = builder.BuildSorts(query.Sort);
            var selection = query.Fields == null ? RecordSelection.All(_design, design, withRecords: false) : RecordSelection.Parse(_design, design, query.Fields);

            var hash = RecordCursor.HashQuery(module, query.FilterText, string.Join(",", query.Sort.Select(e => (e.Descending ? "-" : string.Empty) + e.Field)));
            var cursor = query.Cursor == null ? null : RecordCursor.Read(http, query.Cursor, hash);
            //limit を省いた続きは、始めたときの件数で続ける
            var limit = Math.Min(Math.Min(query.Limit ?? cursor?.Limit ?? _options.DefaultLimit, _options.MaxLimit), design.MaxReadCount ?? int.MaxValue);

            var idVariables = RecordReader.IdVariables(design);
            var byId = query.Sort.Count == 0 && idVariables.Count > 0;
            RecordReader.AddIdSort(design, condition);
            var page = 0;
            if (cursor != null && byId)
            {
                var next = After(idVariables, cursor.LastId ?? []);
                condition.Condition = condition.Condition == null ? next : MultiMatchCondition.And(condition.Condition, next);
            }
            else if (cursor != null)
            {
                //ページ番号は件数が決めるので、途中で件数を変えられない
                if (limit != cursor.Limit) throw RecordException.Invalid("limit", RecordErrorCodes.InvalidQuery, string.Format(Resources.RestApi_LimitChanged, cursor.Limit));
                page = cursor.Page;
            }
            condition.LimitCount = limit;

            var rows = await ReadAsync(builder, () => _reader.ReadPageAsync(design, condition, page, selection));
            AuditContext.Current?.AddRead(design.Name, rows, recordIds: false);
            var records = new List<Dictionary<string, object?>>();
            foreach (var row in rows.Items) records.Add(await _reader.ToRecordAsync(design, row, selection));

            var total = cursor?.Total ?? rows.TotalCount;
            string? nextCursor = null;
            if (byId && rows.Items.Count > 0 && rows.TotalCount > rows.Items.Count)
                nextCursor = new RecordCursor(hash, total, LastId(rows.Items[^1], idVariables), 0, limit).Write(http);
            else if (!byId && rows.TotalCount > (page + 1L) * limit)
                nextCursor = new RecordCursor(hash, total, null, page + 1, limit).Write(http);
            return new RestApiResult(StatusCodes.Status200OK, new { records, nextCursor, totalCount = total });
        }

        //項目どうしの比較は列をそのまま比べるので、値の型が同じでも列の型が違うと DB が断る (PostgreSQL の text = integer など)。要求の側で直せる誤りとして返す
        async Task<T> ReadAsync<T>(RecordQueryBuilder builder, Func<Task<T>> read)
        {
            try
            {
                return await read();
            }
            catch (DbException e) when (builder.ComparesFields && !e.IsTransient)
            {
                _logger?.LogWarning(e, "The record API could not compare the fields");
                throw RecordException.Invalid("filter", RecordErrorCodes.InvalidQuery, Resources.RestApi_QueryOtherFieldFailed);
            }
        }

        static string[] LastId(ModuleData row, List<string> variables)
            => variables.Select(e => row.TryGetVariableValue(e, out var value) ? Text(value) : string.Empty).ToArray();

        static string Text(object? value) => value switch
        {
            DateTime d => d.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset d => d.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            TimeOnly t => t.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        };

        //最後の Id より後。複合キーは (a > x) or (a = x and b > y) ...
        static MatchConditionBase After(List<string> variables, string[] last)
        {
            if (variables.Count != last.Length) throw new RecordException(StatusCodes.Status400BadRequest, RecordErrorCodes.InvalidCursor, Resources.RestApi_InvalidCursor);
            var cases = new List<MatchConditionBase>();
            for (var i = 0; i < variables.Count; i++)
            {
                var conditions = Enumerable.Range(0, i + 1).Select(n => (MatchConditionBase)new FieldValueMatchCondition
                {
                    SearchTargetVariable = variables[n], Comparison = n == i ? MatchComparison.GreaterThan : MatchComparison.Equal, Value = MultiTypeValue.Create(last[n]),
                }).ToArray();
                cases.Add(conditions.Length == 1 ? conditions[0] : MultiMatchCondition.And(conditions));
            }
            return cases.Count == 1 ? cases[0] : MultiMatchCondition.Or(cases.ToArray());
        }

        FileFieldDesign FindFile(string module, string field)
            => _reader.FindModule(module).Fields.FirstOrDefault(e => e.Name == field) is FileFieldDesign file && FieldRules.HasColumn(file) ? file
                : throw new RecordException(StatusCodes.Status404NotFound, RecordErrorCodes.UnknownField, string.Format(Resources.RestApi_UnknownField, module, field));

        RecordWriter Writer(HttpContext http) => new(_io, _design, new RecordFiles(http, _io), _options.MaxChildRecords, _options.IsUniqueViolation, _logger);

        //更新と upsert は、書かれた値を今の内容と比べる (同じ値は変更なし・違えば誤り) ので、応答から今の値が分かる。
        //読むスコープの無いアクセストークンには、読む前に断る (Cookie などトークンでない要求は、その人の権限のまま)
        //版を書いた削除も、今の版と比べる (合うかどうかで今の版が分かる)。「今の版で」(*) は比べない
        static bool ComparesVersion(string? version) => !string.IsNullOrEmpty(version) && version != RecordOperation.AnyVersion;

        static void CheckCanCompare(HttpContext http)
        {
            if (OAuthServer.GetClient(http.User) != null && !OAuthServer.HasScope(http.User, OAuthScopes.DataRead))
                throw new RecordException(StatusCodes.Status403Forbidden, RecordErrorCodes.AccessDenied, string.Format(Resources.RestApi_ReadScopeRequired, OAuthScopes.DataRead));
        }

        async Task<RecordWriteResult> WriteAsync(HttpContext http, RecordOperation operation) => (await Writer(http).ExecuteAsync([operation], isBatch: false))[0];

        static RestApiResult Saved(RecordWriteResult result, PathString? records)
        {
            var isCreated = result.Status == RecordWriteResult.Created;
            var location = isCreated && records != null && result.Id.Length > 0 ? records.Value.ToUriComponent() + "/" + Uri.EscapeDataString(result.Id) : null;
            return new RestApiResult(isCreated ? StatusCodes.Status201Created : StatusCodes.Status200OK, SavedBody(result, withStatus: false), result.Version, location);
        }

        static Dictionary<string, object?> SavedBody(RecordWriteResult result, bool withStatus)
        {
            var body = new Dictionary<string, object?> { ["id"] = result.Id };
            if (result.Version != null) body["version"] = result.Version;
            if (withStatus) body["status"] = result.Status;
            return body;
        }

        //If-Match (ETag の書き方) か本文の version。両方あって違えば誤り
        static string? Version(HttpContext http, string? bodyVersion)
        {
            var header = http.Request.Headers.IfMatch.ToString().Trim();
            if (header.Length == 0) return bodyVersion;
            if (header.StartsWith("W/", StringComparison.Ordinal)) header = header[2..];
            var version = header == RecordOperation.AnyVersion ? header : header.Trim('"');
            if (version.Length == 0 || version.Contains('"') || version.Contains(',') || (!string.IsNullOrEmpty(bodyVersion) && bodyVersion != version))
                throw RecordException.InvalidRequest(Resources.RestApi_InvalidIfMatch);
            return version;
        }

        //パスの %2F は、サーバーが区切りと区別するために戻さずに渡してくる
        static string Unescape(string value) => value.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);

        async Task<JsonElement> ReadBodyAsync(HttpContext http)
        {
            LimitBody(http, _options.MaxRequestBodyBytes);
            var content = await ReadAllAsync(http, _options.MaxRequestBodyBytes);
            if (content.Length == 0) throw RecordException.InvalidRequest(Resources.RestApi_BodyRequired);
            return RecordRequests.ParseJson(content);
        }

        static void LimitBody(HttpContext http, long max)
        {
            if (http.Request.ContentLength > max) throw TooLarge(max);
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature) feature.MaxRequestBodySize = max;
        }

        static async Task<byte[]> ReadAllAsync(HttpContext http, long max)
        {
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted)) > 0)
            {
                if (memory.Length + read > max) throw TooLarge(max);
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }

        static RecordException TooLarge(long max) => new(StatusCodes.Status413PayloadTooLarge, RecordErrorCodes.TooLarge, string.Format(Resources.RestApi_TooLarge, max));

        //共通の外枠: アプリの利用条件 → 本体 → 失敗を problem に
        async Task<IActionResult> RunAsync(HttpContext http, Func<Task<IActionResult>> body)
        {
            if (OAuthServer.GetClient(http.User) is { Length: > 0 } client) AuditContext.Current?.AddNote("Client", client);
            try
            {
                await _io.AuthorizationChecker.CheckAppAccessAsync();
                return await body();
            }
            catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { throw; }
            catch (AuditLogException) { throw; }
            catch (RecordQueryException e)
            {
                return RestApiResult.Problem(http, RecordRequests.FromQueryError(e));
            }
            catch (BadHttpRequestException e)
            {
                return RestApiResult.Problem(http, e.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? new RecordException(e.StatusCode, RecordErrorCodes.TooLarge, e.Message) : new RecordException(e.StatusCode, RecordErrorCodes.InvalidRequest, e.Message));
            }
            catch (Exception e)
            {
                if (RecordWriter.FromException(e, _options.IsUniqueViolation) is { } known) return RestApiResult.Problem(http, known);
                _logger?.LogError(e, "The record API failed (requestId {RequestId})", http.TraceIdentifier);
                return RestApiResult.Problem(http, new RecordException(StatusCodes.Status500InternalServerError, RecordErrorCodes.ServerError, _options.ShowServerErrorDetail ? e.Message : Resources.RestApi_ServerError)
                {
                    Unreverted = (e as RecordSubmitException)?.Unreverted ?? [],
                });
            }
        }
    }
}
