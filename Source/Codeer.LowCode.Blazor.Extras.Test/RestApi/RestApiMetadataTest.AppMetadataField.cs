using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.DesignLogic.Transfer;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>
    /// AppMetadataField (ブラウザで作る説明) のテスト。画面へ送られる設計だけから作った内容を、サーバーの API が同じユーザーに返す内容と突き合わせ、
    /// JSON の見本を JsonTransferField に入れて保存できることを確かめる。
    /// </summary>
    public partial class RestApiMetadataTest
    {
        async Task<DbClientServices> CreateClientAsync(Action<AppMetadataFieldDesign>? setup = null)
        {
            var field = new AppMetadataFieldDesign { Name = "Meta" };
            setup?.Invoke(field);
            Design.AddModule(new ModuleDesign { Name = "Bar", Fields = { field } });
            foreach (var name in new[] { "Every", "Order" })
            {
                var module = Design.Modules.Find(name)!;
                module.Fields.Add(new JsonTransferFieldDesign { Name = "Json" });
                var layout = new DetailLayoutDesign();
                layout.DataOnlyFields.AddRange(module.Fields.Select(e => e.Name));
                module.DetailLayouts[""] = layout;
            }
            Design.Modules.Find("Note")!.ListLayouts[""] = ListLayout("Body");
            Design.Modules.Find("Item")!.ListLayouts[""] = ListLayout("Product", "Qty");

            var frame = new PageFrameDesign { Name = "Main", IsApplicationRoot = true, Header = { ModuleName = "Bar", Links = { new PageLink { Module = "Customer", Title = "顧客", ModuleUrlSegment = "cust" } } } };
            frame.Left.Links.AddRange([new PageLink { Module = "Every", Title = "全部|の型" }, new PageLink { Module = "Order", Title = "受注" }]);
            ((IEditablePageFrameDesign)Design.PageFrames).Add(frame);

            var transfer = DesignDataTransferLogic.CreateTransferDesignData(Design);
            var front = DesignDataTransferLogic.ToDesignData(new MemoryStream(DesignDataTransferLogic.ToBinary(DesignDataTransferLogic.AddResolvedPageFrames(transfer, Design.ResolvePageFrames(new UrlResolver(), null)))));
            var client = new DbClientServices(front, () => OpenIO()) { CurrentUserId = UserId };
            client.CurrentUserData = (await OpenIO().GetListAsync(new SearchCondition { ModuleName = "AppUser", Condition = MultiMatchCondition.And(Match("Id.Value", MatchComparison.Equal, MultiTypeValue.Create(UserId))) }, 0)).Items.Single();
            return client;
        }

        static ListLayoutDesign ListLayout(params string[] names)
        {
            var layout = new ListLayoutDesign();
            layout.Elements.Add(names.Select(e => new ListElement { FieldName = e }).ToList());
            return layout;
        }

        //画面を使う相手への説明にだけあるもの: 画面だけのモジュール・レコードを持つかの印・画面での一覧の読み方
        static void RemoveScreens(JsonObject module)
        {
            Assert.That(module.Remove("hasRecords"));
            foreach (var list in (module["fields"]?.AsArray() ?? []).Select(e => e!["list"]).OfType<JsonObject>())
            {
                list.Remove("paged");
                if (list["fields"] != null) list.Remove("module");
            }
        }

        const string BaseUri = "https://app.example/sub/";

        static async Task<string> FileAsync(DbClientServices client) => await DocumentAsync(await MetaAsync(client));

        static async Task<string> DocumentAsync(AppMetadataField meta)
        {
            var (name, content) = (await meta.CreateFileAsync(BaseUri))!.Value;
            Assert.That(name, Is.EqualTo("app-guide.md"));
            return Encoding.UTF8.GetString(content.ToArray());
        }

        //ファイルに載っているモジュールの説明と見本 (人と AI が読むものそのまま)
        static Dictionary<string, (JsonObject Json, JsonObject? Template)> Read(string text)
        {
            var modules = new Dictionary<string, (JsonObject, JsonObject?)>();
            foreach (var section in text.Split("\n## "))
            {
                var blocks = section.Split("```json\n").Skip(1).Select(e => JsonNode.Parse(e[..e.IndexOf("\n```")])!.AsObject()).ToList();
                if (blocks.Count != 0) modules.Add((string)blocks[0]["name"]!, (blocks[0], blocks.ElementAtOrDefault(1)));
            }
            return modules;
        }

        static async Task<AppMetadataField> MetaAsync(DbClientServices client) => (await client.CreateNewAsync("Bar")).GetField<AppMetadataField>("Meta")!;

        [TestCase("1")]
        [TestCase("2")]
        [TestCase("9")]
        public async Task 画面の説明は_同じユーザーにAPIが返すものと一致する(string user)
        {
            UserId = user;
            var client = await CreateClientAsync();
            var text = await FileAsync(client);
            var modules = Read(text);
            Assert.That(modules.Keys, Does.Contain("Bar"));
            var server = (await CallAsync((s, h) => s.GetModulesAsync(h), CreateHttp())).Json.GetProperty("modules").EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToList();
            Assert.That(server.Count, Is.GreaterThan(10));
            Assert.That(modules.Where(e => (bool)e.Value.Json["hasRecords"]!).Select(e => e.Key), Is.EqualTo(server));
            foreach (var name in server)
            {
                RemoveScreens(modules[name].Json);
                AssertJson((await ModuleAsync(name)).Json, modules[name].Json.ToJsonString(), name);
            }
            Assert.That(client.ListCalls, Is.Empty, "サーバーに問い合わせない");
            Assert.That(text, Does.Not.Contain("CustomerId").And.Not.Contain("Extra/color").And.Not.Contain("cust\""), "DB の名前は出ない");
            if (user == "1") Assert.That(text, Does.Not.Contain("受注").And.Not.Contain("\"module\":\"Order\"").And.Not.Contain("\n## Order"));
        }

        [Test]
        public async Task 項目の権限の書き方ごとに_APIと一致する()
        {
            var every = Design.Modules.Find("Every")!;
            void Add(string name, Action<PermissionFieldDesign> setup)
            {
                var permission = new PermissionFieldDesign { Name = name };
                setup(permission);
                every.Fields.Add(permission);
            }
            var isHigh = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            Add("Json1", e => { e.TargetFields.Add("Js"); e.WriteCondition.Condition = isHigh; });
            Add("Either", e => { e.TargetFields.Add("Num"); e.ReadCondition.Condition = MultiMatchCondition.Or(isHigh, Match("Name.Value", MatchComparison.Equal, MultiTypeValue.Create("公開"))); });
            Add("Except", e =>
            {
                e.IsExcludeMode = true;
                e.TargetFields.AddRange(["Name", "Note", "Js", "Lines", "Customer", "Once"]);
                e.WriteCondition.Condition = isHigh;
            });
            foreach (var user in new[] { "2", "9" })
            {
                UserId = user;
                var client = await CreateClientAsync();
                var described = Read(await FileAsync(client))["Every"].Json;
                RemoveScreens(described);
                AssertJson((await ModuleAsync("Every")).Json, described.ToJsonString(), user);
                var isReadOnly = described["fields"]!.AsArray().ToDictionary(e => (string)e!["name"]!, e => e!["readOnly"] != null);
                Assert.That((isReadOnly["Size"], isReadOnly["Num"], isReadOnly["Name"], isReadOnly["Html"]), Is.EqualTo(user == "9" ? (false, false, false, false) : (true, true, false, true)));
            }
        }

        [Test]
        public async Task 見本に値を入れて_JsonTransferFieldに入れ_保存できる()
        {
            var client = await CreateClientAsync();
            var (described, sample) = Read(await FileAsync(client))["Every"];
            var template = sample!;
            var fields = template["Fields"]!.AsObject();
            var readOnly = described["fields"]!.AsArray().Where(e => e!["readOnly"] != null).Select(e => (string)e!["name"]!).ToList();
            Assert.That(fields.Select(e => e.Key), Is.EquivalentTo(described["fields"]!.AsArray().Select(e => (string)e!["name"]!).Except(readOnly).Except(["Id", "File", "Blob", "Js", "FreeJs", "Rows", "Lines"])));

            Assert.That(fields["AllNotes"]!.AsObject().Select(e => e.Key), Is.EqualTo(new[] { "Children", "TypeFullName" }));

            //そのまま入れても断られない (全部が空)
            var module = await client.CreateNewAsync("Every");
            var transfer = module.GetField<JsonTransferField>("Json")!;
            Assert.That((await transfer.SetJsonAsync(template.ToJsonString())).Message, Is.Not.Empty);

            var types = described["fields"]!.AsArray().ToDictionary(e => (string)e!["name"]!, e => e!);
            foreach (var name in fields.Select(e => e.Key).ToList())
            {
                if (fields[name]!["Children"] is { } rows)
                {
                    Assert.That(rows[0]!["Fields"]!.AsObject().Select(e => e.Key), Is.EqualTo(new[] { "Id", "Body" }), "親への結び付きは書かない");
                    rows[0]!["Fields"]!.AsObject().Remove("Id");
                    rows[0]!["Fields"]!["Body"]!["Value"] = "メモ";
                }
                else if (fields[name]!["Data"] is { } embedded) embedded["Fields"]!["City"]!["Value"] = "東京";
                else fields[name]!["Value"] = Sample(types[name]);
            }
            var result = await transfer.SetJsonAsync(template.ToJsonString());
            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(await module.SubmitAsync(), Is.True, string.Join("\n", client.Logger.ErrorList));

            var saved = await GetAsync("Every", module.GetIdText());
            Assert.That(saved.Status, Is.EqualTo(200));
            foreach (var name in fields.Select(e => e.Key))
            {
                if (name == "Secret") continue;
                if (name == "AllNotes") Assert.That(saved.Fields.GetProperty(name)[0].GetProperty("fields").GetProperty("Body").GetString(), Is.EqualTo("メモ"));
                else if (name == "Address") Assert.That(saved.Fields.GetProperty(name).GetProperty("fields").GetProperty("City").GetString(), Is.EqualTo("東京"));
                else if ((string)types[name]["type"]! == "datetime") Assert.That(saved.Fields.GetProperty(name).GetString(), Does.StartWith("2026-01-31T09:30:00"), name);
                else AssertJson(saved.Fields.GetProperty(name), Sample(types[name])!.ToJsonString(), name);
            }

            static JsonNode Sample(JsonNode field) => field["candidates"] is JsonArray candidates ? candidates[0]!["value"]!.DeepClone() : (string)field["type"]! switch
            {
                "number" => JsonValue.Create(3), "boolean" => JsonValue.Create(true), "date" => "2026-01-31", "time" => "09:30:00", "datetime" => "2026-01-31T09:30:00", "color" => "#ff0000", "html" => "<p>あ</p>", "link" or "select" => "1", _ => "あ",
            };
        }

        [Test]
        public async Task 今ある行は_見本のIdで突き合わせる()
        {
            var client = await CreateClientAsync();
            var template = Read(await FileAsync(client))["Order"].Template!;
            var items = template["Fields"]!["Items"]!.DeepClone();
            var row = items["Children"]![0]!["Fields"]!.AsObject();
            Assert.That(row.Select(e => e.Key), Is.EqualTo(new[] { "Id", "Product", "Qty" }), "親への結び付き (Order・Kind) と、行の中の一覧は書かない");
            var added = items["Children"]![0]!.DeepClone();
            (row["Id"]!["Value"], row["Product"]!["Value"], row["Qty"]!["Value"]) = ("1", "天板", 7);
            added["Fields"]!["Product"]!["Value"] = "新しい行"; //Id は null のまま
            added["Fields"]!["Qty"]!["Value"] = 2;
            items["Children"]!.AsArray().Add(added);
            template["Fields"] = new JsonObject { ["Items"] = items };

            var module = await client.OpenAsync("Order", "1");
            var result = await module.GetField<JsonTransferField>("Json")!.SetJsonAsync(template.ToJsonString());
            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(await module.SubmitAsync(), Is.True, string.Join("\n", client.Logger.ErrorList));
            var rows = await QueryAsync("SELECT * FROM Items WHERE OrderId = 1 ORDER BY Id");
            Assert.That(rows.Select(e => $"{e["Id"]}:{e["Kind"]}:{e["Product"]}:{e["Qty"]}"), Is.EqualTo(new[] { "1:A:天板:7", "3:B:別の種類:9", "5:A:新しい行:2" }));
        }

        [Test]
        public async Task ファイルの内容()
        {
            var client = await CreateClientAsync(e => e.GuideResource = "guide.md");
            var every = Design.Modules.Find("Every")!;
            var meta = await MetaAsync(client);
            var text = await DocumentAsync(meta);
            TestContext.Out.WriteLine(text);
            Assert.That(text, Does.Contain("guide.md").And.Contain("https://app.example/sub\n").And.Contain(DateTime.Now.ToString("yyyy-MM-dd")).And.Contain("json-transfer-paste").And.Not.Contain("jsonTransfer.").And.Not.Contain("appMetadata"));
            Assert.That(text, Does.Contain("| Every | 全部\\|の型 | /Main/Every/{Id} |").And.Contain("| Customer | 顧客 | /Main/cust/{Id} |").And.Contain("| Item |  |  |").And.Not.Contain("Orders"));
            Assert.That(text.Split('\n').Count(e => e.StartsWith("{\"name\":\"Name\",\"label\":\"名前\"")), Is.EqualTo(1), "項目 1 つが 1 行");
            client.Resource = _ => new MemoryStream(); //無いファイルに 200 と空を返すサーバー
            Assert.That(await DocumentAsync(meta), Does.Contain("guide.md"));
            client.Resource = _ => new MemoryStream("# 業務"u8.ToArray());
            Assert.That(await DocumentAsync(meta), Does.Contain("\n\n# 業務\n\n---").And.Not.Contain("guide.md"));
            Assert.That((meta.IsModified, meta.GetData()), Is.EqualTo((false, (FieldDataBase?)null)));
        }

        [Test]
        public async Task フォルダを指定すると_中身と合わせたzipになる()
        {
            var client = await CreateClientAsync(e => e.ResourceFolder = @"\AIKit/");
            var files = new Dictionary<string, string> { ["AIKit/CLAUDE.md"] = "指示", ["AIKit/見本/注文書 A&B.txt"] = "見本", ["AIKit/App-Guide.md"] = "古い説明", ["AIKit/空.txt"] = "" };
            string? asked = null;
            client.ResourcePaths = folder => { asked = folder; return files.Keys.ToList(); };
            client.Resource = path => files.TryGetValue(path, out var text) ? new MemoryStream(Encoding.UTF8.GetBytes(text)) : null;
            var meta = await MetaAsync(client);

            var (name, content) = (await meta.CreateFileAsync(BaseUri))!.Value;

            Assert.That((name, asked), Is.EqualTo(("app-guide.zip", "AIKit")));
            using var zip = new ZipArchive(content);
            var entries = zip.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open(), Encoding.UTF8).ReadToEnd());
            Assert.That(entries.Keys, Is.EqualTo(new[] { "app-guide.md", "CLAUDE.md", "見本/注文書 A&B.txt", "空.txt" }), "フォルダの中身が先頭の階層に入る。同じ名前は、作った説明の方");
            Assert.That((entries["CLAUDE.md"], entries["見本/注文書 A&B.txt"], entries["空.txt"]), Is.EqualTo(("指示", "見本", "")));
            Assert.That(entries["app-guide.md"], Does.Contain("\n- `CLAUDE.md`\n- `見本/注文書 A&B.txt`\n- `空.txt`\n"));
            Assert.That(Read(entries["app-guide.md"]).Keys, Does.Contain("Every"));

            //足りないまま渡さない
            client.Resource = path => path.EndsWith("CLAUDE.md") ? null : new MemoryStream();
            Assert.That(await meta.CreateFileAsync(BaseUri), Is.Null, "読めないファイルがある");
            client.ResourcePaths = _ => [];
            Assert.That(await meta.CreateFileAsync(BaseUri), Is.Null, "フォルダが無い");
            client.ResourcePaths = _ => null;
            Assert.That(await meta.CreateFileAsync(BaseUri), Is.Null, "ホストが対応していない");
            client.ResourcePaths = _ => throw new HttpRequestException();
            Assert.That(await meta.CreateFileAsync(BaseUri), Is.Null, "通信の失敗");
        }

        [Test]
        public async Task 載せるモジュールを絞ると_行と埋め込みのモジュールも付く()
        {
            var client = await CreateClientAsync(e => e.ModuleNames.AddRange(["Customer", "Every", "Nothing"]));
            Assert.That(Read(await FileAsync(client)).Keys, Is.EqualTo(new[] { "Customer", "Every", "Address", "Line", "Note" }));
        }

        [Test]
        public async Task 画面のスキーマは_アプリの説明のその画面の分と同じ()
        {
            var client = await CreateClientAsync();
            var all = Read(await FileAsync(client));
            var module = await client.CreateNewAsync("Order");
            var text = (await module.GetField<JsonTransferField>("Json")!.CreateSchemaAsync(BaseUri))!;
            var schema = Read(text);
            Assert.That(schema.Keys.First(), Is.EqualTo("Order"));
            Assert.That(schema.Keys, Does.Contain("Item").And.Not.Contain("Every"));
            foreach (var (name, value) in schema) Assert.That((value.Json.ToJsonString(), value.Template?.ToJsonString()), Is.EqualTo((all[name].Json.ToJsonString(), all[name].Template?.ToJsonString())), name);
            Assert.That(text, Does.Contain("json-transfer-paste").And.Contain("https://app.example/sub\n"));

            UserId = "1"; //Order を読めない
            var denied = await CreateClientAsync();
            Assert.That(await new Codeer.LowCode.Blazor.Extras.Metadata.AppDocument((await MetaAsync(denied)).Services, BaseUri).CreateAsync("Order"), Is.Null);
        }

        [Test]
        public async Task 詳細の画面に置いてある押すものを載せる()
        {
            var note = Design.Modules.Find("Note")!;
            note.Fields.AddRange([new SubmitButtonFieldDesign { Name = "Save", Text = "保存|する" }, new ButtonFieldDesign { Name = "Go", Text = "進む" }, new ButtonFieldDesign { Name = "NotPlaced" }, new JsonTransferFieldDesign { Name = "Io" }, new JsonTransferFieldDesign { Name = "CopyOnly", Action = JsonTransferAction.Copy }]);
            var grid = new GridLayoutDesign();
            grid.Rows.Add(new GridRow { Columns = new[] { "Save", "Go", "Io", "CopyOnly" }.Select(e => new GridColumn { Layout = new FieldLayoutDesign { FieldName = e } }).ToList() });
            note.DetailLayouts[""] = new DetailLayoutDesign { Layout = grid };
            var customer = Design.Modules.Find("Customer")!; //画面を持つモジュール
            customer.Fields.Add(new SubmitButtonFieldDesign { Name = "Save", Text = "登録" });
            customer.DetailLayouts[""] = new DetailLayoutDesign { Layout = new GridLayoutDesign { Rows = { new GridRow { Columns = { new GridColumn { Layout = new FieldLayoutDesign { FieldName = "Save" } } } } } } };
            var text = await FileAsync(await CreateClientAsync());
            Assert.That(text, Does.Contain("| `[data-module='Customer'] [data-name='Save'] button` | 保存 | 登録 |").And.Contain("| `[data-name='Save'] button` | 保存 | 保存\\|する |").And.Contain("| `[data-name='Go'] button` | ボタン | 進む |").And.Contain("| `[data-name='Io'] button[data-system='json-transfer-paste']` | JSON 貼り付け |  |").And.Not.Contain("[data-name='CopyOnly']").And.Not.Contain("[data-name='NotPlaced']"));
        }

        [Test]
        public void 開ける画面の無いモジュールにURLを出さない()
        {
            var main = new PageFrameDesign { Name = "Main", IsApplicationRoot = true };
            main.Left.Links.AddRange([new PageLink { Module = "Order" }, new PageLink { Module = "Customer", PageFrame = "Sub", ModuleUrlSegment = "cust" }, new PageLink { Module = "Every", PageFrame = "Sub" }, new PageLink { Module = "Pair", PageFrame = "Nothing" }]);
            var sub = new PageFrameDesign { Name = "Sub" };
            sub.OtherPageModuleDesigns.Add(new ModulePageDesign { Module = "Every" });
            sub.Header.Links.Add(new PageLink { Module = "Customer" });
            foreach (var frame in new[] { main, sub }) ((IEditablePageFrameDesign)Design.PageFrames).Add(frame);
            string? Url(string name) => Codeer.LowCode.Blazor.Extras.Metadata.ModulePages.Urls(Design.PageFrames, Design.Modules.Find(name)!)?.Detail;
            Assert.That((Url("Order"), Url("Every")), Is.EqualTo(("/Main/Order/{Id}", "/Sub/Every/{Id}")));
            Assert.That(Url("Customer"), Is.EqualTo("/Sub/Customer/{Id}"), "リンクのセグメント (cust) のページは Sub に無い。Sub のページで開く");
            Assert.That((Url("Item"), Url("Pair")), Is.EqualTo(((string?)null, (string?)null)));
        }

        [Test]
        public void ページの種類で開けない画面のURLを出さない()
        {
            var main = new PageFrameDesign { Name = "Main", IsApplicationRoot = true };
            void Page(string module, ModulePageType type, string segment = "") => main.OtherPageModuleDesigns.Add(new ModulePageDesign { Module = module, ModulePageType = type, ModuleUrlSegment = segment });
            Design.AddModule(new ModuleDesign { Name = "Screen", Fields = { new TextFieldDesign { Name = "Text" } } });
            Design.Modules.Find("Item")!.ListLayouts[""] = ListLayout("Product");
            Page("Order", ModulePageType.List);
            Page("Every", ModulePageType.Detail);
            Page("Item", ModulePageType.Auto);
            Page("Customer", ModulePageType.Auto); //一覧のレイアウトが空なら、開くと詳細
            Page("Note", ModulePageType.ListToDetail);
            Page("Screen", ModulePageType.Auto);
            Page("Address", ModulePageType.List);
            Page("Address", ModulePageType.Detail, "one");
            ((IEditablePageFrameDesign)Design.PageFrames).Add(main);
            var urls = new[] { "Order", "Every", "Item", "Customer", "Note", "Screen", "Address" }.Select(e => Codeer.LowCode.Blazor.Extras.Metadata.ModulePages.Urls(Design.PageFrames, Design.Modules.Find(e)!)!.Value);
            Assert.That(urls, Is.EqualTo(new (string?, string?)[]
            {
                ("/Main/Order", null), (null, "/Main/Every/{Id}"), ("/Main/Item", "/Main/Item/{Id}"), (null, "/Main/Customer/{Id}"), ("/Main/Note", "/Main/Note/{Id}"), (null, "/Main/Screen"), ("/Main/Address", "/Main/one/{Id}"),
            }));
        }

        [Test]
        public async Task 今ある行は_変えない項目を省ける()
        {
            var client = await CreateClientAsync();
            var module = await client.OpenAsync("Order", "1");
            JsonObject Text(string? value, string type = "Text") => new() { ["Value"] = value, ["TypeFullName"] = $"Codeer.LowCode.Blazor.Repository.Data.{type}FieldData" };
            var before = (await QueryAsync("SELECT * FROM Items WHERE OrderId = 1 AND Kind = 'A' ORDER BY Id")).Select(e => string.Join("|", e.Values)).ToList();
            var rows = new JsonArray();
            foreach (var row in await QueryAsync("SELECT Id FROM Items WHERE OrderId = 1 AND Kind = 'A' ORDER BY Id"))
                rows.Add(new JsonObject { ["Name"] = "Item", ["Fields"] = new JsonObject { ["Id"] = Text($"{row["Id"]}", "Id") } });
            Assert.That(rows.Count, Is.GreaterThan(1));
            rows[0]!["Fields"]!["Product"] = Text("名前だけ変える");
            rows.Add(new JsonObject { ["Name"] = "Item", ["Fields"] = new JsonObject { ["Product"] = Text("足す行") } });
            var json = new JsonObject { ["Fields"] = new JsonObject { ["Items"] = new JsonObject { ["Children"] = rows, ["TypeFullName"] = "Codeer.LowCode.Blazor.Repository.Data.ListFieldData" } } };
            var result = await module.GetField<JsonTransferField>("Json")!.SetJsonAsync(json.ToJsonString());
            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(await module.SubmitAsync(), Is.True, string.Join("\n", client.Logger.ErrorList));
            var after = await QueryAsync("SELECT * FROM Items WHERE OrderId = 1 AND Kind = 'A' ORDER BY Id");
            Assert.That(after.Count, Is.EqualTo(before.Count + 1));
            Assert.That(after.Skip(1).Take(before.Count - 1).Select(e => string.Join("|", e.Values)), Is.EqualTo(before.Skip(1)), "Id だけの行は変わらない");
            Assert.That(after[0]["Product"], Is.EqualTo("名前だけ変える"));
            var names = after[0].Keys.ToList();
            Assert.That(names.Where((e, i) => $"{after[0][e]}" != before[0].Split('|')[i]), Is.EqualTo(new[] { "Product", "Ver" }), "書かなかった項目は変わらない");
            Assert.That(after[^1]["Product"], Is.EqualTo("足す行"));
        }

        [Test]
        public async Task モジュールが400あるときの時間()
        {
            var every = Design.Modules.Find("Every")!;
            for (var i = 0; i < 400; i++)
            {
                var module = Codeer.LowCode.Blazor.Json.JsonConverterEx.JsonClone(every);
                module.Name = "Copy" + i;
                Design.AddModule(module);
            }
            var client = await CreateClientAsync();
            for (var i = 0; i < 2; i++)
            {
                var watch = Stopwatch.StartNew();
                var text = await FileAsync(client);
                TestContext.Out.WriteLine($"{i}: {watch.ElapsedMilliseconds} ms / {text.Length} 文字");
                Assert.That(Read(text).Count, Is.GreaterThan(400));
            }
        }

        [Test]
        public void 設計チェック()
        {
            var field = new AppMetadataFieldDesign { Name = "Meta", GuideResource = "a.md", ModuleNames = { "Order", "Nothing", "Nothing" } };
            Design.AddModule(new ModuleDesign { Name = "Bar", Fields = { field } });
            List<DesignCheckInfo> Check() => field.CheckDesign(new DesignCheckContext("Bar", Design, []));
            Assert.That(Check().Select(e => ((FieldDesignCheckInfo)e).Location.Member), Is.EqualTo(new[] { "ModuleNames" }), "デザイナの外では、ファイルの有無は確かめない");
            var before = AppMetadataFieldDesign.ResourceExists;
            try
            {
                AppMetadataFieldDesign.ResourceExists = e => e == "b.md";
                Assert.That(Check().Select(e => e.Code), Does.Contain("AppMetadataFieldDesign:1"));
                (field.GuideResource, field.ModuleNames) = ("b.md", ["Order"]);
                Assert.That(Check(), Is.Empty);
            }
            finally
            {
                AppMetadataFieldDesign.ResourceExists = before;
            }
        }
    }
}
