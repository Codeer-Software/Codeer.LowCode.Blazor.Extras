using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.DesignKnowledge;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.Mcp;
using Codeer.LowCode.Blazor.Extras.Server.RestApi;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Microsoft.Extensions.AI;
using OpenIddict.Abstractions;
using System.Security.Claims;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    #region 本体とも Extras とも関係の無いライブラリの項目

    /// <summary>期間 (値の基底クラスを使わず、開始と終了を持つ)。</summary>
    public class PeriodFieldDesign() : FieldDesignBase(typeof(PeriodFieldDesign).FullName!), IRequired, IUpdateProtected
    {
        [DbColumn(nameof(PeriodFieldData.Start))] public string StartColumn { get; set; } = string.Empty;
        [DbColumn(nameof(PeriodFieldData.End))] public string EndColumn { get; set; } = string.Empty;
        public bool IsRequired { get; set; }
        public bool IsUpdateProtected { get; set; }
        public override string GetWebComponentTypeFullName() => string.Empty;
        public override string GetSearchWebComponentTypeFullName() => string.Empty;
        public override string GetSearchControlTypeFullName() => string.Empty;
        public override FieldBase CreateField() => throw new NotSupportedException();
        public override FieldDataBase? CreateData() => new PeriodFieldData();
    }

    public class PeriodFieldData() : FieldDataBase(typeof(PeriodFieldData).FullName!)
    {
        public DateOnly? Start { get; set; }
        public DateOnly? End { get; set; }
        public override bool Equals(object? obj) => obj is PeriodFieldData e && (e.Start, e.End) == (Start, End);
        public override int GetHashCode() => HashCode.Combine(Start, End);
    }

    /// <summary>金額と通貨 (値の基底クラスに 2 つ目の値を足す。通貨には最初の値がある)。</summary>
    public class MoneyFieldDesign() : ValueFieldDesignBase(typeof(MoneyFieldDesign).FullName!)
    {
        [DbColumn(nameof(MoneyFieldData.Value))] public string AmountColumn { get; set; } = string.Empty;
        [DbColumn(nameof(MoneyFieldData.Currency))] public string CurrencyColumn { get; set; } = string.Empty;
        public override string GetWebComponentTypeFullName() => string.Empty;
        public override string GetSearchWebComponentTypeFullName() => string.Empty;
        public override string GetSearchControlTypeFullName() => string.Empty;
        public override FieldBase CreateField() => throw new NotSupportedException();
        public override FieldDataBase? CreateData() => new MoneyFieldData();
    }

    public class MoneyFieldData() : ValueFieldDataBase<decimal?>(typeof(MoneyFieldData).FullName!)
    {
        public string? Currency { get; set; } = "JPY";
    }

    /// <summary>量と単位 (データの基底クラスも使わずに、Value という名前の値を持つ)。</summary>
    public class QuantityFieldDesign() : FieldDesignBase(typeof(QuantityFieldDesign).FullName!), IRequired
    {
        [DbColumn(nameof(QuantityFieldData.Value))] public string ValueColumn { get; set; } = string.Empty;
        [DbColumn(nameof(QuantityFieldData.Unit))] public string UnitColumn { get; set; } = string.Empty;
        public bool IsRequired { get; set; }
        public override string GetWebComponentTypeFullName() => string.Empty;
        public override string GetSearchWebComponentTypeFullName() => string.Empty;
        public override string GetSearchControlTypeFullName() => string.Empty;
        public override FieldBase CreateField() => throw new NotSupportedException();
        public override FieldDataBase? CreateData() => new QuantityFieldData();
    }

    public class QuantityFieldData() : FieldDataBase(typeof(QuantityFieldData).FullName!)
    {
        public int? Value { get; set; }
        public string? Unit { get; set; }
        public override bool Equals(object? obj) => obj is QuantityFieldData e && (e.Value, e.Unit) == (Value, Unit);
        public override int GetHashCode() => HashCode.Combine(Value, Unit);
    }

    /// <summary>文字の項目に、読み出さない列を足したもの。</summary>
    public class SealedFieldDesign() : ValueFieldDesignBase(typeof(SealedFieldDesign).FullName!)
    {
        [DbColumn(nameof(SealedFieldData.Value))] public string TextColumn { get; set; } = string.Empty;
        [DbColumn(nameof(SealedFieldData.Hash), IsWriteOnly = true)] public string HashColumn { get; set; } = string.Empty;
        public override string GetWebComponentTypeFullName() => string.Empty;
        public override string GetSearchWebComponentTypeFullName() => string.Empty;
        public override string GetSearchControlTypeFullName() => string.Empty;
        public override FieldBase CreateField() => throw new NotSupportedException();
        public override FieldDataBase? CreateData() => new SealedFieldData();
    }

    public class SealedFieldData() : ValueFieldDataBase<string>(typeof(SealedFieldData).FullName!)
    {
        public string? Hash { get; set; }
    }

    /// <summary>いろいろな型の値と、JSON の値にできない型の値 (Raw)。</summary>
    public class ExoticFieldDesign() : FieldDesignBase(typeof(ExoticFieldDesign).FullName!)
    {
        [DbColumn(nameof(ExoticValueData.Count))] public string CountColumn { get; set; } = string.Empty;
        [DbColumn(nameof(ExoticValueData.Rate))] public string RateColumn { get; set; } = string.Empty;
        [DbColumn(nameof(ExoticValueData.At))] public string AtColumn { get; set; } = string.Empty;
        [DbColumn(nameof(ExoticValueData.Flag))] public string FlagColumn { get; set; } = string.Empty;
        [DbColumn(nameof(ExoticValueData.Raw))] public string RawColumn { get; set; } = string.Empty;
        public override string GetWebComponentTypeFullName() => string.Empty;
        public override string GetSearchWebComponentTypeFullName() => string.Empty;
        public override string GetSearchControlTypeFullName() => string.Empty;
        public override FieldBase CreateField() => throw new NotSupportedException();
        public override FieldDataBase? CreateData() => new ExoticValueData();
    }

    public class ExoticValueData() : FieldDataBase(typeof(ExoticValueData).FullName!)
    {
        public int? Count { get; set; }
        public double? Rate { get; set; }
        public DateTime? At { get; set; }
        public bool? Flag { get; set; }
        public byte[]? Raw { get; set; }
        public override bool Equals(object? obj) => ReferenceEquals(this, obj);
        public override int GetHashCode() => 0;
    }

    /// <summary>選択の項目に、文字の値を足したもの。</summary>
    public class KindFieldDesign : SelectFieldDesign
    {
        public KindFieldDesign() => TypeFullName = typeof(KindFieldDesign).FullName!;
        [DbColumn(nameof(KindFieldData.Note))] public string NoteColumn { get; set; } = string.Empty;
        public override FieldDataBase? CreateData() => new KindFieldData();
    }

    public class KindFieldData : SelectFieldData
    {
        public KindFieldData() => TypeFullName = typeof(KindFieldData).FullName!;
        public string? Note { get; set; }
    }

    /// <summary>値は 1 つだが、データの基底クラスを使わないもの。</summary>
    public class CounterFieldDesign() : FieldDesignBase(typeof(CounterFieldDesign).FullName!)
    {
        [DbColumn(nameof(CounterFieldData.Value))] public string Column { get; set; } = string.Empty;
        public override string GetWebComponentTypeFullName() => string.Empty;
        public override string GetSearchWebComponentTypeFullName() => string.Empty;
        public override string GetSearchControlTypeFullName() => string.Empty;
        public override FieldBase CreateField() => throw new NotSupportedException();
        public override FieldDataBase? CreateData() => new CounterFieldData();
    }

    public class CounterFieldData() : FieldDataBase(typeof(CounterFieldData).FullName!)
    {
        public int? Value { get; set; }
        public override bool Equals(object? obj) => obj is CounterFieldData e && e.Value == Value;
        public override int GetHashCode() => Value ?? 0;
    }

    #endregion

    /// <summary>値を複数持つ項目 (ほかのライブラリの項目) を、API と MCP の道具で読み書き・検索・集計する。</summary>
    public class RestApiMultipleValueTest : RestApiTestBase
    {
        PeriodFieldDesign _period = null!;
        MoneyFieldDesign _money = null!;

        [SetUp]
        public async Task SetUp()
        {
            await ExecuteAsync("CREATE TABLE Plans (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT, S DATE, E DATE, Amount NUMERIC, Currency TEXT, Txt TEXT, Hash TEXT, Cnt INTEGER, Rate REAL, At DATETIME, Flag BOOLEAN, Raw BLOB, One INTEGER,"
                + " Js TEXT, Rows TEXT, CustomerId INTEGER, Ver INTEGER)");
            await ExecuteAsync("CREATE TABLE Steps (Id INTEGER PRIMARY KEY AUTOINCREMENT, PlanId INTEGER, Name TEXT, S DATE, E DATE, Amount NUMERIC, Currency TEXT)");
            await ExecuteAsync("INSERT INTO Plans (Id, Name, S, E, Amount, Currency, Txt, Hash, Cnt, Rate, At, Flag, Raw, One, Js, Rows, Ver) VALUES "
                + "(1, 'a', '2026-01-01 00:00:00', '2026-01-31 00:00:00', 100, 'USD', 't', 'h', 3, 1.5, '2026-01-01 09:00:00', 1, x'0102', 7, '{\"from\":\"2026-05-01\",\"to\":\"2026-05-31\",\"tag\":\"x\"}', '[{\"from\":\"2026-06-01\",\"to\":\"2026-06-30\",\"label\":\"r\"}]', 1), "
                + "(2, 'b', '2026-02-01 00:00:00', '2026-01-31 00:00:00', 50, 'USD', NULL, NULL, 10, NULL, NULL, 0, NULL, NULL, NULL, NULL, 1), (3, 'c', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 1)");
            await ExecuteAsync("INSERT INTO Steps VALUES (1, 1, 's1', '2026-01-01 00:00:00', '2026-01-10 00:00:00', 5, 'EUR'), (2, 1, 's2', '2026-01-11 00:00:00', '2026-01-31 00:00:00', NULL, NULL), (3, 2, 's3', '2026-02-01 00:00:00', NULL, NULL, NULL)");
            DbAccessor.ClearTableDefinitionCache();

            _period = new PeriodFieldDesign { Name = "Period", StartColumn = "S", EndColumn = "E" };
            _money = new MoneyFieldDesign { Name = "Money", AmountColumn = "Amount", CurrencyColumn = "Currency" };
            var js = new JsonFieldDesign { Name = "Js", DbColumn = "Js" };
            js.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "from", NodeType = JsonNodeType.Text }, new() { Key = "to", NodeType = JsonNodeType.Text }, new() { Key = "tag", NodeType = JsonNodeType.Text }]);
            var row = new JsonFieldDesign { Name = "Json", DbColumn = "Json" };
            row.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "from", NodeType = JsonNodeType.Text }, new() { Key = "to", NodeType = JsonNodeType.Text }, new() { Key = "label", NodeType = JsonNodeType.Text }]);
            Design.AddModule(new ModuleDesign { Name = "PlanRow", Fields = { row, new PeriodFieldDesign { Name = "Span", StartColumn = "Json/from", EndColumn = "Json/to" }, new TextFieldDesign { Name = "Label", DbColumn = "Json/label" } } });
            Design.AddModule(Module("Step", "Steps", Id(), Link("Plan", "PlanId", "Plan", "Name"), Text("Name"), new PeriodFieldDesign { Name = "Period", StartColumn = "S", EndColumn = "E" }, new MoneyFieldDesign { Name = "Money", AmountColumn = "Amount", CurrencyColumn = "Currency" }));
            Design.AddModule(Module("Plan", "Plans", Id(), Version(), Text("Name"), _period, _money, new SealedFieldDesign { Name = "Sealed", TextColumn = "Txt", HashColumn = "Hash" },
                new ExoticFieldDesign { Name = "Exotic", CountColumn = "Cnt", RateColumn = "Rate", AtColumn = "At", FlagColumn = "Flag", RawColumn = "Raw" }, new CounterFieldDesign { Name = "Counter", Column = "One" },
                js, new PeriodFieldDesign { Name = "Span", StartColumn = "Js/from", EndColumn = "Js/to" }, new TextFieldDesign { Name = "Tag", DbColumn = "Js/tag" },
                new ListFieldDesign { Name = "Rows", DbColumn = "Rows", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("PlanRow") },
                new ListFieldDesign { Name = "Steps", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("Step") { Condition = Bind("Plan.Value", "Id.Value") } }));
        }

        ListFieldDesign Steps => (ListFieldDesign)Design.Modules.Find("Plan")!.Fields.First(e => e.Name == "Steps");

        void Restrict(string module, string field, bool isRead, bool isWrite)
        {
            var rule = new PermissionFieldDesign { Name = "Rule", TargetFields = { field } };
            if (isRead) rule.ReadCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            if (isWrite) rule.WriteCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            Design.Modules.Find(module)!.Fields.Add(rule);
        }

        static string Text(JsonElement json) => json.GetRawText().Replace(" ", "");
        async Task<string> RowAsync(string columns, int id = 1, string table = "Plans") => string.Join("|", (await QueryAsync($"SELECT {columns} FROM {table} WHERE Id = {id}"))[0].Values.Select(e => Convert.ToString(e, System.Globalization.CultureInfo.InvariantCulture)));
        async Task<string> VersionAsync(string id = "1") => (await GetAsync("Plan", id)).Version;
        async Task<Reply> PatchAsync(string fields, string id = "1") => await UpdateAsync("Plan", id, $$"""{ "version": "{{await VersionAsync(id)}}", "fields": {{fields}} }""");
        static string[] Ids(Reply reply) => reply.Json.TryGetProperty("records", out var records) ? records.EnumerateArray().Select(e => e.GetProperty("id").GetString()!).ToArray() : [reply.ToString()];

        [Test]
        public async Task 読む()
        {
            var reply = await GetAsync("Plan", "1");
            Assert.That(Text(reply.Fields.GetProperty("Period")), Is.EqualTo("""{"Start":"2026-01-01","End":"2026-01-31"}"""), reply.ToString());
            Assert.That(Text(reply.Fields.GetProperty("Money")), Is.EqualTo("""{"Value":100,"Currency":"USD"}"""));
            Assert.That(Text(reply.Fields.GetProperty("Exotic")), Is.EqualTo("""{"Count":3,"Rate":1.5,"At":"2026-01-01T09:00:00","Flag":true}"""));
            Assert.That(reply.Fields.TryGetProperty("Sealed", out _), Is.False, "読み出さない列を持つ項目は、本体が丸ごと読み出さない");
            Assert.That(reply.Fields.GetProperty("Counter").GetInt32(), Is.EqualTo(7));
            Assert.That(Text(reply.Fields.GetProperty("Span")), Is.EqualTo("""{"Start":"2026-05-01","End":"2026-05-31"}"""));
            Assert.That(Text(reply.Fields.GetProperty("Rows")[0].GetProperty("fields").GetProperty("Span")), Is.EqualTo("""{"Start":"2026-06-01","End":"2026-06-30"}"""));
            Assert.That(Text(reply.Fields.GetProperty("Steps")[1].GetProperty("fields").GetProperty("Period")), Is.EqualTo("""{"Start":"2026-01-11","End":"2026-01-31"}"""));
            Assert.That(reply.ToString(), Does.Not.Contain("Hash").And.Not.Contain("Raw"));

            var empty = (await GetAsync("Plan", "3")).Fields;
            foreach (var name in new[] { "Period", "Exotic", "Counter", "Span" }) Assert.That(empty.GetProperty(name).ValueKind, Is.EqualTo(JsonValueKind.Null), name);
            Assert.That(Text((await GetAsync("Step", "1", "Plan.Period,Period")).Fields), Is.EqualTo("""{"Plan.Period":{"Start":"2026-01-01","End":"2026-01-31"},"Period":{"Start":"2026-01-01","End":"2026-01-10"}}"""));
            Assert.That((await GetAsync("Plan", "1", "Period.End")).Errors, Is.EqualTo(new[] { "fields:unknown_field" }));
            Assert.That((await GetAsync("Step", "1", "Plan.Period.End")).Errors, Is.EqualTo(new[] { "fields:unknown_field" }));
        }

        [Test]
        public async Task 書いた値だけが変わる()
        {
            Assert.That((await PatchAsync("""{ "Period": { "End": "2026-03-31" }, "Money": { "Value": 7 }, "Exotic": { "Count": 4 }, "Counter": 8 }""")).Status, Is.EqualTo(200));
            Assert.That(await RowAsync("date(S), date(E), Amount, Currency, Cnt, Rate, Flag + 0, hex(Raw), One, Txt, Hash"), Is.EqualTo("2026-01-01|2026-03-31|7|USD|4|1.5|1|0102|8|t|h"));

            //項目ごと null は全部を空に。扱えない値は残る
            Assert.That((await PatchAsync("""{ "Period": null, "Money": { "Currency": null }, "Exotic": null }""")).Status, Is.EqualTo(200));
            Assert.That(await RowAsync("S, E, Amount, Currency, Cnt, Rate, At, hex(Raw)"), Is.EqualTo("||7|||||0102"));
        }

        [Test]
        public async Task 読んだまま送り返すのは変更なし()
        {
            var read = await GetAsync("Plan", "1");
            Assert.That((await UpdateAsync("Plan", "1", $$"""{ "version": "{{read.Version}}", "fields": {{read.Fields.GetRawText()}} }""")).Status, Is.EqualTo(200));
            Assert.That(await VersionAsync(), Is.EqualTo(read.Version));
            Assert.That((await PatchAsync("""{ "Period": {}, "Exotic": { "Rate": 1.50, "Count": 3.0 }, "Money": { "Currency": "USD" } }""")).Status, Is.EqualTo(200));
            Assert.That(await VersionAsync(), Is.EqualTo(read.Version));
        }

        [TestCase("""{ "Period": "2026-01-01" }""", "Period:invalid_type")]
        [TestCase("""{ "Period": { "Start": "x", "Finish": "2026-01-01" } }""", "Period.Start:invalid_type,Period.Finish:unknown_field")]
        [TestCase("""{ "Period": { "start": "2026-01-01" } }""", "Period.start:unknown_field")]
        [TestCase("""{ "Period": { "TypeFullName": "x" } }""", "Period.TypeFullName:unknown_field")]
        [TestCase("""{ "Period.End": "2026-01-01" }""", "Period.End:unknown_field")]
        [TestCase("""{ "Money": { "Currency": "@temporary:1" } }""", "Money.Currency:invalid_value")]
        [TestCase("""{ "Money": { "Currency": { "ref": "a" } } }""", "Money.Currency:invalid_type")]
        [TestCase("""{ "Exotic": { "Count": 1.5 } }""", "Exotic.Count:invalid_type")]
        [TestCase("""{ "Exotic": { "Count": 3000000000 } }""", "Exotic.Count:invalid_type")]
        [TestCase("""{ "Exotic": { "Rate": 1e999 } }""", "Exotic.Rate:invalid_type")]
        [TestCase("""{ "Exotic": { "Raw": "AQ==" } }""", "Exotic.Raw:unknown_field")]
        [TestCase("""{ "Counter": 1.5 }""", "Counter:invalid_type")]
        [TestCase("""{ "Sealed": "new" }""", "Sealed:read_only")]
        [TestCase("""{ "Sealed": { "Hash": "x" } }""", "Sealed:read_only")]
        public async Task 書き方の誤り(string fields, string errors)
        {
            var before = await RowAsync("*");
            var reply = await PatchAsync(fields);
            Assert.That((reply.Status, string.Join(",", reply.Errors)), Is.EqualTo((400, errors)), reply.ToString());
            Assert.That(await RowAsync("*"), Is.EqualTo(before));
        }

        [Test]
        public async Task 追加()
        {
            var created = await CreateAsync("Plan", """{ "fields": { "Name": "n", "Period": { "Start": "2026-04-01" }, "Money": { "Value": 3 }, "Steps": [ { "fields": { "Name": "s", "Period": { "End": "2026-04-02" } } } ], "Span": { "End": "2026-04-03" } } }""");
            Assert.That(created.Status, Is.EqualTo(201), created.ToString());
            var fields = (await GetAsync("Plan", created.Id)).Fields;
            Assert.That(Text(fields.GetProperty("Period")), Is.EqualTo("""{"Start":"2026-04-01","End":null}"""));
            Assert.That(Text(fields.GetProperty("Money")), Is.EqualTo("""{"Value":3,"Currency":"JPY"}"""), "書かない値は、項目の最初の値");
            Assert.That(Ids(await QueryRecordsAsync("Plan", """{ "filter": { "field": "Period.Start", "value": "2026-04-01" } }""")), Is.EqualTo(new[] { created.Id }));
            Assert.That(Text(fields.GetProperty("Span")), Is.EqualTo("""{"Start":null,"End":"2026-04-03"}"""));
            Assert.That(Text(fields.GetProperty("Steps")[0].GetProperty("fields").GetProperty("Period")), Is.EqualTo("""{"Start":null,"End":"2026-04-02"}"""));
            Assert.That((await CreateAsync("Plan", """{ "fields": { "Name": "n", "Sealed": "x" } }""")).Errors, Is.EqualTo(new[] { "Sealed:read_only" }));
        }

        [Test]
        public async Task 必須と追加後の変更の禁止()
        {
            _period.IsRequired = _money.IsRequired = true;
            foreach (var fields in new[] { """{ "Name": "x" }""", """{ "Period": null, "Money": null }""", """{ "Period": {}, "Money": { "Currency": "USD" } }""" })
                Assert.That((await CreateAsync("Plan", $$"""{ "fields": {{fields}} }""")).Errors.Select(e => e.Replace(".Value", "")).Distinct(), Is.EquivalentTo(new[] { "Period:required", "Money:required" }), fields);
            Assert.That((await PatchAsync("""{ "Period": { "Start": null } }""")).Status, Is.EqualTo(200), "片方が残る");
            Assert.That((await PatchAsync("""{ "Period": { "End": null } }""")).Errors, Is.EqualTo(new[] { "Period:required" }));
            Assert.That((await PatchAsync("""{ "Money": { "Value": null } }""")).Errors, Is.EqualTo(new[] { "Money.Value:required" }));
            _period.IsUpdateProtected = true;
            Assert.That((await PatchAsync("""{ "Period": { "End": "2026-12-01" } }""")).Errors, Is.EqualTo(new[] { "Period:read_only" }));
            Assert.That((await PatchAsync("""{ "Period": { "End": "2026-01-31" } }""")).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task 権限は項目ごとに中の値へ効く()
        {
            Restrict("Plan", "Period", isRead: true, isWrite: true);
            Assert.That((await GetAsync("Plan", "1")).Fields.TryGetProperty("Period", out _), Is.False);
            Assert.That((await QueryRecordsAsync("Plan", """{ "filter": { "field": "Period.End", "value": "2026-01-31" } }""")).Status, Is.EqualTo(403));
            Assert.That((await QueryRecordsAsync("Plan", """{ "sort": ["Period.End"] }""")).Status, Is.EqualTo(403));
            Assert.That((await QueryRecordsAsync("Step", """{ "filter": { "field": "Plan.Period.End", "value": "2026-01-31" } }""")).Status, Is.EqualTo(403));
            Assert.That((await AggregateAsync("Plan", """{ "groupBy": [ { "field": "Period.End" } ], "measures": [ { "function": "count" } ] }""")).Status, Is.EqualTo(403));
            Assert.That((await AggregateAsync("Plan", """{ "measures": [ { "function": "countDistinct", "field": "Period.End" } ] }""")).Status, Is.EqualTo(403));
            foreach (var value in new[] { """{ "End": "2026-01-31" }""", """{ "End": "x" }""", """{ "Nothing": 1 }""" })
                Assert.That((await PatchAsync($$"""{ "Period": {{value}} }""")).Errors, Is.EqualTo(new[] { "Period:read_only" }), "値を見る前に断る: " + value);
            UserId = "9";
            Assert.That((await QueryRecordsAsync("Plan", """{ "filter": { "field": "Period.End", "value": "2026-01-31" } }""")).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task 行によって読めない項目は_値によらず同じに断る()
        {
            var rule = new PermissionFieldDesign { Name = "Rule", TargetFields = { "Period", "Exotic" } };
            rule.ReadCondition.Condition = Match("Name.Value", MatchComparison.NotEqual, MultiTypeValue.Create("a"));
            Design.Modules.Find("Plan")!.Fields.Add(rule);
            Assert.That((await GetAsync("Plan", "1")).Fields.TryGetProperty("Period", out _), Is.False);
            var before = await RowAsync("*");
            foreach (var value in new[] { """{ "End": "2026-01-31" }""", """{ "End": "2026-12-31" }""" })
                Assert.That((await PatchAsync($$"""{ "Period": {{value}} }""")).Errors, Is.EqualTo(new[] { "Period:read_only" }), "今の値と同じかどうかを区別させない: " + value);
            foreach (var value in new[] { """{ "Start": "2026-01-01", "End": "2026-01-31" }""", """{ "Start": "2027-01-01", "End": "2027-01-31" }""", "null" })
                Assert.That((await PatchAsync($$"""{ "Period": {{value}} }""")).Status, Is.EqualTo(403), value);
            Assert.That((await PatchAsync("""{ "Exotic": null }""")).Errors, Is.EqualTo(new[] { "Exotic:read_only" }));
            Assert.That(await RowAsync("*"), Is.EqualTo(before));
            Assert.That((await PatchAsync("""{ "Period": { "End": "2026-12-31" } }""", "2")).Status, Is.EqualTo(200));
            Assert.That(await RowAsync("date(S), date(E)", 2), Is.EqualTo("2026-02-01|2026-12-31"));
        }

        [TestCase("""{ "field": "Period.End", "value": "2026-01-31" }""", "1,2")]
        [TestCase("""{ "field": "Period.Start", "comparison": "greaterThan", "value": "2026-01-15" }""", "2")]
        [TestCase("""{ "field": "Period.Start", "value": null }""", "3")]
        [TestCase("""{ "field": "Period.Start", "comparison": "in", "value": ["2026-01-01", "2026-02-01"] }""", "1,2")]
        [TestCase("""{ "field": "Money.Value", "comparison": "lessThan", "value": 100 }""", "2")]
        [TestCase("""{ "field": "Money.Currency", "comparison": "like", "value": "US" }""", "1,2")]
        [TestCase("""{ "field": "Exotic.Count", "comparison": "greaterThan", "value": 5 }""", "2")]
        [TestCase("""{ "field": "Exotic.Rate", "value": 1.5 }""", "1")]
        [TestCase("""{ "field": "Exotic.Flag", "value": true }""", "1")]
        [TestCase("""{ "field": "Exotic.At", "value": "2026-01-01T09:00:00" }""", "1")]
        [TestCase("""{ "field": "Counter", "value": 7 }""", "1")]
        [TestCase("""{ "field": "Span.End", "value": "2026-05-31" }""", "1")]
        [TestCase("""{ "field": "Steps.Period.End", "value": "2026-01-10" }""", "1")]
        [TestCase("""{ "field": "Steps.Money.Currency", "value": "EUR" }""", "1")]
        public async Task 条件(string filter, string ids)
            => Assert.That(string.Join(",", Ids(await QueryRecordsAsync("Plan", $$"""{ "filter": {{filter}} }"""))), Is.EqualTo(ids));

        [Test]
        public async Task 並びとリンクの先()
        {
            Assert.That(Ids(await QueryRecordsAsync("Plan", """{ "filter": { "field": "Money.Value", "comparison": "greaterThan", "value": 0 }, "sort": ["Money.Value"] }""")), Is.EqualTo(new[] { "2", "1" }));
            Assert.That(Ids(await QueryRecordsAsync("Plan", """{ "filter": { "field": "Exotic.Count", "comparison": "greaterThan", "value": 0 }, "sort": ["-Exotic.Count"] }""")), Is.EqualTo(new[] { "2", "1" }));
            Assert.That(Ids(await QueryRecordsAsync("Step", """{ "filter": { "field": "Plan.Period.Start", "value": "2026-02-01" } }""")), Is.EqualTo(new[] { "3" }));
            Assert.That(Ids(await QueryRecordsAsync("Step", """{ "sort": ["-Plan.Period.Start", "Id"] }""")), Is.EqualTo(new[] { "3", "1", "2" }));
            Assert.That(Ids(await ListAsync("Plan", "sort=-Period.Start&limit=1")), Is.EqualTo(new[] { "2" }));
        }

        [TestCase("""{ "filter": { "field": "Period", "value": "2026-01-31" } }""", "filter[0]:invalid_query")]
        [TestCase("""{ "sort": ["Period"] }""", "sort:invalid_query")]
        [TestCase("""{ "filter": { "field": "Sealed.Hash", "value": "h" } }""", "filter[0]:unknown_field")]
        [TestCase("""{ "sort": ["Sealed.Hash"] }""", "sort:unknown_field")]
        [TestCase("""{ "filter": { "field": "Exotic.Raw", "value": "h" } }""", "filter[0]:unknown_field")]
        [TestCase("""{ "filter": { "field": "Period.TypeFullName", "value": "h" } }""", "filter[0]:unknown_field")]
        [TestCase("""{ "filter": { "field": "Period.End", "value": "x" } }""", "filter[0]:invalid_query")]
        public async Task 条件の誤り(string query, string error)
        {
            var reply = await QueryRecordsAsync("Plan", query);
            Assert.That((reply.Status, reply.Errors.FirstOrDefault()), Is.EqualTo((400, error)), reply.ToString());
        }

        [Test]
        public async Task 集計()
        {
            var reply = await AggregateAsync("Plan", """
                { "filter": { "field": "Money.Value", "comparison": "greaterThan", "value": 0 }, "groupBy": [ { "field": "Period.End" }, { "field": "Exotic.Count" }, { "field": "Exotic.Flag" }, { "field": "Exotic.Rate" }, { "field": "Money.Currency" } ],
                  "measures": [ { "function": "count" }, { "function": "countDistinct", "field": "Period.Start" } ], "sort": [ { "target": "group", "index": 1 } ] }
                """);
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(Text(reply.Json.GetProperty("groups")[0]), Is.EqualTo("""{"key":{"Period.End":"2026-01-31","Exotic.Count":3,"Exotic.Flag":true,"Exotic.Rate":1.5,"Money.Currency":"USD"},"values":{"count":1,"countDistinct_Period.Start":1}}"""));
            Assert.That(Text((await AggregateAsync("Plan", """{ "groupBy": [ { "field": "Counter" } ], "measures": [ { "function": "count" } ] }""")).Json.GetProperty("groups")), Does.Contain("""{"Counter":7}"""));
            var linked = await AggregateAsync("Step", """{ "groupBy": [ { "field": "Plan.Period.Start" } ], "measures": [ { "function": "count" } ] }""");
            Assert.That(linked.Json.GetProperty("groups").EnumerateArray().Select(e => Text(e.GetProperty("key"))), Is.EqualTo(new[] { """{"Plan.Period.Start":"2026-01-01"}""", """{"Plan.Period.Start":"2026-02-01"}""" }));

            foreach (var (query, error) in new[]
            {
                ("""{ "groupBy": [ { "field": "Period" } ], "measures": [ { "function": "count" } ] }""", "groupBy[0]:invalid_query"),
                ("""{ "groupBy": [ { "field": "Period.End", "dateUnit": "month" } ], "measures": [ { "function": "count" } ] }""", "groupBy[0]:invalid_query"),
                ("""{ "groupBy": [ { "field": "Sealed.Hash" } ], "measures": [ { "function": "count" } ] }""", "groupBy[0]:unknown_field"),
                ("""{ "measures": [ { "function": "countDistinct", "field": "Period" } ] }""", "measures[0]:invalid_query"),
                ("""{ "measures": [ { "function": "sum", "field": "Money.Value" } ] }""", "measures[0]:invalid_query"),
                ("""{ "measures": [ { "function": "max", "field": "Sealed.Hash" } ] }""", "measures[0]:unknown_field"),
            })
            {
                var wrong = await AggregateAsync("Plan", query);
                Assert.That((wrong.Status, wrong.Errors.FirstOrDefault()), Is.EqualTo((400, error)), query + wrong);
            }
        }

        [Test]
        public async Task 書き込み専用の列を持つ項目は_値としてどこにも使えない()
        {
            foreach (var name in new[] { "Sealed", "Sealed.Value", "Sealed.Hash" })
            {
                foreach (var reply in new[]
                {
                    await QueryRecordsAsync("Plan", $$"""{ "filter": { "field": "{{name}}", "value": "t" } }"""),
                    await QueryRecordsAsync("Plan", $$"""{ "sort": ["{{name}}"] }"""),
                    await AggregateAsync("Plan", $$"""{ "groupBy": [ { "field": "{{name}}" } ], "measures": [ { "function": "count" } ] }"""),
                    await AggregateAsync("Plan", $$"""{ "measures": [ { "function": "countDistinct", "field": "{{name}}" } ] }"""),
                    await AggregateAsync("Plan", $$"""{ "measures": [ { "function": "max", "field": "{{name}}" } ] }"""),
                    await GetAsync("Plan", "1", name), await UpsertAsync("Plan", name, "t", """{ "fields": {} }"""), await PatchAsync($$"""{ "{{name}}": "x" }"""),
                }) Assert.That(reply.Status, Is.EqualTo(400), name + reply);
            }
        }

        [Test]
        public async Task 選択の項目に値を足した項目()
        {
            var kind = new KindFieldDesign { Name = "Kind", DbColumn = "Name", NoteColumn = "Txt" };
            kind.Candidates.AddRange(["種類 A,a", "種類 T,t"]);
            Design.Modules.Find("Plan")!.Fields.Add(kind);
            Assert.That(Text((await GetAsync("Plan", "1")).Fields.GetProperty("Kind")), Is.EqualTo("""{"Value":"a","Note":"t"}"""));
            var reply = await AggregateAsync("Plan", """{ "filter": { "field": "Kind.Note", "value": "t" }, "groupBy": [ { "field": "Kind.Value" }, { "field": "Kind.Note" } ], "measures": [ { "function": "count" } ] }""");
            Assert.That(Text(reply.Json.GetProperty("groups")[0]), Is.EqualTo("""{"key":{"Kind.Value":"a","Kind.Note":"t"},"text":{"Kind.Value":"種類A"},"values":{"count":1}}"""), "足した値には、候補の表示名を付けない");
            Assert.That((await PatchAsync("""{ "Kind": { "Value": "x", "Note": "x" } }""")).Errors, Is.EqualTo(new[] { "Kind.Value:not_in_candidates" }));
            Assert.That((await PatchAsync("""{ "Kind": { "Note": "x" } }""")).Status, Is.EqualTo(200));
            Assert.That(await RowAsync("Name, Txt"), Is.EqualTo("a|x"));
        }

        [Test]
        public async Task キー()
        {
            Assert.That((await UpsertAsync("Plan", "Period", "2026-01-01", """{ "fields": {} }""")).Errors, Is.EqualTo(new[] { "key.field:unknown_field" }));
            Assert.That((await UpsertAsync("Plan", "Money", "1", """{ "fields": {} }""")).Errors, Is.EqualTo(new[] { "key.field:unknown_field" }));
            Assert.That((await UpsertAsync("Plan", "Counter", "x", """{ "fields": {} }""")).Errors, Is.EqualTo(new[] { "key.value:invalid_type" }));
            var added = await UpsertAsync("Plan", "Counter", "99", """{ "fields": { "Period": { "End": "2026-08-01" } } }""");
            Assert.That(added.Status, Is.EqualTo(201), added.ToString());
            Assert.That((await UpsertAsync("Plan", "Counter", "99", $$"""{ "version": "{{added.Version}}", "fields": { "Period": { "Start": "2026-07-01" } } }""")).Status, Is.EqualTo(200));
            Assert.That(Text((await GetAsync("Plan", added.Id)).Fields.GetProperty("Period")), Is.EqualTo("""{"Start":"2026-07-01","End":"2026-08-01"}"""));
        }

        [Test]
        public async Task JSONの項目のノード()
        {
            Assert.That((await PatchAsync("""{ "Js": { "to": "2026-09-30" } }""")).Status, Is.EqualTo(200));
            Assert.That(Text((await GetAsync("Plan", "1")).Fields.GetProperty("Js")), Is.EqualTo("""{"from":"2026-05-01","to":"2026-09-30","tag":"x"}"""));
            Assert.That((await PatchAsync("""{ "Span": { "Start": "2026-09-01" } }""")).Status, Is.EqualTo(200));
            Assert.That(Text((await GetAsync("Plan", "1")).Fields.GetProperty("Js")), Is.EqualTo("""{"from":"2026-09-01","to":"2026-09-30","tag":"x"}"""));
            foreach (var fields in new[] { """{ "Js": { "to": "2026-10-31" }, "Span": { "Start": "2026-10-01" } }""", """{ "Span": { "Start": "2026-11-01" }, "Js": { "to": "2026-11-30" } }""" })
                Assert.That((await PatchAsync(fields)).Status, Is.EqualTo(200));
            Assert.That(Text((await GetAsync("Plan", "1")).Fields.GetProperty("Span")), Is.EqualTo("""{"Start":"2026-11-01","End":"2026-11-30"}"""));
            Assert.That((await PatchAsync("""{ "Js": { "to": "2026-12-31" }, "Span": { "End": "2026-12-30" } }""")).Errors, Is.EqualTo(new[] { "Span.End:invalid_value" }));
            Assert.That((await PatchAsync("""{ "Span": { "End": "2026-12-30" }, "Js": { "to": "2026-12-31" } }""")).Errors, Is.EqualTo(new[] { "Js.to:invalid_value" }));
            Assert.That((await PatchAsync("""{ "Js": { "to": "x" } }""")).Errors, Is.EqualTo(new[] { "Js.to:invalid_type" }));
            Assert.That((await PatchAsync("""{ "Js": null }""")).Status, Is.EqualTo(200));
            Assert.That((await GetAsync("Plan", "1")).Fields.GetProperty("Span").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task 列にJSONで持つ行()
        {
            Assert.That((await PatchAsync("""{ "Rows": [ { "fields": { "Span": { "Start": "2026-06-02", "End": "2026-06-03" }, "Label": "a" } }, { "fields": { "Json": { "from": "2026-06-04", "to": "2026-06-05" }, "Span": { "End": "2026-06-06" } } }, { "fields": { "Json": { "to": "2026-06-07" } } } ] }""")).Status, Is.EqualTo(200));
            var rows = (await GetAsync("Plan", "1")).Fields.GetProperty("Rows").EnumerateArray().Select(e => Text(e.GetProperty("fields").GetProperty("Span"))).ToList();
            Assert.That(rows, Is.EqualTo(new[] { """{"Start":"2026-06-02","End":"2026-06-03"}""", """{"Start":"2026-06-04","End":"2026-06-06"}""", """{"Start":null,"End":"2026-06-07"}""" }));
            Assert.That((await PatchAsync("""{ "Rows": [ { "fields": { "Span": { "Start": "x" } } }, { "fields": { "Json": { "to": "y" } } }, { "fields": { "Span": { "Z": 1 } } } ] }""")).Errors,
                Is.EqualTo(new[] { "Rows[0].Span.Start:invalid_type", "Rows[1].Json.to:invalid_type", "Rows[2].Span.Z:unknown_field" }));
        }

        [TestCase(ListReplaceMode.None)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        [TestCase(ListReplaceMode.All)]
        public async Task 子の行(ListReplaceMode mode)
        {
            Steps.ReplaceMode = mode;
            var reply = await PatchAsync("""{ "Steps": [ { "id": "1", "fields": { "Period": { "End": "2026-01-09" } } }, { "id": "2", "fields": {} } ] }""");
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            var rows = await QueryAsync("SELECT Name, S, E, Amount, Currency FROM Steps WHERE PlanId = 1 ORDER BY Name");
            Assert.That(string.Join("|", rows[0].Values.Select(e => e is DateTime d ? d.ToString("yyyy-MM-dd") : e?.ToString()?.Split(' ')[0])), Is.EqualTo("s1|2026-01-01|2026-01-09|5|EUR"));
            Assert.That(rows, Has.Count.EqualTo(2));
        }

        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        [TestCase(ListReplaceMode.All)]
        public async Task 行の作り直しで_読めない値が消えるなら断る(ListReplaceMode mode)
        {
            Steps.ReplaceMode = mode;
            var step = Design.Modules.Find("Step")!;
            step.Fields.RemoveAll(e => e.Name is "Money");
            step.Fields.Add(new SealedFieldDesign { Name = "Sealed", TextColumn = "Currency", HashColumn = "Amount" });
            var reply = await PatchAsync("""{ "Steps": [ { "id": "1", "fields": { "Name": "x" } }, { "id": "2", "fields": {} } ] }""");
            Assert.That(reply.Errors.FirstOrDefault(), Is.EqualTo("Steps[0]:not_allowed"), reply.ToString());
            Assert.That(await RowAsync("Name, Amount", 1, "Steps"), Is.EqualTo("s1|5"));
        }

        [Test]
        public async Task 一覧の条件が中の値を決める()
        {
            Steps.SearchCondition.Condition = MultiMatchCondition.And(Bind("Plan.Value", "Id.Value"), Match("Money.Currency", MatchComparison.Equal, MultiTypeValue.Create("EUR")));
            Assert.That((await PatchAsync("""{ "Steps": [ { "fields": { "Name": "n1", "Money": { "Value": 9 } } }, { "fields": { "Name": "n2" } } ] }""")).Status, Is.EqualTo(200));
            Assert.That((await QueryAsync("SELECT Name, Amount, Currency FROM Steps WHERE Name LIKE 'n%' ORDER BY Name")).Select(e => string.Join("|", e.Values)), Is.EqualTo(new[] { "n1|9|EUR", "n2||EUR" }));
            Assert.That((await PatchAsync("""{ "Steps": [ { "fields": { "Name": "n3", "Money": { "Currency": "USD" } } } ] }""")).Errors, Is.EqualTo(new[] { "Steps[0].Money.Currency:invalid_value" }));
        }

        [Test]
        public async Task 本体が読み戻せない型のノードには書けない()
        {
            var plan = Design.Modules.Find("Plan")!;
            plan.Fields.OfType<JsonFieldDesign>().Single(e => e.Name == "Js").JsonFieldSettings.JsonNodes.Add(new() { Key = "count", NodeType = JsonNodeType.Number });
            plan.Fields.Add(new CounterFieldDesign { Name = "NodeCount", Column = "Js/count" });
            var row = Design.Modules.Find("PlanRow")!;
            row.Fields.OfType<JsonFieldDesign>().Single().JsonFieldSettings.JsonNodes.Add(new() { Key = "count", NodeType = JsonNodeType.Number });
            row.Fields.Add(new ExoticFieldDesign { Name = "NodeExotic", CountColumn = "Json/count" });
            Assert.That((await PatchAsync("""{ "NodeCount": 5 }""")).Errors, Is.EqualTo(new[] { "NodeCount:read_only" }));
            Assert.That((await PatchAsync("""{ "Js": { "count": 5 } }""")).Errors, Is.EqualTo(new[] { "Js.count:read_only" }));
            Assert.That((await PatchAsync("""{ "Rows": [ { "fields": { "NodeExotic": { "Count": 5 } } }, { "fields": { "Json": { "count": 5 } } } ] }""")).Errors, Is.EqualTo(new[] { "Rows[0].NodeExotic:read_only", "Rows[1].Json.count:read_only" }));
            Assert.That((await PatchAsync("""{ "Js": { "tag": "y" }, "Rows": [ { "fields": { "Json": { "count": null, "label": "l" } } } ] }""")).Status, Is.EqualTo(200));
            Assert.That((await GetAsync("Plan", "1")).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task 見られない項目の名前は_結び付きの誤りに出ない()
        {
            Steps.SearchCondition.Condition = MultiMatchCondition.And(Bind("Plan.Value", "Id.Value"), Bind("Money.Value", "Id.Value"));
            const string body = """{ "fields": { "Name": "n", "Steps": [ { "fields": { "Name": "s" } } ] } }""";
            Assert.That((await CreateAsync("Plan", body)).Errors, Is.EqualTo(new[] { "Steps[0].Money.Value:invalid_value" }));
            Restrict("Step", "Money", isRead: true, isWrite: true);
            var reply = await CreateAsync("Plan", body);
            Assert.That(reply.Errors, Is.EqualTo(new[] { "Steps[0]:not_allowed" }));
            Assert.That(reply.ToString(), Does.Not.Contain("Money"));
        }

        [Test]
        public async Task 必須のリンクの誤りは_リンクの先の項目の誤りと別に出る()
        {
            var step = Design.Modules.Find("Step")!;
            step.Fields.OfType<LinkFieldDesign>().Single().IsRequired = true;
            Assert.That((await CreateAsync("Step", """{ "fields": { "Plan.Name": "x" } }""")).Errors, Is.EquivalentTo(new[] { "Plan.Name:read_only", "Plan:required" }));
        }

        [Test]
        public async Task まとめての書き込み()
        {
            var reply = await BatchAsync(new { method = "create", module = "Plan", @ref = "p", fields = new { Period = new { Start = "2026-01-01" } } },
                new { method = "create", module = "Step", fields = new { Plan = new { @ref = "p" }, Period = new { End = "2026-01-02" } } });
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Steps s JOIN Plans p ON p.Id = s.PlanId WHERE date(p.S) = '2026-01-01' AND date(s.E) = '2026-01-02'"), Is.EqualTo(1));
        }

        IReadOnlyList<ModuleDataMcpTool> Tools()
        {
            var http = CreateHttp("/mcp", claims: [new Claim(OpenIddictConstants.Claims.Private.Scope, "data.read"), new Claim(OpenIddictConstants.Claims.Private.Scope, "data.write"), new Claim(OAuthServer.ClientDisplayClaim, "t")]);
            return new ModuleDataMcpTools(_ => Task.FromResult(new ModuleDataAccessScope(OpenIO())), () => Design, new ModuleDataAccessOptions()).CreateTools(http);
        }

        async Task<JsonElement> InvokeAsync(string name, string args)
            => JsonDocument.Parse((string)(await Tools().Single(e => e.Name == name).InvokeAsync(new AIFunctionArguments(JsonDocument.Parse(args).RootElement.EnumerateObject().ToDictionary(e => e.Name, e => (object?)e.Value.Clone()))))!).RootElement.Clone();

        [Test]
        public async Task MCPの道具()
        {
            var found = await InvokeAsync("find_records", """{ "moduleName": "Plan", "purpose": "p", "filter": [ { "field": "Period.Start", "value": "2026-01-01" } ], "fields": ["Period.End", "Money"] }""");
            Assert.That(Text(found.GetProperty("rows")[0]), Does.Contain("\"Period\":{\"Start\":\"2026-01-01\",\"End\":\"2026-01-31\"}").And.Contain("\"Money\":{\"Value\":100,\"Currency\":\"USD\"}"), found.ToString());
            Assert.That((await InvokeAsync("find_records", """{ "moduleName": "Plan", "purpose": "p", "filter": [ { "field": "Period", "value": "2026-01-01" } ] }""")).GetProperty("error").GetString(), Does.Contain("Period.名前"));

            var record = await InvokeAsync("get_record", """{ "moduleName": "Plan", "purpose": "p", "id": "1" }""");
            Assert.That(Text(record.GetProperty("row")), Does.Contain("\"Exotic\":{").And.Not.Contain("Hash"));
            Assert.That(Text((await InvokeAsync("find_records", """{ "moduleName": "Plan", "purpose": "p", "fields": ["Counter"] }""")).GetProperty("rows")), Does.Contain("\"Counter\":7"));
            var written = await InvokeAsync("update_record", $$"""{ "moduleName": "Plan", "id": "1", "version": "{{record.GetProperty("version").GetString()}}", "fields": { "Period": { "End": "2026-02-02" } } }""");
            Assert.That(written.GetProperty("status").GetString(), Is.EqualTo("updated").IgnoreCase, written.ToString());
            Assert.That(await RowAsync("date(S), date(E)"), Is.EqualTo("2026-01-01|2026-02-02"));

            var groups = await InvokeAsync("aggregate_records", """{ "moduleName": "Plan", "purpose": "p", "measures": [ { "function": "countDistinct", "field": "Period.Start" } ], "groupBy": [ { "field": "Exotic.Count" } ] }""");
            Assert.That(Text(groups.GetProperty("groups")), Does.Contain("""{"key":{"Exotic.Count":3},"countDistinct_Period.Start":1}"""), groups.ToString());
            var table = await InvokeAsync("cross_tab", """{ "moduleName": "Plan", "purpose": "p", "measures": [ { "function": "count" } ], "rows": [ { "field": "Period.End" } ], "columns": [ { "field": "Money.Currency" } ] }""");
            Assert.That(Text(table.GetProperty("rows")), Does.Contain("\"Period.End\":\"2026-02-02\""), table.ToString());

            var text = await DesignDescriber.DescribeModuleAsync(Design, "Plan", 0, new MetadataAccess(OpenIO().AuthorizationChecker), includesScreens: false);
            Assert.That(text!.ReplaceLineEndings("\n"), Does.Contain("- Period Period, 値を複数持つ (値は { 名前: 値 }。条件・並び・集計では「Period.名前」と書く)\n  - Start date\n  - End date\n").And.Not.Contain("Hash").And.Not.Contain("Raw"));
            Assert.That(DesignDescriber.DescribeModule(Design, "Plan", 0), Does.Contain("列 S (Start), E (End)"));
        }

        [Test]
        public void 本体とExtrasの項目は_値の形が変わらない()
        {
            foreach (var type in new[] { typeof(TextFieldDesign).Assembly, typeof(MarkdownFieldDesign).Assembly }.SelectMany(e => e.GetTypes()).Where(e => typeof(FieldDesignBase).IsAssignableFrom(e) && !e.IsAbstract && !e.ContainsGenericParameters && e.GetConstructor([]) != null))
            {
                var field = (FieldDesignBase)Activator.CreateInstance(type)!;
                foreach (var property in type.GetProperties().Where(e => e.PropertyType == typeof(string) && e.CanWrite && e.GetCustomAttributes(typeof(DbColumnAttribute), true).Length > 0)) property.SetValue(field, "C");
                Assert.That(FieldRules.IsMultiple(field), Is.False, type.Name);
                Assert.That(FieldRules.CanRefer(field), Is.EqualTo(FieldRules.ValueType(field) == typeof(string) && field is not (JsonFieldDesign or PasswordFieldDesign)), type.Name);
                if (field is not ValueFieldDesignBase) Assert.That(FieldRules.ValueType(field), Is.Null, type.Name);
                if (field is ValueFieldDesignBase and not PasswordFieldDesign && FieldRules.ValueType(field) != null) Assert.That(FieldRules.ValueColumn(field), Is.EqualTo("C"), type.Name);
                Assert.That(FieldRules.HasHiddenColumn(field), Is.EqualTo(field is PasswordHashFieldDesign or LoginAccountContractFieldDesign or SemanticSearchFieldDesign || type.GetProperties().SelectMany(e => e.GetCustomAttributes(typeof(DbColumnAttribute), true)).Any(e => ((DbColumnAttribute)e).IsWriteOnly)), type.Name);
            }
        }
    }

    public partial class RestApiMetadataTest
    {
        async Task PrepareMultipleValuesAsync()
        {
            await ExecuteAsync("CREATE TABLE Terms (Id INTEGER PRIMARY KEY AUTOINCREMENT, S DATE, E DATE, Amount NUMERIC, Currency TEXT, Txt TEXT, Hash TEXT, Cnt INTEGER, Js TEXT)");
            DbAccessor.ClearTableDefinitionCache();
            var js = new JsonFieldDesign { Name = "Js", DbColumn = "Js" };
            js.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "from", NodeType = JsonNodeType.Text }, new() { Key = "to", NodeType = JsonNodeType.Text }]);
            Design.AddModule(Module("Term", "Terms", Id(), new PeriodFieldDesign { Name = "Period", StartColumn = "S", EndColumn = "E" }, new MoneyFieldDesign { Name = "Money", DisplayName = "金額", IsRequired = true, AmountColumn = "Amount", CurrencyColumn = "Currency" },
                new SealedFieldDesign { Name = "Sealed", TextColumn = "Txt", HashColumn = "Hash" }, new ExoticFieldDesign { Name = "Exotic", CountColumn = "Cnt" }, js, new PeriodFieldDesign { Name = "Span", StartColumn = "Js/from", EndColumn = "Js/to" }));
        }

        [Test]
        public async Task 値を複数持つ項目の説明とスキーマ()
        {
            await PrepareMultipleValuesAsync();
            var fields = await FieldsAsync("Term");
            AssertJson(fields["Period"], """{ "name": "Period", "type": "object", "search": true, "members": [ { "name": "Start", "type": "date" }, { "name": "End", "type": "date" } ] }""", "Period");
            AssertJson(fields["Money"], """{ "name": "Money", "label": "金額", "type": "object", "required": true, "search": true, "members": [ { "name": "Value", "type": "number", "required": true }, { "name": "Currency", "type": "text" } ] }""", "Money");
            Assert.That(fields.ContainsKey("Sealed"), Is.False);
            AssertJson(fields["Exotic"], """{ "name": "Exotic", "type": "object", "search": true, "members": [ { "name": "Count", "type": "number", "decimals": 0 } ] }""", "Exotic");
            AssertJson(fields["Js"], """{ "name": "Js", "type": "json", "keys": [ { "key": "from", "field": "Span.Start" }, { "key": "to", "field": "Span.End" } ] }""", "Js");

            var document = (await OpenApiAsync("Term")).Json;
            Assert.That(InvalidSchemas(document), Is.Empty);
            foreach (var (body, isValid) in new[]
            {
                ("""{ "Money": { "Value": 1 }, "Period": { "End": "2026-01-01" }, "Exotic": { "Count": 1 }, "Js": { "to": "2026-01-01" } }""", true), ("""{ "Money": { "Value": 1, "Currency": null }, "Period": null }""", true),
                ("""{ "Money": { "Currency": "USD" } }""", false), ("""{ "Money": null }""", false), ("""{ "Money": { "Value": 1 }, "Period": { "Finish": "2026-01-01" } }""", false), ("""{ "Money": { "Value": 1 }, "Exotic": { "Count": 1.5 } }""", false),
                ("""{ "Money": { "Value": 1 }, "Period": "2026-01-01" }""", false), ("""{ "Money": { "Value": 1 }, "Sealed": "x" }""", false),
            })
            {
                var json = Parse($$"""{ "fields": {{body}} }""");
                AssertValid(document, "Term.Create", json, isValid);
                Assert.That((await CreateAsync("Term", json.GetRawText())).Status, Is.EqualTo(isValid ? 201 : 400), body);
            }
            AssertValid(document, "Term.Record", (await GetAsync("Term", "1")).Json);
            AssertValid(document, "Term.Update", Parse("""{ "fields": { "Money": { "Currency": "USD" } } }"""));
            Assert.That((await UpdateAsync("Term", "1", """{ "fields": { "Money": { "Currency": "USD" } } }""")).Status, Is.EqualTo(200));
        }

        [TestCase("Money.Currency", "EUR", "Money.Currency", """{ "Money": { "Value": 1 } }""", "{}")]
        [TestCase("Money.Value", "5", "Money.Value", """{ "Money": { "Currency": "USD" } }""", null)]
        [TestCase("Money.Value", "5", "Money.Value", "{}", null)]
        public async Task 一覧の条件が中の値の一部を決めるとき_行の説明とスキーマが実際と合う(string variable, string value, string preset, string accepted, string? refused)
        {
            await PrepareMultipleValuesAsync();
            await ExecuteAsync("CREATE TABLE Plans2 (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT)");
            await ExecuteAsync("ALTER TABLE Terms ADD COLUMN Parent INTEGER");
            DbAccessor.ClearTableDefinitionCache();
            Design.Modules.Find("Term")!.Fields.Add(Text("Parent"));
            Design.AddModule(Module("Plan2", "Plans2", Id(), Text("Name"), new ListFieldDesign { Name = "Terms", CanCreate = true, CanUpdate = true, CanDelete = true,
                SearchCondition = new SearchCondition("Term") { Condition = MultiMatchCondition.And(Bind("Parent.Value", "Id.Value"), Match(variable, MatchComparison.Equal, value == "5" ? MultiTypeValue.Create(5m) : MultiTypeValue.Create(value))) } }));
            Assert.That((await FieldsAsync("Plan2"))["Terms"].GetProperty("list").GetProperty("presetFields").EnumerateArray().Select(e => e.GetString()), Is.EquivalentTo(new[] { "Parent", preset }));
            var document = (await OpenApiAsync("Plan2,Term")).Json;
            Assert.That(InvalidSchemas(document), Is.Empty);
            foreach (var (fields, isValid) in new[] { (accepted, true), (refused, false) }.Where(e => e.Item1 != null))
            {
                var body = Parse($$"""{ "fields": { "Terms": [ { "fields": {{fields}} } ] } }""");
                AssertValid(document, "Plan2.Create", body, isValid);
                Assert.That((await CreateAsync("Plan2", body.GetRawText())).Status, Is.EqualTo(isValid ? 201 : 400), fields);
            }
        }

        [Test]
        public async Task 一覧の条件がどれか1つを決めれば_必須の期間は書かなくてよい()
        {
            await PrepareMultipleValuesAsync();
            await ExecuteAsync("CREATE TABLE Plans2 (Id INTEGER PRIMARY KEY AUTOINCREMENT, S DATE, Parent INTEGER)");
            await ExecuteAsync("ALTER TABLE Terms ADD COLUMN Parent INTEGER");
            DbAccessor.ClearTableDefinitionCache();
            var term = Design.Modules.Find("Term")!;
            term.Fields.Add(Text("Parent"));
            term.Fields.OfType<PeriodFieldDesign>().Single(e => e.Name == "Period").IsRequired = true;
            var terms = new ListFieldDesign { Name = "Terms", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("Term") { Condition = MultiMatchCondition.And(Bind("Parent.Value", "Id.Value"), Bind("Period.Start", "Day.Value")) } };
            Design.AddModule(Module("Plan2", "Plans2", Id(), new DateFieldDesign { Name = "Day", DbColumn = "S" }, terms));
            var document = (await OpenApiAsync("Plan2,Term")).Json;
            var body = Parse("""{ "fields": { "Day": "2026-01-01", "Terms": [ { "fields": { "Money": { "Value": 1 } } } ] } }""");
            AssertValid(document, "Plan2.Create", body);
            var created = await CreateAsync("Plan2", body.GetRawText());
            Assert.That(created.Status, Is.EqualTo(201), created.ToString());

            foreach (var (period, isValid) in new[] { ("{}", false), ("""{ "End": "2026-01-02" }""", true) })
            {
                var term1 = Parse($$"""{ "fields": { "Money": { "Value": 1 }, "Period": {{period}} } }""");
                AssertValid(document, "Term.Create", term1, isValid);
                Assert.That((await CreateAsync("Term", term1.GetRawText())).Status, Is.EqualTo(isValid ? 201 : 400), period);
            }

            //見本を null のまま入れると結び付きが外れるので、一部だけが決まる項目も行の見本に書かない
            var builder = new AppMetadataBuilder(Design, Design.PageFrames, new MetadataAccess(OpenIO().AuthorizationChecker), includesScreens: true);
            var text = (await JsonTemplate.CreateAsync(Design, builder, (await builder.DescribeAsync("Plan2"))!))!.ToJsonString();
            Assert.That(text, Does.Contain("\"Money\"").And.Not.Contain("\"Period\""));
        }

        [Test]
        public async Task upsertのキーの候補に_値を複数持つ項目は出ない()
        {
            await PrepareMultipleValuesAsync();
            Design.Modules.Find("Term")!.Fields.Add(new TextFieldDesign { Name = "Code", DbColumn = "Txt" });
            var key = (await OpenApiAsync("Term")).Json.GetProperty("paths").GetProperty("/records/Term/by/{field}/{value}").GetProperty("put").GetProperty("parameters")[0].GetProperty("schema").GetProperty("enum");
            Assert.That(key.EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "Code" }));
        }

        [Test]
        public async Task データの型も自作した項目の_中心の値の型が合う()
        {
            await PrepareMultipleValuesAsync();
            Design.AddModule(Module("Stock", "Terms", Id(), new QuantityFieldDesign { Name = "Qty", ValueColumn = "Cnt", UnitColumn = "Currency", IsRequired = true }));
            AssertJson((await FieldsAsync("Stock"))["Qty"], """{ "name": "Qty", "type": "object", "required": true, "search": true, "members": [ { "name": "Value", "type": "number", "required": true, "decimals": 0 }, { "name": "Unit", "type": "text" } ] }""", "Qty");
            var document = (await OpenApiAsync("Stock")).Json;
            foreach (var (value, isValid) in new[] { ("""{ "Value": 3, "Unit": "本" }""", true), ("""{ "Value": "3" }""", false), ("""{ "Value": 1.5 }""", false), ("""{ "Unit": "本" }""", false) })
            {
                var body = Parse($$"""{ "fields": { "Qty": {{value}} } }""");
                AssertValid(document, "Stock.Create", body, isValid);
                Assert.That((await CreateAsync("Stock", body.GetRawText())).Status, Is.EqualTo(isValid ? 201 : 400), value);
            }
            AssertValid(document, "Stock.Record", (await GetAsync("Stock", "1")).Json);
            var groups = await AggregateAsync("Stock", """{ "groupBy": [ { "field": "Qty.Value" }, { "field": "Qty.Unit" } ], "measures": [ { "function": "count" } ] }""");
            Assert.That(groups.Json.GetProperty("groups")[0].GetProperty("key").GetRawText().Replace(" ", ""), Is.EqualTo("""{"Qty.Value":3,"Qty.Unit":"本"}"""), groups.ToString());
        }

        [Test]
        public async Task 値を複数持つ項目は_画面の説明と見本にも中の値が出る()
        {
            await PrepareMultipleValuesAsync();
            var term = Design.Modules.Find("Term")!;
            var builder = new AppMetadataBuilder(Design, Design.PageFrames, new MetadataAccess(OpenIO().AuthorizationChecker), includesScreens: true);
            var template = await JsonTemplate.CreateAsync(Design, builder, (await builder.DescribeAsync("Term"))!);
            var text = template!.ToJsonString();
            Assert.That(text, Does.Contain("\"Period\":{\"Start\":null,\"End\":null,\"TypeFullName\"").And.Contain("\"Money\":{\"Value\":null,\"Currency\":null,\"TypeFullName\"").And.Not.Contain("Hash"));
            Assert.That(term.Fields, Is.Not.Empty);
        }
    }
}
