using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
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
    /// キーでのアクセス (ApiAccessField + ApiAccessStore)。画面で発行した ID と秘密で、認可サーバーのトークンを取って口を呼ぶところまで通す。
    /// </summary>
    [TestFixture(DataSourceType.SQLite)]
    [TestFixture(DataSourceType.PostgreSQL)]
    public class ApiAccessFieldTest(DataSourceType type) : ApiAccessTestBase(type)
    {
        static string? ClientIdOf(Module module) => ((TextField)module.GetField("ClientId")!).Value;

        //連携用の人に、キーでの REST と MCP の読み取りだけを許しておく
        [SetUp]
        public Task AllowRead() => AllowAsync("2", "allow_key", "allow_rest", "allow_mcp");

        async Task<Module> NewAsync(string name = "neo")
        {
            var module = await _client.CreateNewAsync("AppUser");
            await ((TextField)module.GetField("UserName")!).SetValueAsync(name);
            foreach (var field in new[] { "IsActive", "AllowKey", "AllowRest" }) await ((BooleanField)module.GetField(field)!).SetValueAsync(true);
            return module;
        }

        static async Task SetAsync(Module module, string field, bool value)
        {
            await ((BooleanField)module.GetField(field)!).SetValueAsync(value);
            Assert.That(await module.SubmitAsync(), Is.True);
        }

        async Task AssertStoppedAsync(string token, string clientId, string secret, string error = "invalid_client")
        {
            await AssertCallsAsync(token, 401, 401, 401, 401);
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret), error);
        }

        [Test]
        public async Task 新規の行で発行すると行が追加されそのIDと秘密でその人としてつなげる()
        {
            var module = await NewAsync();
            Assert.That(await Field(module).IssueAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            var (clientId, secret) = Field(module).Issued!;
            Assert.That(clientId, Does.Match("^cli_[0-9a-f]{32}$"));
            Assert.That(secret, Does.Match("^[A-Za-z0-9_-]{43}$"));
            var id = module.GetIdText();
            Assert.That((await RowAsync(id))["client_id"], Is.EqualTo(clientId));
            Assert.That(module.IsNewData, Is.False);
            Assert.That(module.IsModified, Is.False);

            var token = await AccessTokenAsync(clientId, secret);
            var body = (await (await SendAsync(HttpMethod.Get, "api/v1/records", bearer: token)).Content.ReadAsStringAsync()).Split('|');
            Assert.That((body[0], body[1], body[3]), Is.EqualTo((id, "neo", clientId)));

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

            var read = JsonConverterEx.SerializeObject(await CreateIO().GetListAsync(new SearchCondition { ModuleName = "AppUser" }, 0));
            Assert.That(read, Does.Contain(clientId).And.Not.Contain(hash).And.Not.Contain(secret));
        }

        [Test]
        public async Task 書き込みを許さなければ読むだけで許した分も後から取り消せる()
        {
            var (module, clientId, secret) = await IssueAsync();
            var response = await SucceededAsync(await RequestTokenAsync(clientId, secret, "data.read data.write"));
            Assert.That(response.GetProperty("scope").GetString(), Is.EqualTo("data.read"));
            await AssertCallsAsync(response.GetProperty("access_token").GetString()!, 200, 403, 200, 403);
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret, "data.write"), "invalid_scope");

            await SetAsync(module, "AllowWrite", true);
            //読むだけのときに取ったトークンでは書けないまま
            await AssertCallsAsync(response.GetProperty("access_token").GetString()!, 200, 403, 200, 403);
            var writable = await AccessTokenAsync(clientId, secret);
            await AssertCallsAsync(writable, 200, 200, 200, 200);

            await SetAsync(module, "AllowWrite", false);
            await AssertCallsAsync(writable, 200, 403, 200, 403);
        }

        [Test]
        public async Task キーでのアクセスを外すと発行済みのトークンも使えず戻すとまたつなげる()
        {
            var (module, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            await SetAsync(module, "AllowKey", false);
            await AssertStoppedAsync(token, clientId, secret);
            //ログインでのアクセスを許していても、キーではつなげない
            await SetAsync(module, "AllowLogin", true);
            await AssertStoppedAsync(token, clientId, secret);

            //ほかの項目だけの保存で、ID と秘密は変わらない
            await SetAsync(module, "AllowKey", true);
            await AssertCallsAsync(token, 200, 403, 200, 403);
            await AccessTokenAsync(clientId, secret);
        }

        [Test]
        public async Task 許していない人の行でもキーは発行できるが許すまでつなげない()
        {
            var (_, clientId, secret) = await IssueAsync("3");
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret), "invalid_client");
            await AllowAsync("3", "allow_key");
            //つなぎ方を許しても、使える口が 1 つも無ければトークンは出ない
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret), "invalid_target");
            await AllowAsync("3", "allow_key", "allow_rest");
            await AssertCallsAsync(await AccessTokenAsync(clientId, secret), 200, 403, 401, 401);
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task 許していない口は宛先にできず呼べない(bool isRest)
        {
            var (allowed, allowedUrl, deniedUrl) = isRest ? ("allow_rest", RestUrl, McpUrl) : ("allow_mcp", McpUrl, RestUrl);
            await AllowAsync("2", "allow_key", allowed, "allow_write");
            var (_, clientId, secret) = await IssueAsync();
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret, resource: deniedUrl), "invalid_target");

            var token = await AccessTokenAsync(clientId, secret);
            var onlyAllowed = await AccessTokenAsync(clientId, secret, allowedUrl);
            foreach (var e in new[] { token, onlyAllowed })
            {
                if (isRest) await AssertCallsAsync(e, 200, 200, 401, 401);
                else await AssertCallsAsync(e, 401, 401, 200, 200);
            }

            //後から許しても、前に取ったトークンの宛先は増えない。取り直せば使える
            await AllowAsync("2", "allow_key", "allow_rest", "allow_mcp");
            Assert.That(isRest ? await ReadMcpAsync(token) : await ReadRestAsync(token), Is.EqualTo(HttpStatusCode.Unauthorized));
            var both = await AccessTokenAsync(clientId, secret);
            await AssertCallsAsync(both, 200, 403, 200, 403);

            //両方の口のトークンも、外した口だけがすぐに使えなくなる
            await AllowAsync("2", "allow_key", allowed);
            if (isRest) await AssertCallsAsync(both, 200, 403, 401, 401);
            else await AssertCallsAsync(both, 401, 401, 200, 403);
        }

        [TestCase("DELETE FROM {0} WHERE id = 2")]
        [TestCase("UPDATE {0} SET is_deleted = true WHERE id = 2")]
        [TestCase("UPDATE {0} SET allow_key = NULL WHERE id = 2")]
        [TestCase("UPDATE {0} SET secret_hash = NULL WHERE id = 2")]
        [TestCase("UPDATE {0} SET secret_hash = 'xyz' WHERE id = 2")]
        [TestCase("UPDATE {0} SET client_id = NULL WHERE id = 2")]
        //大文字・小文字の違う ID (区別しない照合順序の DB では、行は合う)
        [TestCase("UPDATE {0} SET client_id = upper(client_id) WHERE id = 2")]
        //同じ ID の行が 2 つ (一意制約の無い表)
        [TestCase("DROP INDEX ux_{0}", "UPDATE {0} SET client_id = (SELECT client_id FROM {0} WHERE id = 2), allow_key = true, allow_rest = true, allow_mcp = true WHERE id = 3")]
        public async Task 削除や欠けた行や紛らわしい行ではつなげない(params string[] statements)
        {
            var (_, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            foreach (var sql in statements) await ExecuteAsync(string.Format(sql, Users));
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
            Assert.That(await ReadRestAsync(token), Is.EqualTo(HttpStatusCode.OK));

            var ui = (DummyUIService)_client.Core.UIService;
            ui.MessageBoxAnswer = _ => Properties.Resources.ApiAccess_Reissue;
            //開き直した画面でも同じ
            var reopened = await _client.OpenAsync("AppUser", "2");
            Assert.That(await Field(reopened).IssueAsync(), Is.True);
            Assert.That(ui.MessageBoxes.Last(), Is.EqualTo(FieldDesign.ReissueConfirmMessage));
            var issued = Field(reopened).Issued!;
            Assert.That(issued.ClientId, Is.EqualTo(clientId));
            Assert.That(issued.Secret, Is.Not.EqualTo(secret));
            await AssertStoppedAsync(token, clientId, secret);
            Assert.That(await ReadRestAsync(await AccessTokenAsync(clientId, issued.Secret)), Is.EqualTo(HttpStatusCode.OK));
        }

        //認証 (1 回目の読み出し) とトークンの発行 (2 回目の読み出し) の間に、秘密を作り直された・許可を外された要求
        [TestCase("secret_hash = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'", "invalid_client")]
        [TestCase("allow_key = false", "invalid_client")]
        [TestCase("allow_rest = false, allow_mcp = false", "invalid_target")]
        public async Task 認証の後に行を変えられた要求にはトークンを出さない(string change, string error)
        {
            var (_, clientId, secret) = await IssueAsync();
            var reads = 0;
            _apiAccess = () =>
            {
                if (++reads == 2) ExecuteAsync($"UPDATE {Users} SET {change} WHERE id = 2").GetAwaiter().GetResult();
                return ApiAccessStore.Create(_design, _db);
            };
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret), error);
            Assert.That(reads, Is.EqualTo(2));
        }

        //画面に ID を置いていない・開いた後にほかの画面で発行した行
        [Test]
        public async Task 画面のIDが空でも保存済みのIDは変えない()
        {
            var (_, clientId, _) = await IssueAsync();
            var opened = await _client.OpenAsync("AppUser", "2");
            await opened.GetField("ClientId")!.InitializeDataAsync(null);
            ((DummyUIService)_client.Core.UIService).MessageBoxAnswer = _ => Properties.Resources.ApiAccess_Reissue;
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

        //画面の保存ボタンを押す (検証してから保存する)
        async Task ClickSubmitAsync(Module module)
        {
            await ((SubmitButtonField)module.GetField("Submit")!).InvokeOnClick();
            Assert.That(((DummyUIService)_client.Core.UIService).Errors, Is.Empty, string.Join("\n", _client.Logger.ErrorList));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 発行済みのユーザーをコピーして保存すると写ったIDは空になり元のキーはそのまま使える(bool issues)
        {
            UserModule.Fields.Add(new SubmitButtonFieldDesign { Name = "Submit" });
            var (_, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            var before = await RowAsync();

            var module = await _client.OpenAsync("AppUser", "2");
            await module.CopyModuleAsync();
            Assert.That((module.IsNewData, ClientIdOf(module)), Is.EqualTo((true, clientId)));
            await ((TextField)module.GetField("UserName")!).SetValueAsync("batch2");
            if (issues) Assert.That(await Field(module).IssueAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            else await ClickSubmitAsync(module);

            var row = await RowAsync("4");
            Assert.That((row["user_name"], Convert.ToBoolean(row["allow_key"])), Is.EqualTo(((object)"batch2", true)));
            if (issues)
            {
                Assert.That(row["client_id"], Is.EqualTo(Field(module).Issued!.ClientId).And.Not.EqualTo(clientId));
                await AccessTokenAsync(Field(module).Issued!.ClientId, Field(module).Issued!.Secret);
            }
            else foreach (var column in new[] { "client_id", "secret_hash" }) Assert.That(row[column], Is.Null.Or.EqualTo(DBNull.Value));

            //元の行
            static string[] Texts(IDictionary<string, object> values) => values.Select(e => e.Key + "=" + e.Value).ToArray();
            Assert.That(Texts(await RowAsync()), Is.EqualTo(Texts(before)));
            Assert.That(await ReadRestAsync(token), Is.EqualTo(HttpStatusCode.OK));
            await AccessTokenAsync(clientId, secret);
        }

        [Test]
        public async Task 発行済みの行を保存してもIDは残る()
        {
            UserModule.Fields.Add(new SubmitButtonFieldDesign { Name = "Submit" });
            var (issued, clientId, secret) = await IssueAsync();
            var opened = await _client.OpenAsync("AppUser", "2");
            Assert.That(await opened.ValidateInput(), Is.True);
            Assert.That(ClientIdOf(opened), Is.EqualTo(clientId));

            //開き直した画面でも、発行した画面のままでも
            foreach (var module in new[] { opened, issued })
            {
                var name = "名前 " + _client.SubmitCalls.Count;
                await ((TextField)module.GetField("UserName")!).SetValueAsync(name);
                await ClickSubmitAsync(module);
                var row = await RowAsync();
                Assert.That((row["user_name"], row["client_id"]), Is.EqualTo(((object)name, (object)clientId)));
                await AccessTokenAsync(clientId, secret);
            }
        }

        [Test]
        public async Task キーをほかの人の行へ移すと前の持ち主のトークンは使えない()
        {
            var (_, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            await AllowAsync("3", "allow_key", "allow_rest", "allow_mcp");
            var hash = (await RowAsync())["secret_hash"];
            await ExecuteAsync($"UPDATE {Users} SET client_id = NULL, secret_hash = NULL WHERE id = 2");
            await ExecuteAsync($"UPDATE {Users} SET client_id = '{clientId}', secret_hash = '{hash}' WHERE id = 3");
            await AssertCallsAsync(token, 401, 401, 401, 401);
            var body = await (await SendAsync(HttpMethod.Get, "api/v1/records", bearer: await AccessTokenAsync(clientId, secret))).Content.ReadAsStringAsync();
            Assert.That(body, Does.StartWith("3|taro|"));
        }

        [Test]
        public async Task 停止中の人のキーではつなげない()
        {
            var (_, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            await ExecuteAsync($"UPDATE {Users} SET is_active = false WHERE id = 2");
            await AssertStoppedAsync(token, clientId, secret, "invalid_grant");
        }

        [Test]
        public async Task 契約の無いアプリでは行のIdで動く()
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

            await AllowAsync("2", "allow_key", "allow_login", "allow_rest", "allow_mcp");
            await SendAsync(HttpMethod.Get, "test-login?user=2");
            var authorize = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, Pkce().Challenge));
            Assert.That(authorize.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task キーを使わない設計ではメタデータにキーのつなぎ方を出さない()
        {
            await RestartAsync(new OAuthServerSettings { RedirectUris = [Callback] });
            await RemoveKeyAsync();
            var metadata = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-authorization-server"));
            Assert.That(metadata.GetProperty("grant_types_supported").ToString(), Does.Contain("authorization_code").And.Not.Contain("client_credentials"));
            Assert.That(metadata.GetProperty("token_endpoint_auth_methods_supported").ToString(), Does.Contain("none").And.Not.Contain("client_secret"));
        }

        [Test]
        public async Task 許可のフィールドの無いアプリではキーを受けずメタデータにも出さない()
        {
            var (_, clientId, secret) = await IssueAsync();
            await RestartAsync(new OAuthServerSettings { RedirectUris = [Callback] });
            async Task<(string Grants, string Methods)> MetadataAsync()
            {
                var metadata = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-authorization-server"));
                return (metadata.GetProperty("grant_types_supported").ToString(), metadata.GetProperty("token_endpoint_auth_methods_supported").ToString());
            }
            var with = await MetadataAsync();
            Assert.That(with.Grants, Does.Contain("client_credentials"));
            Assert.That(with.Methods, Does.Contain("client_secret_basic").And.Contain("client_secret_post").And.Contain("none"));

            UserModule.Fields.Remove(FieldDesign);
            Assert.That(ApiAccessStore.Create(_design, _db), Is.Null);
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret), "invalid_client");
            var without = await MetadataAsync();
            Assert.That(without.Grants, Does.Not.Contain("client_credentials"));
            Assert.That(without.Methods, Does.Not.Contain("client_secret"));
        }

        [Test]
        public async Task 書けない人は発行できず秘密も出ない()
        {
            //画面: 押せない
            _client.CurrentUserId = "3";
            _client.CurrentUserData = CreateUser("3", isAdmin: false);
            Assert.That(Field(await _client.OpenAsync("AppUser", "2")).CanIssue, Is.False);

            //画面を通さずに保存を送っても、サーバーが断る
            _client.CurrentUserData = CreateUser("3", isAdmin: true);
            _userId = "3";
            var module = await _client.OpenAsync("AppUser", "2");
            Assert.That(await Field(module).IssueAsync(), Is.False);
            Assert.That(Field(module).Issued, Is.Null);
            Assert.That(ClientIdOf(module), Is.Null.Or.Empty);
            Assert.That(_client.SubmitCalls, Has.Count.EqualTo(1));
            Assert.That((await RowAsync())["client_id"], Is.Null.Or.EqualTo(DBNull.Value));
        }

        [Test]
        public async Task 管理者でなければ自分の許可も書き換えられない()
        {
            var (_, clientId, secret) = await IssueAsync();
            //画面を通さずに保存を送っても、サーバーが断る
            _userId = _client.CurrentUserId = "2";
            foreach (var field in new[] { "AllowKey", "AllowLogin", "AllowRest", "AllowMcp", "AllowWrite" })
            {
                var module = await _client.OpenAsync("AppUser", "2");
                var flag = (BooleanField)module.GetField(field)!;
                await flag.SetValueAsync(flag.Value != true);
                Assert.That(await module.SubmitAsync(), Is.Not.True, field);
            }
            await AssertCallsAsync(await AccessTokenAsync(clientId, secret), 200, 403, 200, 403);
        }

        //本人が自分の行を書けるアプリ: 名前は直せるが、許可の書き換えもキーの発行も PermissionField で断る
        [Test]
        public async Task 項目の権限で守れば本人は許可もキーも変えられない()
        {
            UserModule.UserWriteCondition.Condition = null;
            UserModule.Fields.Add(CreatePermission(Protected));
            var (_, clientId, secret) = await IssueAsync();
            _userId = _client.CurrentUserId = "2";

            //画面: 許可の項目は書けず、発行も押せない
            var admin = _client.CurrentUserData;
            _client.CurrentUserData = CreateUser("2", isAdmin: false);
            var opened = await _client.OpenAsync("AppUser", "2");
            Assert.That(((BooleanField)opened.GetField("AllowWrite")!).IsViewOnly, Is.True);
            Assert.That(Field(opened).CanIssue, Is.False);
            await ((TextField)opened.GetField("UserName")!).SetValueAsync("新しい名前");
            Assert.That(await opened.SubmitAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));

            //画面を通さずに保存を送っても、サーバーが断る
            _client.CurrentUserData = admin;
            foreach (var field in new[] { "AllowKey", "AllowLogin", "AllowRest", "AllowMcp", "AllowWrite" })
            {
                var module = await _client.OpenAsync("AppUser", "2");
                var flag = (BooleanField)module.GetField(field)!;
                await flag.SetValueAsync(flag.Value != true);
                Assert.That(await module.SubmitAsync(), Is.Not.True, field);
            }
            ((DummyUIService)_client.Core.UIService).MessageBoxAnswer = _ => Properties.Resources.ApiAccess_Reissue;
            var issuing = await _client.OpenAsync("AppUser", "2");
            Assert.That(await Field(issuing).IssueAsync(), Is.False);
            Assert.That(Field(issuing).Issued, Is.Null);
            await AssertCallsAsync(await AccessTokenAsync(clientId, secret), 200, 403, 200, 403);
        }

        static readonly string[] Protected = ["AllowKey", "AllowLogin", "AllowRest", "AllowMcp", "AllowWrite", "ClientId", "Api"];

        static PermissionFieldDesign CreatePermission(params string[] targets) => new()
        {
            Name = "Permission", TargetFields = [.. targets], WriteCondition = new ModuleMatchCondition { ModuleName = "AppUser", Condition = IsTrue("CurrentUser.IsAdmin.Value") },
        };

        //失敗した後の通常の保存で、ID の列に長さ 0 の文字を書かない (一意制約で 2 行目から保存できなくなる)
        [TestCase(true)]
        [TestCase(false)]
        public async Task 発行に失敗した後に通常の保存ができIDは空のまま(bool isNew)
        {
            for (var i = 0; i < 2; i++)
            {
                var module = await NewAsync("neo" + i);
                if (!isNew) Assert.That(await module.SubmitAsync(), Is.True);
                _userId = "3";
                Assert.That(await Field(module).IssueAsync(), Is.False);
                Assert.That(Field(module).Issued, Is.Null);
                _userId = "1";
                await ((TextField)module.GetField("UserName")!).SetValueAsync("変更 " + i);
                Assert.That(await module.SubmitAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            }
            var rows = await _db.QueryAsync(Ds, $"SELECT client_id, secret_hash FROM {Users} WHERE id > 3", new());
            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That(rows.SelectMany(e => e.Values), Has.All.Null.Or.All.EqualTo(DBNull.Value));
        }

        [Test]
        public async Task 発行せずに保存した行はIDが空で後から開いて発行できる()
        {
            var module = await NewAsync();
            Assert.That(await module.SubmitAsync(), Is.True);
            var id = module.GetIdText();
            var row = await RowAsync(id);
            foreach (var column in new[] { "client_id", "secret_hash" }) Assert.That(row[column], Is.Null.Or.EqualTo(DBNull.Value));
            var (_, clientId, secret) = await IssueAsync(id);
            await AccessTokenAsync(clientId, secret);
        }

        [Test]
        public async Task 保存済みのIDを読めなければ発行しない()
        {
            var (_, clientId, secret) = await IssueAsync();
            var opened = await _client.OpenAsync("AppUser", "2");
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
            Assert.That((await RowAsync("4"))["secret_hash"], Is.Not.Null.And.Not.EqualTo(DBNull.Value));
            Assert.That(((DummyUIService)_client.Core.UIService).Errors, Is.EqualTo(new[] { Properties.Resources.ApiAccess_SaveUnknown }));

            //開き直せば、ID はそのままで秘密を作り直せる
            _client.ReturnsNothing = false;
            var opened = await _client.OpenAsync("AppUser", "4");
            var clientId = ClientIdOf(opened);
            Assert.That(clientId, Does.StartWith("cli_"));
            ((DummyUIService)_client.Core.UIService).MessageBoxAnswer = _ => Properties.Resources.ApiAccess_Reissue;
            Assert.That(await Field(opened).IssueAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            Assert.That(Field(opened).Issued!.ClientId, Is.EqualTo(clientId));
            await AccessTokenAsync(clientId!, Field(opened).Issued!.Secret);
        }

        [Test]
        public async Task 必須の項目が空なら保存しない()
        {
            var module = await _client.CreateNewAsync("AppUser");
            Assert.That(await Field(module).IssueAsync(), Is.False);
            Assert.That(_client.SubmitCalls, Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task キーを使わない設計ではキーを受けず発行もできない(bool removesColumns)
        {
            var (_, clientId, secret) = await IssueAsync();
            var token = await AccessTokenAsync(clientId, secret);
            Assert.That(Field(await _client.OpenAsync("AppUser", "2")).CanIssue, Is.True);

            //クライアント ID と秘密の列は、残っていても無くてもよい
            if (removesColumns) await RemoveKeyAsync();
            else FieldDesign.AllowKeyField = "";
            await AssertStoppedAsync(token, clientId, secret);
            Assert.That(await ApiAccessStore.Create(_design, _db)!.FindByClientIdAsync(clientId), Is.Null);

            //画面: 発行は押せない。ユーザーの追加と更新はいつもどおりできる
            var opened = await _client.OpenAsync("AppUser", "2");
            Assert.That(Field(opened).CanIssue, Is.False);
            var submits = _client.SubmitCalls.Count;
            Assert.That(await Field(opened).IssueAsync(), Is.False);
            Assert.That(_client.SubmitCalls.Count, Is.EqualTo(submits));
            foreach (var module in new[] { opened, await NewAsync() })
            {
                await ((TextField)module.GetField("UserName")!).SetValueAsync("新しい名前");
                Assert.That(await module.ValidateInput(), Is.True);
                Assert.That(await module.SubmitAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
                Assert.That((await RowAsync(module.GetIdText()))["user_name"], Is.EqualTo("新しい名前"));
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task キーと口1つをチェック1つにした設計ではその口を読むだけになる(bool isRest)
        {
            var (role, flag, column, deniedUrl) = isRest ? ("AllowRestField", "AllowRest", "allow_rest", McpUrl) : ("AllowMcpField", "AllowMcp", "allow_mcp", RestUrl);
            UseOnly("AllowKeyField", role);
            FieldDesign.AllowKeyField = flag;
            var (_, clientId, secret) = await IssueAsync();

            //役割に指定していない列は、オンでも使わない
            var unused = new[] { "allow_key", "allow_login", "allow_rest", "allow_mcp", "allow_write" }.Where(e => e != column).ToArray();
            await AllowAsync("2", unused);
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret), "invalid_client");

            await AllowAsync("2", [column, .. unused]);
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret, "data.write"), "invalid_scope");
            await AssertErrorAsync(await RequestTokenAsync(clientId, secret, resource: deniedUrl), "invalid_target");
            var response = await SucceededAsync(await RequestTokenAsync(clientId, secret, "data.read data.write"));
            Assert.That(response.GetProperty("scope").GetString(), Is.EqualTo("data.read"));
            var token = response.GetProperty("access_token").GetString()!;
            if (isRest) await AssertCallsAsync(token, 200, 403, 401, 401);
            else await AssertCallsAsync(token, 401, 401, 200, 403);

            await AllowAsync("2", unused);
            await AssertStoppedAsync(token, clientId, secret);
        }

        List<(int Code, string Member)> Check(string moduleName = "AppUser")
            => _design.Modules.Find(moduleName)!.Fields.OfType<ApiAccessFieldDesign>().First().CheckDesign(new DesignCheckContext(moduleName, _design, Utilities.CreateDataSource()))
                .Where(e => e.Code.StartsWith(nameof(ApiAccessFieldDesign))).Select(e => (int.Parse(e.Code.Split(':')[1]), ((FieldDesignCheckInfo)e).Location.Member)).ToList();

        //フィールドの有無・型など、本体の共通の検査も含めた全部
        string[] CheckAll() => FieldDesign.CheckDesign(new DesignCheckContext("AppUser", _design, Utilities.CreateDataSource())).Select(e => e.Code + " " + e.Message).ToArray();

        [Test]
        public void デザインチェック_役割は使うものだけ指定すればよい()
        {
            Assert.That(Check(), Is.Empty);
            var before = CheckAll();
            foreach (var role in Roles)
            {
                var property = typeof(ApiAccessFieldDesign).GetProperty(role)!;
                var value = property.GetValue(FieldDesign);
                property.SetValue(FieldDesign, "");
                Assert.That(CheckAll(), Is.EqualTo(before), role);
                property.SetValue(FieldDesign, value);
            }

            //同じ項目を複数の役割に指定してもよい
            FieldDesign.AllowLoginField = FieldDesign.AllowKeyField = "AllowMcp";
            Assert.That(CheckAll(), Is.EqualTo(before));
        }

        [Test]
        public void デザインチェック_キーを使わなければクライアントIDと秘密の列は空でよい()
        {
            UseOnly("AllowLoginField", "AllowMcpField");
            (FieldDesign.ClientIdField, FieldDesign.DbColumnSecretHash) = ("", "");
            Assert.That(CheckAll(), Is.Empty);
            FieldDesign.AllowLoginField = "AllowMcp";
            Assert.That(CheckAll(), Is.Empty);
            FieldDesign.AllowKeyField = "AllowMcp";
            Assert.That(Check(), Is.EqualTo(new[] { (1, "ClientIdField"), (1, "DbColumnSecretHash") }));
        }

        [TestCase("AllowRestField,AllowMcpField,AllowWriteField", "AllowLoginField")]
        [TestCase("AllowKeyField,AllowLoginField,AllowWriteField", "AllowMcpField")]
        [TestCase("AllowWriteField", "AllowLoginField,AllowMcpField")]
        [TestCase("", "AllowLoginField,AllowMcpField")]
        public void デザインチェック_つなぎ方と口は1つずつ要る(string roles, string members)
        {
            UseOnly(roles.Split(','));
            Assert.That(Check(), Is.EqualTo(members.Split(',').Select(e => (6, e))));
            var messages = string.Join("\n", CheckAll());
            Assert.That(messages.Contains(Properties.Resources.ApiAccessCheck_NoConnection), Is.EqualTo(members.Contains("AllowLoginField")));
            Assert.That(messages.Contains(Properties.Resources.ApiAccessCheck_NoResource), Is.EqualTo(members.Contains("AllowMcpField")));
        }

        [Test]
        public void デザインチェック_キーを使うなら必須()
        {
            foreach (var name in new[] { "ClientIdField", "DbColumnSecretHash" })
            {
                var property = typeof(ApiAccessFieldDesign).GetProperty(name)!;
                var value = property.GetValue(FieldDesign);
                property.SetValue(FieldDesign, "");
                Assert.That(Check(), Is.EqualTo(new[] { (1, name) }));
                property.SetValue(FieldDesign, value);
            }
        }

        [Test]
        public void デザインチェック_役割のフィールドの型と存在()
        {
            int Count() => FieldDesign.CheckDesign(new DesignCheckContext("AppUser", _design, Utilities.CreateDataSource())).Count;
            var before = Count();
            FieldDesign.AllowMcpField = "Nothing";
            Assert.That(Count(), Is.GreaterThan(before));
            FieldDesign.AllowMcpField = "UserName";
            Assert.That(Count(), Is.GreaterThan(before));
            FieldDesign.AllowMcpField = "AllowMcp";
            FieldDesign.ClientIdField = "AllowMcp";
            Assert.That(Count(), Is.GreaterThan(before));
        }

        [Test]
        public void デザインチェック_ログインユーザーのモジュール以外と二つと表なし()
        {
            _design.AppSettings.CurrentUserModuleDesignName = "";
            Assert.That(Check().Select(e => e.Code), Is.EqualTo(new[] { 2 }));
            _design.AppSettings.CurrentUserModuleDesignName = "AppUser";

            var other = new ModuleDesign { Name = "Other" };
            other.Fields.Add(CreateField());
            _design.AddModule(other);
            Assert.That(Check().Select(e => e.Code), Is.EqualTo(new[] { 4 }));
            Assert.That(Check("Other").Select(e => e.Code).Distinct(), Is.EquivalentTo(new[] { 2, 3, 4, 5 }));

            //同じモジュールに 2 つでも、クエリのモジュールでも
            other.Fields.Clear();
            UserModule.Fields.Add(CreateField());
            Assert.That(Check().Select(e => e.Code), Is.EqualTo(new[] { 4 }));
            UserModule.Fields.RemoveAt(UserModule.Fields.Count - 1);
            UserModule.Fields.Add(new QueryFieldDesign { Name = "Query" });
            Assert.That(Check().Select(e => e.Code), Is.EqualTo(new[] { 5 }));
        }

        //守られていない項目の名前 (指摘の文章に入る) を、指摘の順に
        string[] Unprotected()
        {
            var checks = FieldDesign.CheckDesign(new DesignCheckContext("AppUser", _design, Utilities.CreateDataSource())).Where(e => e.Code.StartsWith(nameof(ApiAccessFieldDesign))).ToList();
            Assert.That(checks.Select(e => e.Code), Has.All.EqualTo(nameof(ApiAccessFieldDesign) + ":3"));
            return checks.Select(c => UserModule.Fields.Select(e => e.Name).Single(e => c.Message == string.Format(Properties.Resources.ApiAccessCheck_UnprotectedFormat, e))).ToArray();
        }

        [Test]
        public void デザインチェック_許可の項目とキーを書ける人を絞っていない()
        {
            //モジュールの書き込みの条件: 中身の無い条件は、無いものとして扱う
            Assert.That(Unprotected(), Is.Empty);
            foreach (var empty in new MatchConditionBase?[] { null, new MultiMatchCondition(), new MultiMatchCondition { Children = [new MultiMatchCondition()] }, new FieldValueMatchConditionNonNull { SearchTargetVariable = "IsAdmin.Value" } })
            {
                UserModule.UserWriteCondition.Condition = empty;
                Assert.That(Unprotected(), Is.EquivalentTo(Protected));
            }

            //PermissionField: 対象にした項目だけが守られる。条件が見る項目 (管理者の印) も守る
            string[] all = [.. Protected, "IsAdmin"];
            var permission = CreatePermission(all);
            UserModule.Fields.Add(permission);
            Assert.That(Unprotected(), Is.Empty);
            foreach (var name in all)
            {
                permission.TargetFields = all.Where(e => e != name).ToList();
                Assert.That(Unprotected(), Is.EqualTo(new[] { name }));
            }

            //2 つに分けて守ってもよい
            UserModule.Fields.Add(CreatePermission(all[^1]));
            Assert.That(Unprotected(), Is.Empty);
            UserModule.Fields.RemoveAt(UserModule.Fields.Count - 1);

            //除外モード: 挙げた項目だけが守られない
            permission.IsExcludeMode = true;
            permission.TargetFields = ["UserName"];
            Assert.That(Unprotected(), Is.Empty);
            permission.TargetFields = ["UserName", "AllowMcp"];
            Assert.That(Unprotected(), Is.EqualTo(new[] { "AllowMcp" }));

            //読み取りの条件だけでは守られない
            permission.TargetFields = [];
            (permission.ReadCondition, permission.WriteCondition) = (permission.WriteCondition, new ModuleMatchCondition());
            Assert.That(Unprotected(), Is.EquivalentTo(Protected));
        }

        [Test]
        public void デザインチェック_守るのは指定した役割の項目だけ()
        {
            UserModule.UserWriteCondition.Condition = null;
            UseOnly("AllowLoginField", "AllowMcpField");
            (FieldDesign.ClientIdField, FieldDesign.DbColumnSecretHash) = ("", "");
            Assert.That(Unprotected(), Is.EquivalentTo(new[] { "AllowLogin", "AllowMcp", "Api" }));

            var permission = ProtectBy(IsTrue("CurrentUser.IsAdmin.Value"), "AllowLogin", "AllowMcp", "Api", "IsAdmin");
            Assert.That(Unprotected(), Is.Empty);

            //チェック 1 つにした設計
            FieldDesign.AllowLoginField = "AllowMcp";
            permission.TargetFields.Remove("AllowLogin");
            Assert.That(Unprotected(), Is.Empty);
            permission.TargetFields.Remove("AllowMcp");
            //2 つの役割に指定した項目でも、指摘は 1 件
            Assert.That(Unprotected(), Is.EqualTo(new[] { "AllowMcp" }));
        }

        PermissionFieldDesign ProtectBy(MatchConditionBase condition, params string[] targets)
        {
            var permission = CreatePermission(targets);
            permission.WriteCondition.Condition = condition;
            UserModule.Fields.Add(permission);
            return permission;
        }

        [Test]
        public void デザインチェック_行の値を見る書き込み条件は守りに数えない()
        {
            var writable = UserModule.UserWriteCondition.Condition;
            UserModule.UserWriteCondition.Condition = null;
            var permission = ProtectBy(IsTrue("IsAdmin.Value"), [.. Protected, "IsAdmin"]);
            foreach (var condition in new MatchConditionBase[]
            {
                IsTrue("IsAdmin.Value"),
                new MultiMatchCondition { IsOrMatch = true, Children = [IsTrue("CurrentUser.IsAdmin.Value"), IsTrue("IsAdmin.Value")] },
                new MultiMatchCondition { Children = [IsTrue("CurrentUser.IsAdmin.Value"), new MultiMatchCondition { Children = [IsTrue("IsActive.Value")] }] },
            })
            {
                permission.WriteCondition.Condition = condition;
                Assert.That(Unprotected(), Is.EquivalentTo(Protected));
            }
            Assert.That(Check().Select(e => e.Member), Is.EquivalentTo(new[] { "AllowKeyField", "AllowLoginField", "AllowRestField", "AllowMcpField", "AllowWriteField", "ClientIdField", "Name" }));

            //モジュールを書ける人を絞ってあれば出ない
            UserModule.UserWriteCondition.Condition = writable;
            Assert.That(Unprotected(), Is.Empty);
        }

        [Test]
        public void デザインチェック_書き込み条件が見る項目も守る()
        {
            var writable = UserModule.UserWriteCondition.Condition;
            UserModule.UserWriteCondition.Condition = null;
            var permission = ProtectBy(IsTrue("CurrentUser.IsAdmin.Value"), Protected);
            Assert.That(Unprotected(), Is.EqualTo(new[] { "IsAdmin" }));
            Assert.That(Check(), Is.EqualTo(new[] { (3, "Name") }));

            UserModule.UserWriteCondition.Condition = writable;
            Assert.That(Unprotected(), Is.Empty);
            UserModule.UserWriteCondition.Condition = null;

            permission.TargetFields.Add("IsAdmin");
            Assert.That(Unprotected(), Is.Empty);
            permission.TargetFields.Remove("IsAdmin");

            //管理者の印を守る条件が、行の値を見るもの → 守りに数えない
            var admin = ProtectBy(IsTrue("IsAdmin.Value"), "IsAdmin");
            Assert.That(Unprotected(), Is.EqualTo(new[] { "IsAdmin" }));
            //別の項目を見るもの → その項目も守る
            admin.WriteCondition.Condition = IsTrue("CurrentUser.IsActive.Value");
            Assert.That(Unprotected(), Is.EqualTo(new[] { "IsActive" }));
            admin.TargetFields.Add("IsActive");
            Assert.That(Unprotected(), Is.Empty);
        }

        static FieldVariableMatchCondition AreEqual(string left, string right) => new() { SearchTargetVariable = left, Comparison = MatchComparison.Equal, Variable = right };

        [Test]
        public void デザインチェック_書き込み条件の右辺が見る項目も守る()
        {
            UserModule.UserWriteCondition.Condition = null;
            var permission = ProtectBy(AreEqual("CurrentUser.IsActive.Value", "CurrentUser.IsAdmin.Value"), [.. Protected, "IsActive"]);
            Assert.That(Unprotected(), Is.EqualTo(new[] { "IsAdmin" }));
            Assert.That(Check(), Is.EqualTo(new[] { (3, "Name") }));
            permission.TargetFields.Add("IsAdmin");
            Assert.That(Unprotected(), Is.Empty);
        }

        [TestCase("CurrentUser.IsAdmin.Value", "IsAdmin.Value")]
        [TestCase("IsAdmin.Value", "CurrentUser.IsAdmin.Value")]
        public void デザインチェック_どちらかの辺が行の項目の書き込み条件は守りに数えない(string left, string right)
        {
            UserModule.UserWriteCondition.Condition = null;
            ProtectBy(AreEqual(left, right), [.. Protected, "IsAdmin"]);
            Assert.That(Unprotected(), Is.EquivalentTo(Protected));
        }

        [Test]
        public void デザインチェック_誰も満たさない書き込み条件ではIdを守らなくてよい()
        {
            UserModule.UserWriteCondition.Condition = null;
            ProtectBy(new FieldValueMatchCondition { SearchTargetVariable = "CurrentUser.Id.Value", Comparison = MatchComparison.Equal, Value = new StringValue { Value = "__nobody__" } }, Protected);
            Assert.That(Unprotected(), Is.Empty);
        }

        //CurrentUser を付け忘れた条件 (IsAdmin.Value == true)。本体は、まだ無い行には行の値を見る条件を当てない
        [Test]
        public async Task 行の値を見る書き込み条件では管理者でない人が許可つきのユーザーを追加できるのでデザインチェックで止める()
        {
            UserModule.UserWriteCondition.Condition = null;
            var permission = ProtectBy(IsTrue("IsAdmin.Value"), [.. Protected, "IsAdmin"]);
            Assert.That(Unprotected(), Is.EquivalentTo(Protected));
            _userId = _client.CurrentUserId = "3";
            _client.CurrentUserData = CreateUser("3", isAdmin: false);

            //許可とクライアント ID を自分で決めた行
            async Task<bool?> AddAsync(string name, string clientId)
            {
                var module = await NewAsync(name);
                await ((TextField)module.GetField("ClientId")!).SetValueAsync(clientId);
                return await module.SubmitAsync();
            }
            Assert.That(await AddAsync("neo", "cli_chosen"), Is.True, string.Join("\n", _client.Logger.ErrorList));
            var row = await RowAsync("4");
            Assert.That((Convert.ToBoolean(row["allow_key"]), Convert.ToBoolean(row["allow_rest"]), row["client_id"]), Is.EqualTo((true, true, (object)"cli_chosen")));

            //発行もでき、作ったユーザーとしてつなげる
            var issuing = await NewAsync("neo2");
            Assert.That(await Field(issuing).IssueAsync(), Is.True, string.Join("\n", _client.Logger.ErrorList));
            var (clientId, secret) = Field(issuing).Issued!;
            Assert.That(await ReadRestAsync(await AccessTokenAsync(clientId, secret)), Is.EqualTo(HttpStatusCode.OK));

            //CurrentUser の条件なら、同じ操作をサーバーが断る (画面は管理者のつもりで送る)
            permission.WriteCondition.Condition = IsTrue("CurrentUser.IsAdmin.Value");
            Assert.That(Unprotected(), Is.Empty);
            _client.CurrentUserData = CreateUser("3", isAdmin: true);
            Assert.That(await AddAsync("neo3", "cli_chosen3"), Is.Not.True);
            Assert.That(await Field(await NewAsync("neo4")).IssueAsync(), Is.False);
            Assert.That(await _db.QueryAsync(Ds, $"SELECT id FROM {Users}", new()), Has.Count.EqualTo(5));
        }
    }
}
