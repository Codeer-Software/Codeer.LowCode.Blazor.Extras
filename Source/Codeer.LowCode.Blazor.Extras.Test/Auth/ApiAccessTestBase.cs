using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.Extras.Server.Jobs;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Net;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.Auth
{
    /// <summary>
    /// 人ごとの許可 (ログインユーザーのモジュールに置いた ApiAccessField) を持つアプリの認可サーバーの土台。
    /// ユーザー: 1 = 管理者 / 2 = 連携用 (batch。セッションの印が無い) / 3 = 一般 (taro)。始めは誰にも何も許していない (列は NULL)。
    /// </summary>
    public abstract class ApiAccessTestBase(DataSourceType type) : OAuthServerTestBase, IAuthenticationContext
    {
        protected const string Ds = "Main";
        const string PgVariable = "API_ACCESS_PG_CONNECTION";
        protected const string RestUrl = "https://localhost/api/v1";
        protected const string McpUrl = "https://localhost/mcp";
        protected const string SettingsSecret = "settings-0123456789abcdef0123456789abcdef";
        protected const string WebCallback = "https://web.test/signin";

        string _dbFile = null!;
        protected DbAccessor _db = null!;
        protected DesignData _design = null!;
        protected DbClientServices _client = null!;
        protected string _userId = "1";

        protected string Users { get; } = "app_users_" + Guid.NewGuid().ToString("N")[..8];

        public Task<string> GetCurrentUserIdAsync() => Task.FromResult(_userId);

        //設定で登録したクライアント (人ごとの許可を見ない)
        protected override ServiceAccount[] CreateServiceAccounts() => [new() { Name = "batch", User = "batch" }];
        protected override OAuthServerSettings CreateSettings() => new()
        {
            RedirectUris = [Callback],
            Clients =
            [
                new() { ClientId = "settings-writer", Scopes = ["data.read", "data.write"], ServiceAccount = "batch", Secrets = [SettingsSecret] },
                new() { ClientId = "settings-reader", Scopes = ["data.read"], ServiceAccount = "batch", Secrets = [SettingsSecret] },
                new() { ClientId = "settings-web", Scopes = ["data.read", "data.write"], RedirectUris = [WebCallback], Secrets = [SettingsSecret] },
            ],
        };

        [SetUp]
        public async Task SetUpDb()
        {
            _userId = "1";
            DbAccessor.ClearTableDefinitionCache();
            var connection = Environment.GetEnvironmentVariable(PgVariable);
            if (type == DataSourceType.PostgreSQL && string.IsNullOrEmpty(connection)) Assert.Ignore(PgVariable + " が未設定");
            _dbFile = Path.Combine(Path.GetTempPath(), $"apiaccess_test_{Guid.NewGuid():N}.db");
            _db = new DbAccessor([new DataSource { Name = Ds, DataSourceType = type, ConnectionString = type == DataSourceType.SQLite ? $"Data Source={_dbFile}" : connection! }]);
            var id = type == DataSourceType.SQLite ? "INTEGER PRIMARY KEY AUTOINCREMENT" : "BIGSERIAL PRIMARY KEY";
            //SQLite は、大文字・小文字を区別しない照合順序の DB の代わり
            var clientId = type == DataSourceType.SQLite ? "TEXT COLLATE NOCASE" : "TEXT";
            await ExecuteAsync($"CREATE TABLE {Users} (id {id}, user_name TEXT, is_admin BOOLEAN, is_active BOOLEAN, session_stamp TEXT, is_deleted BOOLEAN,"
                + $" allow_key BOOLEAN, allow_login BOOLEAN, allow_rest BOOLEAN, allow_mcp BOOLEAN, allow_write BOOLEAN, client_id {clientId}, secret_hash TEXT)");
            await ExecuteAsync($"CREATE UNIQUE INDEX ux_{Users} ON {Users} (client_id)");
            await ExecuteAsync($"INSERT INTO {Users} (user_name, is_admin, is_active, session_stamp) VALUES ('admin', true, true, 'stamp-1'), ('batch', false, true, NULL), ('taro', false, true, 'stamp-3')");
            _design = CreateDesign();
            _client = new DbClientServices(_design, CreateIO) { CurrentUserId = "1", CurrentUserData = CreateUser("1", isAdmin: true) };
            _accounts = LoginAccountStore.Create(_design, _db);
            _apiAccess = () => ApiAccessStore.Create(_design, _db);
        }

        [TearDown]
        public async Task TearDownDb()
        {
            if (_db == null) return;
            if (type == DataSourceType.PostgreSQL) await ExecuteAsync($"DROP TABLE IF EXISTS {Users}");
            await _db.DisposeAsync();
            SqliteTestDb.Delete(_dbFile);
        }

        protected static ModuleData CreateUser(string id, bool isAdmin)
        {
            var user = new ModuleData { Name = "AppUser" };
            user.Fields["Id"] = new IdFieldData { Value = id };
            user.Fields["IsAdmin"] = new BooleanFieldData { Value = isAdmin };
            return user;
        }

        protected Task ExecuteAsync(string sql) => _db.ExecuteAsync(Ds, sql, new());

        protected async Task<IDictionary<string, object>> RowAsync(string id = "2") => (await _db.QueryAsync(Ds, $"SELECT * FROM {Users} WHERE id = {id}", new())).Single();

        protected ModuleDataIO CreateIO() => new(_design, this, _db, new TemporaryFileManager(_db, [], new List<IFileStorage>()));

        protected static FieldValueMatchCondition IsTrue(string variable) => new() { SearchTargetVariable = variable, Comparison = MatchComparison.Equal, Value = new BooleanValue { Value = true } };

        DesignData CreateDesign()
        {
            var design = new DesignData();
            design.AppSettings.CurrentUserModuleDesignName = "AppUser";
            var user = new ModuleDesign { Name = "AppUser", DataSourceName = Ds, DbTable = Users };
            user.UserWriteCondition.ModuleName = "AppUser";
            user.UserWriteCondition.Condition = IsTrue("IsAdmin.Value");
            user.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            user.Fields.Add(new TextFieldDesign { Name = "UserName", DbColumn = "user_name", IsRequired = true });
            user.Fields.Add(new BooleanFieldDesign { Name = "IsAdmin", DbColumn = "is_admin" });
            user.Fields.Add(new BooleanFieldDesign { Name = "IsActive", DbColumn = "is_active" });
            user.Fields.Add(new BooleanFieldDesign { Name = "LogicalDelete", DbColumn = "is_deleted" });
            user.Fields.Add(new LoginAccountContractFieldDesign { Name = "LoginAccount", LoginName = "UserName", IsActive = "IsActive", DbColumnSessionStamp = "session_stamp" });
            user.Fields.Add(new BooleanFieldDesign { Name = "AllowKey", DbColumn = "allow_key" });
            user.Fields.Add(new BooleanFieldDesign { Name = "AllowLogin", DbColumn = "allow_login" });
            user.Fields.Add(new BooleanFieldDesign { Name = "AllowRest", DbColumn = "allow_rest" });
            user.Fields.Add(new BooleanFieldDesign { Name = "AllowMcp", DbColumn = "allow_mcp" });
            user.Fields.Add(new BooleanFieldDesign { Name = "AllowWrite", DbColumn = "allow_write" });
            user.Fields.Add(new TextFieldDesign { Name = "ClientId", DbColumn = "client_id" });
            user.Fields.Add(CreateField());
            design.AddModule(user);
            return design;
        }

        protected static ApiAccessFieldDesign CreateField() => new()
        {
            Name = "Api", AllowKeyField = "AllowKey", AllowLoginField = "AllowLogin", AllowRestField = "AllowRest", AllowMcpField = "AllowMcp", AllowWriteField = "AllowWrite",
            ClientIdField = "ClientId", DbColumnSecretHash = "secret_hash",
        };

        protected static readonly string[] Roles = ["AllowKeyField", "AllowLoginField", "AllowRestField", "AllowMcpField", "AllowWriteField"];

        /// <summary>挙げた役割だけを使う設計にする (ほかの役割は空)。</summary>
        protected void UseOnly(params string[] roles)
        {
            foreach (var role in Roles.Except(roles)) typeof(ApiAccessFieldDesign).GetProperty(role)!.SetValue(FieldDesign, "");
        }

        /// <summary>キーを使わない設計にする。クライアント ID の項目と、ID・秘密の列も無くす。</summary>
        protected async Task RemoveKeyAsync()
        {
            (FieldDesign.AllowKeyField, FieldDesign.ClientIdField, FieldDesign.DbColumnSecretHash) = ("", "", "");
            UserModule.Fields.RemoveAll(e => e.Name == "ClientId");
            await ExecuteAsync($"DROP INDEX ux_{Users}");
            foreach (var column in new[] { "client_id", "secret_hash" }) await ExecuteAsync($"ALTER TABLE {Users} DROP COLUMN {column}");
            DbAccessor.ClearTableDefinitionCache();
        }

        protected ModuleDesign UserModule => _design.Modules.Find("AppUser")!;
        protected ApiAccessFieldDesign FieldDesign => UserModule.Fields.OfType<ApiAccessFieldDesign>().Single();
        protected static ApiAccessField Field(Module module) => (ApiAccessField)module.GetField("Api")!;

        /// <summary>その人の許可を、列に直接書く ("allow_key" など。挙げなかったものはオフ)。</summary>
        protected Task AllowAsync(string userId, params string[] columns)
            => ExecuteAsync($"UPDATE {Users} SET " + string.Join(", ", new[] { "allow_key", "allow_login", "allow_rest", "allow_mcp", "allow_write" }.Select(e => $"{e} = {(columns.Contains(e) ? "true" : "false")}")) + $" WHERE id = {userId}");

        /// <summary>管理者が画面でその人の行を開き、キーを発行する。</summary>
        protected async Task<(Module Module, string ClientId, string Secret)> IssueAsync(string userId = "2")
        {
            var module = await _client.OpenAsync("AppUser", userId);
            Assert.That(await Field(module).IssueAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            var issued = Field(module).Issued!;
            return (module, issued.ClientId, issued.Secret);
        }

        protected Task<HttpResponseMessage> RequestTokenAsync(string clientId, string secret, string? scope = null, string? resource = null)
        {
            var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = clientId, ["client_secret"] = secret };
            if (scope != null) form["scope"] = scope;
            if (resource != null) form["resource"] = resource;
            return TokenAsync(form);
        }

        protected static async Task<JsonElement> SucceededAsync(HttpResponseMessage response)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
            return await JsonAsync(response);
        }

        protected async Task<string> AccessTokenAsync(string clientId, string secret, string? resource = null)
        {
            var token = await SucceededAsync(await RequestTokenAsync(clientId, secret, resource: resource));
            Assert.That(token.TryGetProperty("refresh_token", out _), Is.False);
            return token.GetProperty("access_token").GetString()!;
        }

        protected Task<HttpStatusCode> ReadRestAsync(string token) => CallAsync(token, "api/v1/records");
        protected Task<HttpStatusCode> WriteRestAsync(string token) => CallAsync(token, "api/v1/records", HttpMethod.Post);
        protected Task<HttpStatusCode> ReadMcpAsync(string token) => CallAsync(token, "mcp");
        protected Task<HttpStatusCode> WriteMcpAsync(string token) => CallAsync(token, "mcp", HttpMethod.Post);

        /// <summary>そのトークンでの 4 つの口 (REST を読む・書く、MCP を読む・書く) の状態コード。</summary>
        protected async Task AssertCallsAsync(string token, int readRest, int writeRest, int readMcp, int writeMcp)
            => Assert.That(new[] { (int)await ReadRestAsync(token), (int)await WriteRestAsync(token), (int)await ReadMcpAsync(token), (int)await WriteMcpAsync(token) },
                Is.EqualTo(new[] { readRest, writeRest, readMcp, writeMcp }));
    }
}
