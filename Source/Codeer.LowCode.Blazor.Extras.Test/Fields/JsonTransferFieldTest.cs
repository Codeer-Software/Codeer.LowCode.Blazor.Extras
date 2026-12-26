using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Test.EditHistory;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Utils;

namespace Codeer.LowCode.Blazor.Extras.Test.Fields
{
    /// <summary>
    /// JsonTransferField: 画面のデータを JSON で出す・JSON を画面に入れる (保存はしない)。
    /// 受注 (Order) に明細の一覧 (Items = 親の保存に乗る)・参照するだけの一覧 (Related)・添付 (Attachment) がある画面で確かめる。
    /// </summary>
    public class JsonTransferFieldTest
    {
        static ModuleData Order(string id, string title, decimal? amount, params ModuleData[] items)
        {
            var data = new ModuleData { Name = "Order" };
            data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["Title"] = new TextFieldData { Value = title };
            data.Fields["Amount"] = new NumberFieldData { Value = amount };
            data.Fields["Items"] = new ListFieldData { Children = items.ToList() };
            return data;
        }

        static ModuleData Item(string? id, string name, decimal qty)
        {
            var data = new ModuleData { Name = "OrderItem" };
            if (id != null) data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["Order"] = new LinkFieldData { Value = "1" };
            data.Fields["Name"] = new TextFieldData { Value = name };
            data.Fields["Qty"] = new NumberFieldData { Value = qty };
            return data;
        }

        static Task<(Module Module, JsonTransferField Field)> CreateAsync(ModuleData? data = null)
            => CreateAsync(_ => { }, data);

        /// <param name="setup">設計と、一覧の読み出しの応答を変える。受注の詳細レイアウトには全部のフィールドを置いてある。</param>
        static async Task<(Module Module, JsonTransferField Field)> CreateAsync(Action<TestServices> setup, ModuleData? data = null,
            bool withCustomer = false, bool withDetails = false)
        {
            var design = EditHistoryTestDesigns.Create(withHistoryField: false, withFile: true, withCustomer: withCustomer, withDetails: withDetails);
            var order = design.Modules.Find("Order")!;
            order.Fields.Add(new JsonTransferFieldDesign { Name = "Json" });
            order.Fields.Add(new ButtonFieldDesign { Name = "Button" });
            var layout = new DetailLayoutDesign();
            layout.DataOnlyFields.AddRange(order.Fields.Select(e => e.Name));
            order.DetailLayouts[""] = layout;
            var services = new TestServices(design);
            services.App.CurrentUserData = new ModuleData { Name = "AppUser" };
            setup(services);
            var module = await ModuleCreationService.CreateModuleAsync(services.Core,
                data ?? Order("1", "A", 100, Item("10", "X", 1), Item("11", "Y", 2)), ModuleLayoutType.Detail);
            return (module, module.GetField<JsonTransferField>("Json")!);
        }

        static string Json(ModuleData data) => JsonConverterEx.SerializeObject(data);

        static ModuleData Fields(params (string Name, FieldDataBase? Data)[] fields)
        {
            var data = new ModuleData { Name = "Order" };
            foreach (var (name, fieldData) in fields) data.Fields[name] = fieldData!;
            return data;
        }

        [Test]
        public async Task 出すJSONはモジュールのデータそのまま_一覧の行も入る()
        {
            var (module, field) = await CreateAsync();

            var data = JsonConverterEx.DeserializeObject<ModuleData>(await field.GetJsonAsync())!;

            Assert.That(data.Name, Is.EqualTo("Order"));
            Assert.That(((TextFieldData)data.Fields["Title"]).Value, Is.EqualTo("A"));
            Assert.That(((NumberFieldData)data.Fields["Amount"]).Value, Is.EqualTo(100));
            var rows = ((ListFieldData)data.Fields["Items"]).Children;
            Assert.That(rows.Select(e => ((TextFieldData)e.Fields["Name"]).Value), Is.EqualTo(new[] { "X", "Y" }));
            Assert.That(data.Fields.ContainsKey("Json"), Is.False, "この部品は値を持たない");
            Assert.That(await field.GetJsonAsync(), Is.EqualTo(Json(module.GetData())));
        }

        [Test]
        public async Task 出したJSONをそのまま入れても何も変わらない()
        {
            TestServices? services = null;
            var (module, field) = await CreateAsync(e => services = e);
            services!.App.ListRequests.Clear();

            var result = await field.SetJsonAsync(await field.GetJsonAsync());

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.IsModified, Is.False);
            Assert.That(module.GetField<ListField>("Items")!.Rows.Select(e => e.GetIdText()), Is.EqualTo(new[] { "10", "11" }));
            //サーバーを読まない・保存に何も載らない
            Assert.That(services.App.ListRequests, Is.Empty);
            var submit = module.GetSubmitData();
            Assert.That(submit.Add.Count + submit.Update.Count + submit.Delete.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task 保存していない行があっても_ほかの項目だけを書き換えたJSONでは行を作り直さない()
        {
            var (module, field) = await CreateAsync();
            var list = module.GetField<ListField>("Items")!;
            await list.AddRowAsync();
            await list.Rows[2].GetField<TextField>("Name")!.SetValueAsync("新しい行");
            var rows = list.Rows.ToList();

            var data = JsonConverterEx.DeserializeObject<ModuleData>(await field.GetJsonAsync())!;
            ((TextFieldData)data.Fields["Title"]).Value = "B";
            var result = await field.SetJsonAsync(JsonConverterEx.SerializeObject(data));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("B"));
            Assert.That(list.Rows, Is.EqualTo(rows), "同じ行のまま");
        }

        [Test]
        public async Task 同じ値の項目は入れない_違う項目だけが変更になる()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(Json(Fields(("Title", new TextFieldData { Value = "A" }), ("Amount", new NumberFieldData { Value = 200 }))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<TextField>("Title")!.IsModified, Is.False);
            Assert.That(module.GetField<NumberField>("Amount")!.IsModified, Is.True);
        }

        [Test]
        public async Task ページで読む一覧は入れない()
        {
            //今のページの行しか持っていないので、突き合わせると 画面に無い行を足し・JSON に無い行を外してしまう
            var (module, field) = await CreateAsync(e =>
                ((ListFieldDesign)e.Core.AppInfoService.GetDesignData().Modules.Find("Order")!.Fields.First(f => f.Name == "Items")).SearchCondition.LimitCount = 10);

            var result = await field.SetJsonAsync(Json(Fields(("Title", new TextFieldData { Value = "B" }), ("Items", new ListFieldData { Children = [Item("99", "Z", 9)] }))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<ListField>("Items")!.Rows.Select(e => e.GetIdText()), Is.EqualTo(new[] { "10", "11" }));
            Assert.That(module.GetSubmitData().Delete, Is.Empty);
        }

        [Test]
        public async Task 新しく足す行の中の一覧は入れない()
        {
            TestServices? services = null;
            var (module, field) = await CreateAsync(e => services = e, withDetails: true);
            services!.App.ListRequests.Clear();
            var added = Item(null, "Z", 9);
            added.Fields["Details"] = new ListFieldData { Children = [new ModuleData { Name = "OrderItemDetail", Fields = { ["Memo"] = new TextFieldData { Value = "m" } } }] };

            var result = await field.SetJsonAsync(Json(Fields(("Items", new ListFieldData { Children = [Item("10", "X", 1), Item("11", "Y", 2), added] }))));

            Assert.That(result.Ok, Is.True, result.Message);
            var rows = module.GetField<ListField>("Items")!.Rows;
            Assert.That(rows.Count, Is.EqualTo(3));
            Assert.That(rows[2].GetField<TextField>("Name")!.Value, Is.EqualTo("Z"));
            Assert.That(rows[2].GetField<ListField>("Details")!.RowCount, Is.EqualTo(0));
            Assert.That(services.App.ListRequests, Is.Empty);
        }

        [Test]
        public async Task 新しく足す行にもサーバーだけが書く項目は入れない()
        {
            var (module, field) = await CreateAsync(e =>
                e.Core.AppInfoService.GetDesignData().Modules.Find("OrderItem")!.Fields.Add(new ApprovalFlowFieldDesign { Name = "Flow" }));
            var added = Item(null, "Z", 9);
            added.Fields["Flow"] = new Codeer.LowCode.Blazor.Extras.Data.ApprovalFlowFieldData { Id = "123" };
            var changed = Item("10", "X2", 1);
            changed.Fields["Flow"] = new Codeer.LowCode.Blazor.Extras.Data.ApprovalFlowFieldData { Id = "123" };

            var result = await field.SetJsonAsync(Json(Fields(("Items", new ListFieldData { Children = [changed, Item("11", "Y", 2), added] }))));

            Assert.That(result.Ok, Is.True, result.Message);
            var rows = module.GetField<ListField>("Items")!.Rows;
            Assert.That(rows[0].GetField<TextField>("Name")!.Value, Is.EqualTo("X2"));
            Assert.That(rows[0].GetField<ApprovalFlowField>("Flow")!.FlowId, Is.Empty);
            Assert.That(rows[2].GetField<TextField>("Name")!.Value, Is.EqualTo("Z"));
            Assert.That(rows[2].GetField<ApprovalFlowField>("Flow")!.FlowId, Is.Empty);
        }

        [Test]
        public async Task 列を持たない埋め込みモジュールは入れない()
        {
            var (module, field) = await CreateAsync(e =>
            {
                var order = e.Core.AppInfoService.GetDesignData().Modules.Find("Order")!;
                order.Fields.Add(new ModuleFieldDesign { Name = "Free", ModuleName = "Customer", LayoutName = "" });
                order.DetailLayouts[""].DataOnlyFields.Add("Free");
            }, withCustomer: true);
            var child = new ModuleData { Name = "Customer", Fields = { ["Name"] = new TextFieldData { Value = "x" } } };

            var result = await field.SetJsonAsync(Json(Fields(("Title", new TextFieldData { Value = "B" }), ("Free", new ModuleFieldData { Data = child }))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<ModuleField>("Free")!.ChildModule?.GetField<TextField>("Name")?.Value, Is.Null.Or.Empty);
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("B"));
        }

        [Test]
        public async Task 入れた値は変更になる_保存はしない_書いていない項目は触らない()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(Json(Fields(("Title", new TextFieldData { Value = "B" }))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("B"));
            Assert.That(module.GetField<NumberField>("Amount")!.Value, Is.EqualTo(100), "書いていない項目はそのまま");
            Assert.That(module.GetField<ListField>("Items")!.Rows.Count, Is.EqualTo(2), "書いていない一覧はそのまま");
            Assert.That(module.IsModified, Is.True, "変更のまま残る (保存は利用者が行う)");
        }

        [Test]
        public async Task モジュール名は省ける()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync("""{"Fields":{"Title":{"Value":"B","TypeFullName":"Codeer.LowCode.Blazor.Repository.Data.TextFieldData"}}}""");

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("B"));
        }

        [Test]
        public async Task 一覧は行のIdで突き合わせる_更新_追加_書いていない行は外す()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(Json(Fields(("Items", new ListFieldData { Children = [Item("11", "Y2", 5), Item(null, "Z", 9)] }))));

            Assert.That(result.Ok, Is.True, result.Message);
            var rows = module.GetField<ListField>("Items")!.Rows;
            Assert.That(rows.Select(e => e.GetField<TextField>("Name")!.Value), Is.EqualTo(new[] { "Y2", "Z" }));
            Assert.That(rows[0].GetIdText(), Is.EqualTo("11"), "今ある行は Id で突き合わせて書き換える");
            Assert.That(rows[0].GetField<NumberField>("Qty")!.Value, Is.EqualTo(5));
            Assert.That(rows[1].IsNewData, Is.True, "Id の無い行は新しい行");
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("A"));
        }

        [Test]
        public async Task システムの項目と参照するだけの一覧は入れない()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(Json(Fields(
                ("Id", new IdFieldData { Value = "999" }),
                ("Related", new ListFieldData { Children = [Item("10", "X", 1)] }))));

            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Is.EqualTo("反映できる項目がありませんでした。"));
            Assert.That(module.GetField<IdField>("Id")!.Value, Is.EqualTo("1"));
            Assert.That(module.IsModified, Is.False);
        }

        /// <summary>コネクターの添付と同じ宣言の項目。値の書き方をこちらで決められない。</summary>
        public class ConnectorFileFieldDesign : TextFieldDesign, IConfirmCopyFieldDesign
        {
            bool IConfirmCopyFieldDesign.NeedCopy => false;
        }

        [Test]
        public async Task 値の書き方を決められない項目は入れない()
        {
            var (module, field) = await CreateAsync(e =>
            {
                var modules = e.Core.AppInfoService.GetDesignData().Modules;
                foreach (var name in new[] { "Order", "OrderItem" }) modules.Find(name)!.Fields.Add(new ConnectorFileFieldDesign { Name = "Linked", DbColumn = "linked" });
            });
            var old = Item("10", "X2", 1);
            old.Fields["Linked"] = new TextFieldData { Value = "other" };
            var added = Item("", "Z", 3);
            added.Fields.Remove("Id");
            added.Fields["Linked"] = new TextFieldData { Value = "other" };

            var result = await field.SetJsonAsync(Json(Fields(
                ("Title", new TextFieldData { Value = "B" }),
                ("Linked", new TextFieldData { Value = "other" }),
                ("Items", new ListFieldData { Children = [old, Item("11", "Y", 2), added] }))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("B"));
            Assert.That(module.GetField<TextField>("Linked")!.Value, Is.Null.Or.Empty);
            var rows = module.GetField<ListField>("Items")!.Rows;
            Assert.That(rows.Select(e => e.GetField<TextField>("Name")!.Value), Is.EqualTo(new[] { "X2", "Y", "Z" }));
            Assert.That(rows.Select(e => e.GetField<TextField>("Linked")!.Value), Has.All.Null.Or.All.Empty);
        }

        [Test]
        public async Task 添付ファイルは入れない()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(Json(Fields(
                ("Title", new TextFieldData { Value = "B" }),
                ("Attachment", new FileFieldData { FileName = "other.pdf", FileGuid = Guid.Parse("11111111-1111-1111-1111-111111111111") }))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("B"));
            Assert.That(module.GetField<FileField>("Attachment")!.FileName, Is.Null.Or.Empty);
        }

        [Test]
        public async Task ほかの画面のJSONは入れない()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(Json(Item("10", "X", 1)));

            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Is.EqualTo("'OrderItem' の JSON です。この画面は 'Order' です。"));
            Assert.That(module.IsModified, Is.False);
        }

        [Test]
        public async Task 画面に無い項目があれば何も入れずに名前を返す()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(Json(Fields(
                ("Title", new TextFieldData { Value = "B" }),
                ("Titel", new TextFieldData { Value = "C" }))));

            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Is.EqualTo("この画面に無い項目です: Titel"));
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("A"), "合わない JSON では何も変えない");
        }

        [Test]
        public async Task 項目とデータの型が合わなければ何も入れずに名前を返す()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(Json(Fields(
                ("Title", new TextFieldData { Value = "B" }),
                ("Amount", new TextFieldData { Value = "100" }),
                ("Button", new TextFieldData { Value = "x" }))));

            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Is.EqualTo("項目とデータの型が合いません: Amount, Button"));
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("A"));
        }

        [Test]
        public async Task 一覧の行の中も確かめる_無い項目と型違いは何も入れずに場所つきで返す()
        {
            var (module, field) = await CreateAsync();
            var typo = Item("10", "X", 1);
            typo.Fields["Nmae"] = new TextFieldData { Value = "X2" };
            var wrongType = Item("11", "Y", 2);
            wrongType.Fields["Qty"] = new TextFieldData { Value = "abc" };

            var unknown = await field.SetJsonAsync(Json(Fields(("Title", new TextFieldData { Value = "B" }), ("Items", new ListFieldData { Children = [typo] }))));
            Assert.That(unknown.Message, Is.EqualTo("この画面に無い項目です: Items[0].Nmae"));

            var mismatched = await field.SetJsonAsync(Json(Fields(("Items", new ListFieldData { Children = [Item("10", "X", 1), wrongType] }))));
            Assert.That(mismatched.Message, Is.EqualTo("項目とデータの型が合いません: Items[1].Qty"));

            var otherModule = await field.SetJsonAsync(Json(Fields(("Items", new ListFieldData { Children = [Order("1", "A", 1)] }))));
            Assert.That(otherModule.Message, Is.EqualTo("項目とデータの型が合いません: Items[0]"));

            Assert.That(module.IsModified, Is.False, "合わない JSON では何も変えない");
            Assert.That(module.GetField<ListField>("Items")!.Rows.Count, Is.EqualTo(2));
        }

        [Test]
        public async Task レイアウトに置いていない一覧は出さない_入れない_読み込みもしない()
        {
            //明細の一覧をレイアウトから外す = 行を読み込んでいない。空の一覧を入れると、本体は行を読んで全部外してしまう
            TestServices? services = null;
            var (module, field) = await CreateAsync(e =>
            {
                services = e;
                e.Core.AppInfoService.GetDesignData().Modules.Find("Order")!.DetailLayouts[""].DataOnlyFields.Remove("Items");
                e.App.ListProvider = _ => new Paging<ModuleData> { TotalCount = 2, Items = [Item("10", "X", 1), Item("11", "Y", 2)] };
            }, Fields(("Id", new IdFieldData { Value = "1" }), ("Title", new TextFieldData { Value = "A" })));

            services!.App.ListRequests.Clear(); //画面を開いたときの読み出し (参照するだけの一覧) は数えない
            var json = await field.GetJsonAsync();
            Assert.That(JsonConverterEx.DeserializeObject<ModuleData>(json)!.Fields.ContainsKey("Items"), Is.False);

            var result = await field.SetJsonAsync(Json(Fields(("Title", new TextFieldData { Value = "B" }), ("Items", new ListFieldData()))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(services!.App.ListRequests, Is.Empty, "行を読みに行かない");
            var submit = module.GetSubmitData();
            Assert.That(submit.Delete, Is.Empty);
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("B"));
        }

        [Test]
        public async Task 行のレイアウトに置いていない行の中の一覧も入れない()
        {
            TestServices? services = null;
            var (module, field) = await CreateAsync(e =>
            {
                services = e;
                e.App.ListProvider = _ => new Paging<ModuleData> { TotalCount = 1, Items = [new ModuleData { Name = "OrderItemDetail", Fields = { ["Id"] = new IdFieldData { Value = "100" } } }] };
            }, withDetails: true);
            var row = Item("10", "X2", 1);
            row.Fields["Details"] = new ListFieldData();
            services!.App.ListRequests.Clear();

            var result = await field.SetJsonAsync(Json(Fields(("Items", new ListFieldData { Children = [row, Item("11", "Y", 2)] }))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(services!.App.ListRequests, Is.Empty, "内訳を読みに行かない");
            Assert.That(module.GetField<ListField>("Items")!.Rows[0].GetField<TextField>("Name")!.Value, Is.EqualTo("X2"));
            Assert.That(module.GetSubmitData().Delete, Is.Empty);
        }

        [Test]
        public async Task 項目ごとのnullは受け付けない()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync("""{"Fields":{"Related":null,"Title":null}}""");

            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Is.EqualTo("項目とデータの型が合いません: Related, Title"));
            Assert.That(module.IsModified, Is.False);
        }

        [Test]
        public async Task 埋め込みモジュールは中の項目を入れる_Idを書いても参照は付け替えない()
        {
            static ModuleData Customer(string id, string name)
            {
                var data = new ModuleData { Name = "Customer" };
                data.Fields["Id"] = new IdFieldData { Value = id };
                data.Fields["Name"] = new TextFieldData { Value = name };
                return data;
            }
            var current = Order("1", "A", 100);
            current.Fields["Customer"] = new ModuleFieldData { Id = "5", Data = Customer("5", "B社") };
            var (module, field) = await CreateAsync(e => e.App.ListProvider = _ => new Paging<ModuleData>(), current, withCustomer: true);

            var typo = Customer("5", "x");
            typo.Fields["Nmae"] = new TextFieldData { Value = "x" };
            var unknown = await field.SetJsonAsync(Json(Fields(("Customer", new ModuleFieldData { Id = "5", Data = typo }))));
            Assert.That(unknown.Message, Is.EqualTo("この画面に無い項目です: Customer[0].Nmae"));

            var result = await field.SetJsonAsync(Json(Fields(("Customer", new ModuleFieldData { Id = "9", Data = Customer("9", "A社") }))));

            Assert.That(result.Ok, Is.True, result.Message);
            var child = module.GetField<ModuleField>("Customer")!.ChildModule!;
            Assert.That(child.GetIdText(), Is.EqualTo("5"), "ほかのレコードへ付け替えない");
            Assert.That(child.GetField<TextField>("Name")!.Value, Is.EqualTo("A社"));
        }

        [Test]
        public async Task 表示専用の画面には入れない()
        {
            var (module, field) = await CreateAsync();
            module.IsViewOnly = true;

            var result = await field.SetJsonAsync(Json(Fields(("Title", new TextFieldData { Value = "B" }))));

            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Is.EqualTo("今は JSON を入れられません。"));
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("A"));
        }

        [Test]
        public async Task 行の中の添付ファイルも入れない()
        {
            var (module, field) = await CreateAsync(e =>
                e.Core.AppInfoService.GetDesignData().Modules.Find("OrderItem")!.Fields.Add(new FileFieldDesign { Name = "Photo", DbColumnFileName = "photo_name", DbColumnFileGuid = "photo_guid" }));
            var row = Item("10", "X2", 1);
            row.Fields["Photo"] = new FileFieldData { FileName = "b.pdf", FileGuid = Guid.NewGuid() };

            var result = await field.SetJsonAsync(Json(Fields(
                ("Attachment", new FileFieldData { FileName = "a.pdf" }),
                ("Items", new ListFieldData { Children = [row, Item("11", "Y", 2)] }))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<FileField>("Attachment")!.FileName, Is.Null.Or.Empty);
            var target = module.GetField<ListField>("Items")!.Rows[0];
            Assert.That(target.GetField<TextField>("Name")!.Value, Is.EqualTo("X2"));
            Assert.That(target.GetField<FileField>("Photo")!.FileName, Is.Null.Or.Empty);
            Assert.That(target.GetField<FileField>("Photo")!.IsModified, Is.False);
        }

        [Test]
        public async Task 使えなくしてある間は入れない()
        {
            var (module, field) = await CreateAsync();
            field.IsEnabled = false;

            var result = await field.SetJsonAsync(Json(Fields(("Title", new TextFieldData { Value = "B" }))));

            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Is.EqualTo("今は JSON を入れられません。"));
            Assert.That(module.GetField<TextField>("Title")!.Value, Is.EqualTo("A"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        [TestCase("abc")]
        [TestCase("null")]
        [TestCase("[1, 2]")]
        [TestCase("""{"Fields":{"Title":{"Value":"B","TypeFullName":"No.Such.Type"}}}""")]
        [TestCase("""{"Fields":null}""")]
        [TestCase("""{"Fields":{"Items":{"Children":[null],"TypeFullName":"Codeer.LowCode.Blazor.Repository.Data.ListFieldData"}}}""")]
        [TestCase("""{"Fields":{"Items":{"Children":[{"Name":"OrderItem","Fields":null}],"TypeFullName":"Codeer.LowCode.Blazor.Repository.Data.ListFieldData"}}}""")]
        public async Task JSONとして読めなければ何も入れない(string? json)
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(json);

            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Is.EqualTo("画面のデータの JSON として読めません。"));
            Assert.That(module.IsModified, Is.False);
        }

        [Test]
        public async Task 値を空にするには値がnullのデータを書く()
        {
            var (module, field) = await CreateAsync();

            var result = await field.SetJsonAsync(Json(Fields(("Amount", new NumberFieldData { Value = null }))));

            Assert.That(result.Ok, Is.True, result.Message);
            Assert.That(module.GetField<NumberField>("Amount")!.Value, Is.Null);
        }

        [Test]
        public void ボタンの見た目_既定は2つのアイコンだけのボタン()
        {
            var design = new JsonTransferFieldDesign { Name = "Json" };
            var field = new JsonTransferField(design);
            Assert.That((field.ShowsCopy, field.ShowsPaste, field.ShowsSchema), Is.EqualTo((true, true, false)));
            Assert.That(field.ButtonCssClass, Is.EqualTo("btn btn-outline-secondary"));
            Assert.That((design.CopyText, design.CopyIcon), Is.EqualTo((string.Empty, "bi bi-clipboard")));
            Assert.That((design.PasteText, design.PasteIcon), Is.EqualTo((string.Empty, "bi bi-clipboard-check")));

            design.Variant = ButtonVariant.Primary;
            Assert.That(field.ButtonCssClass, Is.EqualTo("btn btn-primary"));

            foreach (var (action, copy, paste, schema) in new[] { (JsonTransferAction.Copy, true, false, false), (JsonTransferAction.Paste, false, true, false), (JsonTransferAction.Schema, false, false, true), (JsonTransferAction.All, true, true, true) })
            {
                design.Action = action;
                Assert.That((field.ShowsCopy, field.ShowsPaste, field.ShowsSchema), Is.EqualTo((copy, paste, schema)), $"{action}");
            }
        }

        [Test]
        public void 設計チェックは名前だけ()
        {
            var (designData, module) = Utilities.CreateDesignData();
            var field = new JsonTransferFieldDesign { Name = "Json" };
            module.Fields.Add(field);

            var ret = field.CheckDesign(new DesignCheckContext("mod", designData, Utilities.CreateDataSource()));

            Assert.That(ret, Is.Empty);
            Assert.That(field.CreateData(), Is.Null);
        }
    }
}
