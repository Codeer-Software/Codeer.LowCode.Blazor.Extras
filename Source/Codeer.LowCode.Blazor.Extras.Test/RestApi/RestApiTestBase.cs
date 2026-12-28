using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.Extras.Server.RestApi;
using Codeer.LowCode.Blazor.Extras.Test.AuditLog;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>
    /// レコード API のテストの土台。SQLite の実 DB に、API が扱う形のひととおり (子の一覧・孫・埋め込み・JSON・添付・権限・楽観ロック・複合キー) を置き、
    /// <see cref="RestApiService"/> の応答を実際に書き出して (状態コード・ヘッダー・本文) 確かめる。
    /// ユーザー: "2" = 担当 (Rank 10) / "3" = 別の担当 (Rank 10) / "9" = 管理者 (Rank 30) / "1" = 一般 (Rank 1。Order を読めない) / "0" = 利用停止
    /// </summary>
    public abstract class RestApiTestBase : IAuthenticationContext
    {
        protected const string Ds = "Main";
        protected DbAccessor Db = null!;
        protected DesignData Design = null!;
        protected RestApiOptions Options = null!;
        protected string UserId = "2";
        protected IModuleDataIOInterceptor? Interceptor;
        internal CapturingAuditSink Audit = null!;
        protected AuditContext? LastAudit;
        ServiceProvider _services = null!;
        string _dbFile = null!;
        readonly Dictionary<Guid, byte[]> _files = [];

        public Task<string> GetCurrentUserIdAsync() => Task.FromResult(UserId);

        sealed class MemoryStorage(Dictionary<Guid, byte[]> files) : IFileStorage
        {
            public string Name => "S";
            public Task<MemoryStream> ReadAsync(Guid guid) => Task.FromResult(new MemoryStream(files[guid]));
            public Task WriteAsync(Guid guid, MemoryStream content) { files[guid] = content.ToArray(); return Task.CompletedTask; }
            public Task DeleteAsync(Guid guid) { files.Remove(guid); return Task.CompletedTask; }
        }

        /// <summary>読み出しが返した行を控える (どの項目まで読んだかを確かめる)。</summary>
        protected sealed class ReadSpy : IModuleDataIOInterceptor
        {
            readonly List<(string Module, ModuleData Row)> _rows = [];

            public Task<List<ModuleSubmitResult>> SubmitAsync(ModuleDataIO io, SubmitContext context, List<ModuleSubmitData> transactionData, Func<Task<List<ModuleSubmitResult>>> next) => next();

            public Task GetListAsync(ModuleDataIO io, SearchCondition condition, Codeer.LowCode.Blazor.Utils.Paging<ModuleData> result)
            {
                _rows.AddRange(result.Items.Select(e => (condition.ModuleName, e)));
                return Task.CompletedTask;
            }

            /// <summary>添付の中身まで読んだ行の数。</summary>
            public int ContentCount(string module, string field) => _rows.Count(e => e.Module == module && e.Row.Fields.GetValueOrDefault(field) is FileFieldData { Content: not null });
        }

        [SetUp]
        public async Task SetUpBase()
        {
            UserId = "2";
            Audit = new CapturingAuditSink();
            Options = new RestApiOptions { IsUniqueViolation = e => Causes(e).OfType<SqliteException>().Any(x => x.SqliteExtendedErrorCode is 2067 or 1555) };
            DbAccessor.ClearTableDefinitionCache();
            _dbFile = Path.Combine(Path.GetTempPath(), $"restapi_test_{Guid.NewGuid():N}.db");
            Db = new DbAccessor([new DataSource { Name = Ds, DataSourceType = DataSourceType.SQLite, ConnectionString = $"Data Source={_dbFile}" }]);
            foreach (var sql in Schema) await ExecuteAsync(sql);
            Design = CreateDesign();
            _services = new ServiceCollection().AddLogging().AddDataProtection().Services.AddMvcCore().Services
                .AddSingleton(new AuditLogger(new AuditLogSettings { Enabled = true }, [Audit])).BuildServiceProvider();
        }

        [TearDown]
        public void TearDownBase()
        {
            AuditContext.Current = null;
            Db.Dispose();
            _services.Dispose();
            SqliteTestDb.Delete(_dbFile);
        }

        static IEnumerable<Exception> Causes(Exception? e)
        {
            for (; e != null; e = e.InnerException) yield return e;
        }

        protected async Task ExecuteAsync(string sql) => await Db.ExecuteAsync(Ds, sql, new());

        protected async Task<List<IDictionary<string, object>>> QueryAsync(string sql)
            => (await Db.QueryAsync(Ds, sql, new())).Select(e => (IDictionary<string, object>)e.ToDictionary(x => x.Key, x => x.Value!)).ToList();

        protected async Task<object?> ScalarAsync(string sql) => (await QueryAsync(sql)).FirstOrDefault()?.Values.First();

        #region 設計

        static readonly string[] Schema =
        [
            "CREATE TABLE AppUsers (Id TEXT PRIMARY KEY, Rank INTEGER, IsActive INTEGER)",
            "INSERT INTO AppUsers VALUES ('0', 30, 0), ('1', 1, 1), ('2', 10, 1), ('3', 10, 1), ('9', 30, 1)",
            "CREATE TABLE Customers (Id INTEGER PRIMARY KEY, Name TEXT)",
            "INSERT INTO Customers VALUES (1, '青空商事'), (2, '緑山工業')",
            "CREATE TABLE Orders (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT, Amount NUMERIC, Status TEXT, OrderedOn DATE, StartsAt DATETIME, LocalAt DATETIME, CustomerId INTEGER, OwnerId TEXT,"
                + " IsUrgent INTEGER, Memo TEXT DEFAULT 'DB の既定', Fixed TEXT, Secret TEXT, Salt TEXT, FileName TEXT, FileSize INTEGER, FileGuid TEXT, AddressId INTEGER, Extra TEXT, UpdatedAt DATETIME, Ver INTEGER)",
            "INSERT INTO Orders (Id, Title, Amount, Status, OrderedOn, StartsAt, LocalAt, CustomerId, OwnerId, IsUrgent, Memo, Extra, Ver) VALUES "
                + "(1, '机', 100, '10', '2026-01-10', '2026-01-10 03:00:00', '2026-01-10 09:00:00', 1, '2', 1, '内緒', '{\"color\":\"赤\",\"size\":3,\"other\":true}', 5), "
                + "(2, '椅子', 50, '20', '2026-01-20', NULL, NULL, 1, '2', 0, NULL, NULL, 1), (3, '棚', 300, '20', '2026-02-05', NULL, NULL, 2, '2', NULL, NULL, NULL, 1), (4, '照明', 80, '10', '2026-02-15', NULL, NULL, 2, '3', NULL, NULL, NULL, 1)",
            "CREATE TABLE Items (Id INTEGER PRIMARY KEY AUTOINCREMENT, OrderId INTEGER, Kind TEXT, Product TEXT, Qty INTEGER, Ver INTEGER)",
            "INSERT INTO Items VALUES (1, 1, 'A', '天板', 1, 1), (2, 1, 'A', '脚', 4, 1), (3, 1, 'B', '別の種類', 9, 1), (4, 2, 'A', '背もたれ', 1, 1)",
            "CREATE TABLE Parts (Id INTEGER PRIMARY KEY AUTOINCREMENT, ItemId INTEGER, Name TEXT)",
            "INSERT INTO Parts VALUES (1, 1, 'ねじ')",
            "CREATE TABLE Addresses (Id INTEGER PRIMARY KEY AUTOINCREMENT, City TEXT)",
            "CREATE TABLE Stamps (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT, Stamp DATETIME, Deleted INTEGER DEFAULT 0)",
            //末尾の 1: SQLite は日時を文字で比べるので、ミリ秒の末尾が 0 だと、本体が渡す値 (末尾の 0 を書かない) と合わない
            "CREATE TRIGGER StampsVersion AFTER UPDATE ON Stamps BEGIN UPDATE Stamps SET Stamp = strftime('%Y-%m-%d %H:%M:%f', 'now') || '1' WHERE Id = NEW.Id; END",
            "INSERT INTO Stamps VALUES (1, 'あ', '2026-01-01 00:00:00.123', 0), (2, 'い', '2026-01-01 00:00:00', 1)",
            "CREATE TABLE Codes (Code TEXT PRIMARY KEY, Name TEXT, Email TEXT UNIQUE)",
            "INSERT INTO Codes VALUES ('A/1', 'えー', 'a@example.com'), ('B', 'びー', 'b@example.com')",
            "CREATE TABLE Pairs (K1 TEXT, K2 INTEGER, Name TEXT, PRIMARY KEY (K1, K2))",
            "INSERT INTO Pairs VALUES ('x', 1, 'x1'), ('x', 2, 'x2'), ('y', 1, 'y1')",
            "CREATE TABLE Logged (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT, Note TEXT)",
            "INSERT INTO Logged VALUES (1, 'もと', '残る')",
            "CREATE TABLE LogLines (Name TEXT, Note TEXT)",
            "CREATE TABLE Blobs (Id INTEGER PRIMARY KEY AUTOINCREMENT, FileName TEXT, Content BLOB)",
            "CREATE TABLE Tmp (Guid TEXT, CreatedAt DATETIME, Owner TEXT)",
        ];

        protected static FieldValueMatchCondition Match(string variable, MatchComparison comparison, MultiTypeValue value) => new() { SearchTargetVariable = variable, Comparison = comparison, Value = value };
        protected static FieldVariableMatchCondition Bind(string variable, string parent) => new() { SearchTargetVariable = variable, Comparison = MatchComparison.Equal, Variable = parent };

        protected static ModuleDesign Module(string name, string table, params FieldDesignBase[] fields)
        {
            var module = new ModuleDesign { Name = name, DataSourceName = Ds, DbTable = table };
            module.Fields.AddRange(fields);
            return module;
        }

        protected static IdFieldDesign Id() => new() { Name = "Id", DbColumn = "Id" };
        protected static TextFieldDesign Text(string name) => new() { Name = name, DbColumn = name };
        protected static OptimisticLockingFieldDesign Version() => new() { Name = "OptimisticLocking", DbColumn = "Ver", IncrementVersion = true };

        protected static LinkFieldDesign Link(string name, string column, string module, string text)
            => new() { Name = name, DbColumn = column, ValueVariable = "Id.Value", DisplayTextVariable = text + ".Value", SearchCondition = new SearchCondition(module) };

        static DesignData CreateDesign()
        {
            var d = new DesignData();
            d.AppSettings.CurrentUserModuleDesignName = "AppUser";
            d.AppSettings.AppAccessConditions.ModuleName = "AppUser";
            d.AppSettings.AppAccessConditions.Condition = Match("IsActive.Value", MatchComparison.Equal, MultiTypeValue.Create(true));
            d.AddModule(Module("AppUser", "AppUsers", Id(), new NumberFieldDesign { Name = "Rank", DbColumn = "Rank" }, new BooleanFieldDesign { Name = "IsActive", DbColumn = "IsActive" }));
            d.AddModule(Module("Customer", "Customers", Id(), Text("Name")));
            d.AddModule(Module("Address", "Addresses", Id(), new TextFieldDesign { Name = "City", DbColumn = "City", IsRequired = true }));
            d.AddModule(Module("Part", "Parts", Id(), Link("ItemId", "ItemId", "Item", "Product"), Text("Name")));

            d.AddModule(Module("Item", "Items", Id(), Link("Order", "OrderId", "Order", "Title"), Text("Kind"), new TextFieldDesign { Name = "Product", DbColumn = "Product", IsRequired = true },
                new NumberFieldDesign { Name = "Qty", DbColumn = "Qty", Min = 1 }, Version(),
                new ListFieldDesign { Name = "Parts", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("Part") { Condition = Bind("ItemId.Value", "Id.Value") } }));

            var status = new SelectFieldDesign { Name = "Status", DbColumn = "Status" };
            status.Candidates.AddRange(["進行中,10", "完了,20"]);
            var extra = new JsonFieldDesign { Name = "Extra", DbColumn = "Extra" };
            extra.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "color", NodeType = JsonNodeType.Text }, new() { Key = "size", NodeType = JsonNodeType.Number }]);
            var order = Module("Order", "Orders", Id(), Version(),
                new TextFieldDesign { Name = "Title", DbColumn = "Title", IsRequired = true, MaxLength = 10 },
                new NumberFieldDesign { Name = "Amount", DbColumn = "Amount", Min = 0, Max = 1000 }, status,
                new DateFieldDesign { Name = "OrderedOn", DbColumn = "OrderedOn" },
                new DateTimeFieldDesign { Name = "StartsAt", DbColumn = "StartsAt", SaveAsUtc = true },
                new DateTimeFieldDesign { Name = "LocalAt", DbColumn = "LocalAt" },
                Link("Customer", "CustomerId", "Customer", "Name"), Text("OwnerId"),
                new BooleanFieldDesign { Name = "IsUrgent", DbColumn = "IsUrgent" }, Text("Memo"),
                new TextFieldDesign { Name = "Fixed", DbColumn = "Fixed", IsUpdateProtected = true },
                new PasswordFieldDesign { Name = "Secret" }, new PasswordHashFieldDesign { Name = "SecretHash", PasswordFieldName = "Secret", DbColumnHash = "Secret", DbColumnSalt = "Salt" }, new PasswordFieldDesign { Name = "Unused" },
                new FileFieldDesign { Name = "File", StorageName = "S", DbColumnFileName = "FileName", DbColumnFileSize = "FileSize", DbColumnFileGuid = "FileGuid", AllowedExtensions = ".txt", MaxAllowedSize = 100 },
                new ModuleFieldDesign { Name = "Address", DbColumn = "AddressId", ModuleName = "Address" },
                extra, new TextFieldDesign { Name = "Color", DbColumn = "Extra/color" }, new NumberFieldDesign { Name = "Size", DbColumn = "Extra/size" },
                new DateTimeFieldDesign { Name = "UpdatedAt", DbColumn = "UpdatedAt", SaveAsUtc = true },
                new ListFieldDesign
                {
                    Name = "Items", CanCreate = true, CanUpdate = true, CanDelete = true,
                    SearchCondition = new SearchCondition("Item")
                    {
                        Condition = MultiMatchCondition.And(Bind("Order.Value", "Id.Value"), Match("Kind.Value", MatchComparison.Equal, MultiTypeValue.Create("A"))),
                        SortConditions = { new SortCondition { Variable = "Qty.Value" } },
                    },
                },
                new ListFieldDesign { Name = "ReadOnlyItems", SearchCondition = new SearchCondition("Item") { Condition = Bind("Order.Value", "Id.Value") } });
            order.UserReadCondition.ModuleName = "AppUser";
            order.UserReadCondition.Condition = Match("Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(5));
            order.UserWriteCondition.ModuleName = "AppUser";
            order.UserWriteCondition.Condition = Match("Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(5));
            order.DataReadCondition.ModuleName = "Order";
            order.DataReadCondition.Condition = Bind("OwnerId.Value", "CurrentUser.Id.Value");
            var permission = new PermissionFieldDesign { Name = "P", TargetFields = { "Memo" } };
            permission.ReadCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            permission.WriteCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            order.Fields.Add(permission);
            d.AddModule(order);

            d.AddModule(Module("Stamp", "Stamps", Id(), Text("Name"), new OptimisticLockingFieldDesign { Name = "OptimisticLocking", DbColumn = "Stamp" }, new BooleanFieldDesign { Name = "LogicalDelete", DbColumn = "Deleted" }));
            d.AddModule(Module("Code", "Codes", new IdFieldDesign { Name = "Id", DbColumn = "Code", IsManualInput = true }, Text("Name"), Text("Email")));
            d.AddModule(Module("Pair", "Pairs", new IdFieldDesign { Name = "Id", CompositeIdVariables = { "K1.Value", "K2.Value" }, CompositeIdSeparator = "-" }, Text("K1"), new NumberFieldDesign { Name = "K2", DbColumn = "K2" }, Text("Name")));
            d.AddModule(Module("Blob", "Blobs", Id(), new FileFieldDesign { Name = "File", DbColumnFileName = "FileName", DbColumnFileContent = "Content" }));

            var log = new ExecuteSqlFieldDesign { Name = "Log", Timing = ExecuteSqlTiming.Update, WithStandardIO = ExecuteSqlWithStandardIO.After };
            log.ExecuteSqlSetting.MethodType = ExecuteSqlMethodType.NonQuery;
#pragma warning disable CS0612
            log.ExecuteSqlSetting.SqlText = "INSERT INTO LogLines (Name, Note) VALUES (@Name, @Note)";
#pragma warning restore CS0612
            log.ExecuteSqlSetting.Parameters.AddRange([new DbParameterSetting { Name = "Name", DbType = "TEXT" }, new DbParameterSetting { Name = "Note", DbType = "TEXT" }]);
            d.AddModule(Module("Logged", "Logged", Id(), Text("Name"), Text("Note"), log));

            var closed = Module("Closed", "Customers", Id(), Text("Name"));
            closed.CanCreate = closed.CanUpdate = closed.CanDelete = false;
            d.AddModule(closed);
            return d;
        }

        #endregion

        #region 呼び出し

        protected ModuleDataIO OpenIO(TemporaryFileManager? files = null)
        {
            var io = new PasswordHashingModuleDataIO(Design, this, Db, files ?? OpenFiles());
            io.AddInterceptor(new AuditIOInterceptor(Design, new AuditLogDatabaseSettings()));
            if (Interceptor != null) io.AddInterceptor(Interceptor);
            return io;
        }

        TemporaryFileManager OpenFiles() => new(Db, [new TemporaryFileTableInfo { DataSourceName = Ds, Table = "Tmp", GuidColumn = "Guid", CreatedDateTimeColumn = "CreatedAt", OwnerColumn = "Owner" }], new List<IFileStorage> { new MemoryStorage(_files) }, this);

        protected DefaultHttpContext CreateHttp(string path = "/api/v1", string? query = null, byte[]? body = null, string? ifMatch = null, params Claim[] claims)
        {
            var http = new DefaultHttpContext { RequestServices = _services };
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId), .. claims], "test"));
            http.Request.Path = path;
            if (query != null) http.Request.QueryString = new QueryString(query);
            http.Request.Body = new MemoryStream(body ?? []);
            if (ifMatch != null) http.Request.Headers.IfMatch = ifMatch;
            http.Response.Body = new MemoryStream();
            return http;
        }

        protected sealed record Reply(int Status, JsonElement Json, IHeaderDictionary Headers, byte[] Content)
        {
            public string Code => Json.GetProperty("code").GetString()!;
            public JsonElement Fields => Json.GetProperty("fields");
            public string Version => Json.GetProperty("version").GetString()!;
            public string Id => Json.GetProperty("id").GetString()!;
            public string[] Errors => Json.TryGetProperty("errors", out var errors) ? errors.EnumerateArray().Select(e => $"{e.GetProperty("path").GetString()}:{e.GetProperty("code").GetString()}").ToArray() : [];
            public override string ToString() => $"{Status} {Encoding.UTF8.GetString(Content)}";
        }

        protected async Task<Reply> CallAsync(Func<RestApiService, HttpContext, Task<IActionResult>> action, HttpContext http)
        {
            LastAudit = new AuditContext();
            AuditContext.Current = LastAudit;
            var files = OpenFiles();
            var result = await action(new RestApiService(OpenIO(files), files, Design, Options), http);
            await result.ExecuteResultAsync(new ActionContext(http, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()));
            var content = ((MemoryStream)http.Response.Body).ToArray();
            var isJson = http.Response.ContentType?.Contains("json") == true;
            return new Reply(http.Response.StatusCode, isJson ? JsonDocument.Parse(content).RootElement.Clone() : default, http.Response.Headers, content);
        }

        protected static byte[] Json(object body) => body is string text ? Encoding.UTF8.GetBytes(text) : JsonSerializer.SerializeToUtf8Bytes(body);

        protected Task<Reply> ListAsync(string module, string query = "") => CallAsync((s, h) => s.GetRecordsAsync(h, module), CreateHttp(query: query.Length == 0 ? null : "?" + query));
        protected Task<Reply> QueryRecordsAsync(string module, object body) => CallAsync((s, h) => s.QueryRecordsAsync(h, module), CreateHttp(body: Json(body)));
        protected Task<Reply> AggregateAsync(string module, object body) => CallAsync((s, h) => s.AggregateAsync(h, module), CreateHttp(body: Json(body)));
        protected Task<Reply> GetAsync(string module, string id, string? fields = null) => CallAsync((s, h) => s.GetRecordAsync(h, module, id), CreateHttp(query: fields == null ? null : "?fields=" + fields));
        protected Task<Reply> CreateAsync(string module, object body) => CallAsync((s, h) => s.CreateRecordAsync(h, module), CreateHttp("/api/v1/records/" + module, body: Json(body)));
        protected Task<Reply> UpdateAsync(string module, string id, object body, string? ifMatch = null) => CallAsync((s, h) => s.UpdateRecordAsync(h, module, id), CreateHttp(body: Json(body), ifMatch: ifMatch));
        protected Task<Reply> UpsertAsync(string module, string field, string value, object body, string? ifMatch = null)
            => CallAsync((s, h) => s.UpsertRecordAsync(h, module, field, value), CreateHttp($"/api/v1/records/{module}/by/{field}/{value}", body: Json(body), ifMatch: ifMatch));
        protected Task<Reply> DeleteAsync(string module, string id, string? ifMatch = null) => CallAsync((s, h) => s.DeleteRecordAsync(h, module, id), CreateHttp(ifMatch: ifMatch));
        protected Task<Reply> BatchAsync(params object[] operations) => CallAsync((s, h) => s.BatchAsync(h), CreateHttp(body: Json(new { operations })));
        protected Task<Reply> UploadAsync(string module, string field, string fileName, string content)
            => CallAsync((s, h) => s.UploadFileAsync(h, module, field), CreateHttp(query: "?fileName=" + Uri.EscapeDataString(fileName), body: Encoding.UTF8.GetBytes(content)));
        protected Task<Reply> DownloadAsync(string module, string id, string field) => CallAsync((s, h) => s.DownloadFileAsync(h, module, id, field), CreateHttp());

        #endregion
    }
}
