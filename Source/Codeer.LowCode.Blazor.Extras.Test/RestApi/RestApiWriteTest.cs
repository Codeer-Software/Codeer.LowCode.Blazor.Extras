using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using OpenIddict.Abstractions;
using System.Security.Claims;
using System.Text;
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
        public async Task できない操作は405_書けない項目はread_only()
        {
            UserId = "1";
            Assert.That((await CreateAsync("Order", F(new { Nothing = 1, Status = "x" }))).Status, Is.EqualTo(403), "使えないモジュールの項目を、誤りの応答から探れない");
            Assert.That((await ListAsync("Order", "sort=Nothing")).Status, Is.EqualTo(403));
            UserId = "2";
            Assert.That((await CreateAsync("Closed", F(new { Name = "x" }))).Status, Is.EqualTo(405));
            Assert.That((await UpdateAsync("Closed", "1", F(new { Name = "x" }))).Status, Is.EqualTo(405));
            Assert.That((await DeleteAsync("Closed", "1")).Status, Is.EqualTo(405));
            var denied = await CreateAsync("Order", F(new { Title = "a", OwnerId = "2", Memo = "書けない" }));
            Assert.That(denied.Errors, Is.EqualTo(new[] { "Memo:read_only" }), denied.ToString());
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
            var reply = await UpdateAsync("Order", "1", F(before.Fields, before.Version));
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
            var again = await UpdateAsync("Stamp", "1", F(new { Name = "あ3" }, updated.Version));
            Assert.That(again.Status, Is.EqualTo(200), $"{updated.Version} {again}");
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
            await ExecuteAsync("UPDATE Codes SET Tags = '[{\"no\":9,\"other\": true}]' WHERE Code = 'A/1'");
            Assert.That((await UpdateAsync("Code", "A/1", (await GetAsync("Code", "A/1")).Json)).Status, Is.EqualTo(200), "今の行に必須の値が無くても、送り返しは変更なし");
            Assert.That(await ScalarAsync("SELECT Tags FROM Codes WHERE Code = 'A/1'"), Is.EqualTo("[{\"no\":9,\"other\": true}]"));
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

        static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

        async Task<string> ContentAsync(string id)
        {
            var download = await DownloadAsync("Blob", id, "File");
            return download.Status == 200 ? Encoding.UTF8.GetString(download.Content) : download.Status.ToString();
        }

        [Test]
        public async Task DBの列に入れる添付は本文に中身を書く()
        {
            var created = await CreateAsync("Blob", F(new { File = new { fileName = "b.bin", content = Base64("列の中") } }));
            Assert.That(created.Status, Is.EqualTo(201), created.ToString());
            Assert.That(await ContentAsync(created.Id), Is.EqualTo("列の中"));

            //読んだ形の送り返しは変更なし
            var read = await GetAsync("Blob", created.Id);
            Assert.That(read.Fields.GetProperty("File").GetProperty("fileName").GetString(), Is.EqualTo("b.bin"));
            Assert.That((await UpdateAsync("Blob", created.Id, read.Json)).Status, Is.EqualTo(200));
            Assert.That(await ContentAsync(created.Id), Is.EqualTo("列の中"));

            Assert.That((await UpdateAsync("Blob", created.Id, F(new { File = new { fileName = "c.bin", content = Base64("差し替え") } }))).Status, Is.EqualTo(200));
            Assert.That(await ContentAsync(created.Id), Is.EqualTo("差し替え"));
            Assert.That((await UpsertAsync("Blob", "Id", created.Id, F(new { File = new { fileName = "c.bin", content = Base64("upsert") } }))).Status, Is.EqualTo(200));
            Assert.That(await ContentAsync(created.Id), Is.EqualTo("upsert"));
            var batch = await CallAsync((x, h) => x.BatchAsync(h), CreateHttp(body: JsonSerializer.SerializeToUtf8Bytes(new { operations = new object[]
            {
                new { method = "create", module = "Blob", fields = new { File = new { fileName = "1.bin", content = Base64("一つ目") } } },
                new { method = "create", module = "Blob", fields = new { File = new { fileName = "2.bin", content = Base64("二つ目") } } },
            } })));
            Assert.That(batch.Status, Is.EqualTo(200), batch.ToString());
            Assert.That(await ContentAsync(batch.Json.GetProperty("results")[1].GetProperty("id").GetString()!), Is.EqualTo("二つ目"));

            Assert.That((await UpdateAsync("Blob", created.Id, F(new { File = (object?)null }))).Status, Is.EqualTo(200));
            Assert.That(await ContentAsync(created.Id), Is.EqualTo("404"));
        }

        [Test]
        public async Task DBの列に入れる添付は子の行にも書ける()
        {
            await ExecuteAsync("ALTER TABLE Blobs ADD COLUMN OwnerCode TEXT");
            Codeer.LowCode.Blazor.DbAccess.DbAccessor.ClearTableDefinitionCache();
            Design.Modules.Find("Blob")!.Fields.Add(new TextFieldDesign { Name = "OwnerCode", DbColumn = "OwnerCode" });
            Design.Modules.Find("Code")!.Fields.Add(new ListFieldDesign
            {
                Name = "Files", CanCreate = true, CanUpdate = true, CanDelete = true,
                SearchCondition = new SearchCondition("Blob") { Condition = new FieldVariableMatchCondition { SearchTargetVariable = "OwnerCode.Value", Comparison = MatchComparison.Equal, Variable = "Id.Value" } },
            });
            var reply = await UpdateAsync("Code", "B", F(new { Files = new[] { new { fields = new { File = new { fileName = "a.bin", content = Base64("子") } } } } }));
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(await ContentAsync((await ScalarAsync("SELECT Id FROM Blobs WHERE OwnerCode = 'B'"))!.ToString()!), Is.EqualTo("子"));
            Assert.That((await UpdateAsync("Code", "B", F(new { Files = new[] { new { fields = new { File = new { fileName = "a.bin", content = "???" } } } } }))).Errors, Is.EqualTo(new[] { "Files[0].File.content:invalid_type" }));
        }

        [TestCase(ListReplaceMode.All, false)]
        [TestCase(ListReplaceMode.All, true)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert, false)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert, true)]
        public async Task 作り直される行の_触っていない添付は残る(ListReplaceMode mode, bool isLogicalDelete)
        {
            await ExecuteAsync("CREATE TABLE Docs (Id INTEGER PRIMARY KEY AUTOINCREMENT, OwnerCode TEXT, Name TEXT, FileName TEXT, FileSize INTEGER, FileGuid TEXT, BlobName TEXT, Blob BLOB, Deleted INTEGER DEFAULT 0)");
            var doc = Module("Doc", "Docs", Id(), Text("OwnerCode"), Text("Name"),
                new FileFieldDesign { Name = "File", StorageName = "S", DbColumnFileName = "FileName", DbColumnFileSize = "FileSize", DbColumnFileGuid = "FileGuid" }, new FileFieldDesign { Name = "Blob", DbColumnFileName = "BlobName", DbColumnFileContent = "Blob" });
            if (isLogicalDelete) doc.Fields.Add(new BooleanFieldDesign { Name = "LogicalDelete", DbColumn = "Deleted" });
            Design.AddModule(doc);
            Design.Modules.Find("Code")!.Fields.Add(new ListFieldDesign { Name = "Docs", CanCreate = true, CanUpdate = true, CanDelete = true, ReplaceMode = mode, SearchCondition = new SearchCondition("Doc") { Condition = Bind("OwnerCode.Value", "Id.Value") } });

            async Task<object> RowAsync(string name)
            {
                var token = (await UploadAsync("Doc", "File", name + ".txt", "置き場所 " + name)).Json.GetProperty("fileToken").GetString();
                return new { fields = new { Name = name, File = new { fileToken = token }, Blob = new { fileName = name + ".bin", content = Base64("列 " + name) } } };
            }
            var first = await UpdateAsync("Code", "B", F(new { Docs = new[] { await RowAsync("a"), await RowAsync("b") } }));
            Assert.That(first.Status, Is.EqualTo(200), first.ToString());

            //読んだ一覧の 1 行の名前だけを変えて、2 回送り返す
            foreach (var text in new[] { "変更 1", "変更 2" })
            {
                var body = System.Text.Json.Nodes.JsonNode.Parse((await GetAsync("Code", "B")).Json.GetRawText())!;
                body["fields"]!["Docs"]!.AsArray().Single(e => (string?)e!["fields"]!["Name"] != "b")!["fields"]!["Name"] = text;
                var reply = await UpdateAsync("Code", "B", body.ToJsonString());
                Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            }

            var rows = (await GetAsync("Code", "B")).Fields.GetProperty("Docs").EnumerateArray().OrderByDescending(e => e.GetProperty("fields").GetProperty("Name").GetString()).ToList();
            Assert.That(rows.Select(e => e.GetProperty("fields").GetProperty("Name").GetString()), Is.EqualTo(new[] { "変更 2", "b" }));
            foreach (var (row, name) in rows.Zip(["a", "b"]))
            {
                var id = row.GetProperty("id").GetString()!;
                Assert.That(Encoding.UTF8.GetString((await DownloadAsync("Doc", id, "File")).Content), Is.EqualTo("置き場所 " + name));
                Assert.That(Encoding.UTF8.GetString((await DownloadAsync("Doc", id, "Blob")).Content), Is.EqualTo("列 " + name));
            }
        }

        [Test]
        public async Task 本文に書く添付の誤りと_入れ方の取り違えは理由を返す()
        {
            var file = (FileFieldDesign)Design.Modules.Find("Blob")!.Fields.First(e => e.Name == "File");
            (file.AllowedExtensions, file.MaxAllowedSize) = (".bin", 10);
            async Task<string[]> ErrorsAsync(object value) => [.. (await CreateAsync("Blob", F(new { File = value }))).Errors];
            Assert.That(await ErrorsAsync(new { fileName = "a.bin", content = Base64(new string('x', 11)) }), Is.EqualTo(new[] { "File.content:too_large" }));
            Assert.That(await ErrorsAsync(new { fileName = "a.exe", content = "" }), Is.EqualTo(new[] { "File.fileName:invalid_value" }));
            Assert.That(await ErrorsAsync(new { content = "" }), Is.EqualTo(new[] { "File.fileName:required" }));
            Assert.That(await ErrorsAsync(new { fileName = "a.bin", content = "base64 でない" }), Is.EqualTo(new[] { "File.content:invalid_type" }));
            Assert.That(await ErrorsAsync(new { fileName = "a.bin", content = 1 }), Is.EqualTo(new[] { "File.content:invalid_type" }));
            Assert.That(await ErrorsAsync(new { fileToken = "x" }), Is.EqualTo(new[] { "File:not_allowed" }));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Blobs"), Is.EqualTo(0));
            Assert.That((await CreateAsync("Blob", F(new { File = new { fileName = "a.bin", content = Base64("0123456789") } }))).Status, Is.EqualTo(201), "ちょうど上限");

            var upload = await UploadAsync("Blob", "File", "a.bin", "x");
            Assert.That((upload.Status, upload.Errors.Single()), Is.EqualTo((400, "File:not_allowed")));
            Assert.That(upload.ToString(), Does.Contain("base64"));
            var stored = await UpdateAsync("Order", "1", F(new { File = new { fileName = "a.txt", content = Base64("x") } }), "*");
            Assert.That(stored.Errors, Is.EqualTo(new[] { "File:not_allowed" }));

            Options.MaxRequestBodyBytes = 100;
            Assert.That((await CreateAsync("Blob", F(new { File = new { fileName = "a.bin", content = new string('A', 200) } }))).Status, Is.EqualTo(413));
        }

        #endregion

        #region 読んだレコードの送り返し

        //Order の全部 (システムの項目・リンク越し・子の一覧・孫・埋め込み・JSON・添付) に値を入れる
        const string AllFields = "Title,Amount,Status,OrderedOn,StartsAt,LocalAt,Customer,Customer.Name,OwnerId,IsUrgent,Memo,Fixed,File,Extra,Color,Size,CreatedAt,UpdatedAt,Creator,"
            + "Address,Items,Items.Order,Items.Order.Title,Items.CreatedAt,Items.Parts,Items.Parts.Name,ReadOnlyItems";

        async Task PrepareAsync(ListReplaceMode mode)
        {
            await ExecuteAsync("UPDATE AppUsers SET Rank = 30 WHERE Id = '2'");
            await ExecuteAsync("ALTER TABLE Orders ADD COLUMN CreatedAt DATETIME");
            await ExecuteAsync("ALTER TABLE Orders ADD COLUMN Creator TEXT");
            await ExecuteAsync("ALTER TABLE Items ADD COLUMN CreatedAt DATETIME");
            Codeer.LowCode.Blazor.DbAccess.DbAccessor.ClearTableDefinitionCache();
            var order = Design.Modules.Find("Order")!;
            order.Fields.Add(new DateTimeFieldDesign { Name = "CreatedAt", DbColumn = "CreatedAt", SaveAsUtc = true });
            order.Fields.Add(new TextFieldDesign { Name = "Creator", DbColumn = "Creator" });
            Design.Modules.Find("Item")!.Fields.Add(new DateTimeFieldDesign { Name = "CreatedAt", DbColumn = "CreatedAt" });
            ((ListFieldDesign)order.Fields.First(e => e.Name == "Items")).ReplaceMode = mode;
            var token = (await UploadAsync("Order", "File", "a.txt", "abc")).Json.GetProperty("fileToken").GetString();
            var prepared = await UpdateAsync("Order", "1", F(new { File = new { fileToken = token }, Address = new { fields = new { City = "津" } } }), "*");
            Assert.That(prepared.Status, Is.EqualTo(200), prepared.ToString());
            await ExecuteAsync("UPDATE Orders SET CreatedAt = '2026-01-02 03:04:05.678', Creator = '9', Fixed = '固定'");
            await ExecuteAsync("UPDATE Items SET CreatedAt = '2026-01-02 03:04:05'");
        }

        async Task<string> DumpAsync()
        {
            var text = new StringBuilder();
            foreach (var table in new[] { "Orders", "Items", "Parts", "Addresses" })
                foreach (var row in await QueryAsync($"SELECT * FROM {table} ORDER BY Id")) text.AppendLine(table + " " + string.Join("|", row.Select(e => $"{e.Key}={e.Value}")));
            return text.ToString();
        }

        [TestCase(ListReplaceMode.None)]
        [TestCase(ListReplaceMode.All)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        public async Task 読んだレコードの丸ごとの送り返しは何も変えず_1項目だけ直せばその項目だけ変わる(ListReplaceMode mode)
        {
            await PrepareAsync(mode);
            var before = await DumpAsync();
            var submits = 0;
            Interceptor = new CountSubmits(() => submits++);
            foreach (var fields in new[] { null, AllFields })
            {
                var read = await GetAsync("Order", "1", fields);
                Assert.That(read.Status, Is.EqualTo(200), read.ToString());
                var same = await UpdateAsync("Order", "1", read.Json);
                Assert.That((same.Status, same.Json.TryGetProperty("version", out var v) ? v.GetString() : null), Is.EqualTo((200, read.Version)), same.ToString());
                Assert.That(await DumpAsync(), Is.EqualTo(before));
                Assert.That(submits, Is.Zero, "変更が無ければ保存を呼ばない");
            }

            var edited = System.Text.Json.Nodes.JsonNode.Parse((await GetAsync("Order", "1", AllFields)).Json.GetRawText())!;
            edited["fields"]!["Amount"] = 555;
            var reply = await UpdateAsync("Order", "1", edited.ToJsonString());
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            string Mask(string dump) => System.Text.RegularExpressions.Regex.Replace(dump, @"(UpdatedAt=[^|]*|Ver=\d+|Amount=[\d.]+)", "*");
            var after = await DumpAsync();
            Assert.That(Mask(after), Is.EqualTo(Mask(before)));
            Assert.That(after, Does.Contain("Amount=555"));
            Assert.That(after.Split('\n').Where(e => !e.StartsWith("Orders")), Is.EqualTo(before.Split('\n').Where(e => !e.StartsWith("Orders"))));
        }

        sealed class CountSubmits(Action onSubmit) : Codeer.LowCode.Blazor.DataIO.IModuleDataIOInterceptor
        {
            public Task<List<Codeer.LowCode.Blazor.DataIO.ModuleSubmitResult>> SubmitAsync(Codeer.LowCode.Blazor.DataIO.ModuleDataIO io, Codeer.LowCode.Blazor.DataIO.SubmitContext context,
                List<Codeer.LowCode.Blazor.DataIO.ModuleSubmitData> transactionData, Func<Task<List<Codeer.LowCode.Blazor.DataIO.ModuleSubmitResult>>> next)
            {
                onSubmit();
                return next();
            }
            public Task GetListAsync(Codeer.LowCode.Blazor.DataIO.ModuleDataIO io, SearchCondition condition, Codeer.LowCode.Blazor.Utils.Paging<Codeer.LowCode.Blazor.Repository.Data.ModuleData> result) => Task.CompletedTask;
        }

        [Test]
        public async Task 書けない項目は今の値と違えば誤り_追加では同じ値でも誤り()
        {
            await PrepareAsync(ListReplaceMode.None);
            var fields = (await GetAsync("Order", "1", AllFields)).Fields;
            Assert.That((await UpdateAsync("Order", "1", F(new Dictionary<string, object?> { ["CreatedAt"] = "2020-01-01T00:00:00Z", ["Creator"] = null, ["Customer.Name"] = "x", ["Fixed"] = "x" }), "*")).Errors,
                Is.EquivalentTo(new[] { "CreatedAt:read_only", "Creator:read_only", "Customer.Name:read_only", "Fixed:read_only" }));
            Assert.That((await UpdateAsync("Order", "1", F(new { CreatedAt = "2026-01-02T12:04:05.678+09:00" }), "*")).Status, Is.EqualTo(200), "書き方が違っても同じ時刻");
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = new[] { new { id = "1", fields = new { CreatedAt = "2020-01-01T00:00:00" } } } }), "*")).Errors, Is.EqualTo(new[] { "Items[0].CreatedAt:read_only" }));
            Assert.That((await CreateAsync("Order", F(new Dictionary<string, object?> { ["Title"] = "a", ["CreatedAt"] = fields.GetProperty("CreatedAt"), ["Customer.Name"] = "青空商事" }))).Errors,
                Is.EquivalentTo(new[] { "CreatedAt:read_only", "Customer.Name:read_only" }));
        }

        [Test]
        public async Task 更新とupsertは_アクセストークンなら読むスコープも要る()
        {
            await ExecuteAsync("UPDATE Orders SET Fixed = '固定' WHERE Id = 1");
            Claim[] Token(params string[] scopes) => [.. scopes.Select(e => new Claim(OpenIddictConstants.Claims.Private.Scope, e)), new Claim(OAuthServer.ClientDisplayClaim, "t")];
            Task<Reply> PatchAsync(object fields, Claim[] claims) => CallAsync((s, h) => s.UpdateRecordAsync(h, "Order", "1"), CreateHttp(body: Json(F(fields)), ifMatch: "*", claims: claims));
            Task<Reply> PutAsync(object fields, Claim[] claims) => CallAsync((s, h) => s.UpsertRecordAsync(h, "Code", "Email", "a@example.com"), CreateHttp("/api/v1/records/Code/by/Email/a@example.com", body: Json(F(fields)), claims: claims));
            Task<Reply> PostBatchAsync(Claim[] claims, params object[] operations) => CallAsync((s, h) => s.BatchAsync(h), CreateHttp(body: Json(new { operations }), claims: claims));

            //読むスコープがあれば (トークンでない要求も)、今と同じ値は変更なし
            foreach (var claims in new[] { Token("data.read", "data.write"), Array.Empty<Claim>() })
            {
                var same = await PatchAsync(new { Fixed = "固定" }, claims);
                Assert.That(same.Status, Is.EqualTo(200), same.ToString());
                Assert.That((await PatchAsync(new { Fixed = "違う" }, claims)).Errors, Is.EquivalentTo(new[] { "Fixed:read_only" }));
                Assert.That((await PutAsync(new { Name = "えー" }, claims)).Status, Is.EqualTo(200));
            }

            //書くスコープだけなら、今の内容と比べる操作は、値によらず読む前に断る
            var writeOnly = Token("data.write");
            var orders = await ScalarAsync("SELECT COUNT(*) FROM Orders");
            foreach (var reply in new[]
            {
                await PatchAsync(new { Fixed = "固定" }, writeOnly),
                await PatchAsync(new { Fixed = "違う" }, writeOnly),
                await PatchAsync(new { Title = "書ける" }, writeOnly),
                await PutAsync(new { Name = "変更" }, writeOnly),
                await PutAsync(new { Name = "えー" }, writeOnly),
                //batch は、更新か upsert が 1 つでもあれば、前の操作も実行しない
                await PostBatchAsync(writeOnly, new { method = "create", module = "Customer", fields = new { Name = "足さない" } }, new { method = "update", module = "Order", id = "1", version = "*", fields = new { Title = "変更" } }),
                await PostBatchAsync(writeOnly, new { method = "delete", module = "Order", id = "2" }, new { method = "upsert", module = "Code", key = new { field = "Email", value = "a@example.com" }, fields = new { Name = "変更" } }),
            })
            {
                Assert.That((reply.Status, reply.Code), Is.EqualTo((403, "access_denied")), reply.ToString());
                Assert.That(reply.ToString(), Does.Contain("data.read"));
            }
            Assert.That(await ScalarAsync("SELECT Title FROM Orders WHERE Id = 1"), Is.EqualTo("机"));
            Assert.That(await ScalarAsync("SELECT Name FROM Codes WHERE Code = 'A/1'"), Is.EqualTo("えー"));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Customers"), Is.EqualTo(2));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Orders"), Is.EqualTo(orders));

            //追加と削除は、書くスコープだけでできる (batch でも)
            var created = await CallAsync((s, h) => s.CreateRecordAsync(h, "Customer"), CreateHttp("/api/v1/records/Customer", body: Json(F(new { Name = "新しい客" })), claims: writeOnly));
            Assert.That(created.Status, Is.EqualTo(201), created.ToString());
            //版を書いた削除は、今の版と比べるので読むスコープも要る (合うかどうかで今の版が分かる)。「今の版で」(*) は比べない
            foreach (var reply in new[]
            {
                await CallAsync((s, h) => s.DeleteRecordAsync(h, "Customer", created.Id), CreateHttp(ifMatch: "\"n1\"", claims: writeOnly)),
                await PostBatchAsync(writeOnly, new { method = "delete", module = "Customer", id = created.Id, version = "n1" }, new { method = "delete", module = "Customer", id = created.Id }),
            })
            {
                Assert.That((reply.Status, reply.Code), Is.EqualTo((403, "access_denied")), reply.ToString());
            }
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Customers"), Is.EqualTo(3));
            var deleted = await CallAsync((s, h) => s.DeleteRecordAsync(h, "Customer", created.Id), CreateHttp(ifMatch: "*", claims: writeOnly));
            Assert.That(deleted.Status, Is.EqualTo(204), deleted.ToString());
            var batch = await PostBatchAsync(writeOnly, new { method = "create", module = "Customer", fields = new { Name = "batch の客" } });
            Assert.That(batch.Status, Is.EqualTo(200), batch.ToString());
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Customers"), Is.EqualTo(3));
        }

        [Test]
        public async Task 更新は_書いていないDBの列の添付の中身を読まない()
        {
            await ExecuteAsync("ALTER TABLE Blobs ADD COLUMN Note TEXT");
            Design.Modules.Find("Blob")!.Fields.Add(Text("Note"));
            var created = await CreateAsync("Blob", F(new { File = new { fileName = "b.bin", content = Base64("列の中") } }));
            Assert.That(created.Status, Is.EqualTo(201), created.ToString());

            var spy = new ReadSpy();
            Interceptor = spy;
            Assert.That((await UpdateAsync("Blob", created.Id, F(new { Note = "変更" }))).Status, Is.EqualTo(200));
            Assert.That((await UpsertAsync("Blob", "Id", created.Id, F(new { Note = "変更 2" }))).Status, Is.EqualTo(200));
            Assert.That(spy.ContentCount("Blob", "File"), Is.EqualTo(0), "中身を読んでいない");
            Assert.That(await ScalarAsync($"SELECT Note FROM Blobs WHERE Id = {created.Id}"), Is.EqualTo("変更 2"));
            Assert.That(await ContentAsync(created.Id), Is.EqualTo("列の中"), "書いていない添付は残る");

            Assert.That((await DeleteAsync("Blob", created.Id)).Status, Is.EqualTo(204));
        }

        [Test]
        public async Task 読めない項目は今の値と同じかを応答で区別しない()
        {
            var customer = Design.Modules.Find("Customer")!;
            customer.UserReadCondition.ModuleName = "AppUser";
            customer.UserReadCondition.Condition = Codeer.LowCode.Blazor.Repository.Match.MultiMatchCondition.And(new FieldValueMatchCondition { SearchTargetVariable = "Rank.Value", Comparison = MatchComparison.GreaterThan, Value = MultiTypeValue.Create(20) });
            foreach (var name in new[] { "青空商事", "違う" })
                Assert.That((await UpdateAsync("Order", "1", F(new Dictionary<string, object?> { ["Customer.Name"] = name }), "*")).Errors, Is.EqualTo(new[] { "Customer.Name:read_only" }));

            var order = Design.Modules.Find("Order")!;
            order.Fields.OfType<PermissionFieldDesign>().Single().TargetFields.Add("Creator");
            await ExecuteAsync("ALTER TABLE Orders ADD COLUMN Creator TEXT DEFAULT '9'");
            Codeer.LowCode.Blazor.DbAccess.DbAccessor.ClearTableDefinitionCache();
            order.Fields.Add(new TextFieldDesign { Name = "Creator", DbColumn = "Creator" });
            foreach (var value in new[] { "9", "x", null })
                Assert.That((await UpdateAsync("Order", "1", F(new { Creator = value }), "*")).Errors, Is.EqualTo(new[] { "Creator:read_only" }));
            //書く権限の無い (読む権限も無い) 項目への書き込みは、値によらず同じ誤り
            foreach (var value in new[] { "内緒", "x" }) Assert.That((await UpdateAsync("Order", "1", F(new { Memo = value }), "*")).Errors, Is.EqualTo(new[] { "Memo:read_only" }));
        }

        [Test]
        public async Task 読んだ後に変わっていれば_書けない項目の違いより先に409()
        {
            await PrepareAsync(ListReplaceMode.None);
            var read = await GetAsync("Order", "1");
            Assert.That((await UpdateAsync("Order", "1", F(new { Title = "先に変更" }), "*")).Status, Is.EqualTo(200));
            var reply = await UpdateAsync("Order", "1", read.Json);
            Assert.That((reply.Status, reply.Code), Is.EqualTo((409, "version_conflict")), reply.ToString());
        }

        [Test]
        public async Task upsertの更新でも読んだレコードをそのまま送れる()
        {
            var read = await GetAsync("Code", "B");
            Assert.That((await UpsertAsync("Code", "Email", "b@example.com", read.Json)).Status, Is.EqualTo(200));
            var other = System.Text.Json.Nodes.JsonNode.Parse(read.Json.GetRawText())!;
            other["id"] = "A/1";
            Assert.That((await UpsertAsync("Code", "Email", "b@example.com", other.ToJsonString())).Errors, Is.EqualTo(new[] { "id:invalid_value" }));
            Assert.That((await UpsertAsync("Code", "Email", "none@example.com", new { id = "B", fields = new { Name = "x" } })).Errors, Is.EqualTo(new[] { "id:invalid_value" }));
        }

        [Test]
        public async Task 完全洗い替えの一覧は変わったときだけ入れ替える()
        {
            await PrepareAsync(ListReplaceMode.All);
            await ExecuteAsync("DELETE FROM Parts");
            var items = (await GetAsync("Order", "1", "Items")).Fields.GetProperty("Items");
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = new[] { items[1], items[0] } }), "*")).Status, Is.EqualTo(200));
            Assert.That(await ScalarAsync("SELECT GROUP_CONCAT(Id) FROM Items"), Is.EqualTo("1,2,3,4"), "順が違うだけなら同じ");

            var edited = System.Text.Json.Nodes.JsonNode.Parse(items.GetRawText())!;
            edited[0]!["fields"]!["Qty"] = 7;
            var reply = await UpdateAsync("Order", "1", F(new { Items = edited }), "*");
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That((await QueryAsync("SELECT Product, Qty FROM Items WHERE OrderId = 1 AND Kind = 'A' ORDER BY Id")).Select(e => $"{e["Product"]}{e["Qty"]}"), Is.EqualTo(new[] { "天板7", "脚4" }));
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = Array.Empty<object>() }), "*")).Status, Is.EqualTo(200));
            Assert.That(await ScalarAsync("SELECT GROUP_CONCAT(Product) FROM Items"), Is.EqualTo("別の種類,背もたれ"));
        }

        [Test]
        public async Task 読み切れない完全洗い替えの一覧は断り_ほかの項目は書ける()
        {
            await PrepareAsync(ListReplaceMode.All);
            Options.MaxChildRecords = 1;
            var read = await GetAsync("Order", "1");
            Assert.That(read.Json.GetProperty("incomplete").EnumerateArray().Select(e => e.GetString()), Does.Contain("Items"));
            Assert.That((await UpdateAsync("Order", "1", read.Json)).Errors, Is.EqualTo(new[] { "Items:not_allowed" }));
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = Array.Empty<object>() }), "*")).Errors, Is.EqualTo(new[] { "Items:not_allowed" }));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Items"), Is.EqualTo(4));
            Assert.That((await UpdateAsync("Order", "1", F(new { Title = "a" }), "*")).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task 完全洗い替えも一覧が許す操作だけできる()
        {
            var list = (ListFieldDesign)Design.Modules.Find("Order")!.Fields.First(e => e.Name == "Items");
            list.ReplaceMode = ListReplaceMode.All;
            (list.CanUpdate, list.CanDelete) = (false, false);
            await ExecuteAsync("DELETE FROM Parts");
            var items = (await GetAsync("Order", "1", "Items")).Fields.GetProperty("Items");
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = items }), "*")).Status, Is.EqualTo(200));
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = new object[] { items[0] } }), "*")).Errors, Is.EqualTo(new[] { "Items:not_allowed" }));
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = new object[] { items[0], new { id = "2", fields = new { Qty = 5 } } } }), "*")).Errors, Is.EqualTo(new[] { "Items[1]:not_allowed" }));
        }

        [TestCase(ListReplaceMode.All)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        public async Task 作り直す行の下に行があれば断る(ListReplaceMode mode)
        {
            await PrepareAsync(mode);
            var items = (await GetAsync("Order", "1", "Items")).Fields.GetProperty("Items");
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id = "1", fields = new { Qty = 5 } }, items[1] } }), "*")).Errors, Is.EqualTo(new[] { "Items[0]:not_allowed" }));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Parts"), Is.EqualTo(1));
        }

        [TestCase("DeleteTogether", ListReplaceMode.All, false)]
        [TestCase("DeleteTogether", ListReplaceMode.UpdateAsDeleteInsert, false)]
        [TestCase("Reference", ListReplaceMode.All, false)]
        [TestCase("Reference", ListReplaceMode.UpdateAsDeleteInsert, false)]
        [TestCase("ReferenceByOtherValue", ListReplaceMode.All, true)]
        [TestCase("ReferenceByOtherValue", ListReplaceMode.UpdateAsDeleteInsert, true)]
        public async Task 編集しない一覧も_行と一緒に消えるか結び付きが切れるなら作り直しを断る(string kind, ListReplaceMode mode, bool canWrite)
        {
            await PrepareAsync(mode);
            var parts = (ListFieldDesign)Design.Modules.Find("Item")!.Fields.First(e => e.Name == "Parts");
            parts.CanCreate = parts.CanUpdate = parts.CanDelete = false;
            parts.DeleteTogether = kind == "DeleteTogether";
            if (kind == "ReferenceByOtherValue")
            {
                parts.SearchCondition.Condition = new FieldVariableMatchCondition { SearchTargetVariable = "Name.Value", Comparison = MatchComparison.Equal, Variable = "Product.Value" };
                await ExecuteAsync("UPDATE Parts SET Name = '天板'");
            }
            var items = (await GetAsync("Order", "1", "Items")).Fields.GetProperty("Items");
            var reply = await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id = "1", fields = new { Qty = 5 } }, items[1] } }), "*");
            if (canWrite) Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            else Assert.That(reply.Errors, Is.EqualTo(new[] { "Items[0]:not_allowed" }), reply.ToString());
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Items WHERE Product = '天板' AND Qty = 5"), Is.EqualTo(canWrite ? 1 : 0));
            Assert.That(await ScalarAsync("SELECT COUNT(*) FROM Parts"), Is.EqualTo(1));
        }

        //明細 (Order.Items) に Note を足し、書く人 (担当) の Note への権限を決める。明細 1 = 天板 (数量 1) / 2 = 脚 (数量 4)
        async Task PrepareHiddenAsync(ListReplaceMode mode, string permission)
        {
            await ExecuteAsync("DELETE FROM Parts");
            await ExecuteAsync("ALTER TABLE Items ADD COLUMN Note TEXT");
            await ExecuteAsync("UPDATE Items SET Note = 'keep' || Id");
            Codeer.LowCode.Blazor.DbAccess.DbAccessor.ClearTableDefinitionCache();
            var item = Design.Modules.Find("Item")!;
            var rule = new PermissionFieldDesign { Name = "NoteRule", TargetFields = { "Note" } };
            var isWide = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            if (permission == "Fixed") rule.ReadCondition.Condition = isWide;
            if (permission == "ByRow") rule.ReadCondition.Condition = MultiMatchCondition.Or(isWide, Match("Product.Value", MatchComparison.Equal, MultiTypeValue.Create("天板")));
            if (permission == "WriteFixed") rule.WriteCondition.Condition = isWide;
            if (permission == "WriteByRow") rule.WriteCondition.Condition = Match("Product.Value", MatchComparison.Equal, MultiTypeValue.Create("天板"));
            item.Fields.AddRange([Text("Note"), rule]);
            ((ListFieldDesign)Design.Modules.Find("Order")!.Fields.First(e => e.Name == "Items")).ReplaceMode = mode;
        }

        async Task<string> NotesAsync() => string.Join(",", (await QueryAsync("SELECT Product, Qty, Note FROM Items WHERE OrderId = 1 AND Kind = 'A' ORDER BY Product DESC")).Select(e => $"{e["Product"]}{e["Qty"]}{e["Note"]}"));

        const string OriginalNotes = "脚4keep2,天板1keep1";

        [TestCase(ListReplaceMode.All, "Fixed", "Items[0],Items[1]")]
        [TestCase(ListReplaceMode.All, "ByRow", "Items[1]")]
        [TestCase(ListReplaceMode.All, "WriteFixed", "Items[0],Items[1]")]
        [TestCase(ListReplaceMode.All, "WriteByRow", "")]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert, "Fixed", "Items[1]")]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert, "ByRow", "Items[1]")]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert, "WriteFixed", "Items[1]")]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert, "WriteByRow", "")]
        public async Task 作り直しで値が失われる項目のある行は断る(ListReplaceMode mode, string permission, string refused)
        {
            await PrepareHiddenAsync(mode, permission);
            var read = await GetAsync("Order", "1", "Items");
            Assert.That((await UpdateAsync("Order", "1", read.Json)).Status, Is.EqualTo(200), "送り返しは変更なし");
            Assert.That(await NotesAsync(), Is.EqualTo(OriginalNotes));

            //脚の数量だけを変える
            string Edit(JsonElement json)
            {
                var edited = System.Text.Json.Nodes.JsonNode.Parse(json.GetRawText())!;
                edited["fields"]!["Items"]![1]!["fields"]!["Qty"] = 8;
                return edited.ToJsonString();
            }
            var reply = await UpdateAsync("Order", "1", Edit(read.Json));
            if (refused.Length == 0)
            {
                Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
                Assert.That(await NotesAsync(), Is.EqualTo("脚8keep2,天板1keep1"), "読めて足せる値は引き継ぐ");
                return;
            }
            Assert.That(reply.Errors, Is.EqualTo(refused.Split(',').Select(e => e + ":not_allowed")), reply.ToString());
            Assert.That(reply.ToString(), Does.Not.Contain("Note"));
            Assert.That(await NotesAsync(), Is.EqualTo(OriginalNotes));

            //行の追加は、今の行を作り直さない一覧ならできる
            var items = read.Fields.GetProperty("Items").EnumerateArray().Cast<object>().Append(new { fields = new { Product = "新", Qty = 1 } });
            Assert.That((await UpdateAsync("Order", "1", F(new { Items = items }), "*")).Status, Is.EqualTo(mode == ListReplaceMode.All ? 400 : 200));
            //行の全部を消すのは、消す操作
            if (mode == ListReplaceMode.All) Assert.That((await UpdateAsync("Order", "1", F(new { Items = Array.Empty<object>() }), "*")).Status, Is.EqualTo(200));

            //扱える人は書ける
            await ExecuteAsync("DELETE FROM Items");
            await ExecuteAsync("INSERT INTO Items VALUES (11, 1, 'A', '天板', 1, 1, 'keep1'), (12, 1, 'A', '脚', 4, 1, 'keep2')");
            await ExecuteAsync("UPDATE AppUsers SET Rank = 30 WHERE Id = '2'");
            Assert.That((await UpdateAsync("Order", "1", Edit((await GetAsync("Order", "1", "Items")).Json))).Status, Is.EqualTo(200));
            Assert.That(await NotesAsync(), Is.EqualTo("脚8keep2,天板1keep1"));
        }

        [TestCase(ListReplaceMode.All)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        public async Task 読めない項目に書いて作り直すことも断る(ListReplaceMode mode)
        {
            await PrepareHiddenAsync(mode, "ByRow");
            var reply = await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id = "1" }, new { id = "2", fields = new { Note = "x" } } } }), "*");
            Assert.That(reply.Errors, Is.EqualTo(new[] { "Items[1]:not_allowed" }), reply.ToString());
            Assert.That(await NotesAsync(), Is.EqualTo(OriginalNotes));
        }

        [TestCase(ListReplaceMode.All)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        public async Task 書けない項目が空なら作り直せる(ListReplaceMode mode)
        {
            await PrepareHiddenAsync(mode, "WriteFixed");
            await ExecuteAsync("UPDATE Items SET Note = NULL");
            var reply = await UpdateAsync("Order", "1", F(new { Items = new object[] { new { id = "1" }, new { id = "2", fields = new { Qty = 8 } } } }), "*");
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(await NotesAsync(), Is.EqualTo("脚8,天板1"));
        }

        [TestCase(ListReplaceMode.All)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        public async Task 読み出しに出ない項目のある行も作り直さない(ListReplaceMode mode)
        {
            await PrepareHiddenAsync(mode, "WriteByRow");
            var item = Design.Modules.Find("Item")!;
            item.Fields.RemoveAll(e => e.Name is "Note" or "NoteRule");
            item.Fields.AddRange([new PasswordFieldDesign { Name = "Password" }, new Designs.PasswordHashFieldDesign { Name = "Hash", PasswordFieldName = "Password", DbColumnHash = "Note" }]);
            object Rows(int qty) => F(new { Items = new object[] { new { id = "1" }, new { id = "2", fields = new { Qty = qty } } } });
            Assert.That((await UpdateAsync("Order", "1", Rows(4), "*")).Status, Is.EqualTo(200));
            var reply = await UpdateAsync("Order", "1", Rows(8), "*");
            Assert.That(reply.Errors, Does.Contain("Items[1]:not_allowed"), reply.ToString());
            Assert.That(await NotesAsync(), Is.EqualTo(OriginalNotes));
        }

        [TestCase(ListReplaceMode.All)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        public async Task 孫の一覧も_読めない値のある行を作り直さない(ListReplaceMode mode)
        {
            await ExecuteAsync("ALTER TABLE Parts ADD COLUMN Note TEXT DEFAULT 'keep'");
            Codeer.LowCode.Blazor.DbAccess.DbAccessor.ClearTableDefinitionCache();
            var rule = new PermissionFieldDesign { Name = "NoteRule", TargetFields = { "Note" } };
            rule.ReadCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            Design.Modules.Find("Part")!.Fields.AddRange([Text("Note"), rule]);
            ((ListFieldDesign)Design.Modules.Find("Item")!.Fields.First(e => e.Name == "Parts")).ReplaceMode = mode;
            var body = F(new { Items = new[] { new { id = "1", fields = new { Parts = new[] { new { id = "1", fields = new { Name = "釘" } } } } } } });
            Assert.That((await UpdateAsync("Order", "1", body, "*")).Errors, Is.EqualTo(new[] { "Items[0].Parts[0]:not_allowed" }));
            Assert.That(await ScalarAsync("SELECT Name || Note FROM Parts"), Is.EqualTo("ねじkeep"));
        }

        [TestCase("Fixed")]
        [TestCase("ByRow")]
        [TestCase("List")]
        public async Task 列に持つ一覧も_読めない値が消えるなら断る(string permission)
        {
            await ExecuteAsync("ALTER TABLE Codes ADD COLUMN Tags TEXT");
            Codeer.LowCode.Blazor.DbAccess.DbAccessor.ClearTableDefinitionCache();
            var json = new JsonFieldDesign { Name = "Json", DbColumn = "Json" };
            json.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "name", NodeType = JsonNodeType.Text }]);
            var tag = new ModuleDesign { Name = "Tag", Fields = { json, new TextFieldDesign { Name = "Name", DbColumn = "Json/name" } } };
            Design.AddModule(tag);
            var code = Design.Modules.Find("Code")!;
            code.Fields.Add(new ListFieldDesign { Name = "Tags", DbColumn = "Tags", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("Tag") });
            var isWide = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            var rule = new PermissionFieldDesign { Name = "Rule", TargetFields = { permission is "List" ? "Tags" : "Json" } };
            rule.ReadCondition.Condition = permission switch
            {
                "Fixed" => isWide,
                "ByRow" => MultiMatchCondition.Or(isWide, Match("Name.Value", MatchComparison.Equal, MultiTypeValue.Create("赤"))),
                _ => MultiMatchCondition.Or(isWide, Match("Name.Value", MatchComparison.Equal, MultiTypeValue.Create("えー"))),
            };
            (permission == "List" ? code : tag).Fields.Add(rule);
            const string stored = "[{\"name\":\"赤\"},{\"name\":\"青\"}]";
            await ExecuteAsync($"UPDATE Codes SET Tags = '{stored}'");

            var read = await GetAsync("Code", "B");
            Assert.That((await UpdateAsync("Code", "B", read.Json)).Status, Is.EqualTo(200), "送り返しは変更なし");
            Assert.That(await ScalarAsync("SELECT Tags FROM Codes WHERE Code = 'B'"), Is.EqualTo(stored));
            var reply = await UpdateAsync("Code", "B", F(new { Tags = new[] { new { fields = new { Name = "新" } } } }));
            Assert.That(reply.Errors, Does.Contain("Tags:not_allowed"), reply.ToString());
            Assert.That(await ScalarAsync("SELECT Tags FROM Codes WHERE Code = 'B'"), Is.EqualTo(stored));

            await ExecuteAsync("UPDATE AppUsers SET Rank = 30 WHERE Id = '2'");
            Assert.That((await UpdateAsync("Code", "B", F(new { Tags = new[] { new { fields = new { Name = "新" } } } }))).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task 読めない項目への書き込みは_値によらず応答が同じ()
        {
            PermissionFieldDesign Hide(params string[] names)
            {
                var rule = new PermissionFieldDesign { Name = "HideRule", TargetFields = [.. names] };
                rule.ReadCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
                return rule;
            }
            Design.Modules.Find("Order")!.Fields.Add(Hide("Status", "Amount", "Fixed", "Extra", "File", "ReadOnlyItems"));
            Design.Modules.Find("Order")!.Fields.OfType<TextFieldDesign>().Single(e => e.Name == "Fixed").MaxLength = 3;
            Design.Modules.Find("Item")!.Fields.Add(Hide("Kind"));
            Design.Modules.Find("Item")!.Fields.OfType<TextFieldDesign>().Single(e => e.Name == "Kind").MaxLength = 3;
            Design.Modules.Find("Order")!.Fields.OfType<ListFieldDesign>().Single(e => e.Name == "Items").SearchCondition.Condition = Bind("Order.Value", "Id.Value");

            static string Body(Reply reply)
            {
                var json = System.Text.Json.Nodes.JsonNode.Parse(reply.Json.GetRawText())!.AsObject();
                json.Remove("requestId");
                return $"{reply.Status} {json.ToJsonString()}";
            }
            async Task CheckAsync(string expected, object?[] values, Func<object?, Task<Reply>> write)
            {
                var replies = new List<string>();
                foreach (var value in values)
                {
                    var reply = await write(value);
                    Assert.That(reply.Errors, Is.EqualTo(new[] { expected }), reply.ToString());
                    replies.Add(Body(reply));
                }
                Assert.That(replies.Distinct().Count(), Is.EqualTo(1), string.Join("\n", replies));
            }
            var cases = new (string Field, object?[] Values)[]
            {
                ("Status", ["10", "無い候補", 5, null, new { @ref = "x" }]), ("Amount", [100, 99999, "数でない", null]), ("Fixed", ["短い", "長すぎる文字", 5, null]),
                ("Extra", [new { color = "赤" }, new { none = 1 }, "x", null]), ("Color", ["赤", 5]), ("File", [new { fileToken = "x" }, new { fileName = "a.exe", content = "x" }, 5]),
            };
            foreach (var (field, values) in cases)
            {
                await CheckAsync(field + ":read_only", values, v => UpdateAsync("Order", "1", F(new Dictionary<string, object?> { [field] = v }), "*"));
                await CheckAsync(field + ":read_only", values, v => CreateAsync("Order", F(new Dictionary<string, object?> { ["Title"] = "a", [field] = v })));
            }
            Design.Modules.Find("Item")!.Fields.OfType<TextFieldDesign>().Single(e => e.Name == "Product").IsRequired = false;
            foreach (var row in new[] { new { id = (string?)"1" }, new { id = (string?)null } })
                await CheckAsync("Items[0].Kind:read_only", ["A", "長すぎる文字", 5], v => UpdateAsync("Order", "1", F(new { Items = new[] { new { row.id, version = row.id == null ? null : "*", fields = new { Kind = v } } } }), "*"));

            //読めるが書けない項目は、今の値と同じなら通る
            var rule = Design.Modules.Find("Order")!.Fields.OfType<PermissionFieldDesign>().Single(e => e.Name == "HideRule");
            (rule.WriteCondition.Condition, rule.ReadCondition.Condition) = (rule.ReadCondition.Condition, null);
            Assert.That((await UpdateAsync("Order", "1", F(new { Status = "10", Amount = 100.0, Extra = new { color = "赤" }, Color = "赤" }), "*")).Status, Is.EqualTo(200));
            Assert.That((await UpdateAsync("Order", "1", F(new { Amount = 101, Extra = new { color = "青" } }), "*")).Errors, Is.EqualTo(new[] { "Amount:read_only", "Extra:read_only" }));
        }

        [Test]
        public async Task 列に持つ一覧の読めない項目も_値によらず応答が同じ()
        {
            await ExecuteAsync("ALTER TABLE Codes ADD COLUMN Tags TEXT");
            Codeer.LowCode.Blazor.DbAccess.DbAccessor.ClearTableDefinitionCache();
            var json = new JsonFieldDesign { Name = "Json", DbColumn = "Json" };
            json.JsonFieldSettings.JsonNodes.AddRange([new() { Key = "no", NodeType = JsonNodeType.Number }]);
            var rule = new PermissionFieldDesign { Name = "Rule", TargetFields = { "Json" } };
            rule.ReadCondition.Condition = Match("CurrentUser.Rank.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(20));
            Design.AddModule(new ModuleDesign { Name = "Tag", Fields = { json, new NumberFieldDesign { Name = "No", DbColumn = "Json/no", Max = 5, IsRequired = true }, rule } });
            Design.Modules.Find("Code")!.Fields.Add(new ListFieldDesign { Name = "Tags", DbColumn = "Tags", CanCreate = true, CanUpdate = true, CanDelete = true, SearchCondition = new SearchCondition("Tag") });
            foreach (var value in new object[] { 1, 99, "x" })
                Assert.That((await UpdateAsync("Code", "B", F(new { Tags = new[] { new { fields = new { No = value } } } }))).Errors, Is.EqualTo(new[] { "Tags[0].No:read_only" }));
            var empty = await UpdateAsync("Code", "B", F(new { Tags = new[] { new { fields = new { } } } }));
            Assert.That(empty.Errors, Is.EqualTo(new[] { "Tags[0]:not_allowed" }), empty.ToString());
        }

        [TestCase(ListReplaceMode.All)]
        [TestCase(ListReplaceMode.UpdateAsDeleteInsert)]
        public async Task 値を扱えない型の列は_空と確かめられた行だけ作り直す(ListReplaceMode mode)
        {
            await PrepareHiddenAsync(mode, "WriteByRow");
            var item = Design.Modules.Find("Item")!;
            item.Fields.RemoveAll(e => e.Name is "Note" or "NoteRule");
            Design.AddModule(Module("Flow", "Codes", new IdFieldDesign { Name = "Id", DbColumn = "Code", IsManualInput = true }));
            item.Fields.Add(new Designs.ApprovalFlowFieldDesign { Name = "Flow", DbColumn = "Note", FlowModuleName = "Flow" });
            var body = F(new { Items = new object[] { new { id = "1" }, new { id = "2", fields = new { Qty = 8 } } } });
            var reply = await UpdateAsync("Order", "1", body, "*");
            Assert.That(reply.Errors, Does.Contain("Items[1]:not_allowed"), reply.ToString());
            Assert.That(await NotesAsync(), Is.EqualTo(OriginalNotes));

            //空でも、読めない人には空かどうか分からないので断る
            await ExecuteAsync("UPDATE Items SET Note = NULL");
            var rule = new PermissionFieldDesign { Name = "FlowRule", TargetFields = { "Flow" } };
            rule.ReadCondition.Condition = Match("Product.Value", MatchComparison.Equal, MultiTypeValue.Create("天板"));
            item.Fields.Add(rule);
            Assert.That((await UpdateAsync("Order", "1", body, "*")).Errors, Is.EqualTo(new[] { "Items[1]:not_allowed" }));
            item.Fields.Remove(rule);
            reply = await UpdateAsync("Order", "1", body, "*");
            Assert.That(reply.Status, Is.EqualTo(200), reply.ToString());
            Assert.That(await NotesAsync(), Is.EqualTo("脚8,天板1"));
        }

        [TestCase("天板")]
        [TestCase("無い")]
        [TestCase(null)]
        public async Task 行のIdを読めなければ完全洗い替えを断る(string? readable)
        {
            await PrepareHiddenAsync(ListReplaceMode.All, "WriteByRow");
            var item = Design.Modules.Find("Item")!;
            if (readable == null) item.Fields.RemoveAll(e => e.Name is "Id" or "Parts");
            else
            {
                var rule = new PermissionFieldDesign { Name = "IdRule", TargetFields = { "Id" } };
                rule.ReadCondition.Condition = Match("Product.Value", MatchComparison.Equal, MultiTypeValue.Create(readable));
                item.Fields.Add(rule);
            }
            foreach (var items in new object[] { Array.Empty<object>(), new[] { new { fields = new { Product = "新", Qty = 1 } } } })
            {
                var reply = await UpdateAsync("Order", "1", F(new { Items = items }), "*");
                //Id の権限が行によるなら、Id で並べる読み出しを本体が断る
                if (readable != null) Assert.That((reply.Status, reply.Code), Is.EqualTo((403, "access_denied")), reply.ToString());
                else Assert.That(reply.Errors, Is.EqualTo(new[] { "Items:not_allowed" }), reply.ToString());
            }
            Assert.That(await NotesAsync(), Is.EqualTo(OriginalNotes));
        }

        #endregion
    }
}
