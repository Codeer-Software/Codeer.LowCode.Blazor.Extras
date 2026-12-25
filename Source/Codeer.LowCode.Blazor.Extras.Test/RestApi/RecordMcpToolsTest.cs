using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using OpenIddict.Abstractions;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Mcp;
using Microsoft.Extensions.AI;
using System.Security.Claims;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>MCP の道具: 書く道具とスコープ・版・印・監査 (二段書き)。</summary>
    public class RecordMcpToolsTest : RestApiTestBase
    {
        IReadOnlyList<ModuleDataMcpTool> Tools(params string[] scopes)
        {
            var http = CreateHttp("/mcp", claims: [.. scopes.Select(e => new Claim(OpenIddictConstants.Claims.Private.Scope, e)), new Claim(OAuthServer.ClientDisplayClaim, "テストの AI")]);
            return new ModuleDataMcpTools(_ => Task.FromResult(new ModuleDataAccessScope(OpenIO())), () => Design, new ModuleDataAccessOptions(), isUniqueViolation: Options.IsUniqueViolation).CreateTools(http);
        }

        static async Task<JsonElement> InvokeAsync(IReadOnlyList<ModuleDataMcpTool> tools, string name, Dictionary<string, object?> args)
        {
            if (args.TryGetValue("fields", out var fields)) args["fields"] = JsonSerializer.SerializeToElement(fields);
            var result = await tools.Single(e => e.Name == name).InvokeAsync(new AIFunctionArguments(args));
            Assert.That(result, Is.InstanceOf<string>());
            return JsonDocument.Parse((string)result!).RootElement.Clone();
        }

        [Test]
        public void 書く道具は書くスコープのある接続にだけ出て印が付く()
        {
            Assert.That(Tools("data.read").Select(e => e.Name), Has.None.EndsWith("te_record").And.Contain("get_record"));
            var tools = Tools("data.read", "data.write");
            Assert.That(tools.Where(e => !e.IsReadOnly).Select(e => (e.Name, e.IsDestructive)), Is.EquivalentTo(new[] { ("create_record", false), ("update_record", true), ("delete_record", true) }));
            Assert.That(tools.Select(e => e.Title), Has.None.EqualTo("").And.None.Contains("_"));
        }

        [Test]
        public async Task 読んだ版で更新し_追加と削除もできる()
        {
            var tools = Tools("data.read", "data.write");
            var read = await InvokeAsync(tools, "get_record", new() { ["moduleName"] = "Order", ["purpose"] = "p", ["id"] = "1" });
            var version = read.GetProperty("version").GetString();
            Assert.That(read.GetProperty("row").GetProperty("StartsAt").GetString(), Does.EndWith("Z"));

            var missing = await InvokeAsync(tools, "update_record", new() { ["moduleName"] = "Order", ["id"] = "1", ["fields"] = new { Title = "a" } });
            Assert.That(missing.GetProperty("code").GetString(), Is.EqualTo("version_required"));
            var updated = await InvokeAsync(tools, "update_record", new() { ["moduleName"] = "Order", ["id"] = "1", ["version"] = version, ["fields"] = new { Title = "AI が変更" } });
            Assert.That(updated.GetProperty("status").GetString(), Is.EqualTo("updated"), updated.ToString());
            var conflict = await InvokeAsync(tools, "update_record", new() { ["moduleName"] = "Order", ["id"] = "1", ["version"] = version, ["fields"] = new { Title = "b" } });
            Assert.That(conflict.GetProperty("code").GetString(), Is.EqualTo("version_conflict"));

            var created = await InvokeAsync(tools, "create_record", new() { ["moduleName"] = "Customer", ["fields"] = new { Name = "新" } });
            Assert.That(created.GetProperty("id").GetString(), Is.EqualTo("3"), created.ToString());
            var deleted = await InvokeAsync(tools, "delete_record", new() { ["moduleName"] = "Customer", ["id"] = "3" });
            Assert.That(deleted.GetProperty("status").GetString(), Is.EqualTo("deleted"));
            var invalid = await InvokeAsync(tools, "create_record", new() { ["moduleName"] = "Order", ["fields"] = new { Amount = -1 } });
            Assert.That(invalid.GetProperty("errors").GetArrayLength(), Is.EqualTo(2), invalid.ToString());
        }

        [Test]
        public async Task 権限は画面と同じに効く()
        {
            UserId = "1";
            var denied = await InvokeAsync(Tools("data.write"), "create_record", new() { ["moduleName"] = "Order", ["fields"] = new { Title = "a" } });
            Assert.That(denied.GetProperty("accessDenied").GetBoolean(), Is.True, denied.ToString());
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Orders"), Is.EqualTo(4));
        }

        [Test]
        public async Task 呼び出しごとに試行と結果を監査ログに書く()
        {
            var tools = Tools("data.read", "data.write");
            await InvokeAsync(tools, "get_record", new() { ["moduleName"] = "Order", ["purpose"] = "p", ["id"] = "1" });
            var read = Audit.Events.Single(e => e.Result == AuditResult.Success);
            Assert.That((read.Action, read.Category, read.UserId), Is.EqualTo(("Mcp.get_record", AuditCategory.DataRead, "2")));
            Assert.That((read.Targets.Single().Module, read.Targets.Single().Id), Is.EqualTo(("Order", "1")));
            Assert.That(read.Detail, Does.Contain("Client=テストの AI"));

            Audit.Events.Clear();
            await InvokeAsync(tools, "update_record", new() { ["moduleName"] = "Order", ["id"] = "1", ["version"] = "*", ["fields"] = new { Title = "a" } });
            Assert.That(Audit.Events.Select(e => (e.Action, e.Category, e.Result)), Is.EqualTo(new[]
            {
                ("Mcp.update_record", AuditCategory.DataWrite, AuditResult.Attempt), ("Mcp.update_record", AuditCategory.DataWrite, AuditResult.Success),
            }));
            Assert.That(Audit.Events[1].Targets.Select(e => (e.Module, e.Id, e.Operation)), Is.EqualTo(new[] { ("Order", "1", "Update") }));

            Audit.Events.Clear();
            await InvokeAsync(tools, "update_record", new() { ["moduleName"] = "Order", ["id"] = "4", ["version"] = "*", ["fields"] = new { Title = "a" } });
            Assert.That((Audit.Events[1].Result, Audit.Events[1].Targets.Single().Id), Is.EqualTo((AuditResult.Failure, "4")));
        }

        [Test]
        public async Task 監査ログに書けなければ保存しない()
        {
            Audit.Fail = true;
            Assert.CatchAsync<AuditLogException>(() => InvokeAsync(Tools("data.write"), "create_record", new() { ["moduleName"] = "Customer", ["fields"] = new { Name = "x" } }));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Customers"), Is.EqualTo(2));
        }
    }
}
