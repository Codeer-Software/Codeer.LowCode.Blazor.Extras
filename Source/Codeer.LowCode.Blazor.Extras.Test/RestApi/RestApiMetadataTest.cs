using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Transfer;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.DesignKnowledge;
using Codeer.LowCode.Blazor.Extras.Server.RestApi;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Json.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>
    /// メタデータの口 (me・modules・openapi.json) のテスト。型を一通り持つモジュール (Every) で、説明と実際の読み書きが食い違わないことを突き合わせる。
    /// </summary>
    public partial class RestApiMetadataTest : RestApiTestBase
    {
        [SetUp]
        public async Task SetUp()
        {
            await ExecuteAsync("CREATE TABLE Every (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT, Note TEXT, Num NUMERIC, Flag INTEGER, Day DATE, At TEXT, AtUtc TEXT, Local DATETIME, Utc DATETIME, Kind TEXT, Grade TEXT, Color2 TEXT,"
                + " Picked TEXT, CustomerId INTEGER, FileName TEXT, FileSize INTEGER, FileGuid TEXT, BlobName TEXT, Blob BLOB, Hash TEXT, Salt TEXT, Js TEXT, Whole NUMERIC, Rows TEXT, AddressId INTEGER, Html TEXT, Md TEXT, Color TEXT,"
                + " Once TEXT, UpperOnly TEXT, Hidden TEXT, RowRule TEXT, SearchText TEXT, SearchVector TEXT, CreatedAt DATETIME, UpdatedAt DATETIME, Creator TEXT, Deleted INTEGER DEFAULT 0, Ver INTEGER)");
            await ExecuteAsync("CREATE TABLE Lines (Id INTEGER PRIMARY KEY AUTOINCREMENT, EveryId INTEGER, Product TEXT, Qty INTEGER)");
            await ExecuteAsync("CREATE TABLE Notes (Id INTEGER PRIMARY KEY AUTOINCREMENT, EveryId INTEGER, Body TEXT)");

            var level = new EnumDesign { Name = "Level", ValueType = EnumValueType.Number };
            level.Members.AddRange([new() { Name = "Low", Value = "1", DisplayText = "低" }, new() { Name = "High", Value = "2" }]);
            Design.Enums.Add(level);

            var js = new JsonFieldDesign { Name = "Js", DbColumn = "Js" };
            js.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "size", NodeType = JsonNodeType.Number }, new() { Key = "tag", NodeType = JsonNodeType.Text }]);
            var free = new JsonFieldDesign { Name = "FreeJs", DbColumn = "Js" };
            var rowJson = new JsonFieldDesign { Name = "Json", DbColumn = "Json" };
            rowJson.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "label", NodeType = JsonNodeType.Text }, new() { Key = "no", NodeType = JsonNodeType.Number }]);
            Design.AddModule(new ModuleDesign { Name = "RowOfJson", Fields = { rowJson, new TextFieldDesign { Name = "Label", DbColumn = "Json/label", MaxLength = 5, DisplayName = "札" }, new NumberFieldDesign { Name = "No", DbColumn = "Json/no" } } });
            Design.AddModule(Module("Line", "Lines", Id(), Text("EveryId"), new TextFieldDesign { Name = "Product", DbColumn = "Product", IsRequired = true }, new NumberFieldDesign { Name = "Qty", DbColumn = "Qty", Min = 1 }));
            Design.AddModule(Module("Note", "Notes", Id(), new TextFieldDesign { Name = "EveryId", DbColumn = "EveryId", IsRequired = true }, Text("Body")));

            var kind = new SelectFieldDesign { Name = "Kind", DbColumn = "Kind", DisplayName = "種類" };
            kind.Candidates.AddRange(["進行中,10", "完了,20", "", "そのまま"]);
            var upper = new PermissionFieldDesign { Name = "UpperRule", TargetFields = { "UpperOnly", "NotesOfUpper" } };
            upper.WriteCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            var hidden = new PermissionFieldDesign { Name = "HiddenRule", TargetFields = { "Hidden" } };
            hidden.ReadCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            var row = new PermissionFieldDesign { Name = "RowRule1", TargetFields = { "RowRule" } };
            row.WriteCondition.Condition = Match("Name.Value", MatchComparison.NotEqual, MultiTypeValue.Create("固定"));

            Design.AddModule(Module("Every", "Every", Id(), Version(),
                new TextFieldDesign { Name = "Name", DbColumn = "Name", IsRequired = true, MaxLength = 10, DisplayName = "名前" },
                new TextFieldDesign { Name = "Note", DbColumn = "Note", IsMultiline = true }, new LabelFieldDesign { Name = "NoteLabel", Text = "備考", RelativeField = "Note" },
                new NumberFieldDesign { Name = "Num", DbColumn = "Num", Min = 0, Max = 1000, MaxFractionDigits = 2 },
                new NumberFieldDesign { Name = "Whole", DbColumn = "Whole", MaxFractionDigits = 0 },
                new BooleanFieldDesign { Name = "Flag", DbColumn = "Flag", Text = "急ぎ" },
                new DateFieldDesign { Name = "Day", DbColumn = "Day" }, new TimeFieldDesign { Name = "At", DbColumn = "At" }, new TimeFieldDesign { Name = "AtUtc", DbColumn = "AtUtc", SaveAsUtc = true },
                new DateTimeFieldDesign { Name = "Local", DbColumn = "Local" }, new DateTimeFieldDesign { Name = "Utc", DbColumn = "Utc", SaveAsUtc = true },
                kind, new SelectFieldDesign { Name = "Grade", DbColumn = "Grade", EnumName = "Level" },
                new SelectFieldDesign { Name = "Picked", DbColumn = "Picked", ValueVariable = "Id.Value", DisplayTextVariable = "Name.Value", SearchCondition = new SearchCondition("Customer") },
                new RadioGroupFieldDesign { Name = "Color2", DbColumn = "Color2" }, new RadioButtonFieldDesign { Name = "Red", GroupField = "Color2", Value = "r", Text = "赤" }, new RadioButtonFieldDesign { Name = "Blue", GroupField = "Color2", Value = "b", Text = "青" },
                Link("Customer", "CustomerId", "Customer", "Name"),
                new FileFieldDesign { Name = "File", StorageName = "S", DbColumnFileName = "FileName", DbColumnFileSize = "FileSize", DbColumnFileGuid = "FileGuid", AllowedExtensions = ".TXT, md", MaxAllowedSize = 100 },
                new FileFieldDesign { Name = "Blob", DbColumnFileName = "BlobName", DbColumnFileContent = "Blob" },
                new PasswordFieldDesign { Name = "Secret" }, new PasswordHashFieldDesign { Name = "SecretHash", PasswordFieldName = "Secret", DbColumnHash = "Hash", DbColumnSalt = "Salt" }, new PasswordFieldDesign { Name = "UnusedSecret" },
                js, new NumberFieldDesign { Name = "Size", DbColumn = "Js/size", Max = 9 }, new TextFieldDesign { Name = "Tag", DbColumn = "Js/tag" }, free,
                new ListFieldDesign { Name = "Rows", DbColumn = "Rows", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("RowOfJson") },
                new ModuleFieldDesign { Name = "Address", DbColumn = "AddressId", ModuleName = "Address" }, new ModuleFieldDesign { Name = "OnlyOnScreen", ModuleName = "Address" },
                new RichTextFieldDesign { Name = "Html", DbColumn = "Html" }, new MarkdownFieldDesign { Name = "Md", DbColumn = "Md", MaxLength = 20 }, new ColorPickerFieldDesign { Name = "Color", DbColumn = "Color" },
                new TextFieldDesign { Name = "Once", DbColumn = "Once", IsUpdateProtected = true }, Text("UpperOnly"), Text("Hidden"), Text("RowRule"),
                new TextFieldDesign { Name = "NotStored" }, new ButtonFieldDesign { Name = "Button" },
                new SemanticSearchFieldDesign { Name = "Search", DbColumnText = "SearchText", DbColumnVector = "SearchVector", DbColumnVectorSearch = "SearchVector" },
                new DateTimeFieldDesign { Name = "CreatedAt", DbColumn = "CreatedAt", SaveAsUtc = true }, new DateTimeFieldDesign { Name = "UpdatedAt", DbColumn = "UpdatedAt", SaveAsUtc = true }, Text("Creator"),
                new BooleanFieldDesign { Name = "LogicalDelete", DbColumn = "Deleted" },
                new ListFieldDesign { Name = "Lines", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("Line") { LimitCount = 10, Condition = Bind("EveryId.Value", "Id.Value") } },
                new ListFieldDesign { Name = "ReadOnlyLines", SearchCondition = new SearchCondition("Line") { Condition = Bind("EveryId.Value", "Id.Value") } },
                new ListFieldDesign { Name = "NotesOfUpper", CanCreate = true, SearchCondition = new SearchCondition("Note") { Condition = Bind("EveryId.Value", "Id.Value") } },
                new ListFieldDesign { Name = "AllNotes", CanCreate = true, CanUpdate = true, CanDelete = true, ReplaceMode = ListReplaceMode.All, SearchCondition = new SearchCondition("Note") { Condition = Bind("EveryId.Value", "Id.Value") } },
                upper, hidden, row));
        }

        sealed class UrlResolver : IPageLinkUrlResolver
        {
            public string GetModuleUrl(string currentPageFrame, PageLink pageLink) => "/" + currentPageFrame + "/" + pageLink.Module;
        }

        //項目 → 書く値と、読んだときの値
        async Task<Dictionary<string, (string Write, string Read)>> SamplesAsync()
        {
            var token = (await UploadAsync("Every", "File", "a.txt", "abc")).Json.GetProperty("fileToken").GetString();
            (string, string) Same(string json) => (json, json);
            return new()
            {
                ["Name"] = Same("\"なまえ\""), ["Note"] = Same("\"一\\n二\""), ["Num"] = Same("12.34"), ["Whole"] = Same("3"), ["Flag"] = Same("true"), ["Day"] = Same("\"2026-04-01\""), ["At"] = Same("\"09:30:00\""), ["AtUtc"] = Same("\"00:30:00\""),
                ["Local"] = Same("\"2026-04-01T09:00:00\""), ["Utc"] = Same("\"2026-04-01T00:00:00Z\""), ["Kind"] = Same("\"10\""), ["Grade"] = Same("\"2\""), ["Picked"] = Same("\"1\""), ["Color2"] = Same("\"b\""), ["Customer"] = Same("\"2\""),
                ["File"] = ($$"""{ "fileToken": "{{token}}" }""", """{ "fileName": "a.txt", "fileSize": 3 }"""), ["Blob"] = ("""{ "fileName": "b.bin", "content": "AQID" }""", """{ "fileName": "b.bin", "fileSize": null }"""),
                ["Secret"] = Same("\"pw\""), ["Js"] = Same("""{ "size": 3, "tag": "あ" }"""), ["Size"] = Same("3"), ["Tag"] = Same("\"あ\""), ["FreeJs"] = Same("""{ "size": 3, "tag": "あ" }"""),
                ["Rows"] = ("""[ { "fields": { "Label": "ら", "No": 1 } } ]""", """[ { "fields": { "Json": { "label": "ら", "no": 1 }, "Label": "ら", "No": 1 } } ]"""),
                ["Address"] = ("""{ "fields": { "City": "東京" } }""", """{ "id": "1", "fields": { "City": "東京" } }"""),
                ["Html"] = Same("\"<p>あ</p>\""), ["Md"] = Same("\"# あ\""), ["Color"] = Same("\"#ff0000\""), ["Once"] = Same("\"一度\""), ["UpperOnly"] = Same("\"上\""), ["Hidden"] = Same("\"隠\""), ["RowRule"] = Same("\"行\""),
                ["Lines"] = ("""[ { "fields": { "Product": "板", "Qty": 2 } } ]""", """[ { "id": "1", "fields": { "EveryId": "1", "Product": "板", "Qty": 2 } } ]"""),
                ["ReadOnlyLines"] = ("""[ { "fields": { "Product": "板" } } ]""", ""), ["NotesOfUpper"] = ("""[ { "fields": { "Body": "メモ" } } ]""", """[ { "id": "1", "fields": { "EveryId": "1", "Body": "メモ" } } ]"""),
                ["AllNotes"] = ("""[ { "fields": { "Body": "メモ" } } ]""", """[ { "id": "1", "fields": { "EveryId": "1", "Body": "メモ" } } ]"""),
                ["Search"] = Same("\"x\""), ["CreatedAt"] = Same("\"2026-04-01T00:00:00Z\""), ["UpdatedAt"] = Same("\"2026-04-01T00:00:00Z\""), ["Creator"] = Same("\"x\""), ["Id"] = Same("\"77\""),
            };
        }

        Task<Reply> ModuleAsync(string module) => CallAsync((s, h) => s.GetModuleAsync(h, module), CreateHttp());
        Task<Reply> OpenApiAsync(string modules = "") => CallAsync((s, h) => s.GetOpenApiAsync(h), CreateHttp("/api/v1/openapi.json", "?modules=" + Uri.EscapeDataString(modules)));

        async Task<Dictionary<string, JsonElement>> FieldsAsync(string module) => (await ModuleAsync(module)).Fields.EnumerateArray().ToDictionary(e => e.GetProperty("name").GetString()!);

        static bool Has(JsonElement field, string name) => field.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        static bool IsReadable(JsonElement field) => !field.TryGetProperty("readable", out _);

        //必須だけを書いた追加
        static string CreateBody(string name, string value) => name == "Name" ? $$"""{ "fields": { "Name": {{value}} } }""" : $$"""{ "fields": { "Name": "最低限", "{{name}}": {{value}} } }""";

        static void AssertJson(JsonElement actual, string expected, string message)
        {
            var node = JsonNode.Parse(actual.GetRawText());
            Assert.That(JsonNode.DeepEquals(node, JsonNode.Parse(expected)), Is.True, $"{message}: {node?.ToJsonString()} / {expected}");
        }

        [TestCase("2")]
        [TestCase("9")]
        public async Task 説明の項目と_読んだレコードの項目が一致する(string user)
        {
            UserId = user;
            var id = (await CreateAsync("Every", CreateBody("Name", "\"a\""))).Id;
            foreach (var (module, record) in new[] { ("Every", id), ("Order", "1"), ("Customer", "1"), ("Item", "1"), ("Code", "B"), ("Pair", "x-1"), ("Logged", "1"), ("Stamp", "1") })
            {
                var reply = await GetAsync(module, record);
                if (user == "9" && module == "Order") continue; //9 は 1 番の持ち主でない
                Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
                var fields = await FieldsAsync(module);
                Assert.That(fields.Values.Where(e => e.GetProperty("type").GetString() != "id" && IsReadable(e)).Select(e => e.GetProperty("name").GetString()),
                    Is.EquivalentTo(reply.Fields.EnumerateObject().Select(e => e.Name)), module);
            }
            Assert.That((await FieldsAsync("Every")).Keys, user == "9" ? Does.Contain("Hidden") : Does.Not.Contain("Hidden"));
        }

        [Test]
        public async Task 値の型と制約()
        {
            var module = (await ModuleAsync("Every")).Json;
            Assert.That(module.GetProperty("idInput").GetString(), Is.EqualTo("auto"));
            Assert.That(Has(module, "versioned") && Has(module, "canCreate") && Has(module, "canUpdate") && Has(module, "canDelete") && Has(module, "canRead"));
            var fields = await FieldsAsync("Every");
            Assert.That(fields.ToDictionary(e => e.Key, e => e.Value.GetProperty("type").GetString()), Is.EquivalentTo(new Dictionary<string, string>
            {
                ["Id"] = "id", ["Name"] = "text", ["Note"] = "text", ["Num"] = "number", ["Whole"] = "number", ["Flag"] = "boolean", ["Day"] = "date", ["At"] = "time", ["AtUtc"] = "time", ["Local"] = "datetime", ["Utc"] = "datetime",
                ["Kind"] = "select", ["Grade"] = "select", ["Picked"] = "select", ["Color2"] = "radio", ["Customer"] = "link", ["File"] = "file", ["Blob"] = "file", ["Secret"] = "password",
                ["Js"] = "json", ["Size"] = "number", ["Tag"] = "text", ["FreeJs"] = "json", ["Rows"] = "list", ["Address"] = "module", ["Html"] = "html", ["Md"] = "markdown", ["Color"] = "color",
                ["Once"] = "text", ["UpperOnly"] = "text", ["RowRule"] = "text", ["Search"] = "textsearch", ["CreatedAt"] = "datetime", ["UpdatedAt"] = "datetime", ["Creator"] = "text",
                ["Lines"] = "list", ["ReadOnlyLines"] = "list", ["NotesOfUpper"] = "list", ["AllNotes"] = "list",
            }));
            AssertJson(fields["Name"], """{ "name": "Name", "label": "名前", "type": "text", "required": true, "search": true, "maxLength": 10 }""", "Name");
            AssertJson(fields["Note"], """{ "name": "Note", "label": "備考", "type": "text", "search": true, "multiline": true }""", "ラベルの文字が名前になる");
            AssertJson(fields["Num"], """{ "name": "Num", "type": "number", "search": true, "min": 0, "max": 1000, "decimals": 2 }""", "Num");
            AssertJson(fields["Flag"], """{ "name": "Flag", "label": "急ぎ", "type": "boolean", "search": true }""", "Flag");
            AssertJson(fields["Utc"], """{ "name": "Utc", "type": "datetime", "search": true, "utc": true }""", "Utc");
            AssertJson(fields["Kind"], """{ "name": "Kind", "label": "種類", "type": "select", "search": true, "candidates": [ { "value": "10", "text": "進行中" }, { "value": "20", "text": "完了" }, { "value": "そのまま", "text": "そのまま" } ] }""", "Kind");
            AssertJson(fields["Grade"], """{ "name": "Grade", "type": "select", "search": true, "candidates": [ { "value": "1", "text": "低" }, { "value": "2", "text": "High" } ] }""", "Grade");
            AssertJson(fields["Color2"], """{ "name": "Color2", "type": "radio", "search": true, "candidates": [ { "value": "r", "text": "赤" }, { "value": "b", "text": "青" } ] }""", "Color2");
            AssertJson(fields["Customer"], """{ "name": "Customer", "type": "link", "search": true, "link": { "module": "Customer", "valueField": "Id", "displayField": "Name" } }""", "Customer");
            AssertJson(fields["File"], """{ "name": "File", "type": "file", "search": true, "file": { "maxSize": 100, "extensions": [ "txt", "md" ], "content": false } }""", "File");
            Assert.That(fields["Blob"].GetProperty("file").GetProperty("content").GetBoolean());
            AssertJson(fields["Secret"], """{ "name": "Secret", "type": "password", "readable": false }""", "Secret");
            AssertJson(fields["Js"], """{ "name": "Js", "type": "json", "keys": [ { "key": "size", "field": "Size" }, { "key": "tag", "field": "Tag" } ] }""", "Js");
            AssertJson(fields["Once"], """{ "name": "Once", "type": "text", "createOnly": true, "search": true }""", "Once");
            AssertJson(fields["UpperOnly"], """{ "name": "UpperOnly", "type": "text", "readOnly": true, "search": true }""", "UpperOnly");
            AssertJson(fields["RowRule"], """{ "name": "RowRule", "type": "text", "conditional": true, "search": true }""", "RowRule");
            AssertJson(fields["Address"], """{ "name": "Address", "type": "module", "module": "Address" }""", "Address");
            AssertJson(fields["Lines"], """{ "name": "Lines", "type": "list", "search": true, "list": { "module": "Line", "canCreate": true, "canUpdate": true, "canDelete": true, "presetFields": [ "EveryId" ] } }""", "Lines");
            AssertJson(fields["ReadOnlyLines"], """{ "name": "ReadOnlyLines", "type": "list", "readOnly": true, "search": true, "list": { "module": "Line", "canCreate": false, "canUpdate": false, "canDelete": false, "presetFields": [ "EveryId" ] } }""", "ReadOnlyLines");
            Assert.That(Has(fields["NotesOfUpper"], "readOnly"), "一覧の項目に書く権限が無い");
            Assert.That(Has(fields["AllNotes"].GetProperty("list"), "wholeReplace"));
            var rows = fields["Rows"].GetProperty("list");
            Assert.That(rows.GetProperty("fields").EnumerateArray().Select(e => e.GetProperty("name").GetString()), Is.EqualTo(new[] { "Json", "Label", "No" }));
        }

        /// <summary>値の書き方をこちらで決められない項目 (コネクターの添付と同じ宣言)。</summary>
        public class AttachedFieldDesign() : ValueFieldDesignBase(typeof(AttachedFieldDesign).FullName!), IConfirmCopyFieldDesign
        {
            bool IConfirmCopyFieldDesign.NeedCopy => false;
            [DbColumn(nameof(TextFieldData.Value))]
            public string DbColumn { get; set; } = string.Empty;
            public override string GetWebComponentTypeFullName() => string.Empty;
            public override string GetSearchWebComponentTypeFullName() => string.Empty;
            public override string GetSearchControlTypeFullName() => string.Empty;
            public override FieldBase CreateField() => throw new NotSupportedException();
            public override FieldDataBase? CreateData() => new TextFieldData();
        }

        [Test]
        public async Task 書き方の決まっていない項目は_文字の項目と説明せず_書かせない()
        {
            Design.Modules.Find("Every")!.Fields.Add(new AttachedFieldDesign { Name = "Attached", DbColumn = "Color2", IsRequired = true });
            await ExecuteAsync("INSERT INTO Every (Name, Color2, Ver) VALUES ('a', '[{\"fileKey\":\"1\"}]', 1)");
            AssertJson((await FieldsAsync("Every"))["Attached"], """{ "name": "Attached", "type": "other", "readOnly": true }""", "Attached");
            var text = await DesignDescriber.DescribeModuleAsync(Design, "Every", 0, new MetadataAccess(OpenIO().AuthorizationChecker), includesScreens: false);
            Assert.That(text, Does.Contain("- Attached Attached, 書けない"));

            //値は読める。読んだまま送り返すのは変更なし、違う値は断る。追加で書かなくても、必須とは言わない
            var read = (await GetAsync("Every", "1")).Json;
            Assert.That(read.GetProperty("fields").GetProperty("Attached").GetString(), Does.Contain("fileKey"));
            var version = read.GetProperty("version").GetString();
            var same = JsonSerializer.Serialize(new { version, fields = new { Attached = read.GetProperty("fields").GetProperty("Attached").GetString(), Note = "b" } });
            Assert.That((await UpdateAsync("Every", "1", same)).Status, Is.EqualTo(200));
            version = (await GetAsync("Every", "1")).Json.GetProperty("version").GetString();
            var other = await UpdateAsync("Every", "1", JsonSerializer.Serialize(new { version, fields = new { Attached = "x" } }));
            Assert.That((other.Status, other.ToString().Contains("read_only")), Is.EqualTo((400, true)), other.ToString());
            Assert.That((await CreateAsync("Every", """{ "fields": { "Name": "c" } }""")).Status, Is.EqualTo(201));
            var upsert = await UpsertAsync("Every", "Attached", "x", """{ "fields": { "Name": "d" } }""");
            Assert.That((upsert.Status, upsert.ToString().Contains("key.field")), Is.EqualTo((400, true)), "キーにもできない: " + upsert);
            var document = (await OpenApiAsync("Every")).Json;
            Assert.That(InvalidSchemas(document), Is.Empty);
        }

        [Test]
        public async Task 画面だけのものは_レコードを扱う口に出ない()
        {
            Design.AddModule(new ModuleDesign { Name = "Dashboard", CanCreate = true, Fields = { Id(), new ButtonFieldDesign { Name = "Go" } } });
            var names = (await CallAsync((s, h) => s.GetModulesAsync(h), CreateHttp())).Json.GetProperty("modules").EnumerateArray().Select(e => e.GetProperty("name").GetString()).ToList();
            Assert.That(names, Does.Contain("Every").And.Not.Contain("Dashboard").And.Not.Contain("RowOfJson"));
            Assert.That((await ModuleAsync("Dashboard")).Code, Is.EqualTo("module_not_found"));
            Assert.That((await OpenApiAsync("Dashboard")).Code, Is.EqualTo("module_not_found"));
            Assert.That((await FieldsAsync("Every"))["Rows"].GetProperty("list").TryGetProperty("module", out _), Is.False, "行を親の列に持つ一覧は、行の項目が fields にある");

            var access = new MetadataAccess(OpenIO().AuthorizationChecker);
            Assert.That(await DesignDescriber.DescribeModuleAsync(Design, "Dashboard", 0, access, includesScreens: false), Is.Null);
            Assert.That(await DesignDescriber.DescribeModuleAsync(Design, "Dashboard", 0, access, includesScreens: true), Does.Contain("- Go Button"));
            var text = (await DesignDescriber.DescribeModuleAsync(Design, "Every", 0, access, includesScreens: false))!;
            foreach (var name in new[] { "Button", "UnusedSecret", "NotStored", "OnlyOnScreen", "NoteLabel", "UpperRule", "Red" }) Assert.That(text, Does.Not.Contain("- " + name + " "), name);
            //出る項目は、API の説明と同じ
            var lines = text.ReplaceLineEndings("\n").Split('\n').Where(e => e.StartsWith("- ")).Select(e => e.Split(' ')[1]).ToList();
            Assert.That(lines, Is.EquivalentTo((await FieldsAsync("Every")).Keys));
        }

        [TestCase("2")]
        [TestCase("9")]
        public async Task 書ける項目は書いて読め_書けない項目は断られる(string user)
        {
            UserId = user;
            var samples = await SamplesAsync();
            var fields = await FieldsAsync("Every");
            Assert.That(samples.Keys, Is.SupersetOf(fields.Keys), "全部の項目に見本がある");
            foreach (var (name, field) in fields)
            {
                await ExecuteAsync("DELETE FROM Every; DELETE FROM Lines; DELETE FROM Notes; DELETE FROM Addresses; DELETE FROM sqlite_sequence");
                var (write, read) = samples[name];
                if (name == "File") write = (await SamplesAsync())["File"].Write;
                var created = await CreateAsync("Every", CreateBody(name, write));
                var updating = await CreateAsync("Every", """{ "fields": { "Name": "前" } }""");
                Assert.That(updating.Status, Is.EqualTo(201), updating.ToString());
                if (name == "File") write = (await SamplesAsync())["File"].Write;
                var updated = await UpdateAsync("Every", updating.Id, $$"""{ "version": "*", "fields": { "{{name}}": {{write}} } }""");
                if (Has(field, "readOnly"))
                {
                    foreach (var reply in new[] { created, updated })
                        Assert.That(reply.Status == 403 ? "access_denied" : string.Join(",", reply.Errors.Select(e => e.Split(':')[1])), Is.AnyOf("read_only", "not_allowed", "access_denied"), $"{name}: {reply}");
                    continue;
                }
                Assert.That(created.Status, Is.EqualTo(201), $"{name}: {created}");
                if (Has(field, "createOnly")) Assert.That(updated.Errors, Is.EqualTo(new[] { name + ":read_only" }), name);
                else Assert.That(updated.Status, Is.EqualTo(200), $"{name}: {updated}");
                if (IsReadable(field)) AssertJson((await GetAsync("Every", created.Id)).Fields.GetProperty(name), read, name);
            }
        }

        [Test]
        public async Task 必須_長さ_範囲_桁_候補の説明と_検査が一致する()
        {
            var fields = await FieldsAsync("Every");
            async Task<string[]> ErrorsAsync(string name, string value) => (await CreateAsync("Every", CreateBody(name, value))).Errors;
            foreach (var (name, field) in fields.Where(e => !Has(e.Value, "readOnly")))
            {
                var isRequired = Has(field, "required");
                var type = field.GetProperty("type").GetString();
                Assert.That(await ErrorsAsync(name, "null"), Is.EqualTo(isRequired ? new[] { name + ":required" } : type is "password" ? [name + ":required"] : type is "list" && name != "Rows" ? [name + ":invalid_type"] : System.Array.Empty<string>()), name);
                if (field.TryGetProperty("maxLength", out var max))
                {
                    Assert.That(await ErrorsAsync(name, JsonSerializer.Serialize(new string('a', max.GetInt32()))), Is.Empty, name);
                    Assert.That(await ErrorsAsync(name, JsonSerializer.Serialize(new string('a', max.GetInt32() + 1))), Is.EqualTo(new[] { name + ":too_long" }), name);
                }
                else if (type is "text" or "html") Assert.That(await ErrorsAsync(name, JsonSerializer.Serialize(new string('a', 5000))), Is.Empty, name);
                if (type == "number")
                {
                    if (field.TryGetProperty("min", out var min)) Assert.That(await ErrorsAsync(name, (min.GetDecimal() - 1).ToString()), Is.EqualTo(new[] { name + ":out_of_range" }));
                    if (field.TryGetProperty("max", out var top)) Assert.That(await ErrorsAsync(name, (top.GetDecimal() + 1).ToString()), Is.EqualTo(new[] { name + ":out_of_range" }));
                    Assert.That(await ErrorsAsync(name, "1.234"), Is.EqualTo(field.TryGetProperty("decimals", out _) ? new[] { name + ":invalid_value" } : System.Array.Empty<string>()), name);
                }
                if (field.TryGetProperty("candidates", out var candidates))
                {
                    foreach (var candidate in candidates.EnumerateArray()) Assert.That(await ErrorsAsync(name, candidate.GetProperty("value").GetRawText()), Is.Empty, name);
                    Assert.That(await ErrorsAsync(name, "\"無い候補\""), Is.EqualTo(new[] { name + ":not_in_candidates" }), name);
                }
                if (field.TryGetProperty("search", out _))
                {
                    //一覧は行の有無だけ、添付は中の値で探す
                    var target = type == "file" ? name + ".fileName" : name;
                    var searched = await QueryRecordsAsync("Every", type == "list" ? $$"""{ "filter": { "field": "{{name}}", "comparison": "exists" } }"""
                        : $$"""{ "filter": { "field": "{{target}}", "comparison": "notEqual", "value": null }, "sort": ["{{target}}"] }""");
                    Assert.That(searched.Status, Is.EqualTo(200), $"{name}: {searched}");
                }
            }
        }

        [TestCase("2")]
        [TestCase("9")]
        [TestCase("1")]
        public async Task 画面へ送る設計から作っても同じになる(string user)
        {
            UserId = user;
            var transfer = DesignDataTransferLogic.CreateTransferDesignData(Design);
            var front = DesignDataTransferLogic.ToDesignData(new MemoryStream(DesignDataTransferLogic.ToBinary(DesignDataTransferLogic.AddResolvedPageFrames(transfer, Design.ResolvePageFrames(new UrlResolver(), null)))));
            Assert.That(front.Modules.Find("Every")!.DbTable, Is.EqualTo("*"));
            async Task<string> DescribeAsync(DesignData design)
            {
                var builder = new AppMetadataBuilder(design, Design.PageFrames, new MetadataAccess(OpenIO().AuthorizationChecker), includesScreens: false);
                var modules = new List<ModuleMetadata>();
                foreach (var module in await builder.ListAsync()) modules.Add((await builder.DescribeAsync(module.Name))!);
                return JsonSerializer.Serialize(modules, new JsonSerializerOptions { WriteIndented = true });
            }
            var text = await DescribeAsync(Design);
            Assert.That(await DescribeAsync(front), Is.EqualTo(text));
            Assert.That(text, Does.Not.Contain("Orders").And.Not.Contain("CustomerId"), "DB の名前は出ない");
        }

        [Test]
        public async Task 使えないモジュールは名前も出さない()
        {
            UserId = "1";
            var names = (await CallAsync((s, h) => s.GetModulesAsync(h), CreateHttp())).Json.GetProperty("modules").EnumerateArray().Select(e => e.GetProperty("name").GetString()).ToList();
            Assert.That(names, Does.Contain("Item").And.Not.Contain("Order"));
            var missing = await ModuleAsync("Order");
            Assert.That((missing.Status, missing.Code), Is.EqualTo((404, "module_not_found")));
            Assert.That((await ModuleAsync("Nothing")).Code, Is.EqualTo("module_not_found"));
            Assert.That((await FieldsAsync("Item"))["Order"].TryGetProperty("link", out _), Is.False, "リンク先の名前を出さない");
            Assert.That((await OpenApiAsync("Order")).Code, Is.EqualTo("module_not_found"));
            Assert.That((await OpenApiAsync()).ToString(), Does.Not.Contain("Order.").And.Not.Contain("listOrder"));

            //使えなくなったユーザー
            UserId = "0";
            Assert.That((await ModuleAsync("Item")).Status, Is.EqualTo(403));
            Assert.That((await OpenApiAsync()).Status, Is.EqualTo(403));

            //読めないが追加だけできるモジュール
            UserId = "1";
            Design.Modules.Find("Customer")!.UserReadCondition.ModuleName = "AppUser";
            Design.Modules.Find("Customer")!.UserReadCondition.Condition = Match("Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(5));
            var customer = (await ModuleAsync("Customer")).Json;
            Assert.That((Has(customer, "canRead"), Has(customer, "canCreate"), Has(customer, "canUpdate"), Has(customer, "canDelete")), Is.EqualTo((false, true, false, false)));
            Assert.That((await CreateAsync("Customer", """{ "fields": { "Name": "a" } }""")).Status, Is.EqualTo(201));
            Assert.That((await FieldsAsync("Customer")).Values.Where(e => Has(e, "readOnly")).Select(e => e.GetProperty("name").GetString()), Is.Empty, "読めも書けもしない項目は出ない");
            var paths = (await OpenApiAsync("Customer")).Json.GetProperty("paths");
            Assert.That(paths.GetProperty("/records/Customer").EnumerateObject().Select(e => e.Name), Is.EqualTo(new[] { "post" }));
            Assert.That(paths.TryGetProperty("/records/Customer/{id}", out _), Is.False);
        }

        [Test]
        public async Task 行を追加できない一覧と埋め込みは_追加の本文に出ない()
        {
            var every = Design.Modules.Find("Every")!;
            every.Fields.OfType<ListFieldDesign>().Single(e => e.Name == "Lines").CanCreate = false;
            Design.Modules.Find("Address")!.CanCreate = false;
            var document = (await OpenApiAsync("Every")).Json;
            Assert.That(InvalidSchemas(document), Is.Empty);
            JsonElement Properties(string use) => document.GetProperty("components").GetProperty("schemas").GetProperty("Every." + use).GetProperty("properties");
            Assert.That(Properties("NewFields").EnumerateObject().Select(e => e.Name), Does.Not.Contain("Lines").And.Not.Contain("Address").And.Contain("AllNotes"));
            Assert.That(Properties("UpdateFields").EnumerateObject().Select(e => e.Name), Does.Contain("Lines").And.Contain("Address"));
        }

        [Test]
        public async Task 小数の桁は_浮動小数でも正しい値を落とさない書き方()
        {
            var document = (await OpenApiAsync("Every")).Json;
            Assert.That(document.GetRawText(), Does.Not.Contain("multipleOf"));
            var fields = document.GetProperty("components").GetProperty("schemas").GetProperty("Every.NewFields").GetProperty("properties");
            Assert.That(fields.GetProperty("Whole").GetProperty("type")[0].GetString(), Is.EqualTo("integer"));
            Assert.That(fields.GetProperty("Num").GetProperty("description").GetString(), Does.Contain("2"));
        }

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(false, false)]
        public async Task 除外モードの権限は_PermissionFieldの位置によらず効く(bool isFirst, bool isRead)
        {
            var rule = new PermissionFieldDesign { Name = "Rule", IsExcludeMode = true, TargetFields = { "Open" } };
            (isRead ? rule.ReadCondition : rule.WriteCondition).Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            var module = Module("Guarded", "Customers", Id(), new TextFieldDesign { Name = "Secret", DbColumn = "Name" }, new TextFieldDesign { Name = "Open", DbColumn = "Name" });
            module.Fields.Insert(isFirst ? 0 : module.Fields.Count, rule);
            Design.AddModule(module);
            var fields = await FieldsAsync("Guarded");
            Assert.That(fields.ContainsKey("Secret"), Is.EqualTo(!isRead));
            if (!isRead) Assert.That(Has(fields["Secret"], "readOnly"));
            Assert.That(Has(fields["Open"], "readOnly"), Is.False);
            Assert.That(fields.ContainsKey("Rule"), Is.False);
        }

        [Test]
        public async Task 権限の答えは_1項目ずつ本体に聞いた答えと同じ()
        {
            var random = new Random(1);
            var denied = 0;
            for (var i = 0; i < 80; i++)
            {
                var json = new JsonFieldDesign { Name = "Js", DbColumn = "Js" };
                json.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "size", NodeType = JsonNodeType.Number }, new() { Key = "tag", NodeType = JsonNodeType.Text }]);
                var module = Module("Random" + i, "Every", Id(), Version(), Text("Name"), Text("Note"), Text("Once"), json, new NumberFieldDesign { Name = "Size", DbColumn = "Js/size" }, new TextFieldDesign { Name = "Tag", DbColumn = "tag" },
                    new FileFieldDesign { Name = "File", StorageName = "S", DbColumnFileName = "tag", DbColumnFileGuid = "FileGuid" }, new TextFieldDesign { Name = "UpdatedAt", DbColumn = "UpdatedAt" });
                var names = module.Fields.Select(e => e.Name).Concat(["Rule0", "Rule1", "Nothing"]).ToList();
                for (var n = random.Next(1, 4); n > 0; n--)
                {
                    var rule = new PermissionFieldDesign { Name = "Rule" + n, IsExcludeMode = random.Next(2) == 0, TargetFields = names.Where(_ => random.Next(4) == 0).ToList() };
                    foreach (var condition in new[] { rule.ReadCondition, rule.WriteCondition })
                        condition.Condition = random.Next(4) switch
                        {
                            0 => null,
                            1 => Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20)),
                            2 => Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(0)),
                            _ => Match("Name.Value", MatchComparison.Equal, MultiTypeValue.Create("a")),
                        };
                    module.Fields.Insert(random.Next(module.Fields.Count + 1), rule);
                }
                Design.AddModule(module);
                var access = new MetadataAccess(OpenIO().AuthorizationChecker);
                var described = (await new AppMetadataBuilder(Design, Design.PageFrames, access, includesScreens: false).DescribeAsync(module.Name))!.Fields!.ToDictionary(e => e.Name);
                foreach (var field in module.Fields.Where(e => e is not PermissionFieldDesign && e.Name != "OptimisticLocking"))
                {
                    var message = $"{i} {field.Name}: {string.Join(" / ", module.Fields.OfType<PermissionFieldDesign>().Select(e => $"{e.IsExcludeMode} [{string.Join(",", e.TargetFields)}]"))}";
                    var canRead = await access.CanReadAsync(module, field);
                    Assert.That(described.ContainsKey(field.Name), Is.EqualTo(canRead), message);
                    if (!canRead) denied++;
                    else if (field.Name is not ("Id" or "UpdatedAt")) Assert.That(described[field.Name].ReadOnly, Is.EqualTo(!await access.CanWriteAsync(module, field)), message);
                }
            }
            Assert.That(denied, Is.GreaterThan(50));
        }

        [Test]
        public async Task 読めない項目の名前は_ほかの属性や誤りにも出ない()
        {
            PermissionFieldDesign Hide(params string[] names)
            {
                var rule = new PermissionFieldDesign { Name = "HideRule", TargetFields = [.. names] };
                rule.ReadCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
                return rule;
            }
            Design.Modules.Find("Pair")!.Fields.Add(Hide("K1"));
            Design.Modules.Find("Code")!.Fields.Add(Hide("Name"));
            Design.Modules.Find("Note")!.Fields.Add(Hide("EveryId"));
            Design.Modules.Find("Address")!.Fields.Add(Hide("City"));
            Design.Modules.Find("Every")!.Fields.Add(new LinkFieldDesign { Name = "ByName", DbColumn = "Creator", SearchCondition = new SearchCondition("Code"), ValueVariable = "Name.Value", DisplayTextVariable = "Name.Value" });

            async Task CheckAsync(bool isShown)
            {
                var pair = (await ModuleAsync("Pair")).Json;
                Assert.That(pair.GetProperty("idFields").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(isShown ? new[] { "K1", "K2" } : ["K2"]));
                var fields = await FieldsAsync("Every");
                AssertJson(fields["ByName"].GetProperty("link"), isShown ? """{ "module": "Code", "valueField": "Name", "displayField": "Name" }""" : """{ "module": "Code" }""", "link");
                Assert.That(fields["AllNotes"].GetProperty("list").TryGetProperty("presetFields", out _), Is.EqualTo(isShown));
                var document = (await OpenApiAsync("Every,Pair")).Json;
                AssertValid(document, "api.Module", (await ModuleAsync("Every")).Json);
                Assert.That(document.GetRawText().Contains("\"K1\""), Is.EqualTo(isShown));
                var access = new MetadataAccess(OpenIO().AuthorizationChecker);
                var text = await DesignDescriber.DescribeModuleAsync(Design, "Every", 0, access, includesScreens: true);
                Assert.That(text, Does.Contain(isShown ? "リンク → Code.Name (表示は Name)" : "ByName Link, リンク → Code" + Environment.NewLine));
                Assert.That((await DesignDescriber.DescribeModuleAsync(Design, "Pair", 0, access, includesScreens: true))!.Contains("K1"), Is.EqualTo(isShown));
            }
            await CheckAsync(isShown: false);

            //書こうとしたときの誤り: 必須・一覧の条件で入る値
            foreach (var reply in new[] { await CreateAsync("Address", """{ "fields": {} }"""), await CreateAsync("Every", CreateBody("AllNotes", """[ { "fields": { "Body": "メモ" } } ]""")) })
            {
                Assert.That((reply.Status, reply.Errors.Single().Split(':')[1]), Is.EqualTo((400, "not_allowed")), reply.ToString());
                Assert.That(reply.ToString(), Does.Not.Contain("City").And.Not.Contain("EveryId"));
            }

            UserId = "9";
            await CheckAsync(isShown: true);
            Assert.That((await CreateAsync("Address", """{ "fields": {} }""")).Errors, Is.EqualTo(new[] { "City:required" }));
        }

        [Test]
        public async Task 書けない必須の項目は_AIの説明で必須と書かない()
        {
            Design.Modules.Find("Every")!.Fields.OfType<TextFieldDesign>().Single(e => e.Name == "UpperOnly").IsRequired = true;
            var text = await DesignDescriber.DescribeModuleAsync(Design, "Every", 0, new MetadataAccess(OpenIO().AuthorizationChecker), includesScreens: true);
            Assert.That(text, Does.Contain("- UpperOnly Text, 書けない").And.Contain("- Name [名前] Text, 必須"));
        }

        [Test]
        public async Task 名前がIdでないIdFieldも_応答のスキーマに出る()
        {
            Design.AddModule(Module("TwoIds", "Customers", Id(), new IdFieldDesign { Name = "Other", DbColumn = "Name", IsManualInput = true }));
            var record = await GetAsync("TwoIds", "1");
            Assert.That(record.Fields.TryGetProperty("Other", out _), record.ToString());
            var document = (await OpenApiAsync("TwoIds")).Json;
            foreach (var use in new[] { "Fields", "UpdateFields" })
                Assert.That(document.GetProperty("components").GetProperty("schemas").GetProperty("TwoIds." + use).GetProperty("properties").EnumerateObject().Select(e => e.Name), Is.EqualTo(new[] { "Other" }), use);
            AssertValid(document, "TwoIds.Record", record.Json);
        }

        [Test]
        public async Task 今と同じ内容なら304()
        {
            var http = CreateHttp();
            var first = await CallAsync((s, h) => s.GetModuleAsync(h, "Every"), http);
            var tag = first.Headers.ETag.ToString();
            Assert.That(first.Headers.CacheControl.ToString(), Is.EqualTo("private, no-cache"));
            Assert.That(first.Headers.Vary.ToString(), Does.Contain("Authorization"));

            async Task<Reply> AgainAsync(string match)
            {
                var request = CreateHttp();
                request.Request.Headers.IfNoneMatch = match;
                return await CallAsync((s, h) => s.GetModuleAsync(h, "Every"), request);
            }
            foreach (var match in new[] { tag, "W/" + tag, "\"x\", " + tag, "*" })
            {
                var same = await AgainAsync(match);
                Assert.That((same.Status, same.Content.Length, same.Headers.ETag.ToString()), Is.EqualTo((304, 0, tag)), match);
            }
            Assert.That((await AgainAsync("\"x\"")).Status, Is.EqualTo(200));
            UserId = "9";
            Assert.That((await AgainAsync(tag)).Status, Is.EqualTo(200), "見える項目が違う人");
            UserId = "2";
            Design.Modules.Find("Every")!.Fields.OfType<NumberFieldDesign>().First().Max = 5;
            Assert.That((await AgainAsync(tag)).Status, Is.EqualTo(200), "設計が変わった");
        }

        [Test]
        public async Task 現在のユーザーとつないだクライアント()
        {
            Options.ApplicationName = "受注";
            var me = await CallAsync((s, h) => s.GetMeAsync(h), CreateHttp());
            Assert.That(me.Status, Is.EqualTo(200), me.ToString());
            Assert.That(me.Json.GetProperty("user").GetProperty("id").GetString(), Is.EqualTo("2"));
            Assert.That(me.Json.GetProperty("app").GetString(), Is.EqualTo("受注"));
            Assert.That(TimeZoneInfo.FindSystemTimeZoneById(me.Json.GetProperty("timeZone").GetString()!).BaseUtcOffset, Is.EqualTo(TimeZoneInfo.Local.BaseUtcOffset));
            Assert.That(me.Json.GetProperty("timeZone").GetString(), OperatingSystem.IsWindows() && TimeZoneInfo.Local.Id == "Tokyo Standard Time" ? Is.EqualTo("Asia/Tokyo") : Is.Not.Empty);
            Assert.That(me.Json.GetProperty("utcOffset").GetString(), Is.EqualTo(DateTimeOffset.Now.ToString("zzz")));
            Assert.That(me.Json.GetProperty("apiVersion").GetString(), Is.EqualTo("1"));
            UserId = "0";
            Assert.That((await CallAsync((s, h) => s.GetMeAsync(h), CreateHttp())).Status, Is.EqualTo(403));
        }

        [Test]
        public async Task AIの道具の説明にも_書くのに要る事実が出る()
        {
            var access = new MetadataAccess(OpenIO().AuthorizationChecker);
            var text = (await DesignDescriber.DescribeModuleAsync(Design, "Every", 0, access, includesScreens: true))!;
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            Assert.That(lines, Is.SupersetOf(new[]
            {
                "操作: 参照・追加・更新・削除できる", "Id: 自動で決まる", "版: あり (更新・削除には、読んだときの version が要る)",
                "- Name [名前] Text, 必須, 10 文字まで", "- Num Number, 範囲 0 ～ 1000, 小数 2 桁まで", "- Utc DateTime, UTC の日時", "- Local DateTime, サーバーの現地時刻 (" + ServerTimeZone.Name + " " + ServerTimeZone.Offset + ")", "- AtUtc Time, UTC の時刻",
                "- Color2 RadioGroup, 候補値: r=赤, b=青", "- File File, 100 バイトまで, 拡張子 txt md", "- Secret Password, 値は読めない", "- UnusedSecret Password, 保存されない (読み書きの対象ではない)",
                "- Js Json, キー: size, tag", "- Rows List, 行 → RowOfJson, 書いた行が全部になる (書かない行は消える)", "  - Label [札] text, 5 文字まで", "- Once Text, 追加のときだけ書ける", "- UpperOnly Text, 書けない",
                "- RowRule Text, 読める・書けるかはレコードの内容でも変わる", "- Lines List, 行 → Line, 行を追加・更新・削除できる, 行の EveryId は書かなくてよい (一覧の条件の値が入る)", "- Customer Link, リンク → Customer.Id (表示は Name)",
            }));
            Assert.That(text, Does.Not.Contain("- Hidden Text").And.Not.Contain("OnlyOnScreen").And.Not.Contain("Addresses"));
            Assert.That(lines, Does.Contain("- Picked Select, リンク → Customer.Id (表示は Name)"));

            //見えない項目の名前は、意味検索の元の項目・リンクの表示の項目としても出ない
            Design.Modules.Find("Every")!.Fields.OfType<SemanticSearchFieldDesign>().Single().SourceFields = ["Name", "Hidden"];
            Design.Modules.Find("Customer")!.Fields.Insert(0, new PermissionFieldDesign { Name = "NameRule", TargetFields = { "Name" }, ReadCondition = { Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20)) } });
            text = (await DesignDescriber.DescribeModuleAsync(Design, "Every", 0, access, includesScreens: true))!;
            Assert.That(text, Does.Contain("文章にした項目 [Name] を").And.Not.Contain("Hidden,").And.Not.Contain("Hidden]"));
            Assert.That(text, Does.Contain("リンク → Customer.Id").And.Not.Contain("表示は Name"));
            Assert.That(await DesignDescriber.DescribeModuleAsync(Design, "Nothing", 0, access, includesScreens: true), Is.Null);

            UserId = "1";
            access = new MetadataAccess(OpenIO().AuthorizationChecker);
            Assert.That(await DesignDescriber.DescribeModuleAsync(Design, "Order", 0, access, includesScreens: true), Is.Null, "使えないモジュール");
            Assert.That(await DesignDescriber.DescribeModuleAsync(Design, "Item", 0, access, includesScreens: true), Does.Not.Contain("→ Order"));
        }

        //判定したモジュールを数える
        sealed class CountingAccess(IMetadataAccess access) : IMetadataAccess
        {
            public HashSet<string> Modules { get; } = [];
            public Task<bool> CanReadAsync(ModuleDesign module) { Modules.Add(module.Name); return access.CanReadAsync(module); }
            public Task<bool> CanWriteAsync(ModuleDesign module) { Modules.Add(module.Name); return access.CanWriteAsync(module); }
            public Task<bool> CanReadAsync(ModuleDesign module, FieldDesignBase field) => access.CanReadAsync(module, field);
            public Task<bool> CanWriteAsync(ModuleDesign module, FieldDesignBase field) => access.CanWriteAsync(module, field);
        }

        [Test]
        public async Task AIの道具の説明は_関係するモジュールの権限だけを判定する()
        {
            var access = new CountingAccess(new MetadataAccess(OpenIO().AuthorizationChecker));
            var text = await DesignDescriber.DescribeModuleAsync(Design, "Customer", 0, access, includesScreens: true);
            Assert.That(text, Does.StartWith("# モジュール Customer"));
            Assert.That(access.Modules, Does.Contain("Customer").And.Not.Contain("Every").And.Not.Contain("Order"));

            //大文字小文字の違いでも引ける
            Assert.That(await DesignDescriber.DescribeModuleAsync(Design, "customer", 0, access, includesScreens: true), Is.EqualTo(text));
        }

        //文書の中のスキーマで検査する
        static EvaluationResults Evaluate(JsonElement document, string schema, JsonElement value)
        {
            var schemas = document.GetProperty("components").GetProperty("schemas").GetRawText().Replace("#/components/schemas/", "#/$defs/");
            return JsonSchema.FromText($$"""{ "$ref": "#/$defs/{{schema}}", "$defs": {{schemas}} }""").Evaluate(value, new EvaluationOptions { OutputFormat = global::Json.Schema.OutputFormat.List, RequireFormatValidation = true });
        }

        static string Text(EvaluationResults result) => string.Join("\n", result.Details.Where(e => e.HasErrors).Select(e => $"{e.InstanceLocation} {e.EvaluationPath}: {string.Join(" ", e.Errors!.Values)}"));

        static void AssertValid(JsonElement document, string schema, JsonElement value, bool isValid = true)
        {
            var result = Evaluate(document, schema, value);
            Assert.That(result.IsValid, Is.EqualTo(isValid), $"{schema}: {value.GetRawText()}\n{Text(result)}");
        }

        //components.schemas と、口に書いたスキーマ (引数・本文・応答・ヘッダー) のうち、メタスキーマに合わないもの
        static List<string> InvalidSchemas(JsonElement document)
        {
            var schemas = document.GetProperty("components").GetProperty("schemas").EnumerateObject().Select(e => (Path: e.Name, Schema: e.Value)).ToList();
            foreach (var part in document.EnumerateObject()) Collect(part.Name, part.Value);
            return schemas.Select(e => (e.Path, Result: MetaSchemas.Draft202012.Evaluate(e.Schema, new EvaluationOptions { OutputFormat = global::Json.Schema.OutputFormat.List }))).Where(e => !e.Result.IsValid).Select(e => $"{e.Path}: {Text(e.Result)}").ToList();

            void Collect(string path, JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.Array) foreach (var (item, i) in element.EnumerateArray().Select((e, i) => (e, i))) Collect(path + "/" + i, item);
                if (element.ValueKind != JsonValueKind.Object || path == "components/schemas") return;
                foreach (var property in element.EnumerateObject())
                    if (property.Name == "schema") schemas.Add((path, property.Value));
                    else Collect(path + "/" + property.Name, property.Value);
            }
        }

        static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

        [Test]
        public async Task OpenAPIの文書は検査を通る()
        {
            var reply = await OpenApiAsync();
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            var result = OpenApiDocument.Parse(reply.Json.GetRawText(), "json", new OpenApiReaderSettings());
            Assert.That(result.Diagnostic!.Errors.Select(e => e.ToString()), Is.Empty);
            Assert.That(result.Diagnostic.Warnings.Select(e => e.ToString()), Is.Empty);
            Assert.That(result.Diagnostic.SpecificationVersion, Is.EqualTo(OpenApiSpecVersion.OpenApi3_1));
            var operations = result.Document!.Paths.SelectMany(e => e.Value.Operations!.Values).ToList();
            Assert.That(operations.Select(e => e.OperationId), Is.Unique);
            Assert.That(operations.Select(e => e.OperationId), Is.All.Match("^[A-Za-z0-9_]+$"));
            Assert.That(result.Document.Paths.Keys, Is.SupersetOf(new[] { "/records/Every", "/records/Every/{id}", "/records/Every/by/{field}/{value}", "/records/Every/files/File", "/records/Every/{id}/files/File", "/batch", "/me" }));
            Assert.That(result.Document.Paths.Keys, Does.Not.Contain("/records/Every/files/Blob").And.Not.Contain("/records/RowOfJson"));
            Assert.That(result.Document.Paths["/records/Closed"].Operations!.Keys, Is.EqualTo(new[] { HttpMethod.Get }));
            Assert.That(reply.Json.GetProperty("servers")[0].GetProperty("url").GetString(), Does.EndWith("/api/v1"));

            //スキーマは全部、JSON Schema 2020-12 の書き方に合う (空の anyOf などが無い)
            Assert.That(InvalidSchemas(reply.Json), Is.Empty);
            Assert.That(InvalidSchemas(Parse("""{ "paths": { "x": { "schema": { "anyOf": [] } } }, "components": { "schemas": { "A": { "type": "x" } } } }""")).Count(), Is.EqualTo(2));

            //例は、そのスキーマに合う
            foreach (var schema in reply.Json.GetProperty("components").GetProperty("schemas").EnumerateObject().Where(e => e.Value.TryGetProperty("examples", out _)))
                foreach (var example in schema.Value.GetProperty("examples").EnumerateArray()) AssertValid(reply.Json, schema.Name, example);

            //参照は全部ある
            var schemas = reply.Json.GetProperty("components").GetProperty("schemas").EnumerateObject().Select(e => e.Name).ToHashSet();
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(reply.Json.GetRawText(), "#/components/schemas/([^\"]+)")) Assert.That(schemas, Does.Contain(match.Groups[1].Value));
        }

        [TestCase("2")]
        [TestCase("9")]
        public async Task 実際の応答と本文がスキーマに合う(string user)
        {
            UserId = user;
            var document = (await OpenApiAsync()).Json;
            var fields = await FieldsAsync("Every");
            var samples = await SamplesAsync();
            var all = $$"""{ "fields": { {{string.Join(", ", fields.Where(e => !Has(e.Value, "readOnly")).Select(e => $"\"{e.Key}\": {samples[e.Key].Write}"))}} } }""";
            AssertValid(document, "Every.Create", Parse(all));
            var created = await CreateAsync("Every", all);
            Assert.That(created.Status, Is.EqualTo(201), created.ToString());
            AssertValid(document, "api.Saved", created.Json);

            //書いた例の 1 つずつ
            foreach (var (name, field) in fields.Where(e => !Has(e.Value, "readOnly")))
            {
                AssertValid(document, "Every.Create", Parse(CreateBody(name, samples[name].Write)));
                AssertValid(document, "Every.Update", Parse($$"""{ "version": "*", "fields": { "{{name}}": {{(Has(field, "createOnly") ? samples[name].Read : samples[name].Write)}} } }"""));
            }

            //読んだものは応答のスキーマに合い、そのまま更新の本文としても合い、実際に通る
            var record = await GetAsync("Every", created.Id);
            AssertValid(document, "Every.Record", record.Json);
            AssertValid(document, "Every.Update", record.Json);
            AssertValid(document, "Every.Upsert", record.Json);
            var again = await UpdateAsync("Every", created.Id, record.Json.GetRawText());
            Assert.That(again.Status, Is.EqualTo(200), again.ToString());
            var minimum = await CreateAsync("Every", CreateBody("Name", "\"a\""));
            AssertValid(document, "Every.Record", (await GetAsync("Every", minimum.Id)).Json);

            AssertValid(document, "Every.List", (await ListAsync("Every")).Json);
            var linked = (await ListAsync("Every", "fields=Name,Customer.Name,Lines.Product")).Json;
            AssertValid(document, "Every.List", linked);
            AssertValid(document, "Every.Update", linked.GetProperty("records")[0]);
            foreach (var (module, id) in new[] { ("Customer", "1"), ("Item", "1"), ("Code", "B"), ("Pair", "x-1") }) AssertValid(document, module + ".Record", (await GetAsync(module, id)).Json);

            var aggregate = """{ "groupBy": [ { "field": "Customer" } ], "measures": [ { "function": "count" }, { "function": "sum", "field": "Num" } ], "having": [ { "measureIndex": 0, "comparison": "greaterThan", "value": 0 } ], "sort": [ { "target": "measure", "index": 0, "descending": true } ] }""";
            AssertValid(document, "api.Aggregate", Parse(aggregate));
            AssertValid(document, "api.AggregateResult", (await AggregateAsync("Every", aggregate)).Json);
            var query = """{ "filter": [ { "field": "Kind", "comparison": "in", "value": [ "10" ] }, { "or": [ { "field": "Name", "comparison": "like", "value": "な" } ], "not": false } ], "sort": [ "-Name" ], "fields": [ "Name" ], "limit": 3 }""";
            AssertValid(document, "api.Query", Parse(query));
            AssertValid(document, "Every.List", (await QueryRecordsAsync("Every", query)).Json);
            var operations = """{ "operations": [ { "method": "create", "module": "Customer", "ref": "c", "fields": { "Name": "a" } }, { "method": "update", "module": "Every", "id": "1", "version": "*", "fields": { "Customer": { "ref": "c" } } } ] }""";
            AssertValid(document, "api.Batch", Parse(operations));
            var batch = await CallAsync((s, h) => s.BatchAsync(h), CreateHttp(body: Json(operations)));
            Assert.That(batch.Status, Is.EqualTo(200), batch.ToString());
            AssertValid(document, "api.BatchResult", batch.Json);
            AssertValid(document, "api.UploadedFile", (await UploadAsync("Every", "File", "a.txt", "abc")).Json);
            AssertValid(document, "api.Problem", (await CreateAsync("Every", """{ "fields": { "Num": -1 } }""")).Json);
            AssertValid(document, "api.Me", (await CallAsync((s, h) => s.GetMeAsync(h), CreateHttp())).Json);
            AssertValid(document, "api.ModuleList", (await CallAsync((s, h) => s.GetModulesAsync(h), CreateHttp())).Json);
            AssertValid(document, "api.Module", (await ModuleAsync("Every")).Json);
        }

        [TestCase("""{ "fields": {} }""")]
        [TestCase("""{ "fields": { "Name": null } }""")]
        [TestCase("""{ "fields": { "Name": "" } }""")]
        [TestCase("""{ "fields": { "Name": "12345678901" } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Num": 1001 } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Whole": 1.5 } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Secret": "" } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Secret": null } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Num": "1" } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Kind": "30" } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Day": "4/1" } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Local": "x" } }""")]
        [TestCase("""{ "fields": { "Name": "a", "UpperOnly": "x" } }""")]
        [TestCase("""{ "fields": { "Name": "a", "CreatedAt": "2026-04-01T00:00:00Z" } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Nothing": 1 } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Js": { "size": 10 } } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Lines": [ { "fields": {} } ] } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Lines": [ { "fields": { "Product": "a", "Qty": 0 } } ] } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Rows": [ { "fields": { "Label": "123456" } } ] } }""")]
        [TestCase("""{ "fields": { "Name": "a", "Address": { "fields": { "City": null } } } }""")]
        [TestCase("""{ "fields": { "Name": "a", "File": { "fileName": "a.txt", "content": "AQID" } } }""")]
        [TestCase("""{ "fields": { "Name": "a" }, "other": 1 }""")]
        public async Task スキーマに合わない本文は_APIも断る(string body)
        {
            AssertValid((await OpenApiAsync("Every")).Json, "Every.Create", Parse(body), isValid: false);
            Assert.That((await CreateAsync("Every", body)).Status, Is.AnyOf(400, 403));
        }

        [Test]
        public async Task 名前に英数字以外があっても_参照と番号は英数字だけで重ならない()
        {
            Design.AddModule(Module("受注", "Customers", Id(), Text("Name"), new FileFieldDesign { Name = "写真", StorageName = "S", DbColumnFileName = "Name" }));
            Design.AddModule(Module("A_B", "Customers", Id(), new FileFieldDesign { Name = "C", StorageName = "S", DbColumnFileName = "Name" }));
            Design.AddModule(Module("A", "Customers", Id(), new FileFieldDesign { Name = "B_C", StorageName = "S", DbColumnFileName = "Name" }));
            Assert.That(OpenApiBuilder.Ascii("_x53D7"), Is.Not.EqualTo(OpenApiBuilder.Ascii("受")));
            var reply = await OpenApiAsync("受注,A_B,A");
            var result = OpenApiDocument.Parse(reply.Json.GetRawText(), "json", new OpenApiReaderSettings());
            Assert.That(result.Diagnostic!.Errors, Is.Empty);
            Assert.That(result.Document!.Paths.SelectMany(e => e.Value.Operations!.Values).Select(e => e.OperationId), Is.Unique.And.All.Match("^[A-Za-z0-9_]+$"));
            Assert.That(result.Document.Paths.Keys, Does.Contain("/records/%E5%8F%97%E6%B3%A8/{id}/files/%E5%86%99%E7%9C%9F"));
            Assert.That(result.Document.Components!.Schemas!.Keys, Is.All.Match(@"^[A-Za-z0-9_.\-]+$"));
        }

        [Test]
        public async Task モジュールが互いを指していても止まる()
        {
            //注文 → 明細 → 部品 → 明細…、社員 → 部下 (自分)
            Design.Modules.Find("Part")!.Fields.Add(new ListFieldDesign { Name = "Loop", CanCreate = true, SearchCondition = new SearchCondition("Item") { Condition = Bind("Product.Value", "Name.Value") } });
            Design.Modules.Find("Customer")!.Fields.Add(new ListFieldDesign { Name = "Same", CanCreate = true, CanUpdate = true, SearchCondition = new SearchCondition("Customer") { Condition = Bind("Name.Value", "Name.Value") } });
            var document = (await OpenApiAsync("Order,Customer")).Json;
            Assert.That(OpenApiDocument.Parse(document.GetRawText(), "json", new OpenApiReaderSettings()).Diagnostic!.Errors, Is.Empty);
            var schemas = document.GetProperty("components").GetProperty("schemas").EnumerateObject().Select(e => e.Name).ToList();
            Assert.That(schemas, Does.Contain("Part.NewFields").And.Contain("Item.UpdateFields"));
            Assert.That(document.GetProperty("paths").TryGetProperty("/records/Item", out _), Is.False, "口は、指定したモジュールの分だけ");
            AssertValid(document, "Order.Update", Parse("""{ "fields": { "Items": [ { "fields": { "Product": "a", "Parts": [ { "fields": { "Name": "b", "Loop": [ { "fields": { "Product": "c" } } ] } } ] } } ] } }"""));
        }

        [Test]
        public async Task 項目のあるモジュールが数百あっても待たせない()
        {
            for (var i = 0; i < 400; i++)
            {
                var module = Module("M" + i, "Customers", Id(), Version(),
                    Link("Next", "Name", "M" + (i + 1) % 400, "F0"),
                    new ListFieldDesign { Name = "Rows", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("M" + (i * 7 + 1) % 400) { Condition = Bind("Next.Value", "Id.Value") } });
                for (var n = 0; n < 40; n++)
                {
                    var select = new SelectFieldDesign { Name = "S" + n, DbColumn = "S" + n };
                    if (n % 8 == 0) select.Candidates.AddRange(Enumerable.Range(0, 10).Select(e => $"候補{e},{e}"));
                    module.Fields.Add(n % 8 == 0 ? select : n % 3 == 0 ? new NumberFieldDesign { Name = "F" + n, DbColumn = "F" + n, Min = 0 } : new TextFieldDesign { Name = "F" + n, DbColumn = "F" + n, MaxLength = 50, DisplayName = "項目" + n });
                }
                if (i % 4 == 0) module.Fields.Add(new PermissionFieldDesign { Name = "P", TargetFields = { "F1" }, WriteCondition = { Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20)) } });
                Design.AddModule(module);
            }
            for (var i = 0; i < 2; i++)
            {
                var watch = Stopwatch.StartNew();
                var modules = await CallAsync((s, h) => s.GetModulesAsync(h), CreateHttp());
                TestContext.Out.WriteLine($"modules: {watch.ElapsedMilliseconds} ms, {modules.Content.Length / 1024} KB");
                watch.Restart();
                await ModuleAsync("M0");
                TestContext.Out.WriteLine($"module: {watch.ElapsedMilliseconds} ms");
                watch.Restart();
                var one = await CallAsync((s, h) => s.GetOpenApiAsync(h), CreateHttp("/api/v1/openapi.json", "?modules=Every"));
                TestContext.Out.WriteLine($"openapi (Every): {watch.ElapsedMilliseconds} ms, {one.Content.Length / 1024} KB");
                watch.Restart();
                var all = await OpenApiAsync();
                TestContext.Out.WriteLine($"openapi (all): {watch.ElapsedMilliseconds} ms, {all.Content.Length / 1024} KB");
                Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(10));
            }
        }
    }
}
