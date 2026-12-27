using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using OpenIddict.Abstractions;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Mcp;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Microsoft.Extensions.AI;
using System.Security.Claims;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>MCP の道具: 書く道具とスコープ・版・印・監査 (二段書き)。</summary>
    public class RecordMcpToolsTest : RestApiTestBase
    {
        readonly ModuleDataAccessOptions _options = new();

        [SetUp]
        public void ResetOptions() => (_options.MaxRows, _options.MaxResultChars) = (200, new ModuleDataAccessOptions().MaxResultChars);

        IReadOnlyList<ModuleDataMcpTool> Tools(params string[] scopes)
        {
            var http = CreateHttp("/mcp", claims: [.. scopes.Select(e => new Claim(OpenIddictConstants.Claims.Private.Scope, e)), new Claim(OAuthServer.ClientDisplayClaim, "テストの AI")]);
            return new ModuleDataMcpTools(_ => Task.FromResult(new ModuleDataAccessScope(OpenIO())), () => Design, _options, isUniqueViolation: Options.IsUniqueViolation).CreateTools(http);
        }

        static async Task<JsonElement> InvokeAsync(IReadOnlyList<ModuleDataMcpTool> tools, string name, Dictionary<string, object?> args)
        {
            if (args.TryGetValue("fields", out var fields)) args["fields"] = JsonSerializer.SerializeToElement(fields);
            var result = await tools.Single(e => e.Name == name).InvokeAsync(new AIFunctionArguments(args));
            Assert.That(result, Is.InstanceOf<string>());
            return JsonDocument.Parse((string)result!).RootElement.Clone();
        }

        [Test]
        public async Task 引数の過不足と形の誤りは理由を返す()
        {
            var tools = Tools("data.read", "data.write");
            var missing = await InvokeAsync(tools, "create_record", new() { ["module"] = "X" });
            Assert.That(missing.GetProperty("code").GetString(), Is.EqualTo("invalid_request"));
            Assert.That(missing.GetProperty("error").GetString(), Does.Contain("moduleName"));
            var wrong = await InvokeAsync(tools, "create_record", new() { ["moduleName"] = "X", ["fields"] = "text" });
            Assert.That(wrong.GetProperty("code").GetString(), Is.EqualTo("invalid_request"));
            var unknown = await InvokeAsync(tools, "find_records", new() { ["moduleName"] = "Customer", ["purpose"] = "p", ["filters"] = System.Array.Empty<object>() });
            Assert.That(unknown.GetProperty("code").GetString(), Is.EqualTo("invalid_request"), "黙って捨てない");
            Assert.That(unknown.GetProperty("error").GetString(), Does.Contain("filters"));
            var nested = await InvokeAsync(tools, "find_records", new() { ["moduleName"] = "Customer", ["purpose"] = "p", ["filter"] = JsonSerializer.SerializeToElement(new[] { new { field = "Name", comparision = "notEqual", value = "a" } }) });
            Assert.That(nested.GetProperty("code").GetString(), Is.EqualTo("invalid_request"), nested.ToString());
            Assert.That(nested.GetProperty("error").GetString(), Does.Contain("comparision"));
        }

        [Test]
        public async Task 引数を深く重ねても落ちない()
        {
            const int depth = 20000;
            JsonElement Nest(string open, string inner, string close)
                => JsonDocument.Parse(string.Concat(Enumerable.Repeat(open, depth)) + inner + string.Concat(Enumerable.Repeat(close, depth)), new JsonDocumentOptions { MaxDepth = int.MaxValue }).RootElement;
            var tools = Tools("data.read", "data.write");
            var filters = Nest("[{\"and\":", "[]", "}]");
            foreach (var name in new[] { "find_records", "aggregate_records" })
            {
                var reply = await InvokeAsync(tools, name, new() { ["moduleName"] = "Customer", ["purpose"] = "p", ["filter"] = filters, ["measures"] = JsonSerializer.SerializeToElement(new[] { new { function = "count" } }) });
                Assert.That(reply.GetProperty("code").GetString(), Is.EqualTo("invalid_request"));
            }
            var fields = JsonDocument.Parse("{\"Name\":" + Nest("[", "1", "]").GetRawText() + "}", new JsonDocumentOptions { MaxDepth = int.MaxValue }).RootElement;
            var tool = tools.Single(e => e.Name == "create_record");
            var written = (string)(await tool.InvokeAsync(new AIFunctionArguments { ["moduleName"] = "Customer", ["fields"] = fields }))!;
            Assert.That(JsonDocument.Parse(written).RootElement.GetProperty("code").GetString(), Is.EqualTo("invalid_request"));
        }

        [Test]
        public async Task 業務の説明は_使い方の説明と道具の両方で渡す()
        {
            ModuleDataMcpTools Create(Func<IReadOnlyList<AIChatDocument>>? documents) => new(_ => Task.FromResult(new ModuleDataAccessScope(OpenIO())), () => Design, _options, documents: documents);
            var http = CreateHttp("/mcp", claims: [new Claim(OpenIddictConstants.Claims.Private.Scope, "data.read")]);
            var text = "金額は明細の合計";
            var tools = Create(() => [new AIChatDocument("業務の説明", text)]);
            Assert.That(tools.GetInstructions(), Does.Contain(text).And.Contain("モジュール = データの単位"));
            var read = tools.CreateTools(http).Single(e => e.Name == "read_document");
            Assert.That((read.IsReadOnly, read.Description.Contains("業務の説明"), read.Title), Is.EqualTo((true, true, Server.Properties.Resources.Mcp_Title_read_document)));
            Assert.That(await read.InvokeAsync(new AIFunctionArguments { ["name"] = "業務の説明" }), Is.EqualTo(text));
            text = "変えた説明";
            Assert.That(tools.GetInstructions(), Does.Contain(text), "都度読む");

            foreach (var none in new[] { Create(null), Create(() => []) })
                Assert.That(none.CreateTools(http).Select(e => e.Name), Has.None.EqualTo("read_document").And.Contain("list_modules"));
        }

        [Test]
        public async Task 画面だけのモジュールは一覧に出ない()
        {
            Design.AddModule(new ModuleDesign { Name = "Dashboard", Fields = { new ButtonFieldDesign { Name = "Go" } } });
            var tools = Tools("data.read");
            var list = (string)(await tools.Single(e => e.Name == "list_modules").InvokeAsync(new AIFunctionArguments()))!;
            Assert.That(list, Does.Contain("- Customer").And.Not.Contain("Dashboard").And.Not.Contain("画面"));
            var module = (string)(await tools.Single(e => e.Name == "describe_module").InvokeAsync(new AIFunctionArguments { ["moduleName"] = "Dashboard" }))!;
            Assert.That(module, Does.Contain("はありません"));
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
        public async Task DBの列に入れる添付は中身を書ける()
        {
            var created = await InvokeAsync(Tools("data.write"), "create_record", new() { ["moduleName"] = "Blob", ["fields"] = new { File = new { fileName = "a.bin", content = Convert.ToBase64String("中身"u8) } } });
            Assert.That(created.GetProperty("status").GetString(), Is.EqualTo("created"), created.ToString());
            Assert.That((await DownloadAsync("Blob", created.GetProperty("id").GetString()!, "File")).Content, Is.EqualTo("中身"u8.ToArray()));
        }

        #region 行を丸ごと入れ替える一覧

        Task<JsonElement> ReadAsync(string module, string id) => InvokeAsync(Tools("data.read"), "get_record", new() { ["moduleName"] = module, ["purpose"] = "p", ["id"] = id });

        Task<JsonElement> WriteAsync(string module, string id, object fields)
            => InvokeAsync(Tools("data.read", "data.write"), "update_record", new() { ["moduleName"] = module, ["id"] = id, ["version"] = "*", ["fields"] = fields });

        static void AssertRefused(JsonElement reply, string path)
        {
            var error = reply.GetProperty("errors").EnumerateArray().Single();
            Assert.That((error.GetProperty("path").GetString(), error.GetProperty("code").GetString()), Is.EqualTo((path, "not_allowed")), reply.ToString());
            Assert.That(error.GetProperty("message").GetString(), Is.EqualTo(Server.Properties.Resources.Mcp_ReplaceTruncated));
        }

        //Order.Items を完全洗い替えに、Code.Tags を列に JSON で持つ一覧にする
        async Task PrepareReplacedListsAsync()
        {
            ((ListFieldDesign)Design.Modules.Find("Order")!.Fields.First(e => e.Name == "Items")).ReplaceMode = ListReplaceMode.All;
            await ExecuteAsync("DELETE FROM Parts");
            await ExecuteAsync("ALTER TABLE Codes ADD COLUMN Tags TEXT");
            Codeer.LowCode.Blazor.DbAccess.DbAccessor.ClearTableDefinitionCache();
            var json = new JsonFieldDesign { Name = "Json", DbColumn = "Json" };
            json.JsonFieldSettings.JsonNodes.Add(new() { Key = "name", NodeType = JsonNodeType.Text });
            Design.AddModule(new ModuleDesign { Name = "Tag", Fields = { json, new TextFieldDesign { Name = "Name", DbColumn = "Json/name" } } });
            var code = Design.Modules.Find("Code")!;
            code.Fields.Add(new ListFieldDesign { Name = "Tags", DbColumn = "Tags", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("Tag") });
            await ExecuteAsync("UPDATE Codes SET Tags = '[{\"name\":\"赤\"},{\"name\":\"青\"}]' WHERE Code = 'B'");
        }

        [TestCase("Order", "1", "Items", ListReplaceMode.All)]
        [TestCase("Order", "1", "Items", ListReplaceMode.UpdateAsDeleteInsert)]
        [TestCase("Code", "B", "Tags", ListReplaceMode.None)]
        public async Task 読めない値が消える書き直しはMCPでも断る(string module, string id, string list, ListReplaceMode mode)
        {
            await PrepareReplacedListsAsync();
            ((ListFieldDesign)Design.Modules.Find("Order")!.Fields.First(e => e.Name == "Items")).ReplaceMode = mode;
            var row = Design.Modules.Find(module == "Order" ? "Item" : "Tag")!;
            var rule = new PermissionFieldDesign { Name = "Rule", TargetFields = { module == "Order" ? "Product" : "Json" } };
            rule.ReadCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, Codeer.LowCode.Blazor.Repository.MultiTypeValue.Create(20));
            row.Fields.Add(rule);
            row.Fields.OfType<TextFieldDesign>().ToList().ForEach(e => e.IsRequired = false);
            var table = module == "Order" ? "Items" : "Codes";
            async Task<string> DumpAsync() => string.Join("\n", (await QueryAsync($"SELECT * FROM {table} ORDER BY 1")).Select(e => string.Join("|", e.Values)));
            var before = await DumpAsync();
            object rows = module == "Order" ? new[] { new { id = "1", version = "*", fields = new { Qty = 9 } } } : new[] { new { fields = new { Name = "新" } } };
            var error = (await WriteAsync(module, id, new Dictionary<string, object> { [list] = rows })).GetProperty("errors").EnumerateArray().Last();
            Assert.That((error.GetProperty("code").GetString(), error.GetProperty("message").GetString()), Is.EqualTo(("not_allowed", Server.Properties.Resources.RestApi_RecreateLosesValue)));
            Assert.That(await DumpAsync(), Is.EqualTo(before));
        }

        [TestCase("Order", "1", "Items")]
        [TestCase("Code", "B", "Tags")]
        public async Task 丸ごと入れ替える一覧はget_recordで切り詰められるなら断る(string module, string id, string list)
        {
            await PrepareReplacedListsAsync();
            //文字数で減らすのは行の多い一覧から。確かめる一覧だけにする
            Design.Modules.Find("Order")!.Fields.RemoveAll(e => e.Name == "ReadOnlyItems");
            var table = module + "s";
            async Task<string> DumpAsync() => string.Join("\n", (await QueryAsync($"SELECT * FROM {table} ORDER BY 1")).Concat(await QueryAsync("SELECT * FROM Items ORDER BY Id")).Select(e => string.Join("|", e.Values)));
            var before = await DumpAsync();
            var text = (string)(await Tools("data.read").Single(e => e.Name == "get_record").InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["moduleName"] = module, ["purpose"] = "p", ["id"] = id })))!;
            var one = new Dictionary<string, object> { [list] = new[] { new { fields = module == "Order" ? (object)new { Product = "新" } : new { Name = "新" } } } };
            var other = module == "Order" ? (object)new { Title = "題" } : new { Name = "題" };

            //行数でも、結果の文字数でも
            foreach (var (rows, chars) in new[] { (1, 100000), (200, text.Length - 1) })
            {
                (_options.MaxRows, _options.MaxResultChars) = (rows, chars);
                Assert.That((await ReadAsync(module, id)).GetProperty("children").GetProperty(list).GetProperty("truncated").GetBoolean(), Is.True);
                AssertRefused(await WriteAsync(module, id, one), list);
                AssertRefused(await WriteAsync(module, id, new Dictionary<string, object>(one) { [module == "Order" ? "Title" : "Name"] = "題" }), list);
                AssertRefused(await WriteAsync(module, id, new Dictionary<string, object> { [list] = Array.Empty<object>() }), list);
                Assert.That(await DumpAsync(), Is.EqualTo(before));
            }

            //その一覧に触らない更新は通る
            var untouched = await WriteAsync(module, id, other);
            Assert.That(untouched.GetProperty("status").GetString(), Is.EqualTo("updated"), untouched.ToString());

            //ちょうど収まれば書ける (REST は道具の上限に関係しない)
            (_options.MaxRows, _options.MaxResultChars) = (2, text.Length + 100);
            Assert.That((await ReadAsync(module, id)).GetProperty("children").GetProperty(list).GetProperty("truncated").GetBoolean(), Is.False);
            var written = await WriteAsync(module, id, one);
            Assert.That(written.TryGetProperty("status", out _), Is.True, written.ToString());
            Assert.That((await ReadAsync(module, id)).GetProperty("children").GetProperty(list).GetProperty("rowCount").GetInt32(), Is.EqualTo(1));
        }

        [Test]
        public async Task 切り詰められる一覧でもRESTと追加は変わらない()
        {
            await PrepareReplacedListsAsync();
            _options.MaxRows = 1;
            Assert.That((await UpdateAsync("Order", "1", new { fields = new { Items = new[] { new { fields = new { Product = "新" } } } } }, "*")).Status, Is.EqualTo(200));
            Assert.That((await UpdateAsync("Code", "B", new { fields = new { Tags = new[] { new { fields = new { Name = "新" } } } } })).Status, Is.EqualTo(200));
            var created = await InvokeAsync(Tools("data.write"), "create_record", new() { ["moduleName"] = "Code", ["fields"] = new { Id = "N", Tags = new[] { new { fields = new { Name = "a" } }, new { fields = new { Name = "b" } } } } });
            Assert.That(created.GetProperty("status").GetString(), Is.EqualTo("created"), created.ToString());
        }

        [Test]
        public async Task 行を書いた分だけ変える一覧は切り詰められても書ける()
        {
            _options.MaxRows = 1;
            var reply = await WriteAsync("Order", "1", new { Items = new[] { new { id = "2", version = "*", fields = new { Qty = 5 } } } });
            Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("updated"), reply.ToString());
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Items"), Is.EqualTo(4));
        }

        [Test]
        public async Task 孫の一覧は持ち主の行をget_recordで読んだときで決める()
        {
            ((ListFieldDesign)Design.Modules.Find("Item")!.Fields.First(e => e.Name == "Parts")).ReplaceMode = ListReplaceMode.All;
            await ExecuteAsync("INSERT INTO Parts VALUES (2, 1, 'ナット')");
            var fields = new { Items = new[] { new { id = "1", version = "*", fields = new { Parts = new[] { new { fields = new { Name = "新" } } } } } } };
            _options.MaxRows = 1;
            AssertRefused(await WriteAsync("Order", "1", fields), "Items[0].Parts");
            Assert.That(await ScalarAsync("SELECT GROUP_CONCAT(Name) FROM Parts"), Is.EqualTo("ねじ,ナット"));
            _options.MaxRows = 2;
            var written = await WriteAsync("Order", "1", fields);
            Assert.That(written.TryGetProperty("status", out _), Is.True, written.ToString());
            Assert.That(await ScalarAsync("SELECT GROUP_CONCAT(Name) FROM Parts"), Is.EqualTo("新"));
        }

        [Test]
        public async Task get_recordが行を返さない一覧と失敗するレコードも断る()
        {
            await PrepareReplacedListsAsync();
            var fields = new { Items = new[] { new { fields = new { Product = "新" } } } };
            Design.Modules.Find("Item")!.MaxReadCount = 1;
            Assert.That((await ReadAsync("Order", "1")).TryGetProperty("error", out _), Is.True);
            AssertRefused(await WriteAsync("Order", "1", fields), "Items");
            Design.Modules.Find("Item")!.MaxReadCount = null;

            ((ListFieldDesign)Design.Modules.Find("Order")!.Fields.First(e => e.Name == "Items")).SearchCondition.LimitCount = 10;
            Assert.That((await ReadAsync("Order", "1")).GetProperty("children").GetProperty("Items").TryGetProperty("note", out _), Is.True);
            AssertRefused(await WriteAsync("Order", "1", fields), "Items");
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Items"), Is.EqualTo(4));
        }

        #endregion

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
