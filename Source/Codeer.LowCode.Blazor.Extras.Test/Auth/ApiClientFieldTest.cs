using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.Extras.Data;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.Extras.Services;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Net;

namespace Codeer.LowCode.Blazor.Extras.Test.Auth
{
    /// <summary>
    /// 画面で登録したプログラム (ApiClientField + ApiClientStore)。画面で発行した ID と秘密で、認可サーバーのトークンを取って口を呼ぶところまで通す。
    /// ユーザー: 1 = 管理者 / 2 = 連携用 / 3 = 一般。
    /// </summary>
    [TestFixture(DataSourceType.SQLite)]
    [TestFixture(DataSourceType.PostgreSQL)]
    public class ApiClientFieldTest(DataSourceType type) : OAuthServerTestBase, IAuthenticationContext
    {
        const string Ds = "Main";
        const string PgVariable = "API_CLIENT_PG_CONNECTION";
        readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
        string _dbFile = null!;
        DbAccessor _db = null!;
        DesignData _design = null!;
        DbClientServices _client = null!;
        string _userId = "1";

        string Users => "app_users_" + _suffix;
        string Clients => "api_clients_" + _suffix;

        public Task<string> GetCurrentUserIdAsync() => Task.FromResult(_userId);

        [SetUp]
        public async Task SetUpDb()
        {
            _userId = "1";
            DbAccessor.ClearTableDefinitionCache();
            var connection = Environment.GetEnvironmentVariable(PgVariable);
            if (type == DataSourceType.PostgreSQL && string.IsNullOrEmpty(connection)) Assert.Ignore(PgVariable + " が未設定");
            _dbFile = Path.Combine(Path.GetTempPath(), $"apiclient_test_{Guid.NewGuid():N}.db");
            _db = new DbAccessor([new DataSource { Name = Ds, DataSourceType = type, ConnectionString = type == DataSourceType.SQLite ? $"Data Source={_dbFile}" : connection! }]);
            var id = type == DataSourceType.SQLite ? "INTEGER PRIMARY KEY AUTOINCREMENT" : "BIGSERIAL PRIMARY KEY";
            await ExecuteAsync($"CREATE TABLE {Users} (id {id}, user_name TEXT, is_admin BOOLEAN, is_active BOOLEAN, session_stamp TEXT)");
            await ExecuteAsync($"INSERT INTO {Users} (user_name, is_admin, is_active) VALUES ('admin', true, true), ('batch', false, true), ('taro', false, true)");
            await ExecuteAsync($"CREATE TABLE {Clients} (id {id}, name TEXT, user_id BIGINT, allow_write BOOLEAN, is_enabled BOOLEAN, client_id TEXT UNIQUE, secret_hash TEXT, is_deleted BOOLEAN)");
            _design = CreateDesign();
            _client = new DbClientServices(_design, CreateIO) { CurrentUserId = "1", CurrentUserData = CreateUser("1", isAdmin: true) };
            _accounts = LoginAccountStore.Create(_design, _db);
            _apiClients = () => ApiClientStore.Create(_design, _db);
        }

        [TearDown]
        public async Task TearDownDb()
        {
            if (_db == null) return;
            if (type == DataSourceType.PostgreSQL)
            {
                await ExecuteAsync($"DROP TABLE IF EXISTS {Users}");
                await ExecuteAsync($"DROP TABLE IF EXISTS {Clients}");
            }
            await _db.DisposeAsync();
            SqliteTestDb.Delete(_dbFile);
        }

        static ModuleData CreateUser(string id, bool isAdmin)
        {
            var user = new ModuleData { Name = "AppUser" };
            user.Fields["Id"] = new IdFieldData { Value = id };
            user.Fields["IsAdmin"] = new BooleanFieldData { Value = isAdmin };
            return user;
        }

        Task ExecuteAsync(string sql) => _db.ExecuteAsync(Ds, sql, new());

        async Task<IDictionary<string, object>> RowAsync() => (await _db.QueryAsync(Ds, $"SELECT * FROM {Clients}", new())).Single();

        ModuleDataIO CreateIO() => new(_design, this, _db, new TemporaryFileManager(_db, [], new List<IFileStorage>()));

        DesignData CreateDesign()
        {
            var design = new DesignData();
            design.AppSettings.CurrentUserModuleDesignName = "AppUser";
            var user = new ModuleDesign { Name = "AppUser", DataSourceName = Ds, DbTable = Users };
            user.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            user.Fields.Add(new TextFieldDesign { Name = "UserName", DbColumn = "user_name" });
            user.Fields.Add(new BooleanFieldDesign { Name = "IsAdmin", DbColumn = "is_admin" });
            user.Fields.Add(new BooleanFieldDesign { Name = "IsActive", DbColumn = "is_active" });
            user.Fields.Add(new LoginAccountContractFieldDesign { Name = "LoginAccount", LoginName = "UserName", IsActive = "IsActive", DbColumnSessionStamp = "session_stamp" });
            design.AddModule(user);

            var client = new ModuleDesign { Name = "ApiClient", DataSourceName = Ds, DbTable = Clients };
            client.UserWriteCondition.ModuleName = "AppUser";
            client.UserWriteCondition.Condition = new FieldValueMatchCondition { SearchTargetVariable = "IsAdmin.Value", Comparison = MatchComparison.Equal, Value = new BooleanValue { Value = true } };
            client.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            client.Fields.Add(new TextFieldDesign { Name = "ClientName", DbColumn = "name", IsRequired = true });
            client.Fields.Add(new LinkFieldDesign
            {
                Name = "RunAs", DbColumn = "user_id", ValueVariable = "Id.Value", DisplayTextVariable = "UserName.Value", SearchCondition = new SearchCondition { ModuleName = "AppUser" },
            });
            client.Fields.Add(new BooleanFieldDesign { Name = "AllowWrite", DbColumn = "allow_write" });
            client.Fields.Add(new BooleanFieldDesign { Name = "IsEnabled", DbColumn = "is_enabled" });
            client.Fields.Add(new TextFieldDesign { Name = "ClientId", DbColumn = "client_id" });
            client.Fields.Add(new BooleanFieldDesign { Name = "LogicalDelete", DbColumn = "is_deleted" });
            client.Fields.Add(new ApiClientFieldDesign
            {
                Name = "Api", NameField = "ClientName", UserField = "RunAs", AllowWriteField = "AllowWrite", IsEnabledField = "IsEnabled",
                ClientIdField = "ClientId", DbColumnSecretHash = "secret_hash",
            });
            design.AddModule(client);
            return design;
        }

        ApiClientFieldDesign FieldDesign => _design.Modules.Find("ApiClient")!.Fields.OfType<ApiClientFieldDesign>().Single();

        static ApiClientField Field(Module module) => (ApiClientField)module.GetField("Api")!;

        static string? ClientIdOf(Module module) => ((TextField)module.GetField("ClientId")!).Value;

        async Task<Module> NewAsync(bool allowWrite = false, string user = "2")
        {
            var module = await _client.CreateNewAsync("ApiClient");
            await ((TextField)module.GetField("ClientName")!).SetValueAsync("夜間バッチ");
            await ((LinkField)module.GetField("RunAs")!).SetValueAsync(user);
            await ((BooleanField)module.GetField("AllowWrite")!).SetValueAsync(allowWrite);
            await ((BooleanField)module.GetField("IsEnabled")!).SetValueAsync(true);
            return module;
        }

        async Task<(Module Module, string ClientId, string Secret)> IssueAsync(bool allowWrite = false)
        {
            var module = await NewAsync(allowWrite);
            Assert.That(await Field(module).IssueAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            var issued = Field(module).Issued!;
            return (module, issued.ClientId, issued.Secret);
        }

        Task<HttpResponseMessage> RequestTokenAsync(string clientId, string secret, string? scope = null)
        {
            var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = clientId, ["client_secret"] = secret };
            if (scope != null) form["scope"] = scope;
            return TokenAsync(form);
        }

        async Task<string> AccessTokenAsync(string clientId, string secret)
        {
            var response = await RequestTokenAsync(clientId, secret);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
            var token = await JsonAsync(response);
            Assert.That(token.TryGetProperty("refresh_token", out _), Is.False);
            return token.GetProperty("access_token").GetString()!;
        }

        Task<HttpStatusCode> ReadAsync(string token) => CallAsync(token, "api/v1/records");
        Task<HttpStatusCode> WriteAsync(string token) => CallAsync(token, "api/v1/records", HttpMethod.Post);

        [Test]
        public async Task 新規の行で発行すると行が追加されそのIDと秘密で選んだユーザーとしてつなげる()
        {
            var (module, clientId, secret) = await IssueAsync();
            Assert.That(clientId, Does.Match("^cli_[0-9a-f]{32}$"));
            Assert.That(secret, Does.Match("^[A-Za-z0-9_-]{43}$"));
            Assert.That((await RowAsync())["client_id"], Is.EqualTo(clientId));
            Assert.That(module.IsNewData, Is.False);
            Assert.That(module.IsModified, Is.False);

            var token = await AccessTokenAsync(clientId, secret);
            var body = (await (await SendAsync(HttpMethod.Get, "api/v1/records", bearer: token)).Content.ReadAsStringAsync()).Split('|');
            Assert.That(body[0], Is.EqualTo("2"));
            Assert.That(body[1], Is.EqualTo("batch"));
            Assert.That(body[3], Is.EqualTo(clientId));

            //ヘッダーでの認証でも取れる
            var basic = await TokenAsync(new() { ["grant_type"] = "client_credentials" }, basic: $"{clientId}:{secret}");
            Assert.That(basic.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task 秘密は送信にもDBにも画面の読み出しにも出ない()
        {
            var (_, clientId, secret) = await IssueAsync();
            var hash = (string)(await RowAsync())["secret_hash"];
            Assert.That(hash, Does.Match("^[0-9a-f]{64}$"));
            Assert.That(JsonConverterEx.SerializeObject(_client.SubmitCalls), Does.Contain(hash).And.Not.Contain(secret));
            Assert.That((await RowAsync()).Values.Select(e => e?.ToString() ?? string.Empty), Has.None.Contains(secret));

            var read = JsonConverterEx.SerializeObject(await CreateIO().GetListAsync(new SearchCondition { ModuleName = "ApiClient" }, 0));
            Assert.That(read, Does.Contain(clientId).And.Not.Contain(hash).And.Not.Contain(secret));
        }

        [Test]
        public async Task 書き込みを許さなければ読むだけで許した分も後から取り消せる()
        {
            var (module, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            Assert.That(await ReadAsync(token), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await CallAsync(token, "mcp"), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await WriteAsync(token), Is.EqualTo(HttpStatusCode.Forbidden));
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret, "data.write"), "invalid_scope");

            await SetAsync(module, "AllowWrite", true);
            var writable = await AccessTokenAsync(clientId, secret);
            Assert.That(await WriteAsync(writable), Is.EqualTo(HttpStatusCode.OK));
            //読むだけの口では、書くスコープは出ない・効かない
            Assert.That(await CallAsync(writable, "mcp", HttpMethod.Post), Is.EqualTo(HttpStatusCode.Forbidden));

            await SetAsync(module, "AllowWrite", false);
            Assert.That(await WriteAsync(writable), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await ReadAsync(writable), Is.EqualTo(HttpStatusCode.OK));
        }

        static async Task SetAsync(Module module, string field, bool value)
        {
            await ((BooleanField)module.GetField(field)!).SetValueAsync(value);
            Assert.That(await module.SubmitAsync(), Is.True);
        }

        async Task AssertStoppedAsync(string token, string clientId, string secret, string error = "invalid_client")
        {
            Assert.That(await ReadAsync(token), Is.EqualTo(HttpStatusCode.Unauthorized));
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret), error);
        }

        [Test]
        public async Task 無効にすると発行済みのトークンも使えず有効に戻すとまたつなげる()
        {
            var (module, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            await SetAsync(module, "IsEnabled", false);
            await AssertStoppedAsync(token, clientId, secret);

            //ほかの項目だけの保存で、ID と秘密は変わらない
            await SetAsync(module, "IsEnabled", true);
            Assert.That(await ReadAsync(token), Is.EqualTo(HttpStatusCode.OK));
            await AccessTokenAsync(clientId, secret);
        }

        [TestCase("DELETE FROM {0}")]
        [TestCase("UPDATE {0} SET is_deleted = true")]
        [TestCase("UPDATE {0} SET is_enabled = NULL")]
        [TestCase("UPDATE {0} SET user_id = NULL")]
        [TestCase("UPDATE {0} SET secret_hash = NULL")]
        [TestCase("UPDATE {0} SET secret_hash = 'xyz'")]
        [TestCase("UPDATE {0} SET client_id = NULL")]
        public async Task 削除や欠けた行ではつなげない(string sql)
        {
            var (_, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            await ExecuteAsync(string.Format(sql, Clients));
            await AssertStoppedAsync(token, clientId, secret);
        }

        [Test]
        public async Task 秘密を作り直すとIDは変わらず前の秘密とトークンは使えない()
        {
            var (module, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);

            //確認で取り消せば何も変わらない
            var submits = _client.SubmitCalls.Count;
            Field(module).ClearIssued();
            Assert.That(await Field(module).IssueAsync(), Is.False);
            Assert.That(Field(module).Issued, Is.Null);
            Assert.That(_client.SubmitCalls.Count, Is.EqualTo(submits));
            Assert.That(await ReadAsync(token), Is.EqualTo(HttpStatusCode.OK));

            var ui = (DummyUIService)_client.Core.UIService;
            ui.MessageBoxAnswer = _ => Properties.Resources.ApiClient_Reissue;
            //開き直した画面でも同じ
            var reopened = await _client.OpenAsync("ApiClient", (await RowAsync())["id"].ToString()!);
            Assert.That(await Field(reopened).IssueAsync(), Is.True);
            Assert.That(ui.MessageBoxes.Last(), Is.EqualTo(FieldDesign.ReissueConfirmMessage));
            var issued = Field(reopened).Issued!;
            Assert.That(issued.ClientId, Is.EqualTo(clientId));
            Assert.That(issued.Secret, Is.Not.EqualTo(secret));
            await AssertStoppedAsync(token, clientId, secret);
            Assert.That(await ReadAsync(await AccessTokenAsync(clientId, issued.Secret)), Is.EqualTo(HttpStatusCode.OK));
        }

        //認証 (1 回目の読み出し) とトークンの発行 (2 回目の読み出し) の間に秘密を作り直された要求
        [Test]
        public async Task 認証の後に秘密を作り直された要求には新しい秘密のトークンを出さない()
        {
            var (_, clientId, secret) = await IssueAsync();
            var reads = 0;
            _apiClients = () =>
            {
                if (++reads == 2) ExecuteAsync($"UPDATE {Clients} SET secret_hash = '{new string('a', 64)}'").GetAwaiter().GetResult();
                return ApiClientStore.Create(_design, _db);
            };
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret), "invalid_client");
            Assert.That(reads, Is.EqualTo(2));
        }

        //画面に ID を置いていない・開いた後にほかの画面で発行した行
        [Test]
        public async Task 画面のIDが空でも保存済みのIDは変えない()
        {
            var (_, clientId, secret) = await IssueAsync();
            var opened = await _client.OpenAsync("ApiClient", (await RowAsync())["id"].ToString()!);
            await opened.GetField("ClientId")!.InitializeDataAsync(null);
            ((DummyUIService)_client.Core.UIService).MessageBoxAnswer = _ => Properties.Resources.ApiClient_Reissue;
            Assert.That(await Field(opened).IssueAsync(), Is.True);
            Assert.That(Field(opened).Issued!.ClientId, Is.EqualTo(clientId));
            Assert.That((await RowAsync())["client_id"], Is.EqualTo(clientId));
        }

        [Test]
        public async Task ほかの行を写した新規の行では新しいIDを発行する()
        {
            var (_, clientId, _) = await IssueAsync();
            var copied = await NewAsync();
            await ((TextField)copied.GetField("ClientId")!).SetValueAsync(clientId);
            Assert.That(await Field(copied).IssueAsync(), Is.True);
            Assert.That(Field(copied).Issued!.ClientId, Is.Not.EqualTo(clientId));
        }

        [Test]
        public async Task 動くユーザーを替えると前のユーザーのトークンは使えない()
        {
            var (module, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            await ((LinkField)module.GetField("RunAs")!).SetValueAsync("3");
            Assert.That(await module.SubmitAsync(), Is.True);
            Assert.That(await ReadAsync(token), Is.EqualTo(HttpStatusCode.Unauthorized));
            var body = await (await SendAsync(HttpMethod.Get, "api/v1/records", bearer: await AccessTokenAsync(clientId, secret))).Content.ReadAsStringAsync();
            Assert.That(body, Does.StartWith("3|taro|"));
        }

        [Test]
        public async Task 動くユーザーが停止か削除されるとつなげない()
        {
            var (_, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            await ExecuteAsync($"UPDATE {Users} SET is_active = false WHERE id = 2");
            await AssertStoppedAsync(token, clientId, secret, "invalid_grant");
            await ExecuteAsync($"DELETE FROM {Users} WHERE id = 2");
            await AssertStoppedAsync(token, clientId, secret, "invalid_grant");
        }

        [Test]
        public async Task 契約の無いアプリでは選んだユーザーのIdで動く()
        {
            _accounts = null;
            var (_, clientId, secret) = await IssueAsync();
            var body = await (await SendAsync(HttpMethod.Get, "api/v1/records", bearer: await AccessTokenAsync(clientId, secret))).Content.ReadAsStringAsync();
            Assert.That(body, Is.EqualTo($"2|2||{clientId}"));
        }

        [Test]
        public async Task 間違った秘密と知らないIDと人のログインの流れは断る()
        {
            var (_, clientId, secret) = await IssueAsync();
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret + "x"), "invalid_client");
            await AssertErrorAsync(await RequestTokenAsync(clientId, (string)(await RowAsync())["secret_hash"]), "invalid_client");
            await AssertErrorAsync(await TokenAsync(new() { ["grant_type"] = "client_credentials", ["client_id"] = clientId }), "invalid_request");
            await AssertErrorAsync(await RequestTokenAsync(clientId.ToUpperInvariant(), secret), "invalid_client");
            await AssertErrorAsync(await RequestTokenAsync("cli_" + new string('0', 32), secret), "invalid_client");
            await AssertErrorAsync(await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = "x", ["client_id"] = clientId, ["client_secret"] = secret }), "unauthorized_client");

            await SendAsync(HttpMethod.Get, "test-login?user=1");
            var authorize = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, Pkce().Challenge));
            Assert.That(authorize.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task 登録のモジュールが無ければ受けずメタデータにも出さない()
        {
            var (_, clientId, secret) = await IssueAsync();
            async Task<(string Grants, string Methods)> MetadataAsync()
            {
                var metadata = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-authorization-server"));
                return (metadata.GetProperty("grant_types_supported").ToString(), metadata.GetProperty("token_endpoint_auth_methods_supported").ToString());
            }
            var with = await MetadataAsync();
            Assert.That(with.Grants, Does.Contain("client_credentials"));
            Assert.That(with.Methods, Does.Contain("client_secret_basic").And.Contain("client_secret_post").And.Contain("none"));

            _apiClients = () => null;
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret), "invalid_client");
            var without = await MetadataAsync();
            Assert.That(without.Grants, Does.Not.Contain("client_credentials"));
            Assert.That(without.Methods, Does.Not.Contain("client_secret"));
        }

        [Test]
        public async Task 登録のモジュールが二つあっても自分で登録したクライアントは使える()
        {
            var other = new ModuleDesign { Name = "ApiClient2", DataSourceName = Ds, DbTable = Clients };
            other.Fields.Add(new ApiClientFieldDesign { Name = "Api" });
            var (_, clientId, secret) = await IssueAsync();
            _design.AddModule(other);
            Assert.That(async () => await RequestTokenAsync(clientId, secret), Throws.Exception.With.Message.Contain("only one ApiClientField"));
            Assert.That((await SendAsync(HttpMethod.Get, ".well-known/oauth-authorization-server")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task 書けない人は発行できず秘密も出ない()
        {
            //画面: 押せない
            _client.CurrentUserId = "3";
            _client.CurrentUserData = CreateUser("3", isAdmin: false);
            Assert.That(Field(await _client.CreateNewAsync("ApiClient")).CanIssue, Is.False);

            //画面を通さずに保存を送っても、サーバーが断る
            _client.CurrentUserData = CreateUser("3", isAdmin: true);
            _userId = "3";
            var module = await NewAsync();
            Assert.That(await Field(module).IssueAsync(), Is.False);
            Assert.That(Field(module).Issued, Is.Null);
            Assert.That(ClientIdOf(module), Is.Null.Or.Empty);
            Assert.That(_client.SubmitCalls, Has.Count.EqualTo(1));
            Assert.That(await _db.QueryAsync(Ds, $"SELECT * FROM {Clients}", new()), Is.Empty);
        }

        //失敗した後の通常の保存で、ID の列に長さ 0 の文字を書かない (一意制約で 2 行目から保存できなくなる)
        [TestCase(true)]
        [TestCase(false)]
        public async Task 発行に失敗した後に通常の保存ができIDは空のまま(bool isNew)
        {
            for (var i = 0; i < 2; i++)
            {
                var module = await NewAsync();
                if (!isNew) Assert.That(await module.SubmitAsync(), Is.True);
                _userId = "3";
                Assert.That(await Field(module).IssueAsync(), Is.False);
                Assert.That(Field(module).Issued, Is.Null);
                _userId = "1";
                await ((TextField)module.GetField("ClientName")!).SetValueAsync("変更 " + i);
                Assert.That(await module.SubmitAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            }
            var rows = await _db.QueryAsync(Ds, $"SELECT client_id, secret_hash FROM {Clients}", new());
            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That(rows.SelectMany(e => e.Values), Has.All.Null.Or.All.EqualTo(DBNull.Value));
        }

        [Test]
        public async Task 発行せずに保存した行を開いて発行できる()
        {
            Assert.That(await (await NewAsync()).SubmitAsync(), Is.True);
            var opened = await _client.OpenAsync("ApiClient", (await RowAsync())["id"].ToString()!);
            Assert.That(await Field(opened).IssueAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            await AccessTokenAsync(Field(opened).Issued!.ClientId, Field(opened).Issued!.Secret);
        }

        [Test]
        public async Task 保存済みのIDを読めなければ発行しない()
        {
            var (_, clientId, secret) = await IssueAsync();
            var opened = await _client.OpenAsync("ApiClient", (await RowAsync())["id"].ToString()!);
            var submits = _client.SubmitCalls.Count;
            _client.ReturnsNothing = true;
            Assert.That(await Field(opened).IssueAsync(), Is.False);
            Assert.That(_client.SubmitCalls.Count, Is.EqualTo(submits));
            await AccessTokenAsync(clientId, secret);
        }

        //保存は通って読み直しだけが失敗すると、新しい秘密は誰も見ていない。「失敗」とは言わず、発行し直しを案内する
        [Test]
        public async Task 保存の後の読み直しに失敗したら発行し直しを案内する()
        {
            var module = await NewAsync();
            _client.ReturnsNothing = true;
            Assert.That(await Field(module).IssueAsync(), Is.False);
            Assert.That(Field(module).Issued, Is.Null);
            Assert.That((await RowAsync())["secret_hash"], Is.Not.Null.And.Not.EqualTo(DBNull.Value));
            Assert.That(((DummyUIService)_client.Core.UIService).Errors, Is.EqualTo(new[] { Properties.Resources.ApiClient_SaveUnknown }));

            //開き直せば、ID はそのままで秘密を作り直せる
            _client.ReturnsNothing = false;
            var opened = await _client.OpenAsync("ApiClient", (await RowAsync())["id"].ToString()!);
            var clientId = ClientIdOf(opened);
            Assert.That(clientId, Does.StartWith("cli_"));
            ((DummyUIService)_client.Core.UIService).MessageBoxAnswer = _ => Properties.Resources.ApiClient_Reissue;
            Assert.That(await Field(opened).IssueAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            Assert.That(Field(opened).Issued!.ClientId, Is.EqualTo(clientId));
            await AccessTokenAsync(clientId!, Field(opened).Issued!.Secret);
        }

        [Test]
        public async Task 必須の項目が空なら保存しない()
        {
            var module = await _client.CreateNewAsync("ApiClient");
            Assert.That(await Field(module).IssueAsync(), Is.False);
            Assert.That(_client.SubmitCalls, Is.Empty);
        }

        [Test]
        public async Task 発行せずに保存した行はIDが空()
        {
            var module = await NewAsync();
            Assert.That(await module.SubmitAsync(), Is.True);
            var row = await RowAsync();
            Assert.That(row["client_id"], Is.Null.Or.EqualTo(DBNull.Value));
            Assert.That(row["secret_hash"], Is.Null.Or.EqualTo(DBNull.Value));
        }

        List<int> CheckCodes()
            => FieldDesign.CheckDesign(new DesignCheckContext("ApiClient", _design, Utilities.CreateDataSource()))
                .Select(e => e.Code).Where(e => e.StartsWith(nameof(ApiClientFieldDesign))).Select(e => int.Parse(e.Split(':')[1])).Distinct().Order().ToList();

        [Test]
        public void デザインチェック()
        {
            Assert.That(CheckCodes(), Is.Empty);

            var module = _design.Modules.Find("ApiClient")!;
            FieldDesign.NameField = "";
            Assert.That(CheckCodes(), Is.EqualTo(new[] { 1 }));
            FieldDesign.NameField = "ClientName";

            var link = module.Fields.OfType<LinkFieldDesign>().Single();
            link.ValueVariable = "UserName.Value";
            Assert.That(CheckCodes(), Is.EqualTo(new[] { 2 }));
            link.ValueVariable = "Id.Value";
            link.SearchCondition.ModuleName = "ApiClient";
            Assert.That(CheckCodes(), Is.EqualTo(new[] { 2 }));
            link.SearchCondition.ModuleName = "AppUser";

            var condition = module.UserWriteCondition.Condition;
            foreach (var empty in new MatchConditionBase?[] { null, new MultiMatchCondition(), new MultiMatchCondition { Children = [new MultiMatchCondition()] }, new FieldValueMatchConditionNonNull { SearchTargetVariable = "IsAdmin.Value" } })
            {
                module.UserWriteCondition.Condition = empty;
                Assert.That(CheckCodes(), Is.EqualTo(new[] { 3 }));
            }
            module.UserWriteCondition.Condition = condition;

            var other = new ModuleDesign { Name = "Other" };
            other.Fields.Add(new ApiClientFieldDesign { Name = "Api" });
            module.DbTable = "";
            _design.AddModule(other);
            Assert.That(CheckCodes(), Is.EqualTo(new[] { 4, 5 }));
        }
    }
}
