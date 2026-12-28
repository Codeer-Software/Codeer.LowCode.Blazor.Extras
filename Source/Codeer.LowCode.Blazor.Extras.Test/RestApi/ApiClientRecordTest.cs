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
    /// <summary>API・MCP につなぐプログラムの登録 (ApiClientField) を、API と MCP から触ったとき: 管理者でなければ作れない・変えられない、秘密のハッシュは誰にも見えず書けない。</summary>
    public class ApiClientRecordTest : RestApiTestBase
    {
        static readonly string Hash = new('a', 64);

        [SetUp]
        public async Task SetUpClients()
        {
            await ExecuteAsync("CREATE TABLE Clients (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT, UserId TEXT, AllowWrite INTEGER, IsEnabled INTEGER, ClientId TEXT UNIQUE, SecretHash TEXT)");
            await ExecuteAsync($"INSERT INTO Clients VALUES (1, 'バッチ', '2', 0, 1, 'cli_1', '{Hash}')");
            var module = Module("ApiClient", "Clients", Id(), Text("Name"), Link("User", "UserId", "AppUser", "Id"),
                new BooleanFieldDesign { Name = "AllowWrite", DbColumn = "AllowWrite" }, new BooleanFieldDesign { Name = "IsEnabled", DbColumn = "IsEnabled" }, Text("ClientId"),
                new ApiClientFieldDesign { Name = "Api", NameField = "Name", UserField = "User", AllowWriteField = "AllowWrite", IsEnabledField = "IsEnabled", ClientIdField = "ClientId", DbColumnSecretHash = "SecretHash" });
            module.UserWriteCondition.ModuleName = Design.AppSettings.CurrentUserModuleDesignName;
            module.UserWriteCondition.Condition = Match("Rank.Value", MatchComparison.GreaterThanOrEqual, new DecimalValue { Value = 30 });
            Design.AddModule(module);
        }

        async Task<string> InvokeAsync(string name, Dictionary<string, object?> args)
        {
            var http = CreateHttp("/mcp", claims: [new Claim(OpenIddictConstants.Claims.Private.Scope, "data.read"), new Claim(OpenIddictConstants.Claims.Private.Scope, "data.write"), new Claim(OAuthServer.ClientDisplayClaim, "test")]);
            var tools = new ModuleDataMcpTools(_ => Task.FromResult(new ModuleDataAccessScope(OpenIO())), () => Design, new ModuleDataAccessOptions(), isUniqueViolation: Options.IsUniqueViolation).CreateTools(http);
            if (args.TryGetValue("fields", out var fields)) args["fields"] = JsonSerializer.SerializeToElement(fields);
            return (string)(await tools.Single(e => e.Name == name).InvokeAsync(new AIFunctionArguments(args)))!;
        }

        async Task AssertUnchangedAsync()
        {
            var row = (await QueryAsync("SELECT * FROM Clients")).Single();
            Assert.That((row["UserId"], row["ClientId"], row["SecretHash"], Convert.ToInt32(row["AllowWrite"])), Is.EqualTo(("2", (object)"cli_1", (object)Hash, 0)));
        }

        [Test]
        public async Task 管理者でなければ_APIからもMCPからも作れず変えられない()
        {
            var fields = new { Name = "x", User = "9", AllowWrite = true, IsEnabled = true, ClientId = "cli_2" };
            Assert.That((await CreateAsync("ApiClient", new { fields })).Status, Is.EqualTo(403));
            Assert.That((await UpdateAsync("ApiClient", "1", new { fields = new { User = "9", AllowWrite = true } })).Status, Is.EqualTo(403));
            Assert.That((await DeleteAsync("ApiClient", "1")).Status, Is.EqualTo(403));
            Assert.That(await InvokeAsync("create_record", new() { ["moduleName"] = "ApiClient", ["fields"] = fields }), Does.Contain("\"error\""));
            Assert.That(await InvokeAsync("update_record", new() { ["moduleName"] = "ApiClient", ["id"] = "1", ["fields"] = new { AllowWrite = true } }), Does.Contain("\"error\""));
            await AssertUnchangedAsync();
        }

        [Test]
        public async Task 秘密のハッシュは管理者にも見えず書けない()
        {
            UserId = "9";
            var texts = new List<string>
            {
                Encoding.UTF8.GetString((await ListAsync("ApiClient")).Content),
                Encoding.UTF8.GetString((await GetAsync("ApiClient", "1")).Content),
                await InvokeAsync("find_records", new() { ["moduleName"] = "ApiClient", ["purpose"] = "p" }),
            };
            foreach (var text in texts) Assert.That(text, Does.Contain("cli_1").And.Not.Contain(Hash).And.Not.Contain("SecretHash"));
            Assert.That(await InvokeAsync("describe_module", new() { ["moduleName"] = "ApiClient" }), Does.Contain("ClientId").And.Not.Contain("SecretHash"));

            foreach (var value in new object[] { Hash.Replace('a', 'b'), new { SecretHash = Hash.Replace('a', 'b') } })
            {
                Assert.That((await UpdateAsync("ApiClient", "1", new { fields = new { Api = value } })).Status, Is.InRange(400, 499));
                Assert.That(await InvokeAsync("update_record", new() { ["moduleName"] = "ApiClient", ["id"] = "1", ["fields"] = new { Api = value } }), Does.Contain("\"error\""));
            }
            foreach (var field in new[] { "Api", "Api.SecretHash" })
                Assert.That((await QueryRecordsAsync("ApiClient", new { filter = new[] { new { field, comparison = "equal", value = Hash } } })).Status, Is.InRange(400, 499));
            await AssertUnchangedAsync();

            //管理者は止められる。ハッシュはそのまま
            Assert.That((await UpdateAsync("ApiClient", "1", new { fields = new { IsEnabled = false } })).Status, Is.EqualTo(200));
            var row = (await QueryAsync("SELECT * FROM Clients")).Single();
            Assert.That((Convert.ToInt32(row["IsEnabled"]), row["SecretHash"]), Is.EqualTo((0, (object)Hash)));
            Assert.That(JsonSerializer.Serialize(Audit.Events), Does.Not.Contain(Hash));
        }
    }
}
