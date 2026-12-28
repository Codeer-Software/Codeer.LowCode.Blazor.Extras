using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.SemanticSearch;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.AI.SemanticSearch;
using Codeer.LowCode.Blazor.Extras.Test.AI;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>条件と集計の指定: グループ・項目どうしの比較・行の有無・添付・文章での検索・行を選ぶ集計・空の値。</summary>
    public class RestApiConditionTest : RestApiTestBase
    {
        [SetUp]
        public async Task SetUp()
        {
            foreach (var sql in new[]
            {
                "CREATE TABLE Plans (Id INTEGER PRIMARY KEY, Name TEXT, Planned NUMERIC, Actual NUMERIC, Due DATE, Done DATE, Utc DATETIME, Local DATETIME, SearchText TEXT, SearchVector TEXT)",
                "INSERT INTO Plans (Id, Name, Planned, Actual, Due, Done, SearchText) VALUES (1, '超過', 10, 15, '2026-01-10', '2026-01-12', '納期 遅れ'), (2, '同じ', 10, 10, '2026-01-10', '2026-01-10', '納期'), (3, '未完了', 10, NULL, '2026-01-10', NULL, NULL), (4, '以内', 10, 5, '2026-01-10', '2026-01-05', '請求')",
                "CREATE TABLE Steps (Id INTEGER PRIMARY KEY, PlanId INTEGER, Hours NUMERIC, Kind TEXT, Quota NUMERIC)",
                "INSERT INTO Steps VALUES (1, 1, 20, 'a', 8), (2, 1, 1, 'b', 2), (3, 2, 10, 'a', 10), (4, 4, 3, 'b', 5)",
                "CREATE TABLE Works (Id INTEGER PRIMARY KEY, StepId INTEGER, Hours NUMERIC)",
                "INSERT INTO Works VALUES (1, 1, 20), (2, 2, 9), (3, 3, 4)",
                "UPDATE Orders SET FileName = '見積.txt', FileSize = 30 WHERE Id = 1",
                "UPDATE Orders SET FileName = '図面.txt', FileSize = 90 WHERE Id = 2",
            }) await ExecuteAsync(sql);
            Design.AddModule(Module("Work", "Works", Id(), Link("Step", "StepId", "Step", "Kind"), new NumberFieldDesign { Name = "Hours", DbColumn = "Hours" }));
            Design.AddModule(Module("Step", "Steps", Id(), Link("Plan", "PlanId", "Plan", "Name"), new NumberFieldDesign { Name = "Hours", DbColumn = "Hours" }, new NumberFieldDesign { Name = "Quota", DbColumn = "Quota" }, Text("Kind"),
                new ListFieldDesign { Name = "Works", SearchCondition = new SearchCondition("Work") { Condition = Bind("Step.Value", "Id.Value") } }));
            Design.AddModule(Module("Plan", "Plans", Id(), Text("Name"), new NumberFieldDesign { Name = "Planned", DbColumn = "Planned" }, new NumberFieldDesign { Name = "Actual", DbColumn = "Actual" },
                new DateFieldDesign { Name = "Due", DbColumn = "Due" }, new DateFieldDesign { Name = "Done", DbColumn = "Done" },
                new DateTimeFieldDesign { Name = "Utc", DbColumn = "Utc", SaveAsUtc = true }, new DateTimeFieldDesign { Name = "Local", DbColumn = "Local" },
                new SemanticSearchFieldDesign { Name = "Search", DbColumnText = "SearchText", DbColumnVector = "SearchVector", DbColumnVectorSearch = "SearchVector", SearchMaxDistance = 0.4 },
                new ListFieldDesign { Name = "Steps", SearchCondition = new SearchCondition("Step") { Condition = Bind("Plan.Value", "Id.Value") } }));
        }

        async Task<string> IdsAsync(string module, string filter)
        {
            var reply = await QueryRecordsAsync(module, $$"""{ "filter": {{filter}}, "fields": ["Id"] }""");
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            return string.Join(",", reply.Json.GetProperty("records").EnumerateArray().Select(e => e.GetProperty("id").GetString()));
        }

        [TestCase("""{ "field": "Steps.Hours", "comparison": "greaterThan", "otherField": "Planned" }""", "1")]
        [TestCase("""{ "field": "Steps.Hours", "comparison": "greaterThan", "otherField": "Planned", "not": true }""", "2,3,4")]
        [TestCase("""{ "field": "Steps.Hours", "comparison": "notEqual", "otherField": "Planned" }""", "1,4")]
        [TestCase("""[ { "field": "Steps.Hours", "comparison": "lessThan", "otherField": "Planned" }, { "field": "Steps.Kind", "value": "b" } ]""", "1,4")]
        [TestCase("""{ "field": "Steps.Works.Hours", "otherField": "Steps.Hours" }""", "1")]
        [TestCase("""{ "field": "Actual", "comparison": "greaterThan", "otherField": "Planned" }""", "1")]
        [TestCase("""{ "field": "Actual", "comparison": "greaterThan", "otherField": "Planned", "not": true }""", "2,4")]
        [TestCase("""{ "or": [ { "field": "Done", "comparison": "greaterThan", "otherField": "Due" }, { "field": "Done", "value": null } ] }""", "1,3")]
        [TestCase("""{ "field": "Steps.Hours", "comparison": "greaterThan", "otherField": "Steps.Quota" }""", "1")]
        [TestCase("""[ { "field": "Steps.Hours", "comparison": "lessThan", "otherField": "Steps.Quota" }, { "field": "Steps.Kind", "value": "a" } ]""", "")]
        [TestCase("""[ { "field": "Steps.Hours", "comparison": "lessThan", "otherField": "Steps.Quota" }, { "field": "Steps.Kind", "value": "b" } ]""", "1,4")]
        public async Task 項目どうしの比較(string filter, string expected) => Assert.That(await IdsAsync("Plan", filter), Is.EqualTo(expected));

        [Test]
        public async Task リンクの先の項目とも比べられる()
            => Assert.That(await IdsAsync("Step", """{ "field": "Hours", "comparison": "greaterThan", "otherField": "Plan.Planned" }"""), Is.EqualTo("1"));

        [Test]
        public async Task リンクの先の一覧とも比べられる()
            => Assert.That(await IdsAsync("Step", """{ "field": "Plan.Steps.Hours", "comparison": "greaterThan", "otherField": "Plan.Planned" }"""), Is.EqualTo("1,2"));

        [TestCase("""{ "field": "Steps", "comparison": "exists" }""", "1,2,4")]
        [TestCase("""{ "field": "Steps", "comparison": "notExists" }""", "3")]
        [TestCase("""{ "field": "Steps", "comparison": "exists", "not": true }""", "3")]
        [TestCase("""{ "or": [ { "field": "Steps", "comparison": "notExists" }, { "field": "Steps.Kind", "value": "b" } ] }""", "1,3,4")]
        [TestCase("""[ { "field": "Steps", "comparison": "exists" }, { "field": "Steps.Kind", "value": "b" } ]""", "1,4")]
        [TestCase("""{ "field": "Steps.Kind", "comparison": "containsAll", "value": ["a", "b"] }""", "1")]
        [TestCase("""{ "and": [ { "field": "Steps.Kind", "value": "a" }, { "field": "Steps.Hours", "comparison": "lessThan", "value": 5 } ] }""", "")]
        public async Task 一覧の行(string filter, string expected) => Assert.That(await IdsAsync("Plan", filter), Is.EqualTo(expected));

        [Test]
        public async Task リンクの先の一覧と_行の条件つきの一覧()
        {
            Assert.That(await IdsAsync("Step", """{ "field": "Plan.Steps", "comparison": "exists" }"""), Is.EqualTo("1,2,3,4"));
            Assert.That(await IdsAsync("Order", """{ "field": "Items", "comparison": "notExists" }"""), Is.EqualTo("3"));
            await ExecuteAsync("UPDATE Items SET Kind = 'B' WHERE OrderId = 2");
            Assert.That(await IdsAsync("Order", """{ "field": "Items", "comparison": "notExists" }"""), Is.EqualTo("2,3"), "一覧の条件に合う行だけを数える");
        }

        [Test]
        public async Task 親のリンクの先の項目とも比べられる()
        {
            await ExecuteAsync("INSERT INTO Works VALUES (4, 4, 10)");
            const string filter = """{ "field": "Works.Hours", "otherField": "Plan.Planned" }""";
            Assert.That(await IdsAsync("Step", filter), Is.EqualTo("4"));
            Assert.That((await AggregateAsync("Step", $$"""{ "filter": {{filter}}, "measures": [ { "function": "count" } ] }""")).Json.GetProperty("totalCount").GetInt32(), Is.EqualTo(1));
        }

        [Test]
        public async Task リンクの先の一覧は_途中のモジュールと一覧の項目も読めるときだけ()
        {
            const string body = """{ "filter": { "field": "Plan.Steps", "comparison": "exists" } }""";
            var plan = Design.Modules.Find("Plan")!;
            var permission = new PermissionFieldDesign { Name = "P", TargetFields = { "Steps" } };
            plan.Fields.Add(permission);
            Assert.That((await QueryRecordsAsync("Step", body)).Status, Is.EqualTo(200));
            //画面に置いたリンクの先の一覧は、写しが項目に入る
            var copy = new ListFieldDesign { Name = "Plan.Steps", SearchCondition = new SearchCondition("Step") { Condition = Bind("Plan.Value", "Id.Value") } };
            Design.Modules.Find("Step")!.Fields.Add(copy);
            Assert.That(await IdsAsync("Step", """{ "field": "Plan.Steps", "comparison": "exists" }"""), Is.EqualTo("1,2,3,4"));
            permission.ReadCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            Assert.That((await QueryRecordsAsync("Step", body)).Status, Is.EqualTo(403), "一覧の項目を読めない (写しがある)");
            Design.Modules.Find("Step")!.Fields.Remove(copy);
            Assert.That((await QueryRecordsAsync("Step", body)).Status, Is.EqualTo(403), "一覧の項目を読めない");
            permission.ReadCondition.Condition = Match("Planned.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(1));
            Assert.That((await QueryRecordsAsync("Step", body)).Status, Is.EqualTo(403), "読めるかがレコードの内容で決まる");
            plan.Fields.Remove(permission);
            plan.UserReadCondition.ModuleName = "AppUser";
            plan.UserReadCondition.Condition = Match("Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            Assert.That((await QueryRecordsAsync("Step", body)).Status, Is.EqualTo(403), "途中のモジュールを読めない");
        }

        [TestCase("""{ "groupBy": [ {} ], "measures": [ { "function": "count" } ] }""", "groupBy[0]")]
        [TestCase("""{ "groupBy": [ { "dateUnit": "month" } ], "measures": [ { "function": "count" } ] }""", "groupBy[0]")]
        [TestCase("""{ "measures": [ { "function": "count" }, null ] }""", "measures[1]")]
        [TestCase("""{ "measures": [ { "function": "count" } ], "sort": [ null ] }""", "sort[0]")]
        public async Task 中身の無い集計の指定は400(string body, string path)
            => Assert.That((await AggregateAsync("Plan", body)).Errors, Is.EqualTo(new[] { path + ":invalid_query" }));

        [Test]
        public async Task 項目の無い並びは400() => Assert.That((await QueryRecordsAsync("Plan", """{ "sort": ["-"] }""")).Errors, Is.EqualTo(new[] { "sort:invalid_query" }));

        //空の項目は、notEqual にも大小にも当たらない
        [TestCase("""{ "field": "Actual", "comparison": "notEqual", "value": 10 }""", "1,4")]
        [TestCase("""{ "field": "Actual", "value": 10, "not": true }""", "1,4")]
        [TestCase("""{ "field": "Actual", "comparison": "notIn", "value": [10] }""", "1,4")]
        [TestCase("""{ "or": [ { "field": "Actual", "comparison": "notEqual", "value": 10 }, { "field": "Actual", "value": null } ] }""", "1,3,4")]
        public async Task 空の値(string filter, string expected) => Assert.That(await IdsAsync("Plan", filter), Is.EqualTo(expected));

        [Test]
        public async Task 添付は名前と大きさで探して並べられる()
        {
            Assert.That(await IdsAsync("Order", """{ "field": "File.fileName", "comparison": "like", "value": "見積" }"""), Is.EqualTo("1"));
            Assert.That(await IdsAsync("Order", """{ "field": "File.fileSize", "comparison": "greaterThan", "value": 50 }"""), Is.EqualTo("2"));
            Assert.That(await IdsAsync("Order", """{ "field": "File.fileName", "value": null }"""), Is.EqualTo("3"));
            var sorted = await QueryRecordsAsync("Order", """{ "sort": "-File.fileSize", "filter": { "field": "File.fileSize", "comparison": "notEqual", "value": null } }""");
            Assert.That(sorted.Json.GetProperty("records").EnumerateArray().Select(e => e.GetProperty("id").GetString()), Is.EqualTo(new[] { "2", "1" }), sorted.ToString());
            Assert.That((await QueryRecordsAsync("Order", """{ "filter": { "field": "File", "value": "見積" } }""")).Errors, Is.EqualTo(new[] { "filter[0]:invalid_query" }));
            //添付は本体が集計の対象にしない
            Assert.That((await AggregateAsync("Order", """{ "groupBy": [ { "field": "File.fileName" } ], "measures": [ { "function": "count" } ] }""")).Errors, Is.EqualTo(new[] { "groupBy[0]:invalid_query" }));
            Assert.That((await AggregateAsync("Order", """{ "measures": [ { "function": "sum", "field": "File.fileSize" } ] }""")).Errors, Is.EqualTo(new[] { "measures[0]:invalid_query" }));
        }

        [TestCase("""{ "all": [ { "field": "Name", "value": "a" } ] }""")]
        [TestCase("""{ "and": [] }""")]
        [TestCase("""{ "or": [ {} ] }""")]
        [TestCase("""{ "and": [ { "field": "Name", "value": "a" } ], "or": [ { "field": "Name", "value": "a" } ] }""")]
        [TestCase("""{ "or": [ { "field": "Name", "value": "a" } ], "value": 1 }""")]
        [TestCase("""{ "field": "Name", "comparison": "in", "value": ["a", null] }""")]
        [TestCase("""{ "field": "Name", "comparison": "exists" }""")]
        [TestCase("""{ "field": "Steps", "value": 1 }""")]
        [TestCase("""{ "field": "Steps", "comparison": "exists", "value": null }""")]
        [TestCase("""{ "field": "Steps", "comparison": "exists", "otherField": "Name" }""")]
        [TestCase("""{ "field": "Steps.Works", "comparison": "exists" }""")]
        [TestCase("""{ "field": "Name", "comparison": "containsAll", "value": ["a"] }""")]
        [TestCase("""{ "field": "Name", "value": "a", "otherField": "Name" }""")]
        [TestCase("""{ "field": "Name", "comparison": "like", "otherField": "Name" }""")]
        [TestCase("""{ "field": "Name", "otherField": "Planned" }""")]
        [TestCase("""{ "field": "Utc", "otherField": "Local" }""")]
        [TestCase("""{ "field": "Name", "otherField": "Nothing" }""")]
        [TestCase("""{ "field": "Planned", "otherField": "Steps.Hours" }""")]
        [TestCase("""{ "field": "Steps.Hours", "otherField": "Steps.Kind" }""")]
        [TestCase("""{ "field": "Steps.Works.Hours", "otherField": "Steps" }""")]
        [TestCase("""{ "field": "Steps.Works.Hours", "otherField": "Planned" }""")]
        [TestCase("""{ "field": "Name", "comparison": "similar", "value": "a" }""")]
        [TestCase("""{ "field": "Search", "comparison": "similar", "value": " " }""")]
        [TestCase("""{ "field": "Search", "value": "a" }""")]
        public async Task 使えない条件は400(string filter)
        {
            var reply = await QueryRecordsAsync("Plan", $$"""{ "filter": {{filter}} }""");
            Assert.That(reply.Status, Is.EqualTo(400), reply.ToString());
            Assert.That(reply.Errors.Single(), Does.StartWith("filter"), reply.ToString());
        }

        [Test]
        public async Task 読めない項目は_比べる相手にも行の有無にも使えない()
        {
            Assert.That((await QueryRecordsAsync("Order", """{ "filter": { "field": "Items.Product", "otherField": "Memo" } }""")).Status, Is.EqualTo(403));
            Assert.That((await QueryRecordsAsync("Order", """{ "filter": { "field": "Title", "otherField": "Memo" } }""")).Status, Is.EqualTo(403));
            Assert.That((await QueryRecordsAsync("Order", """{ "filter": { "field": "Memo", "otherField": "Title" } }""")).Status, Is.EqualTo(403));
            Design.Modules.Find("Order")!.Fields.OfType<PermissionFieldDesign>().Single().TargetFields.AddRange(["Items", "File"]);
            Assert.That((await QueryRecordsAsync("Order", """{ "filter": { "field": "Items", "comparison": "notExists" } }""")).Status, Is.EqualTo(403));
            Assert.That((await QueryRecordsAsync("Order", """{ "filter": { "field": "File.fileName", "comparison": "like", "value": "見" } }""")).Status, Is.EqualTo(403));
            Assert.That((await AggregateAsync("Order", """{ "measures": [ { "function": "count" } ], "withinGroupsOf": { "groupBy": [ { "field": "Memo" } ], "measures": [ { "function": "count" } ] } }""")).Status, Is.EqualTo(403));
        }

        [Test]
        public async Task 読めないモジュールの一覧の行の有無は分からない()
        {
            var step = Design.Modules.Find("Step")!;
            step.UserReadCondition.ModuleName = "AppUser";
            step.UserReadCondition.Condition = Match("Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            Assert.That((await QueryRecordsAsync("Plan", """{ "filter": { "field": "Steps", "comparison": "exists" } }""")).Status, Is.EqualTo(403));
            Assert.That((await AggregateAsync("Plan", """{ "measures": [ { "function": "count" } ], "withinGroupsOf": { "filter": { "field": "Steps", "comparison": "exists" }, "groupBy": [ { "field": "Name" } ], "measures": [ { "function": "count" } ] } }""")).Status, Is.EqualTo(403));
        }

        [Test]
        public async Task 上位のグループの行だけを_別の軸で集計する()
        {
            Assert.That((await AggregateAsync("Plan", """{ "filter": { "field": "Steps.Hours", "comparison": "greaterThan", "otherField": "Planned" }, "measures": [ { "function": "count" } ] }""")).Json.GetProperty("totalCount").GetInt32(), Is.EqualTo(1), "集計でも親の項目と比べられる");
            Assert.That((await AggregateAsync("Plan", """{ "filter": { "field": "Actual", "comparison": "greaterThan", "otherField": "Planned" }, "measures": [ { "function": "count" } ] }""")).Json.GetProperty("totalCount").GetInt32(), Is.EqualTo(1), "同じレコードの項目どうしも");
            Assert.That((await QueryRecordsAsync("Item", """{ "filter": { "field": "Parts.Name", "otherField": "Order.Title" } }""")).Status, Is.EqualTo(400), "リンク先に行の閲覧条件があり、結合で読めない");
            const string top = """{ "groupBy": [ { "field": "Customer" } ], "measures": [ { "function": "sum", "field": "Amount" } ], "sort": [ { "target": "measure", "index": 0, "descending": true } ], "limit": 1 }""";
            var reply = await AggregateAsync("Order", $$"""{ "groupBy": [ { "field": "OrderedOn", "dateUnit": "month" } ], "measures": [ { "function": "sum", "field": "Amount" } ], "withinGroupsOf": {{top}} }""");
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            var group = reply.Json.GetProperty("groups").EnumerateArray().Single();
            Assert.That((group.GetProperty("key").GetProperty("OrderedOn").GetString(), group.GetProperty("values").GetProperty("sum_Amount").GetDecimal()), Is.EqualTo(("2026-02-01", 300m)), "自分の行 (1〜3) だけで選ぶ");

            //選ぶ側の条件は外側と別
            var filtered = await AggregateAsync("Order", """{ "filter": { "field": "Amount", "comparison": "lessThan", "value": 200 }, "measures": [ { "function": "count" } ], "withinGroupsOf": { "filter": { "field": "Title", "value": "机" }, "groupBy": [ { "field": "Customer" } ], "measures": [ { "function": "count" } ] } }""");
            Assert.That(filtered.Json.GetProperty("groups")[0].GetProperty("values").GetProperty("count").GetInt32(), Is.EqualTo(2), filtered.ToString());
        }

        [TestCase("""{ "measures": [ { "function": "count" } ] }""", "withinGroupsOf.groupBy")]
        [TestCase("""{ "groupBy": [ { "field": "Name" } ] }""", "withinGroupsOf.measures")]
        [TestCase("""{ "groupBy": [ { "field": "Name" } ], "measures": [ { "function": "count" } ], "limit": 0 }""", "withinGroupsOf.limit")]
        [TestCase("""{ "filter": { "or": [ { "field": "Nothing" } ] }, "groupBy": [ { "field": "Name" } ], "measures": [ { "function": "count" } ] }""", "withinGroupsOf.filter[0].or[0]")]
        [TestCase("""{ "groupBy": [ { "field": "Name" } ], "measures": [ { "function": "count" } ], "withinGroupsOf": {} }""", "withinGroupsOf")]
        public async Task 行を選ぶ集計の誤り(string within, string path)
        {
            var reply = await AggregateAsync("Plan", $$"""{ "measures": [ { "function": "count" } ], "withinGroupsOf": {{within}} }""");
            Assert.That(reply.Status, Is.EqualTo(400), reply.ToString());
            Assert.That(reply.Errors.Single(), Does.StartWith(path), reply.ToString());
        }

        [Test]
        public async Task OpenAPIに書いた例は_そのまま使える()
        {
            foreach (var sql in new[]
            {
                "CREATE TABLE Sales (Id INTEGER PRIMARY KEY, Status TEXT, Amount NUMERIC, OrderedOn DATE, ShippedOn DATE, DueDate DATE, CustomerId INTEGER)",
                "CREATE TABLE SalesItems (Id INTEGER PRIMARY KEY, SalesId INTEGER, Product TEXT, DeliveredOn DATE)",
                "INSERT INTO Customers (Id, Name) VALUES (101, 'Blue Sky')",
                //日付は、SQLite にアプリが書く形
                "INSERT INTO Sales VALUES (1, '10', 1000, '2026-04-01 00:00:00', '2026-04-10 00:00:00', '2026-04-05 00:00:00', 101), (2, '20', 20000, '2026-04-02 00:00:00', '2026-04-03 00:00:00', '2026-04-05 00:00:00', 101), (3, NULL, 500, '2026-05-01 00:00:00', NULL, '2026-05-05 00:00:00', NULL)",
                "INSERT INTO SalesItems VALUES (1, 1, 'Desk', NULL), (2, 1, 'Chair', '2026-04-05 00:00:00'), (3, 2, 'Chair', '2026-04-06 00:00:00')",
            }) await ExecuteAsync(sql);
            DateFieldDesign Date(string name) => new() { Name = name, DbColumn = name };
            Design.AddModule(Module("SalesItem", "SalesItems", Id(), Link("Sales", "SalesId", "Sales", "Status"), Text("Product"), Date("DeliveredOn")));
            Design.AddModule(Module("Sales", "Sales", Id(), Text("Status"), new NumberFieldDesign { Name = "Amount", DbColumn = "Amount" }, Date("OrderedOn"), Date("ShippedOn"), Date("DueDate"), Link("Customer", "CustomerId", "Customer", "Name"),
                new ListFieldDesign { Name = "Items", SearchCondition = new SearchCondition("SalesItem") { Condition = Bind("Sales.Value", "Id.Value") } }));

            var schemas = (await CallAsync((s, h) => s.GetOpenApiAsync(h), CreateHttp("/api/v1/openapi.json", "?modules=Sales"))).Json.GetProperty("components").GetProperty("schemas");
            List<string> Examples(string name) => schemas.GetProperty(name).GetProperty("examples").EnumerateArray().Select(e => e.GetRawText()).ToList();

            var ids = new List<string>();
            foreach (var filter in Examples("api.Filter")) ids.Add(await IdsAsync("Sales", filter));
            Assert.That(ids, Is.EqualTo(new[] { "1,2", "1,3", "1,2", "2,3", "1,2", "1", "2" }));

            var list = await QueryRecordsAsync("Sales", Examples("api.Query").Single());
            Assert.That(list.Json.GetProperty("records").EnumerateArray().Select(e => e.GetProperty("id").GetString()), Is.EqualTo(new[] { "2", "1" }), list.ToString());
            var aggregate = await AggregateAsync("Sales", Examples("api.Aggregate").Single());
            Assert.That(aggregate.Json.GetProperty("groups").EnumerateArray().Single().GetProperty("values").GetRawText(), Is.EqualTo("""{"count":1,"sum_Amount":20000}"""), aggregate.ToString());

            var months = await AggregateAsync("Sales", """{ "groupBy": [ { "field": "OrderedOn", "dateUnit": "month" } ], "measures": [ { "function": "sum", "field": "Amount" } ], "withinGroupsOf": { "groupBy": [ { "field": "Customer" } ], "measures": [ { "function": "sum", "field": "Amount" } ], "sort": [ { "target": "measure", "index": 0, "descending": true } ], "limit": 1 } }""");
            Assert.That(months.Json.GetProperty("groups").EnumerateArray().Single().GetProperty("values").GetRawText(), Is.EqualTo("""{"sum_Amount":21000}"""), "中のグループの項目を外側に書かなくてもよい");

            //書けないと説明したもの
            foreach (var body in new[]
            {
                """{ "sort": ["Items.Product"] }""",
                """{ "filter": { "field": "Status", "comparison": "in", "value": ["10", null] } }""",
                """{ "filter": { "field": "Status", "comparison": "exists" } }""",
                """{ "filter": { "field": "Items", "comparison": "exists", "value": 1 } }""",
                """{ "filter": { "field": "Status", "comparison": "like", "otherField": "Status" } }""",
            }) Assert.That((await QueryRecordsAsync("Sales", body)).Status, Is.EqualTo(400), body);
            Assert.That((await AggregateAsync("Sales", """{ "groupBy": [ { "field": "Items.Product" } ], "measures": [ { "function": "count" } ] }""")).Status, Is.EqualTo(400));
            Assert.That((await AggregateAsync("Sales", """{ "groupBy": [ { "field": "Customer.Name" } ], "measures": [ { "function": "count" } ] }""")).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task 条件の値は_読んだレコードの値と同じ書き方()
        {
            var saved = await UpdateAsync("Order", "1", """{ "version": "*", "fields": { "OrderedOn": "2026-04-01", "StartsAt": "2026-04-01T01:02:03Z", "LocalAt": "2026-04-01T01:02:03" } }""");
            Assert.That(saved.Status, Is.EqualTo(200), saved.ToString());
            var fields = (await GetAsync("Order", "1")).Json.GetProperty("fields");
            foreach (var name in new[] { "Title", "Amount", "Status", "OrderedOn", "StartsAt", "LocalAt", "Customer" })
            {
                var value = fields.GetProperty(name);
                Assert.That(value.ValueKind, Is.Not.EqualTo(JsonValueKind.Null), name);
                Assert.That((await IdsAsync("Order", $$"""{ "field": "{{name}}", "value": {{value.GetRawText()}} }""")).Split(','), Does.Contain("1"), name);
                Assert.That((await IdsAsync("Order", $$"""{ "field": "{{name}}", "comparison": "notEqual", "value": {{value.GetRawText()}} }""")).Split(','), Does.Not.Contain("1"), name);
            }
        }

        [Test]
        public async Task 文章での検索は画面の検索欄と同じ条件になる()
        {
            var filter = JsonSerializer.Deserialize<RecordQuery.Filter>("""{ "Field": "Search", "Comparison": "Similar", "Value": " 納期の遅れ " }""")!;
            var builder = new RecordQueryBuilder(Design, Design.Modules.Find("Plan")!, strict: true);
            var condition = (SemanticMatchCondition)((MultiMatchCondition)builder.BuildCondition([filter]).Condition!).Children.Single();
            Assert.That((condition.FieldName, condition.Text, condition.MaxDistance, condition.Keywords), Is.EqualTo(("Search", "納期の遅れ", (double?)0.4, string.Empty)));
            Assert.That(builder.BuildSorts([new RecordQuery.Sort { Field = "Search" }]).Single().Variable, Is.EqualTo("Search.Value"));

            Assert.That(await IdsAsync("Plan", """{ "field": "Search", "comparison": "like", "value": "納期" }"""), Is.EqualTo("1,2"));
            //キーワードは語ごとに 1 つの値として、値の数の上限に数える
            var words = await QueryRecordsAsync("Plan", "{ \"filter\": { \"field\": \"Search\", \"comparison\": \"like\", \"value\": \"" + string.Join(" ", Enumerable.Range(0, 1001).Select(e => "w" + e)) + "\" } }");
            Assert.That(words.Errors, Is.EqualTo(new[] { "filter[0]:invalid_query" }), words.ToString());
            var sort = await QueryRecordsAsync("Plan", """{ "filter": { "field": "Search", "comparison": "like", "value": "納期" }, "sort": "Search" }""");
            Assert.That((sort.Status, sort.Errors.Single()), Is.EqualTo((400, "sort:invalid_query")), "近い順は similar と");

            //ベクトルで探せない DB・埋め込みの設定が無いアプリでは、理由を返す
            const string body = """{ "filter": { "field": "Search", "comparison": "similar", "value": "納期" }, "sort": "Search" }""";
            foreach (var provider in new FakeEmbeddingProvider?[] { null, new FakeEmbeddingProvider() })
            {
                Interceptor = new SemanticSearchService(() => provider, () => Design).Interceptor;
                var reply = await QueryRecordsAsync("Plan", body);
                Assert.That((reply.Status, reply.Code), Is.EqualTo((400, "rejected")), reply.ToString());
                if (provider != null) Assert.That(provider.Inputs, Is.EqualTo(new[] { "納期" }));
            }
        }

        [Test]
        public void 同じ並びの2回目からは除く()
        {
            //SQL Server は、order by に同じ列を 2 回書くと断る
            var builder = new RecordQueryBuilder(Design, Design.Modules.Find("Plan")!, strict: true);
            var sorts = builder.BuildSorts([new RecordQuery.Sort { Field = "Name" }, new RecordQuery.Sort { Field = "Name", Descending = true }, new RecordQuery.Sort { Field = "Planned", Descending = true }]);
            Assert.That(sorts.Select(e => (e.Variable, e.IsDescending)), Is.EqualTo(new[] { ("Name.Value", false), ("Planned.Value", true) }));

            var aggregate = builder.BuildAggregateCondition(null, [new RecordQuery.GroupBy { Field = "Name" }], [new RecordQuery.Measure { Function = "count" }], null,
                [new RecordQuery.AggregateOrder { Target = "measure", Index = 0, Descending = true }, new RecordQuery.AggregateOrder { Target = "measure", Index = 0 }, new RecordQuery.AggregateOrder { Target = "group", Index = 0 }],
                null, 100, 1);
            Assert.That(aggregate.SortConditions.Select(e => (e.Target, e.Index, e.IsDescending)), Is.EqualTo(new[] { (AggregateSortTarget.Measure, 0, true), (AggregateSortTarget.Group, 0, false) }));
        }
    }
}
