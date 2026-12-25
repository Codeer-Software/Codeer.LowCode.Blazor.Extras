using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>レコード API の読み出し: 1 件・一覧・条件・続き・集計・権限。</summary>
    public class RestApiReadTest : RestApiTestBase
    {
        static string[] Titles(JsonElement json) => json.GetProperty("records").EnumerateArray().Select(e => e.GetProperty("fields").GetProperty("Title").GetString()!).ToArray();
        static string? Cursor(JsonElement json) => json.GetProperty("nextCursor").GetString();

        [Test]
        public async Task 一件は値の項目と子の一覧と版をAPIの形で返す()
        {
            var reply = await GetAsync("Order", "1");

            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(reply.Json.GetProperty("module").GetString(), Is.EqualTo("Order"));
            Assert.That(reply.Id, Is.EqualTo("1"));
            Assert.That(reply.Headers.ETag.ToString(), Is.EqualTo($"\"{reply.Version}\""));
            Assert.That(reply.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
            var fields = reply.Fields;
            Assert.That(fields.GetProperty("Title").GetString(), Is.EqualTo("机"));
            Assert.That(fields.GetProperty("Amount").GetDecimal(), Is.EqualTo(100m));
            Assert.That(fields.GetProperty("Status").GetString(), Is.EqualTo("10"));
            Assert.That(fields.GetProperty("OrderedOn").GetString(), Is.EqualTo("2026-01-10"));
            Assert.That(fields.GetProperty("StartsAt").GetString(), Is.EqualTo("2026-01-10T03:00:00Z"), "UTC で保存する日時は Z つき");
            Assert.That(fields.GetProperty("LocalAt").GetString(), Is.EqualTo("2026-01-10T09:00:00"), "そうでない日時は時差なし");
            Assert.That(fields.GetProperty("Customer").GetString(), Is.EqualTo("1"));
            Assert.That(fields.GetProperty("IsUrgent").GetBoolean(), Is.True);
            Assert.That(fields.GetProperty("Extra").GetProperty("color").GetString(), Is.EqualTo("赤"));
            Assert.That(fields.GetProperty("Extra").GetProperty("size").GetInt32(), Is.EqualTo(3));
            Assert.That(fields.GetProperty("File").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(fields.GetProperty("Address").ValueKind, Is.EqualTo(JsonValueKind.Null));
            foreach (var hidden in new[] { "Secret", "Id", "OptimisticLocking", "P" }) Assert.That(fields.TryGetProperty(hidden, out _), Is.False, hidden);

            //子の一覧は一覧の条件 (親への結び付きと固定値) と並び
            var items = fields.GetProperty("Items").EnumerateArray().ToList();
            Assert.That(items.Select(e => e.GetProperty("fields").GetProperty("Product").GetString()), Is.EqualTo(new[] { "天板", "脚" }));
            Assert.That(items[0].GetProperty("id").GetString(), Is.EqualTo("1"));
            Assert.That(items[0].TryGetProperty("version", out _), Is.True);
            Assert.That(items[0].GetProperty("fields").TryGetProperty("Parts", out _), Is.False, "孫は fields で指定したときだけ");
            Assert.That(fields.GetProperty("ReadOnlyItems").GetArrayLength(), Is.EqualTo(3));
        }

        [Test]
        public async Task fieldsで項目とリンク越しと孫まで選べる()
        {
            var reply = await GetAsync("Order", "1", "Title,Customer.Name,Items.Product,Items.Parts");
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(reply.Fields.EnumerateObject().Select(e => e.Name), Is.EquivalentTo(new[] { "Title", "Customer.Name", "Items" }));
            Assert.That(reply.Fields.GetProperty("Customer.Name").GetString(), Is.EqualTo("青空商事"));
            var item = reply.Fields.GetProperty("Items")[0].GetProperty("fields");
            Assert.That(item.EnumerateObject().Select(e => e.Name), Is.EquivalentTo(new[] { "Product", "Parts" }));
            Assert.That(item.GetProperty("Parts")[0].GetProperty("fields").GetProperty("Name").GetString(), Is.EqualTo("ねじ"));

            var unknown = await GetAsync("Order", "1", "Title,Nothing");
            Assert.That(unknown.Status, Is.EqualTo(400));
            Assert.That(unknown.Errors, Is.EqualTo(new[] { "fields:unknown_field" }));
        }

        [Test]
        public async Task 子の一覧が上限を超えたらincompleteで知らせる()
        {
            Options.MaxChildRecords = 1;
            var reply = await GetAsync("Order", "1", "Items");
            Assert.That(reply.Fields.GetProperty("Items").GetArrayLength(), Is.EqualTo(1));
            Assert.That(reply.Json.GetProperty("incomplete")[0].GetString(), Is.EqualTo("Items"));
        }

        [Test]
        public async Task 読む権限はモジュールと行と項目に効き_空の項目と区別できる()
        {
            //モジュールを読めない
            UserId = "1";
            var denied = await GetAsync("Order", "1");
            Assert.That((denied.Status, denied.Code), Is.EqualTo((403, "access_denied")));
            Assert.That(denied.Headers.ContentType.ToString(), Is.EqualTo("application/problem+json"));
            Assert.That(LastAudit!.Event.Result, Is.EqualTo(AuditResult.Denied));
            Assert.That((await ListAsync("Order")).Status, Is.EqualTo(403));

            //行を読めない = 無いのと同じ答え
            UserId = "2";
            var hidden = await GetAsync("Order", "4");
            var missing = await GetAsync("Order", "999");
            Assert.That((hidden.Status, hidden.Code), Is.EqualTo((404, "record_not_found")));
            Assert.That((missing.Status, missing.Code), Is.EqualTo((404, "record_not_found")));

            //項目を読めない = 項目が出ない (値の有無によらない)。読めて空なら null
            Assert.That((await GetAsync("Order", "1", "Memo")).Fields.TryGetProperty("Memo", out _), Is.False);
            Assert.That((await GetAsync("Order", "2", "Memo")).Fields.TryGetProperty("Memo", out _), Is.False);
            await ExecuteAsync("UPDATE AppUsers SET Rank = 30 WHERE Id = '2'");
            Assert.That((await GetAsync("Order", "1", "Memo")).Fields.GetProperty("Memo").GetString(), Is.EqualTo("内緒"));
            Assert.That((await GetAsync("Order", "2", "Memo")).Fields.GetProperty("Memo").ValueKind, Is.EqualTo(JsonValueKind.Null));

            //アプリの利用条件
            UserId = "0";
            Assert.That((await GetAsync("Customer", "1")).Status, Is.EqualTo(403));
        }

        [Test]
        public async Task 無いモジュールと形の違うIdは404()
        {
            Assert.That((await GetAsync("Nothing", "1")).Code, Is.EqualTo("module_not_found"));
            Assert.That((await GetAsync("Pair", "x")).Status, Is.EqualTo(404));
            Assert.That((await GetAsync("Pair", "x-2")).Fields.GetProperty("Name").GetString(), Is.EqualTo("x2"));
            Assert.That((await GetAsync("Code", "A%2F1")).Fields.GetProperty("Name").GetString(), Is.EqualTo("えー"));
            Assert.That((await GetAsync("Stamp", "2")).Status, Is.EqualTo(404), "論理削除した行");
        }

        [Test]
        public async Task 条件と並びと項目を指定した一覧()
        {
            var filter = Uri.EscapeDataString("""{"field":"Amount","comparison":"greaterThanOrEqual","value":100}""");
            var reply = await ListAsync("Order", $"filter={filter}&sort=-Amount&fields=Title,Customer.Name");
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(Titles(reply.Json), Is.EqualTo(new[] { "棚", "机" }));
            Assert.That(reply.Json.GetProperty("totalCount").GetInt32(), Is.EqualTo(2));
            Assert.That(Cursor(reply.Json), Is.Null);
            Assert.That(reply.Json.GetProperty("records")[0].GetProperty("fields").GetProperty("Customer.Name").GetString(), Is.EqualTo("緑山工業"));

            //入れ子の条件・リンク越し・一覧経由・日時
            var query = await QueryRecordsAsync("Order", new
            {
                filter = new object[]
                {
                    new { any = new object[] { new { field = "Customer.Name", comparison = "like", value = "青空" }, new { field = "Title", comparison = "equal", value = "棚" } } },
                    new { field = "Items.Product", comparison = "equal", value = "天板" },
                    new { field = "StartsAt", comparison = "equal", value = "2026-01-10T12:00:00+09:00" },
                },
                sort = "OrderedOn", fields = new[] { "Title" }, limit = 10,
            });
            Assert.That(query.Status, Is.EqualTo(200), query.ToString());
            Assert.That(Titles(query.Json), Is.EqualTo(new[] { "机" }));
            Assert.That(LastAudit!.Event.Targets.Single().Module, Is.EqualTo("Order"));
        }

        [TestCase("""{"filter":{"field":"Nothing","comparison":"equal","value":1}}""", "filter[0]:unknown_field")]
        [TestCase("""{"filter":{"comparison":"equal"}}""", "filter[0]:invalid_query")]
        [TestCase("""{"filter":{"field":"Title","comparison":"nearly","value":"x"}}""", "filter[0]:invalid_query")]
        [TestCase("""{"filter":{"field":"Title","comparison":"in","value":[]}}""", "filter[0]:invalid_query")]
        [TestCase("""{"filter":{"fild":"Title"}}""", null)]
        [TestCase("""{"sort":"Items"}""", null)]
        [TestCase("""{"limit":0}""", "limit:invalid_query")]
        [TestCase("""{"filtr":{}}""", "filtr:unknown_property")]
        [TestCase("""{"filter":[""", null)]
        public async Task 指定の誤りは場所つきの400(string body, string? expected)
        {
            var reply = await QueryRecordsAsync("Order", body);
            Assert.That(reply.Status, Is.EqualTo(400), reply.ToString());
            if (expected != null) Assert.That(reply.Errors, Is.EqualTo(new[] { expected }), reply.ToString());
        }

        [Test]
        public async Task 並びの指定が無ければ途中の追加と削除で飛ばず重ならない()
        {
            var first = await ListAsync("Customer", "limit=1");
            Assert.That(first.Json.GetProperty("records")[0].GetProperty("id").GetString(), Is.EqualTo("1"));
            await ExecuteAsync("DELETE FROM Customers WHERE Id = 1");
            await ExecuteAsync("INSERT INTO Customers VALUES (3, '三番')");

            var second = await ListAsync("Customer", "limit=1&cursor=" + Uri.EscapeDataString(Cursor(first.Json)!));
            Assert.That(second.Json.GetProperty("records")[0].GetProperty("id").GetString(), Is.EqualTo("2"));
            Assert.That(second.Json.GetProperty("totalCount").GetInt32(), Is.EqualTo(2), "件数は最初に読んだときのもの");
            var third = await ListAsync("Customer", "limit=100&cursor=" + Uri.EscapeDataString(Cursor(second.Json)!));
            Assert.That(third.Json.GetProperty("records")[0].GetProperty("id").GetString(), Is.EqualTo("3"));
            Assert.That(Cursor(third.Json), Is.Null);
        }

        [Test]
        public async Task 複合キーも続きを取れる()
        {
            var ids = new List<string>();
            string? cursor = null;
            do
            {
                var reply = await ListAsync("Pair", "limit=1" + (cursor == null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
                Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
                ids.AddRange(reply.Json.GetProperty("records").EnumerateArray().Select(e => e.GetProperty("id").GetString()!));
                cursor = Cursor(reply.Json);
            }
            while (cursor != null && ids.Count < 10);
            Assert.That(ids, Is.EqualTo(new[] { "x-1", "x-2", "y-1" }));
        }

        [Test]
        public async Task 並びを指定した一覧の続きはページで進む()
        {
            var first = await ListAsync("Order", "sort=-Amount&limit=2");
            Assert.That(Titles(first.Json), Is.EqualTo(new[] { "棚", "机" }));
            var cursor = Uri.EscapeDataString(Cursor(first.Json)!);
            Assert.That(Titles((await ListAsync("Order", "sort=-Amount&cursor=" + cursor)).Json), Is.EqualTo(new[] { "椅子" }));
            Assert.That((await ListAsync("Order", "sort=-Amount&limit=3&cursor=" + cursor)).Errors, Is.EqualTo(new[] { "limit:invalid_query" }));
        }

        [Test]
        public async Task cursorは改ざんと別の条件と別の人では使えない()
        {
            var cursor = Uri.EscapeDataString(Cursor((await ListAsync("Order", "limit=1")).Json)!);
            Assert.That((await ListAsync("Order", "limit=1&cursor=" + cursor)).Status, Is.EqualTo(200));
            Assert.That((await ListAsync("Order", "limit=1&cursor=x" + cursor)).Code, Is.EqualTo("invalid_cursor"));
            Assert.That((await ListAsync("Order", "sort=Title&limit=1&cursor=" + cursor)).Code, Is.EqualTo("invalid_cursor"));
            Assert.That((await ListAsync("Customer", "limit=1&cursor=" + cursor)).Code, Is.EqualTo("invalid_cursor"));
            UserId = "3";
            Assert.That((await ListAsync("Order", "limit=1&cursor=" + cursor)).Code, Is.EqualTo("invalid_cursor"));
        }

        [Test]
        public async Task 件数の上限はオプションとモジュールの最大件数に合わせる()
        {
            Options.MaxLimit = 2;
            Assert.That((await ListAsync("Order", "limit=1000")).Json.GetProperty("records").GetArrayLength(), Is.EqualTo(2));
            Design.Modules.Find("Order")!.MaxReadCount = 1;
            Assert.That((await ListAsync("Order")).Json.GetProperty("records").GetArrayLength(), Is.EqualTo(1));
        }

        [Test]
        public async Task 集計()
        {
            var reply = await AggregateAsync("Order", new
            {
                groupBy = new object[] { new { field = "Customer" }, new { field = "OrderedOn", dateUnit = "month" } },
                measures = new object[] { new { function = "count" }, new { function = "sum", field = "Amount" } },
                sort = new object[] { new { target = "measure", index = 1, descending = true } },
            });
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            var groups = reply.Json.GetProperty("groups");
            Assert.That(groups.GetArrayLength(), Is.EqualTo(2), "読めない行は数えない");
            Assert.That(groups[0].GetProperty("values").EnumerateObject().Select(e => e.Value.GetDecimal()), Is.EqualTo(new[] { 1m, 300m }));
            Assert.That(groups[0].GetProperty("key").GetProperty("Customer").GetString(), Is.EqualTo("2"));
            Assert.That(groups[0].GetProperty("text").GetProperty("Customer").GetString(), Is.EqualTo("緑山工業"));
            Assert.That(groups[0].GetProperty("key").GetProperty("OrderedOn").GetString(), Is.EqualTo("2026-02-01"));
            Assert.That(reply.Json.GetProperty("totalCount").GetInt32(), Is.EqualTo(3));

            Assert.That((await AggregateAsync("Order", new { groupBy = new[] { new { field = "Customer" } } })).Status, Is.EqualTo(400));
        }

        [Test]
        public async Task サーバーの失敗は原文を出さず_開発時だけ出す()
        {
            await ExecuteAsync("DROP TABLE Customers");
            var reply = await ListAsync("Customer");
            Assert.That((reply.Status, reply.Code), Is.EqualTo((500, "server_error")));
            Assert.That(reply.ToString(), Does.Not.Contain("Customers"));
            Assert.That(reply.Json.GetProperty("requestId").GetString(), Is.Not.Empty);
            Assert.That(LastAudit!.Event.Result, Is.EqualTo(AuditResult.Failure));
            Options.ShowServerErrorDetail = true;
            Assert.That((await ListAsync("Customer")).ToString(), Does.Contain("Customers"));
        }

        #region 入れ子と件数の上限

        [Test]
        public async Task fieldsで一覧を辿れるのは5段まで_いくら重ねても落ちない()
        {
            var self = new ListFieldDesign { Name = "Others", SearchCondition = new SearchCondition("Customer") };
            Design.Modules.Find("Customer")!.Fields.Add(self);
            string Path(int depth) => string.Concat(Enumerable.Repeat("Others.", depth)) + "Name";
            Assert.That((await GetAsync("Customer", "1", Path(5))).Status, Is.EqualTo(200));
            Assert.That((await GetAsync("Customer", "1", Path(6))).Errors, Is.EqualTo(new[] { "fields:invalid_query" }));
            foreach (var depth in new[] { 100, 50000 })
            {
                Assert.That((await GetAsync("Customer", "1", Path(depth))).Errors, Is.EqualTo(new[] { "fields:invalid_query" }));
                Assert.That((await QueryRecordsAsync("Customer", new { fields = new[] { Path(depth) } })).Errors, Is.EqualTo(new[] { "fields:invalid_query" }));
            }
            Assert.That((await QueryRecordsAsync("Customer", new { fields = Enumerable.Repeat("Name", 1001) })).Errors, Is.EqualTo(new[] { "fields:invalid_query" }));
        }

        [Test]
        public async Task 要求の入れ子と長い名前で落ちない()
        {
            Design.Modules.Find("Customer")!.Fields.Add(new ListFieldDesign { Name = "Others", CanCreate = true, SearchCondition = new SearchCondition("Customer") });
            const int depth = 20000;
            string Nest(string open, string inner, string close) => string.Concat(Enumerable.Repeat(open, depth)) + inner + string.Concat(Enumerable.Repeat(close, depth));
            var leaf = "{\"field\":\"Name\",\"value\":\"a\"}";
            foreach (var filter in new[] { Nest("{\"all\":[", leaf, "]}"), Nest("{\"any\":[", leaf, "]}"), Nest("{\"not\":true,\"all\":[", leaf, "]}") })
            {
                Assert.That((await QueryRecordsAsync("Customer", "{\"filter\":" + filter + "}")).Status, Is.EqualTo(400));
                Assert.That((await ListAsync("Customer", "filter=" + Uri.EscapeDataString(filter))).Status, Is.EqualTo(400));
                Assert.That((await AggregateAsync("Customer", "{\"measures\":[{\"function\":\"count\"}],\"filter\":" + filter + "}")).Status, Is.EqualTo(400));
            }
            var children = "{\"fields\":{\"Name\":\"a\"," + Nest("\"Others\":[{\"fields\":{\"Name\":\"a\",", "\"Name2\":1", "}}]") + "}}";
            Assert.That((await CreateAsync("Customer", children)).Status, Is.EqualTo(400));
            Assert.That((await CreateAsync("Order", "{\"fields\":{\"Extra\":" + Nest("{\"color\":", "1", "}") + "}}")).Status, Is.EqualTo(400));
            Assert.That((await CallAsync((x, h) => x.BatchAsync(h), CreateHttp(body: Json("{\"operations\":[{\"method\":\"create\",\"module\":\"Customer\"," + children[1..] + "]}")))).Status, Is.EqualTo(400));

            var name = string.Concat(Enumerable.Repeat("Others.", depth)) + "Name";
            Assert.That((await QueryRecordsAsync("Customer", new { filter = new { field = name, value = "a" } })).Status, Is.EqualTo(400));
            Assert.That((await QueryRecordsAsync("Customer", new { sort = new[] { name } })).Status, Is.EqualTo(400));
            Assert.That((await AggregateAsync("Customer", new { groupBy = new[] { new { field = name } }, measures = new[] { new { function = "count" } } })).Status, Is.EqualTo(400));
            Assert.That((await UpdateAsync("Customer", "1", new { fields = new Dictionary<string, object> { [name] = "a" } })).Status, Is.EqualTo(400));
        }

        [Test]
        public async Task 子の行の合計が上限を超えたら400()
        {
            Options.MaxTotalChildRecords = 3;
            Assert.That((await ListAsync("Order", "fields=Items")).Status, Is.EqualTo(400), "1 の 2 行 + 2 の 1 行 + 3 (行なし = 1)");
            var reply = await ListAsync("Order", "fields=Items");
            Assert.That(reply.Errors, Is.EqualTo(new[] { "fields:too_many_records" }), reply.ToString());
            Assert.That((await ListAsync("Order", "fields=Items&limit=2")).Status, Is.EqualTo(200));
            Assert.That((await GetAsync("Order", "1", "Items.Parts")).Status, Is.EqualTo(400), "孫も数える");
            Options.MaxTotalChildRecords = 4;
            Assert.That((await GetAsync("Order", "1", "Items.Parts")).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task 保存されている深いJSONも読める()
        {
            var deep = string.Concat(Enumerable.Repeat("{\"color\":", 60)) + "1" + new string('}', 60);
            await ExecuteAsync($"UPDATE Orders SET Extra = '{deep}' WHERE Id = 1");
            Assert.That((await ListAsync("Order", "fields=Extra")).Status, Is.EqualTo(200));
        }

        #endregion
    }
}
