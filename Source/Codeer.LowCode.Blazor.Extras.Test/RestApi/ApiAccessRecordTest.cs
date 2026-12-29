using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.Mcp;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Microsoft.Extensions.AI;
using OpenIddict.Abstractions;
using System.Security.Claims;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>
    /// 外からのアクセスの許可 (ログインユーザーのモジュールの ApiAccessField) を、REST API と MCP から触ったとき:
    /// 管理者でなければ許可を書き換えられない (本人が自分に許可を出せない)、秘密のハッシュは誰にも見えず書けない。
    /// </summary>
    public class ApiAccessRecordTest : RestApiTestBase
    {
        static readonly string Hash = new('a', 64);
        static readonly string[] Flags = ["AllowKey", "AllowLogin", "AllowRest", "AllowMcp", "AllowWrite"];

        [SetUp]
        public async Task SetUpAccess()
        {
            foreach (var column in Flags.Select(e => e + " INTEGER").Concat(["ClientId TEXT", "SecretHash TEXT"])) await ExecuteAsync("ALTER TABLE AppUsers ADD COLUMN " + column);
            await ExecuteAsync($"UPDATE AppUsers SET AllowKey = 1, AllowRest = 1, ClientId = 'cli_1', SecretHash = '{Hash}' WHERE Id = '2'");
            var module = Design.Modules.Find("AppUser")!;
            module.Fields.AddRange(Flags.Select(e => new BooleanFieldDesign { Name = e, DbColumn = e }));
            module.Fields.Add(Text("ClientId"));
            module.Fields.Add(new ApiAccessFieldDesign
            {
                Name = "Api", AllowKeyField = "AllowKey", AllowLoginField = "AllowLogin", AllowRestField = "AllowRest", AllowMcpField = "AllowMcp", AllowWriteField = "AllowWrite",
                ClientIdField = "ClientId", DbColumnSecretHash = "SecretHash",
            });
        }

        //許可を守る 2 つのやり方: モジュールの書き込みの条件と、許可の項目を対象にした PermissionField
        void Protect(bool byPermissionField)
        {
            var module = Design.Modules.Find("AppUser")!;
            if (byPermissionField)
            {
                var permission = new PermissionFieldDesign { Name = "Permission", TargetFields = [.. Flags, "ClientId", "Api"] };
                permission.WriteCondition.ModuleName = "AppUser";
                permission.WriteCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, new DecimalValue { Value = 30 });
                module.Fields.Add(permission);
                return;
            }
            module.UserWriteCondition.ModuleName = "AppUser";
            module.UserWriteCondition.Condition = Match("Rank.Value", MatchComparison.GreaterThanOrEqual, new DecimalValue { Value = 30 });
        }

        async Task<string> InvokeAsync(string name, Dictionary<string, object?> args)
        {
            var http = CreateHttp("/mcp", claims: [new Claim(OpenIddictConstants.Claims.Private.Scope, "data.read"), new Claim(OpenIddictConstants.Claims.Private.Scope, "data.write"), new Claim(OAuthServer.ClientDisplayClaim, "test")]);
            var tools = new ModuleDataMcpTools(_ => Task.FromResult(new ModuleDataAccessScope(OpenIO())), () => Design, new ModuleDataAccessOptions(), isUniqueViolation: Options.IsUniqueViolation).CreateTools(http);
            if (args.TryGetValue("fields", out var fields)) args["fields"] = JsonSerializer.SerializeToElement(fields);
            return (string)(await tools.Single(e => e.Name == name).InvokeAsync(new AIFunctionArguments(args)))!;
        }

        async Task<IDictionary<string, object>> RowAsync() => (await QueryAsync("SELECT * FROM AppUsers WHERE Id = '2'")).Single();

        async Task AssertUnchangedAsync()
        {
            var row = await RowAsync();
            Assert.That(Flags.Select(e => row[e] is null or DBNull ? 0 : Convert.ToInt32(row[e])), Is.EqualTo(new[] { 1, 0, 1, 0, 0 }));
            Assert.That((row["ClientId"], row["SecretHash"]), Is.EqualTo(((object)"cli_1", (object)Hash)));
            Assert.That(Convert.ToInt32(await ScalarAsync("SELECT count(*) FROM AppUsers")), Is.EqualTo(5));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task 管理者でなければ_自分の許可もAPIからもMCPからも書き換えられない(bool byPermissionField)
        {
            Protect(byPermissionField);
            //モジュールを書けなければ 403、項目だけを書けなければその項目の read_only の誤り
            void AssertDenied(string flag, int status, IEnumerable<string> errors)
            {
                Assert.That(status, Is.EqualTo(byPermissionField ? 400 : 403), flag);
                if (byPermissionField) Assert.That(errors, Is.EqualTo(new[] { flag + ":read_only" }));
            }
            foreach (var flag in Flags)
            {
                var fields = new Dictionary<string, object> { [flag] = flag is not ("AllowKey" or "AllowRest") };
                var updated = await UpdateAsync("AppUser", "2", new { fields });
                AssertDenied(flag, updated.Status, byPermissionField ? updated.Errors : []);
                Assert.That(await InvokeAsync("update_record", new() { ["moduleName"] = "AppUser", ["id"] = "2", ["fields"] = fields }), Does.Contain("\"error\""), flag);
                fields = new() { [flag] = true };
                var created = await CreateAsync("AppUser", new { fields });
                AssertDenied(flag, created.Status, byPermissionField ? created.Errors : []);
                Assert.That(await InvokeAsync("create_record", new() { ["moduleName"] = "AppUser", ["fields"] = fields }), Does.Contain("\"error\""), flag);
            }
            if (!byPermissionField) Assert.That((await DeleteAsync("AppUser", "2")).Status, Is.EqualTo(403));
            await AssertUnchangedAsync();

            //管理者は書き換えられる
            UserId = "9";
            Assert.That((await UpdateAsync("AppUser", "2", new { fields = new { AllowWrite = true } })).Status, Is.EqualTo(200));
            Assert.That(Convert.ToInt32((await RowAsync())["AllowWrite"]), Is.EqualTo(1));
        }

        [Test]
        public async Task 秘密のハッシュは管理者にも見えず書けない()
        {
            Protect(byPermissionField: false);
            UserId = "9";
            var texts = new List<string>
            {
                Encoding.UTF8.GetString((await ListAsync("AppUser")).Content),
                Encoding.UTF8.GetString((await GetAsync("AppUser", "2")).Content),
                await InvokeAsync("find_records", new() { ["moduleName"] = "AppUser", ["purpose"] = "p" }),
            };
            foreach (var text in texts) Assert.That(text, Does.Contain("cli_1").And.Not.Contain(Hash).And.Not.Contain("SecretHash"));
            Assert.That(await InvokeAsync("describe_module", new() { ["moduleName"] = "AppUser" }), Does.Contain("ClientId").And.Not.Contain("SecretHash"));

            foreach (var value in new object[] { Hash.Replace('a', 'b'), new { SecretHash = Hash.Replace('a', 'b') } })
            {
                Assert.That((await UpdateAsync("AppUser", "2", new { fields = new { Api = value } })).Status, Is.InRange(400, 499));
                Assert.That(await InvokeAsync("update_record", new() { ["moduleName"] = "AppUser", ["id"] = "2", ["fields"] = new { Api = value } }), Does.Contain("\"error\""));
            }
            foreach (var field in new[] { "Api", "Api.SecretHash" })
                Assert.That((await QueryRecordsAsync("AppUser", new { filter = new[] { new { field, comparison = "equal", value = Hash } } })).Status, Is.InRange(400, 499));
            await AssertUnchangedAsync();

            //管理者は止められる。ハッシュはそのまま
            Assert.That((await UpdateAsync("AppUser", "2", new { fields = new { AllowKey = false } })).Status, Is.EqualTo(200));
            var row = await RowAsync();
            Assert.That((Convert.ToInt32(row["AllowKey"]), row["SecretHash"]), Is.EqualTo((0, (object)Hash)));
            Assert.That(JsonSerializer.Serialize(Audit.Events), Does.Not.Contain(Hash));
        }
    }
}
