using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Net;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Extras.Test.Auth
{
    /// <summary>人ごとの許可のうち、ログインして許可する流れ (自分で登録したクライアント) と、許可を見ないつなぎ方 (許可のフィールドの無いアプリ・設定で登録したクライアント)。</summary>
    [TestFixture(DataSourceType.SQLite)]
    [TestFixture(DataSourceType.PostgreSQL)]
    public class ApiAccessLoginTest(DataSourceType type) : ApiAccessTestBase(type)
    {
        async Task<HttpResponseMessage> OpenConsentAsync(string userId = "3", string? scope = null, string? resource = null)
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=" + userId);
            return await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, Pkce().Challenge, scope: scope, resource: resource));
        }

        static void AssertRedirectedWith(HttpResponseMessage response, string error)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(response.Headers.Location!.GetLeftPart(UriPartial.Path), Is.EqualTo(Callback));
            Assert.That(response.Headers.Location.Query, Does.Contain("error=" + error).And.Contain("state=xyz").And.Not.Contain("code="));
        }

        static async Task<int> ConsentScopeCountAsync(HttpResponseMessage response)
        {
            var html = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), html);
            return Regex.Matches(html, "<li>").Count;
        }

        static string[] Scopes(System.Text.Json.JsonElement token) => token.GetProperty("scope").GetString()!.Split(' ');

        [Test]
        public async Task ログインでのアクセスを許していない人は許可できない()
        {
            AssertRedirectedWith(await OpenConsentAsync(), "access_denied");
            //キーでのアクセスを許していても同じ
            await AllowAsync("3", "allow_key", "allow_rest", "allow_mcp", "allow_write");
            AssertRedirectedWith(await OpenConsentAsync(), "access_denied");
            //ほかの人の許可は関係ない
            await AllowAsync("1", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            AssertRedirectedWith(await OpenConsentAsync(), "access_denied");
            //つなぎ方だけ許しても、使える口が 1 つも無ければ同じ
            await AllowAsync("3", "allow_login", "allow_write");
            AssertRedirectedWith(await OpenConsentAsync(), "access_denied");
        }

        [TestCase("DELETE FROM {0} WHERE id = 3", "3")]
        [TestCase("UPDATE {0} SET is_deleted = true WHERE id = 3", "3")]
        [TestCase(null, "99")]
        [TestCase(null, "abc")]
        public async Task 行の無い人は許可できない(string? sql, string userId)
        {
            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            if (sql != null) await ExecuteAsync(string.Format(sql, Users));
            AssertRedirectedWith(await OpenConsentAsync(userId), "access_denied");
        }

        [Test]
        public async Task 同意画面と発行するスコープはその人に許した分だけ()
        {
            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp");
            Assert.That(await ConsentScopeCountAsync(await OpenConsentAsync(scope: "data.read data.write")), Is.EqualTo(1));
            AssertRedirectedWith(await OpenConsentAsync(scope: "data.write"), "invalid_scope");
            var (_, readOnly, _) = await GetTokensAsync("3", scope: null);
            await AssertCallsAsync(readOnly, 200, 403, 200, 403);

            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            Assert.That(await ConsentScopeCountAsync(await OpenConsentAsync()), Is.EqualTo(2));
            var (_, writable, _) = await GetTokensAsync("3", scope: null);
            await AssertCallsAsync(writable, 200, 200, 200, 200);
            //前に読むだけで許可したトークンは、書けるようにならない
            await AssertCallsAsync(readOnly, 200, 403, 200, 403);
        }

        [Test]
        public async Task トークンの応答のスコープもその人に許した分だけ()
        {
            await AllowAsync("3", "allow_login", "allow_rest");
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=3");
            var (verifier, challenge) = Pkce();
            var token = await SucceededAsync(await CodeTokenAsync(clientId, await AuthorizeAsync(clientId, challenge, scope: "data.read data.write"), verifier));
            Assert.That(Scopes(token), Is.EquivalentTo(new[] { "data.read", "offline_access" }));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task 許していない口は宛先に入らない(bool isRest)
        {
            var (allowed, allowedUrl, deniedUrl) = isRest ? ("allow_rest", RestUrl, McpUrl) : ("allow_mcp", McpUrl, RestUrl);
            await AllowAsync("3", "allow_login", "allow_write", allowed);
            AssertRedirectedWith(await OpenConsentAsync(resource: deniedUrl), "access_denied");
            var (_, chosen, _) = await GetTokensAsync("3", allowedUrl, scope: null);
            var (clientId, token, refresh) = await GetTokensAsync("3", scope: null);
            foreach (var e in new[] { chosen, token })
            {
                if (isRest) await AssertCallsAsync(e, 200, 200, 401, 401);
                else await AssertCallsAsync(e, 401, 401, 200, 200);
            }

            //後から許しても、同意した宛先は増えない (更新しても)
            await AllowAsync("3", "allow_login", "allow_write", "allow_rest", "allow_mcp");
            await AssertErrorAsync(await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = clientId, ["resource"] = deniedUrl }), "invalid_target");
            var refreshed = (await SucceededAsync(await RefreshAsync(clientId, refresh))).GetProperty("access_token").GetString()!;
            foreach (var e in new[] { token, refreshed })
            {
                if (isRest) await AssertCallsAsync(e, 200, 200, 401, 401);
                else await AssertCallsAsync(e, 401, 401, 200, 200);
            }
        }

        [Test]
        public async Task ログインでのアクセスを外すと使えなくなり戻すと同じトークンでまた使える()
        {
            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            var (clientId, access, refresh) = await GetTokensAsync("3", scope: null);
            await AssertCallsAsync(access, 200, 200, 200, 200);

            await AllowAsync("3", "allow_key", "allow_rest", "allow_mcp", "allow_write");
            await AssertCallsAsync(access, 401, 401, 401, 401);
            await AssertErrorAsync(await RefreshAsync(clientId, refresh), "invalid_grant");

            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            await AssertCallsAsync(access, 200, 200, 200, 200);
            //断った更新は、リフレッシュトークンを使ったことにしない
            _time.Offset = TimeSpan.FromMinutes(5);
            Assert.That((await RefreshAsync(clientId, refresh)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task 書き込みと口の許可は発行の後でもすぐに効く()
        {
            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            var (clientId, access, refresh) = await GetTokensAsync("3", scope: null);

            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp");
            await AssertCallsAsync(access, 200, 403, 200, 403);
            //更新したトークンでも書けない
            var refreshed = await SucceededAsync(await RefreshAsync(clientId, refresh));
            var second = refreshed.GetProperty("access_token").GetString()!;
            await AssertCallsAsync(second, 200, 403, 200, 403);

            await AllowAsync("3", "allow_login", "allow_mcp", "allow_write");
            foreach (var token in new[] { access, second }) await AssertCallsAsync(token, 401, 401, 200, 200);
            await AllowAsync("3", "allow_login", "allow_rest", "allow_write");
            foreach (var token in new[] { access, second }) await AssertCallsAsync(token, 200, 200, 401, 401);

            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            foreach (var token in new[] { access, second }) await AssertCallsAsync(token, 200, 200, 200, 200);
        }

        [Test]
        public async Task 同意画面を開いた後に許可を変えられたらその許可で決め直す()
        {
            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            var form = HiddenInputs(await (await OpenConsentAsync()).Content.ReadAsStringAsync());
            form["consent_decision"] = "allow";
            Task<HttpResponseMessage> AllowConsentAsync() => SendAsync(HttpMethod.Post, "connect/authorize", new FormUrlEncodedContent(form));

            //狭くなった範囲で、もう一度同意画面を出す
            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp");
            Assert.That(await ConsentScopeCountAsync(await AllowConsentAsync()), Is.EqualTo(1));
            await AllowAsync("3", "allow_login", "allow_rest", "allow_write");
            Assert.That(await ConsentScopeCountAsync(await AllowConsentAsync()), Is.EqualTo(2));
            await AllowAsync("3", "allow_rest", "allow_mcp", "allow_write");
            AssertRedirectedWith(await AllowConsentAsync(), "access_denied");

            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            var allowed = await AllowConsentAsync();
            Assert.That(allowed.Headers.Location?.Query, Does.Contain("code="));
        }

        [Test]
        public async Task 認可コードを受け取った後にログインでのアクセスを外されたらコードを使えない()
        {
            await AllowAsync("3", "allow_login", "allow_rest");
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=3");
            var (verifier, challenge) = Pkce();
            var code = await AuthorizeAsync(clientId, challenge);
            await AllowAsync("3", "allow_rest");
            await AssertErrorAsync(await CodeTokenAsync(clientId, code, verifier), "invalid_grant");
        }

        [Test]
        public async Task 停止中か失効した人のトークンは許可があっても使えない()
        {
            await AllowAsync("3", "allow_login", "allow_rest", "allow_mcp");
            var (clientId, access, refresh) = await GetTokensAsync("3");
            await ExecuteAsync($"UPDATE {Users} SET is_active = false WHERE id = 3");
            await AssertCallsAsync(access, 401, 401, 401, 401);
            await AssertErrorAsync(await RefreshAsync(clientId, refresh), "invalid_grant");
            await ExecuteAsync($"UPDATE {Users} SET is_active = true, session_stamp = 'changed' WHERE id = 3");
            await AssertCallsAsync(access, 401, 401, 401, 401);
        }

        //許可のフィールドの無いアプリ: 人ごとには絞らない
        [TestCase(true)]
        [TestCase(false)]
        public async Task 許可のフィールドの無いアプリではログインした人は両方の口で読み書きできる(bool omitsStore)
        {
            if (omitsStore)
            {
                _omitsApiAccess = true;
                await RestartAsync(new OAuthServerSettings { RedirectUris = [Callback] });
            }
            else
            {
                UserModule.Fields.Remove(FieldDesign);
                Assert.That(ApiAccessStore.Create(_design, _db), Is.Null);
            }
            Assert.That(await ConsentScopeCountAsync(await OpenConsentAsync()), Is.EqualTo(2));
            var (clientId, access, refresh) = await GetTokensAsync("3", scope: null);
            await AssertCallsAsync(access, 200, 200, 200, 200);
            await AssertCallsAsync((await SucceededAsync(await RefreshAsync(clientId, refresh))).GetProperty("access_token").GetString()!, 200, 200, 200, 200);
        }

        //同じ項目を、つなぎ方と口の両方の役割に指定してもよい (チェック 1 つ)
        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public async Task ログインと口1つだけの設計ではその口を読むだけになる(bool isMcp, bool isSingle)
        {
            var (role, flag, column) = isMcp ? ("AllowMcpField", "AllowMcp", "allow_mcp") : ("AllowRestField", "AllowRest", "allow_rest");
            UseOnly("AllowLoginField", role);
            if (isSingle) FieldDesign.AllowLoginField = flag;
            await RemoveKeyAsync();
            var (allowedUrl, deniedUrl) = isMcp ? (McpUrl, RestUrl) : (RestUrl, McpUrl);
            Task AssertReadOnlyAsync(string token) => isMcp ? AssertCallsAsync(token, 401, 401, 200, 403) : AssertCallsAsync(token, 200, 403, 401, 401);

            //チェックの無い人は許可できない。役割に指定していない列がオンでも同じ
            string[] needed = isSingle ? [column] : [column, "allow_login"];
            string[] unused = new[] { "allow_key", "allow_login", "allow_rest", "allow_mcp", "allow_write" }.Except(needed).ToArray();
            await AllowAsync("3", unused);
            AssertRedirectedWith(await OpenConsentAsync(), "access_denied");

            //チェックのある人は、その口を読める。ほかの口と書き込みは、列がオンでも使えない
            foreach (var columns in new[] { needed, [.. needed, .. unused] })
            {
                await AllowAsync("3", columns);
                Assert.That(await ConsentScopeCountAsync(await OpenConsentAsync(scope: "data.read data.write")), Is.EqualTo(1));
                AssertRedirectedWith(await OpenConsentAsync(scope: "data.write"), "invalid_scope");
                AssertRedirectedWith(await OpenConsentAsync(resource: deniedUrl), "access_denied");
                await AssertReadOnlyAsync((await GetTokensAsync("3", allowedUrl, scope: null)).AccessToken);
            }

            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=3");
            var (verifier, challenge) = Pkce();
            var token = await SucceededAsync(await CodeTokenAsync(clientId, await AuthorizeAsync(clientId, challenge, scope: null), verifier));
            _cookie = null;
            Assert.That(Scopes(token), Is.EquivalentTo(new[] { "data.read", "offline_access" }));
            var access = token.GetProperty("access_token").GetString()!;
            await AssertReadOnlyAsync(access);
            var refreshed = await SucceededAsync(await RefreshAsync(clientId, token.GetProperty("refresh_token").GetString()!));
            await AssertReadOnlyAsync(refreshed.GetProperty("access_token").GetString()!);

            //チェックを外すと、すぐに使えなくなる
            await AllowAsync("3", unused);
            await AssertCallsAsync(access, 401, 401, 401, 401);
        }

        [Test]
        public async Task 使う役割を後から減らすと発行済みのトークンにも効く()
        {
            await AllowAsync("3", "allow_key", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            var (clientId, access, refresh) = await GetTokensAsync("3", scope: null);
            await AssertCallsAsync(access, 200, 200, 200, 200);
            FieldDesign.AllowWriteField = "";
            await AssertCallsAsync(access, 200, 403, 200, 403);
            FieldDesign.AllowRestField = "";
            await AssertCallsAsync(access, 401, 401, 200, 403);
            //キーだけの設計では、ログインの流れは使えない
            FieldDesign.AllowLoginField = "";
            await AssertCallsAsync(access, 401, 401, 401, 401);
            await AssertErrorAsync(await RefreshAsync(clientId, refresh), "invalid_grant");
            AssertRedirectedWith(await OpenConsentAsync(), "access_denied");
        }

        async Task AssertSettingsClientsWorkAsync()
        {
            await AssertCallsAsync(await AccessTokenAsync("settings-writer", SettingsSecret), 200, 200, 200, 200);
            await AssertCallsAsync(await AccessTokenAsync("settings-reader", SettingsSecret), 200, 403, 200, 403);

            //秘密を持つ Web アプリで、人がログインして許可する流れ
            await SendAsync(HttpMethod.Get, "test-login?user=3");
            var (verifier, challenge) = Pkce();
            var code = await AuthorizeAsync("settings-web", challenge, WebCallback, scope: null);
            _cookie = null;
            var token = await SucceededAsync(await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = WebCallback, ["code_verifier"] = verifier }, basic: "settings-web:" + SettingsSecret));
            await AssertCallsAsync(token.GetProperty("access_token").GetString()!, 200, 200, 200, 200);
            await SucceededAsync(await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = token.GetProperty("refresh_token").GetString()! }, basic: "settings-web:" + SettingsSecret));
        }

        [Test]
        public async Task 設定で登録したクライアントは人ごとの許可を見ず設定のスコープで動く()
        {
            foreach (var userId in new[] { "2", "3" }) await AllowAsync(userId);
            await AssertSettingsClientsWorkAsync();
        }

        [TestCase("別のモジュール", "must be placed in the login user module")]
        [TestCase("二つ", "only one ApiAccessField")]
        [TestCase("役割の項目が無い", "is not a DB field of module")]
        [TestCase("秘密の列が空", "DbColumnSecretHash")]
        public async Task デザインの誤りではキーとログインの経路だけが失敗し設定で登録したクライアントは動く(string mistake, string message)
        {
            foreach (var userId in new[] { "2", "3" }) await AllowAsync(userId, "allow_key", "allow_login", "allow_rest", "allow_mcp", "allow_write");
            var (_, clientId, secret) = await IssueAsync();
            var key = await AccessTokenAsync(clientId, secret);
            var (dynamicClientId, access, refresh) = await GetTokensAsync("3", scope: null);

            var other = new ModuleDesign { Name = "Other", DataSourceName = Ds, DbTable = Users };
            switch (mistake)
            {
                case "別のモジュール":
                    other.Fields.AddRange(UserModule.Fields);
                    UserModule.Fields.RemoveAll(e => e is ApiAccessFieldDesign);
                    _design.AddModule(other);
                    break;
                case "二つ":
                    other.Fields.Add(CreateField());
                    _design.AddModule(other);
                    break;
                case "役割の項目が無い": FieldDesign.AllowMcpField = "Nothing"; break;
                default: FieldDesign.DbColumnSecretHash = ""; break;
            }

            //TestServer は処理されなかった例外をそのまま投げる (実際のサーバーでは 500)
            void AssertFails(Func<Task> action) => Assert.That(async () => await action(), Throws.InstanceOf<InvalidOperationException>().With.Message.Contain(message));
            AssertFails(() => RequestTokenAsync(clientId, secret));
            AssertFails(() => ReadRestAsync(key));
            AssertFails(() => OpenConsentAsync());
            AssertFails(() => RefreshAsync(dynamicClientId, refresh));
            AssertFails(() => ReadRestAsync(access));
            _cookie = null;

            await AssertSettingsClientsWorkAsync();
            Assert.That((await SendAsync(HttpMethod.Get, ".well-known/oauth-authorization-server")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }
}
