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
    /// AppMetadataField (ブラウザで作るアプリのメタデータ) のテスト。画面へ送られる設計だけから作った内容を、サーバーの API が同じユーザーに返す内容と突き合わせ、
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

        static async Task<Dictionary<string, string>> FilesAsync(DbClientServices client) => await FilesAsync(await MetaAsync(client));

        //ダウンロードした zip の中身 (ファイルの名前 → 文字)
        static async Task<Dictionary<string, string>> FilesAsync(AppMetadataField meta)
        {
            var (name, content) = (await meta.CreateFileAsync(BaseUri))!.Value;
            Assert.That(name, Is.EqualTo("app-metadata.zip"));
            using var zip = new ZipArchive(content);
            return zip.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open(), Encoding.UTF8).ReadToEnd());
        }

        const string Entry = "app-metadata.md";

        //モジュールごとのファイルに載っている、項目の説明と見本
        static Dictionary<string, (JsonObject Json, JsonObject? Template)> Read(Dictionary<string, string> files)
            => files.Where(e => e.Key.StartsWith("modules/")).ToDictionary(e => e.Key["modules/".Length..^".md".Length], e => ReadModule(e.Value)!.Value);

        //1 つのファイルに、モジュールが続けて載っているもの (JsonTransferField のスキーマ)
        static Dictionary<string, (JsonObject Json, JsonObject? Template)> Read(string text)
            => text.Split("\n## ").Select(ReadModule).OfType<(JsonObject Json, JsonObject? Template)>().ToDictionary(e => (string)e.Json["name"]!);

        static (JsonObject Json, JsonObject? Template)? ReadModule(string text)
        {
            var blocks = text.Split("```json\n").Skip(1).Select(e => JsonNode.Parse(e[..e.IndexOf("\n```")])!.AsObject()).ToList();
            return blocks.Count == 0 ? null : (blocks[0], blocks.ElementAtOrDefault(1));
        }

        static async Task<AppMetadataField> MetaAsync(DbClientServices client) => (await client.CreateNewAsync("Bar")).GetField<AppMetadataField>("Meta")!;

        [TestCase("1")]
        [TestCase("2")]
        [TestCase("9")]
        public async Task 画面の説明は_同じユーザーにAPIが返すものと一致する(string user)
        {
            UserId = user;
            var client = await CreateClientAsync();
            var files = await FilesAsync(client);
            var text = string.Join("\n", files.Values);
            var modules = Read(files);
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
            if (user == "1") Assert.That(text, Does.Not.Contain("受注").And.Not.Contain("\"module\":\"Order\"").And.Not.Contain("# Order"));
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
                var described = Read(await FilesAsync(client))["Every"].Json;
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
            var (described, sample) = Read(await FilesAsync(client))["Every"];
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
            var template = Read(await FilesAsync(client))["Order"].Template!;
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
            var files = await FilesAsync(meta);
            foreach (var (name, content) in files) TestContext.Out.WriteLine($"===== {name}\n{content}");
            var entry = files[Entry];
            var text = string.Join("\n", files.Values);
            Assert.That(files.Keys.Take(2), Is.EqualTo(new[] { Entry, "operation-guide.md" }));
            Assert.That(entry, Does.Contain("guide.md").And.Contain("https://app.example/sub\n").And.Contain(DateTime.Now.ToString("yyyy-MM-dd")));
            Assert.That(files["operation-guide.md"], Does.Contain("json-transfer-paste").And.Contain("[data-module="));
            Assert.That(files["operation-guide.md"].Split('\n').Where(e => e.StartsWith("## ")).First(), Does.Contain("JSON"), "データの入れ方は、まず JSON 貼り付け (先頭の節)");
            Assert.That(text, Does.Not.Contain("AI").And.Not.Contain("エージェント"), "読む相手を限らない");
            Assert.That(entry, Does.Contain("| [Every](modules/Every.md) | 全部\\|の型 | /Main/Every/{Id} |").And.Contain("| [Customer](modules/Customer.md) | 顧客 | /Main/cust/{Id} |").And.Contain("| [Item](modules/Item.md) |  |  |"));
            Assert.That(text, Does.Not.Contain("Orders"));
            Assert.That(files["modules/Every.md"].Split('\n').Count(e => e.StartsWith("{\"name\":\"Name\",\"label\":\"名前\"")), Is.EqualTo(1), "項目 1 つが 1 行");
            client.Resource = _ => new MemoryStream(); //無いファイルに 200 と空を返すサーバー
            Assert.That((await FilesAsync(meta))[Entry], Does.Contain("'guide.md'"));
            client.Resource = _ => new MemoryStream("# 業務"u8.ToArray());
            Assert.That((await FilesAsync(meta))[Entry], Does.Contain("\n\n# 業務\n\n---").And.Not.Contain("'guide.md'"));
            Assert.That((meta.IsModified, meta.GetData()), Is.EqualTo((false, (FieldDataBase?)null)));
        }

        [Test]
        public async Task フォルダを指定すると_中身も入る()
        {
            var client = await CreateClientAsync(e => e.ResourceFolder = @"\Kit/");
            var files = new Dictionary<string, string> { ["Kit/手順.md"] = "指示", ["Kit/見本/注文書 A&B.txt"] = "見本", ["Kit/App-Metadata.md"] = "古い説明", ["Kit/空.txt"] = "" };
            string? asked = null;
            client.ResourcePaths = folder => { asked = folder; return files.Keys.ToList(); };
            client.Resource = path => files.TryGetValue(path, out var text) ? new MemoryStream(Encoding.UTF8.GetBytes(text)) : null;
            var meta = await MetaAsync(client);

            var entries = await FilesAsync(meta);

            Assert.That(asked, Is.EqualTo("Kit"));
            Assert.That(entries.Keys.Where(e => !e.StartsWith("modules/")), Is.EqualTo(new[] { Entry, "operation-guide.md", "Kit/手順.md", "Kit/見本/注文書 A&B.txt", "Kit/App-Metadata.md", "Kit/空.txt" }), "フォルダのまま入る");
            Assert.That((entries["Kit/手順.md"], entries["Kit/見本/注文書 A&B.txt"], entries["Kit/空.txt"]), Is.EqualTo(("指示", "見本", "")));
            Assert.That(entries[Entry], Does.Contain("\n- `Kit/手順.md`\n- `Kit/見本/注文書 A&B.txt`\n- `Kit/App-Metadata.md`\n- `Kit/空.txt`\n").And.Not.Contain("古い説明"));
            Assert.That(Read(entries).Keys, Does.Contain("Every"));

            //深いフォルダは、最後の名前で入る。作るファイルと重なる名前は、作った方
            meta.Design.ResourceFolder = "Docs/modules";
            files = new() { ["Docs/modules/every.md"] = "古い説明", ["Docs/modules/追加.md"] = "追加" };
            entries = await FilesAsync(meta);
            Assert.That((entries["modules/追加.md"], entries.ContainsKey("modules/every.md"), entries["modules/Every.md"].Contains("古い説明")), Is.EqualTo(("追加", false, false)));

            //足りないまま渡さない
            client.Resource = path => path.EndsWith("追加.md") ? null : new MemoryStream();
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
            Assert.That(Read(await FilesAsync(client)).Keys, Is.EqualTo(new[] { "Customer", "Every", "Address", "Line", "Note" }));
        }

        [Test]
        public async Task JsonTransferFieldのスキーマは_アプリのメタデータのその画面の分と同じ()
        {
            var client = await CreateClientAsync();
            var files = await FilesAsync(client);
            var all = Read(files);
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
            var files = await FilesAsync(await CreateClientAsync());
            var text = string.Join("\n", files.Values);
            Assert.That(text, Does.Contain("| `[data-module='Customer'] [data-name='Save'] button` | 保存 | 登録 |").And.Contain("| `[data-name='Save'] button` | 保存 | 保存\\|する |").And.Contain("| `[data-name='Go'] button` | ボタン | 進む |").And.Contain("| `[data-name='Io'] button[data-system='json-transfer-paste']` | JSON 貼り付け |  |").And.Not.Contain("[data-name='CopyOnly']").And.Not.Contain("[data-name='NotPlaced']"));
        }

        static GridRow Row(params object[] cells) => new() { Columns = cells.Select(e => new GridColumn { Layout = e as LayoutDesignBase ?? new FieldLayoutDesign { FieldName = (string)e } }).ToList() };

        static GridLayoutDesign Grid(params GridRow[] rows) => new() { Rows = [.. rows] };

        //モジュールのファイルの、見出しの下の行
        static List<string> Section(string file, string heading)
            => file.Split("\n## ").Single(e => e.StartsWith(heading + "\n")).Split('\n').Skip(1).Where(e => e.Length != 0 && !e.StartsWith("CSS: ")).ToList();

        //見出しの下の、CSS セレクタの行
        static string? Selectors(string file, string heading)
            => file.Split("\n## ").Single(e => e.StartsWith(heading + "\n")).Split('\n').SingleOrDefault(e => e.StartsWith("CSS: "));

        [Test]
        public async Task 画面のスキーマは_レイアウトの並びのとおり()
        {
            var client = await CreateClientAsync();
            var order = client.GetDesignData().Modules.Find("Order")!;
            order.Fields.AddRange([
                new LabelFieldDesign { Name = "Heading", Text = "受注の\n内容" }, new LabelFieldDesign { Name = "NameLabel", Text = "件名", RelativeField = "Subject" }, new LabelFieldDesign { Name = "IdLabel", Text = "", RelativeField = "Id" }, new TextFieldDesign { Name = "Subject" },
                new SubmitButtonFieldDesign { Name = "Save", Text = "保存" }, new SearchFieldDesign { Name = "Find", ResultsViewFieldName = "Items" }, new CalendarFieldDesign { Name = "Cal", SearchCondition = { ModuleName = "Note" } },
            ]);
            order.DetailLayouts[""] = new DetailLayoutDesign
            {
                Layout = Grid(
                    Row("Heading"),
                    Row("NameLabel", "Subject", "IdLabel", "Id"),
                    Row(new TabLayoutDesign { Tabs = ["明細", "空", "その他"], Layouts = [Grid(Row("Items")), Grid(Row("Nothing")), new GridLayoutDesign { IsExpandable = true, ExpanderLabel = "詳しく", IsViewOnly = true, Rows = { Row("Subject", new FieldLayoutDesign { FieldName = "Subject", IsViewOnly = false }) } }] }),
                    Row("Save", Grid(Row("Find")), "Subject", "Cal"))
            };
            order.DetailLayouts["Mini"] = new DetailLayoutDesign { Layout = new CanvasLayoutDesign { Elements = { new CanvasElement { Top = 20, Layout = new FieldLayoutDesign("Save") }, new CanvasElement { Top = 0, Left = 50, Layout = new FieldLayoutDesign("Id") }, new CanvasElement { Top = 0, Left = 0, Layout = new FieldLayoutDesign("Subject") } } } };
            var list = ListLayout("Id", "Subject");
            list.Elements[^1][1].Label = "備考|欄";
            list.Elements[^1].Add(new ListElement { DetailLayoutName = "Mini" });
            order.ListLayouts[""] = list;
            order.SearchLayouts[""] = new SearchLayoutDesign { Layout = new SearchGridLayoutDesign { Rows = [Row("Subject")] } };

            var files = await FilesAsync(client);
            var file = files["modules/Order.md"];
            TestContext.Out.WriteLine(file);
            Assert.That(Section(file, "1 件の画面"), Is.EqualTo(new[]
            {
                "- `Heading` 受注の 内容 [Label]",
                "- `Subject` 件名 [text, 画面だけ] ｜ `Id` [id]",
                "- タブ「明細」",
                "  - `Items` [List] → `Item` 一覧の列",
                "- タブ「その他」",
                "  - 折りたたみ「詳しく」",
                "    - `Subject` 件名 [text, 画面だけ, 読み取り専用] ｜ `Subject` 件名 [text, 画面だけ]",
                "- `Save` 保存 [SubmitButton]",
                "- `Find` [Search] → `Items`",
                "- `Subject` 件名 [text, 画面だけ] ｜ `Cal` [Calendar] → `Note`",
            }));
            Assert.That(Section(file, "1 件の画面 `Mini`"), Is.EqualTo(new[] { "- `Subject` 件名 [text, 画面だけ] ｜ `Id` [id]", "- `Save` 保存 [SubmitButton]" }));
            Assert.That(Section(file, "一覧の列"), Is.EqualTo(new[] { "- `Id` [id] ｜ `Subject` 備考|欄 [text, 画面だけ] ｜ → 1 件の画面 `Mini`" }));
            Assert.That(Section(file, "検索欄"), Is.EqualTo(new[] { "- `Subject` 件名 [text, 画面だけ]" }));
            Assert.That(Section(file, "開くアドレス"), Does.Contain("| /Main/Order | 一覧 | 一覧の列 / 検索欄 | 新規作成 |").And.Contain("| /Main/Order/{Id} | 1 件の画面 | 1 件の画面 |  |"));
            Assert.That(Section(files["modules/Item.md"], "一覧の列"), Is.Not.Empty);

            Assert.That(Selectors(file, "1 件の画面"), Is.EqualTo("CSS: 1 件の画面 `[data-module='Order'] [data-name='項目名']` ｜ ダイアログ `[data-module-design='Order'] [data-name='項目名']`"));
            Assert.That(Selectors(file, "1 件の画面 `Mini`"), Is.EqualTo("CSS: 一覧の画面 `[list-module='Order'] [data-system='list-field'] tbody tr [data-name='項目名']` ｜ ダイアログ `[data-module-design='Order'] [data-name='項目名']`"));
            Assert.That(Selectors(file, "一覧の列"), Is.EqualTo("CSS: 一覧の画面 `[list-module='Order'] [data-system='list-field'] tbody tr [data-name='項目名']`"));
            Assert.That(Selectors(file, "検索欄"), Is.EqualTo("CSS: 一覧の画面 `[list-module='Order'] [data-system='search-field'] [data-name='項目名']` ｜ 検索 `[list-module='Order'] [data-system='search-field'] [data-system='search']` ｜ 条件を消す `[list-module='Order'] [data-system='search-field'] [data-system='clear']`"));
            Assert.That(Selectors(files["modules/Item.md"], "一覧の列"), Is.Null, "開くアドレスが無い");
        }

        [Test]
        public async Task 場所によって違うセレクタを書く()
        {
            var client = await CreateClientAsync();
            var design = client.GetDesignData();
            var order = design.Modules.Find("Order")!;
            order.Fields.AddRange([new ButtonFieldDesign { Name = "Back", Text = "戻る" }, new SubmitButtonFieldDesign { Name = "Save", Text = "保存" }, new ButtonFieldDesign { Name = "Middle", Text = "中" }, new ButtonFieldDesign { Name = "InDialog", Text = "ダイアログの" }]);
            var (header, footer) = (Row("Back"), Row(Grid(Row("Save"))));
            (header.GridRowType, footer.GridRowType) = (GridRowType.Header, GridRowType.Footer);
            order.DetailLayouts[""] = new DetailLayoutDesign { Layout = Grid(header, Row("Id"), Row("Middle"), footer) };
            order.DetailLayouts["Cell"] = new DetailLayoutDesign { Layout = Grid(Row("InDialog")) };
            var list = ListLayout("Id");
            list.Elements[^1].Add(new ListElement { DetailLayoutName = "Cell" });
            order.ListLayouts[""] = list;
            var frame = design.PageFrames.Find("Main")!;
            (frame.Header.IsVisible, frame.Header.ModuleName, frame.Left.IsVisible, frame.Left.ModuleName) = (true, "Bar", true, "Note");
            design.Modules.Find("Bar")!.DetailLayouts[""] = new DetailLayoutDesign { Layout = Grid(Row("Meta")) };
            design.Modules.Find("Note")!.DetailLayouts[""] = new DetailLayoutDesign { Layout = Grid(Row("Body")) };

            var files = await FilesAsync(client);
            var file = files["modules/Order.md"];
            Assert.That(Section(file, "1 件の画面"), Is.EqualTo(new[] { "- 画面の上の帯 (`main > header` の中)", "  - `Back` 戻る [Button]", "- `Id` [id]", "- `Middle` 中 [Button]", "- 画面の下の帯 (`main > footer` の中)", "  - `Save` 保存 [SubmitButton]" }));
            Assert.That(Section(file, "押すもの").Skip(2).Select(e => e.Split('|')[1].Trim()), Is.EqualTo(new[] { "`main > header [data-name='Back'] button`", "`main > footer [data-name='Save'] button`", "`[data-module='Order'] [data-name='Middle'] button`", "`[data-name='InDialog'] button`" }));
            Assert.That(Selectors(file, "1 件の画面 `Cell`"), Is.EqualTo("CSS: 一覧の画面 `[list-module='Order'] [data-system='list-field'] tbody tr [data-name='項目名']` ｜ ダイアログ `[data-module-design='Order'] [data-name='項目名']`"));
            Assert.That(Selectors(files["modules/Bar.md"], "1 件の画面"), Does.Contain("ヘッダー `[data-system='topbar'] [data-name='項目名']`"));
            Assert.That(Selectors(files["modules/Note.md"], "1 件の画面"), Does.Contain("`[data-system='sidebar'][data-system-placement='left'] [data-name='項目名']`"));
        }

        [Test]
        public async Task 読めないものは_画面のスキーマにも出ない()
        {
            var customer = Design.Modules.Find("Customer")!;
            customer.Fields.AddRange([
                new TextFieldDesign { Name = "Open" }, new TextFieldDesign { Name = "Closed1" }, new ButtonFieldDesign { Name = "Go", Text = "進む" },
                new LinkFieldDesign { Name = "ToOrder", SearchCondition = { ModuleName = "Order" } }, new ListFieldDesign { Name = "OrderRows", SearchCondition = { ModuleName = "Order" } },
                new PermissionFieldDesign { Name = "P", TargetFields = { "Closed1", "Go" }, ReadCondition = { Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20)) } },
            ]);
            customer.DetailLayouts[""] = new DetailLayoutDesign { Layout = Grid(Row("Open", "Closed1", "Go"), Row("ToOrder", "ToOrder.Id"), Row("OrderRows")) };
            UserId = "1"; //Order を読めない
            var screen = Section((await FilesAsync(await CreateClientAsync()))["modules/Customer.md"], "1 件の画面");
            Assert.That(screen, Is.EqualTo(new[] { "- `Open` [text, 画面だけ]", "- `ToOrder` [link, 画面だけ]", "- `OrderRows` [List]" }));
            UserId = "9";
            screen = Section((await FilesAsync(await CreateClientAsync()))["modules/Customer.md"], "1 件の画面");
            Assert.That(screen, Is.EqualTo(new[] { "- `Open` [text, 画面だけ] ｜ `Closed1` [text, 画面だけ] ｜ `Go` 進む [Button]", "- `ToOrder` [link, 画面だけ] → `Order` 一覧の列 / 検索欄 ｜ `ToOrder.Id` [id, 読み取り専用]", "- `OrderRows` [List] → `Order` 一覧の列" }));
        }

        [Test]
        public async Task リンク越しの項目は_置いたモジュールの権限と読み取り専用に従う()
        {
            var client = await CreateClientAsync();
            var design = client.GetDesignData();
            var every = design.Modules.Find("Every")!;
            every.Fields.AddRange([new TextFieldDesign { Name = "Customer.Name" }, new PermissionFieldDesign { Name = "P", IsExcludeMode = true, TargetFields = { "Customer", "Name" }, ReadCondition = { Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(1000)) } }]);
            every.DetailLayouts[""] = new DetailLayoutDesign { Layout = Grid(Row("Customer", "Customer.Name")) };
            Assert.That(Section((await FilesAsync(client))["modules/Every.md"], "1 件の画面"), new NUnit.Framework.Constraints.ConstraintExpression().Exactly(1).Matches<string>(e => e.Contains("`Customer`") && !e.Contains("Customer.Name")));

            every.Fields.RemoveAll(e => e.Name == "P");
            every.ListLayouts[""] = ListLayout("Customer.Name", "Customer.Name");
            every.ListLayouts[""].Elements[^1][1].IsViewOnly = false;
            every.SearchLayouts[""] = new SearchLayoutDesign { OnSearchInitialization = "Init", Layout = new SearchGridLayoutDesign { Rows = [Row("Customer.Name")] } };
            foreach (var canWrite in new[] { false, true })
            {
                design.AppSettings.CanWriteLinkedFields = canWrite;
                var files = await FilesAsync(client);
                bool[] Marks(string heading) => Section(files["modules/Every.md"], heading).Single().Split('｜').Where(e => e.Contains("Customer.Name")).Select(e => e.Contains("読み取り専用")).ToArray();
                Assert.That((Marks("1 件の画面"), Marks("一覧の列"), Marks("検索欄")), Is.EqualTo((new[] { true }, new[] { true, !canWrite }, new[] { false })));
                Assert.That(files[Entry], Does.Contain("| /Main/Every?initialize_search=true | 一覧 | Every |"));
            }
        }

        [Test]
        public async Task 画面の一覧は_メニューの並びのとおり()
        {
            var client = await CreateClientAsync();
            var frame = client.GetDesignData().PageFrames.Find("Main")!;
            frame.Header.IsVisible = true;
            frame.Left.IsVisible = true;
            frame.Left.Links.Add(new PageLink { Module = "Order", Title = "受注/1 番", Id = "a 1" });
            frame.OtherPageModuleDesigns.Add(new ModulePageDesign { Module = "Note" });
            var entry = (await FilesAsync(client))[Entry];
            TestContext.Out.WriteLine(entry);
            var lines = entry[entry.IndexOf("## 画面の一覧")..entry.IndexOf("## モジュールの一覧")].Split('\n').Where(e => e.Length != 0).Skip(1).ToList();
            Assert.That(lines, Is.EqualTo(new[]
            {
                "### Main",
                "- ヘッダーに出るモジュール: Bar",
                "| 場所 | メニューの名前 | 開くアドレス | 画面 | モジュール |",
                "|---|---|---|---|---|",
                "| ヘッダー | 顧客 | /Main/cust | 1 件の画面 | Customer |",
                "| 左のサイドバー | 全部\\|の型 | /Main/Every | 1 件の画面 | Every |",
                "| 左のサイドバー | 受注 | /Main/Order | 1 件の画面 | Order |",
                "| 左のサイドバー | 受注/1 番 | /Main/Order/a%201 | 1 件の画面 | Order |",
                "| (メニューに無い) |  | /Main/Note | 一覧 | Note |",
            }));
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
                var files = await FilesAsync(client);
                TestContext.Out.WriteLine($"{i}: {watch.ElapsedMilliseconds} ms / {files.Values.Sum(e => e.Length)} 文字");
                Assert.That(Read(files).Count, Is.GreaterThan(400));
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
