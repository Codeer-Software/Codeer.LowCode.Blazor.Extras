using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>レコード API の書き込み: 追加・更新・upsert・削除・batch と、検査・楽観ロック・子の一覧・埋め込み・JSON・権限・監査。</summary>
    public class RestApiWriteTest : RestApiTestBase
    {
        static object F(object fields, string? version = null) => version == null ? new { fields } : new { fields, version };

        #region 追加

        [Test]
        public async Task 追加は201とLocationと版を返し_書かない項目はDBの既定値になる()
        {
            var reply = await CreateAsync("Order", F(new
            {
                Title = "新規", Amount = 10, Status = "10", OrderedOn = "2026-03-01", StartsAt = "2026-03-01T09:00:00+09:00", LocalAt = "2026-03-01T09:00:00",
                Customer = "2", OwnerId = "2", IsUrgent = true, Secret = "pw", Extra = new { color = "青", size = 5 },
                Address = new { fields = new { City = "名古屋" } },
                Items = new object[] { new { fields = new { Product = "板", Qty = 2, Parts = new[] { new { fields = new { Name = "釘" } } } } } },
            }));

            Assert.That(reply.Status, Is.EqualTo(201), reply.ToString());
            Assert.That(reply.Id, Is.EqualTo("5"));
            Assert.That(reply.Headers.Location.ToString(), Is.EqualTo("/api/v1/records/Order/5"));
            Assert.That(reply.Headers.ETag.ToString(), Is.EqualTo($"\"{reply.Version}\""));
            var row = (await QueryAsync("SELECT * FROM Orders WHERE Id = 5")).Single();
            Assert.That(row["Memo"], Is.EqualTo("DB の既定"));
            Assert.That(Convert.ToString(row["StartsAt"]), Does.Contain("0:00"), "UTC に直して保存");
            Assert.That(row["Secret"], Is.Not.Null.And.Not.EqualTo("pw"), "パスワードはハッシュで保存される");

            var read = await GetAsync("Order", "5", "StartsAt,Extra,Address,Items,Items.Parts");
            Assert.That(read.Fields.GetProperty("StartsAt").GetString(), Is.EqualTo("2026-03-01T00:00:00Z"));
            Assert.That(read.Fields.GetProperty("Extra").GetProperty("color").GetString(), Is.EqualTo("青"));
            Assert.That(read.Fields.GetProperty("Address").GetProperty("fields").GetProperty("City").GetString(), Is.EqualTo("名古屋"));
            var item = read.Fields.GetProperty("Items")[0].GetProperty("fields");
            Assert.That(item.GetProperty("Kind").GetString(), Is.EqualTo("A"), "一覧の固定値が入る");
            Assert.That(item.GetProperty("Order").GetString(), Is.EqualTo("5"), "親への結び付きが入る");
            Assert.That(item.GetProperty("Parts")[0].GetProperty("fields").GetProperty("Name").GetString(), Is.EqualTo("釘"));

            Assert.That(LastAudit!.Event.Result, Is.EqualTo(AuditResult.Success));
        }

        [Test]
        public async Task 誤りは全部を場所つきで一度に返す()
        {
            var reply = await CreateAsync("Order", F(new
            {
                Amount = 2000, Status = "99", OrderedOn = "2026/03/01", IsUrgent = "yes", Nothing = 1, Id = "7", UpdatedAt = "2026-01-01T00:00:00Z",
                Items = new object[] { new { fields = new { Product = "", Qty = 0 } }, new { fields = new { Product = "x", Kind = "B" } }, new { feilds = new { } } },
                ReadOnlyItems = new object[] { new { fields = new { Product = "y" } } },
            }));
            Assert.That((reply.Status, reply.Code), Is.EqualTo((400, "validation_failed")));
            Assert.That(reply.Errors, Is.EquivalentTo(new[]
            {
                "Title:required", "Amount:out_of_range", "Status:not_in_candidates", "OrderedOn:invalid_type", "IsUrgent:invalid_type", "Nothing:unknown_field", "Id:read_only", "UpdatedAt:read_only",
                "Items[0].Product:required", "Items[0].Qty:out_of_range", "Items[1].Kind:invalid_value", "Items[2].feilds:unknown_property", "ReadOnlyItems[0]:not_allowed",
            }), reply.ToString());
            Assert.That((await CreateAsync("Order", F(new { Title = "a", Unused = "x" }))).Errors, Is.EqualTo(new[] { "Unused:read_only" }), "保存されないパスワードの項目");
            Assert.That((await CreateAsync("Order", F(new { Title = "12345678901" }))).Errors, Is.EqualTo(new[] { "Title:too_long" }));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Orders"), Is.EqualTo(4));
            Assert.That((await CreateAsync("Order", "{ \"fields\": { \"Title\": \"a\", \"Title\": \"b\" } }")).Code, Is.EqualTo("invalid_request"));
            Assert.That((await CreateAsync("Order", "")).Code, Is.EqualTo("invalid_request"));
            Options.MaxRequestBodyBytes = 5;
            Assert.That((await CreateAsync("Order", F(new { Title = "a" }))).Status, Is.EqualTo(413));
        }

        [Test]
        public async Task 手入力のIdと複合キーの追加_重複は409()
        {
            var created = await CreateAsync("Code", F(new { Id = "C/9", Name = "し" }));
            Assert.That((created.Status, created.Id), Is.EqualTo((201, "C/9")), created.ToString());
            Assert.That(created.Headers.Location.ToString(), Is.EqualTo("/api/v1/records/Code/C%2F9"));
            Assert.That(created.Json.TryGetProperty("version", out _), Is.False, "楽観ロックの無いモジュール");
            Assert.That((await CreateAsync("Code", F(new { Name = "し" }))).Errors, Is.EqualTo(new[] { "Id:required" }));
            var duplicate = await CreateAsync("Code", F(new { Id = "D", Email = "a@example.com" }));
            Assert.That((duplicate.Status, duplicate.Code), Is.EqualTo((409, "duplicate")), duplicate.ToString());

            var pair = await CreateAsync("Pair", F(new { K1 = "z", K2 = 7, Name = "z7" }));
            Assert.That((pair.Status, pair.Id), Is.EqualTo((201, "z-7")), pair.ToString());
            Assert.That(await ScalarAsync("SELECT Name FROM Pairs WHERE K1 = 'z' AND K2 = 7"), Is.EqualTo("z7"));
        }

        [Test]
        public async Task 仮のIdの書き方は受け取らない()
        {
            Assert.That((await CreateAsync("Order", F(new { Title = "@replace:1->2" }))).Errors.Length, Is.EqualTo(1));
            Assert.That((await CreateAsync("Order", F(new { Title = "a", OwnerId = "@temporary:x" }))).Errors, Is.EqualTo(new[] { "OwnerId:invalid_value" }));
            Assert.That((await CreateAsync("Code", F(new { Id = "a->b" }))).Errors, Is.EqualTo(new[] { "Id:invalid_value" }));
        }

        [Test]
        public async Task できない操作は405_書けない項目は403()
        {
            UserId = "1";
            Assert.That((await CreateAsync("Order", F(new { Nothing = 1, Status = "x" }))).Status, Is.EqualTo(403), "使えないモジュールの項目を、誤りの応答から探れない");
            Assert.That((await ListAsync("Order", "sort=Nothing")).Status, Is.EqualTo(403));
            UserId = "2";
            Assert.That((await CreateAsync("Closed", F(new { Name = "x" }))).Status, Is.EqualTo(405));
            Assert.That((await UpdateAsync("Closed", "1", F(new { Name = "x" }))).Status, Is.EqualTo(405));
            Assert.That((await DeleteAsync("Closed", "1")).Status, Is.EqualTo(405));
            var denied = await CreateAsync("Order", F(new { Title = "a", OwnerId = "2", Memo = "書けない" }));
            Assert.That((denied.Status, denied.Code), Is.EqualTo((403, "access_denied")), denied.ToString());
            Assert.That(LastAudit!.Event.Result, Is.EqualTo(AuditResult.Denied));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Orders"), Is.EqualTo(4));
        }

        #endregion

        #region 更新

        [Test]
        public async Task 更新は書いた項目だけが変わり版が進む()
        {
            var before = await GetAsync("Order", "1");
            var reply = await UpdateAsync("Order", "1", F(new { Title = "机改" }, before.Version));
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(reply.Version, Is.Not.EqualTo(before.Version));
            var row = (await QueryAsync("SELECT * FROM Orders WHERE Id = 1")).Single();
            Assert.That((row["Title"], Convert.ToInt32(row["Amount"]), row["Memo"], row["Ver"]), Is.EqualTo(((object)"机改", 100, (object)"内緒", (object)6L)));
            Assert.That(row["UpdatedAt"], Is.Not.Null);
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Items"), Is.EqualTo(4), "書かない一覧はそのまま");
            Assert.That((await UpdateAsync("Order", "1", F(new { Amount = (int?)null }, reply.Version))).Status, Is.EqualTo(200));
            Assert.That((await GetAsync("Order", "1", "Amount")).Fields.GetProperty("Amount").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task 読んだレコードをそのまま送り返しても何も変わらない()
        {
            await ExecuteAsync("UPDATE AppUsers SET Rank = 30 WHERE Id = '2'");
            await UpdateAsync("Order", "1", F(new { Address = new { fields = new { City = "津" } } }), "*");
            var before = await GetAsync("Order", "1");
            var editable = before.Fields.EnumerateObject().Where(e => e.Name is not ("ReadOnlyItems")).ToDictionary(e => e.Name, e => e.Value);
            editable.Remove("UpdatedAt");
            var reply = await UpdateAsync("Order", "1", F(editable, before.Version));
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(reply.Version, Is.EqualTo(before.Version));
            Assert.That(LastAudit!.Event.Targets, Is.Empty);
        }

        [Test]
        public async Task 版が無ければ428_古ければ409_アスタリスクは今の版()
        {
            var version = (await GetAsync("Order", "1")).Version;
            var missing = await UpdateAsync("Order", "1", F(new { Title = "a" }));
            Assert.That((missing.Status, missing.Code), Is.EqualTo((428, "version_required")));
            Assert.That((await UpdateAsync("Order", "1", F(new { Title = "a" }), $"\"{version}\"")).Status, Is.EqualTo(200));
            var old = await UpdateAsync("Order", "1", F(new { Title = "b" }), $"\"{version}\"");
            Assert.That((old.Status, old.Code), Is.EqualTo((409, "version_conflict")));
            Assert.That((await UpdateAsync("Order", "1", F(new { Title = "b" }), "*")).Status, Is.EqualTo(200));
            Assert.That((await UpdateAsync("Order", "1", F(new { Title = "c" }, version), "\"other\"")).Status, Is.EqualTo(400), "ヘッダーと本文が違う");
            Assert.That(await ScalarAsync("SELECT Title FROM Orders WHERE Id = 1"), Is.EqualTo("b"));
        }

        //Order を読んだ直後に、ほかの人が更新する
        sealed class UpdateAfterRead(Func<Task> update) : Codeer.LowCode.Blazor.DataIO.IModuleDataIOInterceptor
        {
            bool _done;
            public Task<List<Codeer.LowCode.Blazor.DataIO.ModuleSubmitResult>> SubmitAsync(Codeer.LowCode.Blazor.DataIO.ModuleDataIO io, Codeer.LowCode.Blazor.DataIO.SubmitContext context,
                List<Codeer.LowCode.Blazor.DataIO.ModuleSubmitData> transactionData, Func<Task<List<Codeer.LowCode.Blazor.DataIO.ModuleSubmitResult>>> next) => next();
            public async Task GetListAsync(Codeer.LowCode.Blazor.DataIO.ModuleDataIO io, SearchCondition condition, Codeer.LowCode.Blazor.Utils.Paging<Codeer.LowCode.Blazor.Repository.Data.ModuleData> result)
            {
                if (_done || condition.ModuleName != "Order") return;
                _done = true;
                await update();
            }
        }

        [Test]
        public async Task 読んでから保存するまでの間に変わっても409()
        {
            var version = (await GetAsync("Order", "1")).Version;
            Interceptor = new UpdateAfterRead(() => ExecuteAsync("UPDATE Orders SET Title = '先に変更', Ver = Ver + 1 WHERE Id = 1"));
            var reply = await UpdateAsync("Order", "1", F(new { Title = "a" }, version));
            Assert.That((reply.Status, reply.Code), Is.EqualTo((409, "version_conflict")), reply.ToString());
            Assert.That(await ScalarAsync("SELECT Title FROM Orders WHERE Id = 1"), Is.EqualTo("先に変更"));
        }

        [Test]
        public async Task 日時の時差は項目の保存のしかたに合わせて直す()
        {
            Assert.That((await UpdateAsync("Order", "1", F(new { StartsAt = "2026-04-01T10:00:00", LocalAt = "2026-04-01T10:00:00+00:00" }), "*")).Status, Is.EqualTo(200));
            var fields = (await GetAsync("Order", "1", "StartsAt,LocalAt")).Fields;
            Assert.That(fields.GetProperty("StartsAt").GetString(), Is.EqualTo("2026-04-01T10:00:00Z"), "UTC の項目は、時差なしを UTC として読む");
            Assert.That(fields.GetProperty("LocalAt").GetString(), Is.EqualTo(new DateTime(2026, 4, 1, 10, 0, 0, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss")), "そうでない項目は、サーバーの現地時刻に直す");
        }

        [Test]
        public async Task 日時の版でもぶつかりが分かる()
        {
            var version = (await GetAsync("Stamp", "1")).Version;
            var updated = await UpdateAsync("Stamp", "1", F(new { Name = "あ2" }, version));
            Assert.That(updated.Status, Is.EqualTo(200), updated.ToString());
            Assert.That((await UpdateAsync("Stamp", "1", F(new { Name = "あ3" }, version))).Status, Is.EqualTo(409));
            Assert.That((await UpdateAsync("Stamp", "1", F(new { Name = "あ3" }, updated.Version))).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task 読めない行と無い行の更新と削除は404()
        {
            Assert.That((await UpdateAsync("Order", "4", F(new { Title = "a" }), "*")).Status, Is.EqualTo(404));
            Assert.That((await UpdateAsync("Order", "999", F(new { Title = "a" }), "*")).Status, Is.EqualTo(404));
            Assert.That((await DeleteAsync("Order", "4")).Status, Is.EqualTo(404));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Orders"), Is.EqualTo(4));
        }

        [Test]
        public async Task 必須の項目を空にできず_追加後に変えられない項目がある()
        {
            Assert.That((await UpdateAsync("Order", "1", F(new { Title = (string?)null }), "*")).Errors, Is.EqualTo(new[] { "Title:required" }));
            Assert.That((await UpdateAsync("Order", "1", F(new { Fixed = "x" }), "*")).Errors, Is.EqualTo(new[] { "Fixed:read_only" }));
            Assert.That((await UpdateAsync("Order", "1", F(new Dictionary<string, object> { ["Customer.Name"] = "x" }), "*")).Errors, Is.EqualTo(new[] { "Customer.Name:read_only" }));
        }

        [Test]
        public async Task 手入力のIdは変えられる()
        {
            var reply = await UpdateAsync("Code", "B", F(new { Id = "B2", Name = "びー2" }));
            Assert.That((reply.Status, reply.Id), Is.EqualTo((200, "B2")), reply.ToString());
            Assert.That(await ScalarAsync("SELECT Name FROM Codes WHERE Code = 'B2'"), Is.EqualTo("びー2"));
        }

        [Test]
        public async Task JSONの項目は書いたキーだけが変わる()
        {
            Assert.That((await UpdateAsync("Order", "1", F(new { Extra = new { size = 8 } }), "*")).Status, Is.EqualTo(200));
            var extra = (await GetAsync("Order", "1", "Extra")).Fields.GetProperty("Extra");
            Assert.That((extra.GetProperty("color").GetString(), extra.GetProperty("size").GetInt32(), extra.GetProperty("other").GetBoolean()), Is.EqualTo(("赤", 8, true)));
            Assert.That((await UpdateAsync("Order", "1", F(new { Size = 9 }), "*")).Status, Is.EqualTo(200));
            Assert.That((await GetAsync("Order", "1", "Size")).Fields.GetProperty("Size").GetInt32(), Is.EqualTo(9));
            Assert.That((await UpdateAsync("Order", "1", F(new { Extra = new { color = 1, unknown = 2 } }), "*")).Errors, Is.EquivalentTo(new[] { "Extra.color:invalid_type", "Extra.unknown:unknown_field" }));
            Assert.That((await UpdateAsync("Order", "1", F(new { Extra = new { size = 1 }, Size = 2 }), "*")).Errors.Single(), Does.EndWith("invalid_value"));
        }

        [Test]
        public async Task ExecuteSqlのあるモジュールは編集中の内容の全部で処理が動く()
        {
            var reply = await UpdateAsync("Logged", "1", F(new { Name = "あと" }));
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            var line = (await QueryAsync("SELECT * FROM LogLines")).Single();
            Assert.That((line["Name"], line["Note"]), Is.EqualTo(((object)"あと", (object)"残る")), "書いていない項目は今の値");
        }

        #endregion

        #region 子の一覧と埋め込み

        [Test]
        public async Task 子の一覧は書いた行だけを追加と更新と削除する()
        {
            var read = await GetAsync("Order", "1");
            var items = read.Fields.GetProperty("Items");
            var reply = await UpdateAsync("Order", "1", F(new
            {
                Items = new object[]
                {
                    new { fields = new { Product = "棚板", Qty = 3 } },
                    new { id = "1", version = items[0].GetProperty("version").GetString(), fields = new { Qty = 7, Parts = new object[] { new { id = "1", delete = true }, new { fields = new { Name = "木ねじ" } } } } },
                    new { id = "2", version = items[1].GetProperty("version").GetString(), delete = true },
                },
            }, read.Version));
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(reply.Version, Is.Not.EqualTo(read.Version), "子だけの変更でも親の版が進む");
            var rows = await QueryAsync("SELECT Product, Qty FROM Items WHERE OrderId = 1 AND Kind = 'A' ORDER BY Qty");
            Assert.That(rows.Select(e => $"{e["Product"]}{e["Qty"]}"), Is.EqualTo(new[] { "棚板3", "天板7" }));
            Assert.That((await QueryAsync("SELECT Name FROM Parts WHERE ItemId = 1")).Single()["Name"], Is.EqualTo("木ねじ"));
            Assert.That(LastAudit!.Event.Targets.Select(e => $"{e.Module}:{e.Operation}"), Is.SupersetOf(new[] { "Order:Update", "Item:Add", "Item:Update", "Item:Delete", "Part:Add", "Part:Delete" }));
        }

        [Test]
        public async Task 別の親の行と一覧の条件に合わない行と無い行は同じ誤り()
        {
            foreach (var id in new[] { "4", "3", "999", "abc" })
            {
                var reply = await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id, version = "*", fields = new { Qty = 5 } } } }), "*");
                Assert.That(reply.Errors, Is.EqualTo(new[] { "Items[0].id:record_not_found" }), reply.ToString());
            }
            Assert.That(await ScalarAsync("SELECT SUM(Qty) FROM Items"), Is.EqualTo(15));
        }

        [Test]
        public async Task 子の行の版も確かめる()
        {
            var read = await GetAsync("Order", "1");
            var version = read.Fields.GetProperty("Items")[0].GetProperty("version").GetString();
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id = "1", fields = new { Qty = 5 } } } }, read.Version))).Errors, Is.EqualTo(new[] { "Items[0].version:version_required" }));
            await ExecuteAsync("UPDATE Items SET Ver = 2 WHERE Id = 1");
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id = "1", version, fields = new { Qty = 5 } } } }, read.Version))).Code, Is.EqualTo("version_conflict"));
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id = "1", fields = new { Qty = 5 } } } }), "*")).Status, Is.EqualTo(200), "* は子の行にも及ぶ");
            var fixedValue = await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id = "1", fields = new { Order = "2" } } } }), "*");
            Assert.That(fixedValue.Errors, Is.EqualTo(new[] { "Items[0].Order:invalid_value" }), "親の付け替え");
        }

        [Test]
        public async Task 一覧が許す操作だけできる()
        {
            var list = (ListFieldDesign)Design.Modules.Find("Order")!.Fields.First(e => e.Name == "Items");
            (list.CanCreate, list.CanUpdate, list.CanDelete) = (false, false, false);
            var reply = await UpdateAsync("Order", "1", F(new { Items = new object[] { new { fields = new { Product = "x" } }, new { id = "1", fields = new { Qty = 5 } }, new { id = "2", delete = true } } }), "*");
            Assert.That(reply.Errors, Is.EqualTo(new[] { "Items[0]:not_allowed", "Items[1]:not_allowed", "Items[2]:not_allowed" }));
        }

        [TestCase(ListReplaceMode.All)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        public async Task 洗い替えの一覧も書ける(ListReplaceMode mode)
        {
            ((ListFieldDesign)Design.Modules.Find("Order")!.Fields.First(e => e.Name == "Items")).ReplaceMode = mode;
            var reply = await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id = "2", fields = new { Qty = 8 } }, new { fields = new { Product = "新", Qty = 9 } } } }), "*");
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            var rows = (await QueryAsync("SELECT Product, Qty FROM Items WHERE OrderId = 1 AND Kind = 'A' ORDER BY Qty")).Select(e => $"{e["Product"]}{e["Qty"]}");
            Assert.That(rows, Is.EqualTo(mode == ListReplaceMode.All ? new[] { "脚8", "新9" } : new[] { "天板1", "脚8", "新9" }), "完全洗い替えは、書いた配列が全部の行");
        }

        [Test]
        public async Task 埋め込みは更新か追加で_外せない()
        {
            Assert.That((await UpdateAsync("Order", "1", F(new { Address = new { fields = new { } } }), "*")).Errors, Is.EqualTo(new[] { "Address.City:required" }));
            Assert.That((await UpdateAsync("Order", "1", F(new { Address = new { fields = new { City = "津" } } }), "*")).Status, Is.EqualTo(200));
            var address = (await GetAsync("Order", "1", "Address")).Fields.GetProperty("Address");
            Assert.That(address.GetProperty("fields").GetProperty("City").GetString(), Is.EqualTo("津"));
            var id = address.GetProperty("id").GetString();
            Assert.That((await UpdateAsync("Order", "1", F(new { Address = new { id, fields = new { City = "四日市" } } }), "*")).Status, Is.EqualTo(200));
            Assert.That((await QueryAsync("SELECT City FROM Addresses")).Single()["City"], Is.EqualTo("四日市"));
            Assert.That((await UpdateAsync("Order", "1", F(new { Address = (object?)null }), "*")).Errors, Is.EqualTo(new[] { "Address:not_allowed" }));
            Assert.That((await UpdateAsync("Order", "1", F(new { Address = new { id = "77", fields = new { City = "x" } } }), "*")).Errors, Is.EqualTo(new[] { "Address.id:not_allowed" }));
        }

        [Test]
        public async Task 列に持つ一覧は配列で置き換わる()
        {
            await ExecuteAsync("ALTER TABLE Codes ADD COLUMN Tags TEXT");
            Codeer.LowCode.Blazor.DbAccess.DbAccessor.ClearTableDefinitionCache();
            var json = new JsonFieldDesign { Name = "Json", DbColumn = "Json" };
            json.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "name", NodeType = JsonNodeType.Text }, new() { Key = "no", NodeType = JsonNodeType.Number }]);
            Design.AddModule(new ModuleDesign { Name = "Tag", Fields = { json, new TextFieldDesign { Name = "Name", DbColumn = "Json/name", IsRequired = true }, new NumberFieldDesign { Name = "No", DbColumn = "Json/no" }, new TextFieldDesign { Name = "NotStored" } } });
            Design.Modules.Find("Code")!.Fields.Add(new ListFieldDesign { Name = "Tags", DbColumn = "Tags", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("Tag") });
            var saved = await UpdateAsync("Code", "B", F(new { Tags = new[] { new { fields = new { Name = "赤", No = 1 } }, new { fields = new { Name = "青", No = 2 } } } }));
            Assert.That(saved.Status, Is.EqualTo(200), saved.ToString());
            var tags = (await GetAsync("Code", "B", "Tags")).Fields.GetProperty("Tags");
            Assert.That(tags.EnumerateArray().Select(e => e.GetProperty("fields").GetProperty("Name").GetString()), Is.EqualTo(new[] { "赤", "青" }));
            await ExecuteAsync("UPDATE Codes SET Tags = '[{\"name\":\"赤\",\"no\":1},{\"name\":\"青\",\"no\":2,\"other\":true}]' WHERE Code = 'B'");
            tags = (await GetAsync("Code", "B", "Tags")).Fields.GetProperty("Tags");
            Assert.That((await UpdateAsync("Code", "B", F(new { Tags = new[] { tags[1] } }))).Status, Is.EqualTo(200));
            Assert.That((string?)await ScalarAsync("SELECT Tags FROM Codes WHERE Code = 'B'"), Does.Contain("other").And.Not.Contain("赤"), "読んだ行をそのまま書けば、結線の無いキーも残る");
            Assert.That((await UpdateAsync("Code", "B", F(new { Tags = new[] { new { fields = new { Name = "x", NotStored = "y" } } } }))).Errors, Is.EqualTo(new[] { "Tags[0].NotStored:unknown_field" }));
            Assert.That((await UpdateAsync("Code", "B", F(new { Tags = new[] { new { fields = new { Json = new { name = "x", no = "数でない" } } } } }))).Errors, Is.EqualTo(new[] { "Tags[0].Json.no:invalid_type" }));
            Assert.That((await GetAsync("Code", "B", "Tags")).Fields.GetProperty("Tags").GetArrayLength(), Is.EqualTo(1));
            Assert.That((await UpdateAsync("Code", "B", F(new { Tags = new[] { new { fields = new { No = 1 } } } }))).Errors, Is.EqualTo(new[] { "Tags[0].Name:required" }));
        }

        #endregion

        #region upsert と削除

        [Test]
        public async Task upsertは無ければ追加_あれば更新_複数なら409()
        {
            var created = await UpsertAsync("Code", "Email", "n@example.com", F(new { Id = "N", Name = "ん" }));
            Assert.That((created.Status, created.Id), Is.EqualTo((201, "N")), created.ToString());
            Assert.That(created.Headers.Location.ToString(), Is.EqualTo("/api/v1/records/Code/N"));
            Assert.That(await ScalarAsync("SELECT Email FROM Codes WHERE Code = 'N'"), Is.EqualTo("n@example.com"));
            var updated = await UpsertAsync("Code", "Email", "n@example.com", F(new { Name = "ん2" }));
            Assert.That((updated.Status, updated.Id), Is.EqualTo((200, "N")), updated.ToString());

            Assert.That((await UpsertAsync("Code", "Id", "A%2F1", F(new { Name = "えー2" }))).Status, Is.EqualTo(200));
            Assert.That((await UpsertAsync("Code", "Id", "Z", F(new { Name = "ぜっと" }))).Status, Is.EqualTo(201));
            Assert.That((await UpsertAsync("Code", "Id", "A%2F1", F(new { Email = "b@example.com" }))).Status, Is.EqualTo(409), "ほかの行と重なる値への変更");

            Assert.That((await UpsertAsync("Code", "Email", "n@example.com", F(new { Email = "other@example.com" }))).Errors, Is.EqualTo(new[] { "Email:invalid_value" }), "キーと違う値は、更新でも追加でも書けない");
            var many = await UpsertAsync("Order", "Status", "20", F(new { Title = "x" }), "*");
            Assert.That((many.Status, many.Code), Is.EqualTo((409, "duplicate")));
            Assert.That((await UpsertAsync("Order", "Title", "机", F(new { Amount = 1 }))).Status, Is.EqualTo(428));
            Assert.That((await UpsertAsync("Order", "Title", "無い", F(new { Amount = 1 }), "\"old\"")).Status, Is.EqualTo(409));
            Assert.That((await UpsertAsync("Order", "Secret", "x", F(new { Amount = 1 }))).Status, Is.EqualTo(400));
            Assert.That((await UpsertAsync("Order", "Id", "999", F(new { Title = "x" }))).Status, Is.EqualTo(404), "採番する Id は指定して作れない");
        }

        [Test]
        public async Task 読めない項目をupsertのキーにして値を探れない()
        {
            var hit = await UpsertAsync("Order", "Memo", "内緒", F(new { Amount = 1 }), "*");
            var miss = await UpsertAsync("Order", "Memo", "違う", F(new { Amount = 1 }), "*");
            Assert.That((hit.Status, miss.Status), Is.EqualTo((403, 403)), hit.ToString());
        }

        [Test]
        public async Task 削除()
        {
            var version = (await GetAsync("Order", "2")).Version;
            Assert.That((await DeleteAsync("Order", "2", "\"old\"")).Status, Is.EqualTo(409));
            var reply = await DeleteAsync("Order", "2", $"\"{version}\"");
            Assert.That((reply.Status, reply.Content.Length), Is.EqualTo((204, 0)), reply.ToString());
            Assert.That((await DeleteAsync("Order", "3")).Status, Is.EqualTo(204), "物理削除は版が無くてもよい");
            Assert.That((await DeleteAsync("Order", "3")).Status, Is.EqualTo(404));

            Assert.That((await DeleteAsync("Stamp", "1")).Status, Is.EqualTo(428), "論理削除は版が要る");
            Assert.That((await DeleteAsync("Stamp", "1", "*")).Status, Is.EqualTo(204));
            Assert.That(Convert.ToInt32(await ScalarAsync("SELECT Deleted FROM Stamps WHERE Id = 1")), Is.EqualTo(1));
        }

        #endregion

        #region batch

        [Test]
        public async Task batchは前の操作のレコードを指せて全部成功か全部取り消し()
        {
            var reply = await BatchAsync(
                new { method = "create", module = "Customer", @ref = "c", fields = new { Name = "新しい客" } },
                new { method = "create", module = "Order", @ref = "o", fields = new { Title = "ref", OwnerId = "2", Customer = new { @ref = "c" } } },
                new { method = "update", module = "Order", id = new { @ref = "o" }, fields = new { Amount = 12 } },
                new { method = "upsert", module = "Code", key = new { field = "Email", value = "a@example.com" }, fields = new { Name = "更新" } },
                new { method = "delete", module = "Order", id = "2" });
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            var results = reply.Json.GetProperty("results").EnumerateArray().ToList();
            Assert.That(results.Select(e => e.GetProperty("status").GetString()), Is.EqualTo(new[] { "created", "created", "updated", "updated", "deleted" }));
            Assert.That(results.Select(e => e.GetProperty("id").GetString()), Is.EqualTo(new[] { "3", "5", "5", "A/1", "2" }));
            Assert.That(results[2].TryGetProperty("version", out _), Is.True, reply.ToString());
            var row = (await QueryAsync("SELECT CustomerId, Amount FROM Orders WHERE Id = 5")).Single();
            Assert.That((Convert.ToInt32(row["CustomerId"]), Convert.ToInt32(row["Amount"])), Is.EqualTo((3, 12)));

            //途中の失敗で全部取り消し
            var failed = await BatchAsync(
                new { method = "create", module = "Customer", fields = new { Name = "消える" } },
                new { method = "create", module = "Code", fields = new { Id = "Q", Email = "b@example.com" } });
            Assert.That((failed.Status, failed.Code), Is.EqualTo((409, "duplicate")), failed.ToString());
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Customers WHERE Name = '消える'"), Is.EqualTo(0));
        }

        [Test]
        public async Task batchの誤りは何番目の操作かを返す()
        {
            var ok = new { method = "create", module = "Customer", fields = new { Name = "x" } };
            var invalid = await BatchAsync(ok, new { method = "update", module = "Order", id = "1", version = "*", fields = new { Amount = -1 } });
            Assert.That((invalid.Json.GetProperty("operation").GetInt32(), invalid.Errors.Single()), Is.EqualTo((1, "Amount:out_of_range")));
            Assert.That((await BatchAsync(ok, new { method = "patch", module = "Order" })).Json.GetProperty("operation").GetInt32(), Is.EqualTo(1));
            Assert.That((await BatchAsync(new { method = "update", module = "Order", id = new { @ref = "none" }, fields = new { } })).Errors, Is.EqualTo(new[] { "id:unknown_ref" }));
            Assert.That((await BatchAsync(new { method = "create", module = "Order", fields = new { Title = "a", Customer = new { @ref = "none" } } })).Errors, Is.EqualTo(new[] { "Customer:unknown_ref" }));
            Assert.That((await BatchAsync(new { method = "delete", module = "Order", id = "2" }, new { method = "delete", module = "Order", id = "2" })).Errors, Is.EqualTo(new[] { "id:not_allowed" }));
            Assert.That((await BatchAsync()).Status, Is.EqualTo(400));
            Options.MaxBatchOperations = 1;
            Assert.That((await BatchAsync(ok, ok)).Status, Is.EqualTo(413));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Customers"), Is.EqualTo(2));
        }

        #endregion

        #region 添付

        [Test]
        public async Task 添付は札で渡して保存しダウンロードできる()
        {
            var upload = await UploadAsync("Order", "File", "見積.txt", "中身");
            Assert.That(upload.Status, Is.EqualTo(200), upload.ToString());
            Assert.That((upload.Json.GetProperty("fileName").GetString(), upload.Json.GetProperty("fileSize").GetInt64()), Is.EqualTo(("見積.txt", 6L)));
            var fileToken = upload.Json.GetProperty("fileToken").GetString();
            Assert.That((await DownloadAsync("Order", "1", "File")).Status, Is.EqualTo(404));

            Assert.That((await UpdateAsync("Order", "1", F(new { File = new { fileToken } }), "*")).Status, Is.EqualTo(200));
            var file = (await GetAsync("Order", "1", "File")).Fields.GetProperty("File");
            Assert.That(file.GetProperty("fileName").GetString(), Is.EqualTo("見積.txt"));
            var download = await DownloadAsync("Order", "1", "File");
            Assert.That(System.Text.Encoding.UTF8.GetString(download.Content), Is.EqualTo("中身"));
            Assert.That(download.Headers.ContentDisposition.ToString(), Does.StartWith("attachment"));
            Assert.That(download.Headers.XContentTypeOptions.ToString(), Is.EqualTo("nosniff"));

            Assert.That((await UpdateAsync("Order", "1", F(new { File = file, Title = "同じ" }), "*")).Status, Is.EqualTo(200), "読んだ値の送り返しは変更なし");
            Assert.That((await DownloadAsync("Order", "1", "File")).Status, Is.EqualTo(200));
            Assert.That((await UpdateAsync("Order", "2", F(new { File = new { fileToken } }), "*")).Errors, Is.EqualTo(new[] { "File:invalid_file_token" }), "使用済み");
            Assert.That((await UpdateAsync("Order", "1", F(new { File = (object?)null }), "*")).Status, Is.EqualTo(200));
            Assert.That((await DownloadAsync("Order", "1", "File")).Status, Is.EqualTo(404));
        }

        [Test]
        public async Task 添付の拡張子と大きさと持ち主を確かめる()
        {
            Assert.That((await UploadAsync("Order", "File", "a.exe", "x")).Status, Is.EqualTo(400));
            Assert.That((await UploadAsync("Order", "File", "a.txt", new string('x', 101))).Status, Is.EqualTo(413));
            Assert.That((await UploadAsync("Order", "Title", "a.txt", "x")).Status, Is.EqualTo(404));
            Assert.That((await DownloadAsync("Order", "4", "File")).Status, Is.EqualTo(404));
            UserId = "3";
            var fileToken = (await UploadAsync("Order", "File", "a.txt", "x")).Json.GetProperty("fileToken").GetString();
            UserId = "2";
            Assert.That((await UpdateAsync("Order", "1", F(new { File = new { fileToken } }), "*")).Errors, Is.EqualTo(new[] { "File:invalid_file_token" }));
        }

        [Test]
        public async Task DBの列に入れる添付も同じ口で扱える()
        {
            var fileToken = (await UploadAsync("Blob", "File", "b.bin", "列の中")).Json.GetProperty("fileToken").GetString();
            var created = await CreateAsync("Blob", F(new { File = new { fileToken } }));
            Assert.That(created.Status, Is.EqualTo(201), created.ToString());
            var download = await DownloadAsync("Blob", created.Id, "File");
            Assert.That(System.Text.Encoding.UTF8.GetString(download.Content), Is.EqualTo("列の中"), download.ToString());
        }

        #endregion
    }
}
