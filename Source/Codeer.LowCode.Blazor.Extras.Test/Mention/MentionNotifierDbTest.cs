using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Data;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Mail;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.Extras.Server.Mail;
using Codeer.LowCode.Blazor.Extras.Server.Mention;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using Codeer.LowCode.Blazor.Utils;

namespace Codeer.LowCode.Blazor.Extras.Test.Mention
{
    /// <summary>
    /// メンションの通知メール (MentionNotifier)。実 DB (SQLite) で、クライアントの Module の保存からサーバーのインターセプタ・DB の接続の確定までを通す。
    /// 確定の通知は、ホストと同じ形 (DbAccessor の派生クラスが確定の後・取り消しで知らせる) で付ける。
    /// ユーザー: 1 山田 (営業・保存する人) / 2 佐藤 (営業) / 3 鈴木 (営業・アドレスなし) / 4 高橋 (開発) / 5 退職 (営業・無効)。メモ 1 = 営業。
    /// </summary>
    public class MentionNotifierDbTest : IAuthenticationContext
    {
        const string Ds = "Main";
        string _dbFile = string.Empty;
        NotifyingDbAccessor _db = null!;
        DesignData _design = null!;
        MentionNotifier? _notifier;
        readonly List<MailMessage> _sent = new();
        readonly List<string> _errors = new();
        readonly List<string> _scopeUsers = new();
        int _scopeDisposed;
        bool _senderThrows;
        bool _useScope;
        bool _failAfterSave;
        string _userId = "1";

        public Task<string> GetCurrentUserIdAsync() => Task.FromResult(_userId);

        //ホストの派生クラスと同じ形: 確定の後と、取り消し (破棄) で知らせる
        class NotifyingDbAccessor(DataSource[] dataSources, MentionNotifierDbTest owner) : DbAccessor(dataSources)
        {
            public int SentWhenCommitting { get; private set; } = -1;

            public override async Task CommitAsync()
            {
                SentWhenCommitting = owner._sent.Count;
                await base.CommitAsync();
                owner._notifier?.OnCommitted();
            }

            public override async ValueTask ClearAsync()
            {
                owner._notifier?.OnRolledBack();
                await base.ClearAsync();
            }
        }

        class FakeMailSender(MentionNotifierDbTest owner) : IMailSender
        {
            public int MaxBulkCount => 10000;

            public Task<MailSendResult> SendAsync(MailMessage message)
            {
                if (owner._senderThrows) throw new InvalidOperationException("mail infrastructure down");
                lock (owner._sent) owner._sent.Add(message);
                return Task.FromResult(new MailSendResult { TotalCount = 1, SuccessCount = 1 });
            }

            public Task<MailSendResult> SendBulkAsync(MailBulkTemplate template, List<MailBulkRecipient> recipients)
                => throw new NotSupportedException();
        }

        //本体の保存が済んだ後で失敗にする (外側のインターセプタの失敗 = 保存は取り消される)
        class FailAfterSave(MentionNotifierDbTest owner) : IModuleDataIOInterceptor
        {
            public async Task<List<ModuleSubmitResult>> SubmitAsync(ModuleDataIO io, SubmitContext context, List<ModuleSubmitData> transactionData, Func<Task<List<ModuleSubmitResult>>> next)
            {
                var results = await next();
                if (owner._failAfterSave) foreach (var result in results) result.ExceptionMessage = "failed after save";
                return results;
            }

            public Task GetListAsync(ModuleDataIO io, SearchCondition condition, Paging<ModuleData> result) => Task.CompletedTask;
        }

        sealed class ScopeOwner(MentionNotifierDbTest owner) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                owner._scopeDisposed++;
                return ValueTask.CompletedTask;
            }
        }

        [SetUp]
        public async Task SetUp()
        {
            DbAccessor.ClearTableDefinitionCache();
            _sent.Clear();
            _errors.Clear();
            _scopeUsers.Clear();
            _scopeDisposed = 0;
            _senderThrows = false;
            _useScope = false;
            _failAfterSave = false;
            _userId = "1";
            _notifier = null;
            _dbFile = Path.Combine(Path.GetTempPath(), $"mention_notify_test_{Guid.NewGuid():N}.db");
            _db = new NotifyingDbAccessor([new DataSource { Name = Ds, DataSourceType = DataSourceType.SQLite, ConnectionString = $"Data Source={_dbFile}" }], this);
            await _db.ExecuteAsync(Ds, "CREATE TABLE app_users (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT, login TEXT, dept TEXT, email TEXT, is_active INTEGER)", new());
            await _db.ExecuteAsync(Ds, "CREATE TABLE memos (id INTEGER PRIMARY KEY AUTOINCREMENT, dept TEXT, title TEXT, body TEXT)", new());
            await _db.ExecuteAsync(Ds, "INSERT INTO app_users (name, login, dept, email, is_active) VALUES " +
                "('山田', 'yamada', '営業', 'yamada@example.com', 1), ('佐藤', 'sato', '営業', 'sato@example.com', 1), ('鈴木', 'suzuki', '営業', NULL, 1), " +
                "('高橋', 'takahashi', '開発', 'takahashi@example.com', 1), ('退職', 'taishoku', '営業', 'taishoku@example.com', 0)", new());
            await _db.ExecuteAsync(Ds, "INSERT INTO memos (dept, title, body) VALUES ('営業', '見積', '')", new());
            CreateDesign();
        }

        [TearDown]
        public async Task TearDown()
        {
            if (_notifier != null) await _notifier.Sending;
            await _db.DisposeAsync();
            SqliteTestDb.Delete(_dbFile);
        }

        void CreateDesign()
        {
            _design = new DesignData();

            var user = new ModuleDesign { Name = "AppUser", DataSourceName = Ds, DbTable = "app_users" };
            user.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            user.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "name" });
            user.Fields.Add(new TextFieldDesign { Name = "Login", DbColumn = "login" });
            user.Fields.Add(new TextFieldDesign { Name = "Dept", DbColumn = "dept" });
            user.Fields.Add(new TextFieldDesign { Name = "Email", DbColumn = "email" });
            user.Fields.Add(new BooleanFieldDesign { Name = "IsActive", DbColumn = "is_active" });
            user.Fields.Add(new LoginAccountContractFieldDesign { Name = "Account", LoginName = "Login", IsActive = "IsActive" });
            user.ListLayouts[""] = new ListLayoutDesign { Elements = [[new ListElement { FieldName = "Name" }, new ListElement { FieldName = "Login" }]] };
            _design.AddModule(user);
            _design.AppSettings.CurrentUserModuleDesignName = user.Name;

            var memo = new ModuleDesign { Name = "Memo", DataSourceName = Ds, DbTable = "memos" };
            memo.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            memo.Fields.Add(new TextFieldDesign { Name = "Dept", DbColumn = "dept" });
            memo.Fields.Add(new TextFieldDesign { Name = "Title", DbColumn = "title" });
            memo.Fields.Add(new ListFieldDesign
            {
                Name = "Users",
                SearchCondition = new SearchCondition
                {
                    ModuleName = "AppUser",
                    LimitCount = null,
                    Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = "Dept.Value", Variable = "Dept.Value", Comparison = MatchComparison.Equal }),
                    SortConditions = { new SortCondition { Variable = "Id.Value" } },
                },
            });
            memo.Fields.Add(new RichTextFieldDesign
            {
                Name = "Body", DbColumn = "body",
                MentionListField = "Users", MentionDisplayNameField = "Name", MentionDisplayNameSubField = "Login",
                MentionMailField = "Notify", MentionMailAddressField = "Email",
            });
            memo.Fields.Add(new MailFieldDesign
            {
                Name = "Notify",
                Subject = "{MentionSender} さんが「{Title.Value}」であなたをメンションしました",
                Body = "{MentionRecipient} さん\nメモ {Id.Value} ({Dept.Value}) を見てください。",
            });
            memo.DetailLayouts[""] = new DetailLayoutDesign { DataOnlyFields = { "Dept", "Title", "Body" } };
            _design.AddModule(memo);
        }

        //要求ごとに ModuleDataIO と MentionNotifier を作る (ホストと同じ)。確定の通知は、いちばん新しい MentionNotifier に届く
        ModuleDataIO CreateIO()
        {
            var io = new ModuleDataIO(_design, this, _db, new TemporaryFileManager(_db, [], new List<IFileStorage>()));
            _notifier = new MentionNotifier(_design, new MailConfig { DefaultInfraName = "Fake" }, _ => new FakeMailSender(this),
                _useScope ? OpenScopeAsync : null, e => { lock (_errors) _errors.Add(e); });
            io.AddInterceptor(new FailAfterSave(this));
            io.AddInterceptor(_notifier);
            return io;
        }

        Task<MentionMailScope> OpenScopeAsync(string userId)
        {
            _scopeUsers.Add(userId);
            var io = new ModuleDataIO(_design, this, _db, new TemporaryFileManager(_db, [], new List<IFileStorage>()));
            return Task.FromResult(new MentionMailScope(io, new ScopeOwner(this)));
        }

        async Task<DbClientServices> ClientAsync(string userId = "1")
        {
            _userId = userId;
            var client = new DbClientServices(_design, CreateIO);
            client.CurrentUserData = (await CreateIO().CreateSystemAccess().GetListAsync(new SearchCondition
            {
                ModuleName = "AppUser",
                Condition = MultiMatchCondition.And(new FieldValueMatchCondition { SearchTargetVariable = "Id.Value", Comparison = MatchComparison.Equal, Value = new StringValue { Value = userId } }),
            }, 0)).Items.Single();
            return client;
        }

        static RichTextField Body(Module module) => (RichTextField)module.GetField("Body")!;

        static string M(string id) => $"<span class=\"mention\" data-mention-id=\"{id}\">@someone</span>&nbsp;";

        const string All = "<span class=\"mention\" data-mention-all=\"\">@全員</span>&nbsp;";

        //本文を入れて保存し、裏の送信が終わるのを待つ
        async Task SaveAsync(Module module, string html)
        {
            await Body(module).SetValueAsync(html);
            Assert.That(await module.SubmitAsync(), Is.True);
            await _notifier!.Sending;
        }

        //スクリプト・ジョブと同じく、画面を通さずに保存する
        async Task<List<ModuleSubmitResult>> SubmitUpdateAsync(string id, string html, params MentionAllRecipientsData[] extended)
        {
            var data = new ModuleData { Name = "Memo" };
            data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["Body"] = new RichTextFieldData { Value = html };
            var submit = new ModuleSubmitData { ModuleName = "Memo", Id = id, Update = { data } };
            submit.ExtendedData.AddRange(extended);
            var results = await CreateIO().SubmitWithTransactionAsync([submit]);
            await _notifier!.Sending;
            return results;
        }

        string[] SentTo() => _sent.Select(e => e.To.Single()).OrderBy(e => e).ToArray();

        [Test]
        public async Task 新規作成は本文のメンションの全員に届き_文面は保存したレコードで解決する()
        {
            var client = await ClientAsync();
            var module = await client.CreateNewAsync("Memo");
            await ((TextField)module.GetField("Dept")!).SetValueAsync("営業");
            await ((TextField)module.GetField("Title")!).SetValueAsync("企画");
            //自分 (1) は送らない。候補の一覧に出ない人 (4 = 開発) でも、本文に入っていれば送る
            await SaveAsync(module, "見て " + M("1") + M("2") + M("4"));

            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com", "takahashi@example.com" }));
            var mail = _sent.Single(e => e.To.Single() == "sato@example.com");
            Assert.That(mail.Subject, Is.EqualTo("山田 さんが「企画」であなたをメンションしました"));
            Assert.That(mail.Body, Is.EqualTo("佐藤 さん\nメモ 2 (営業) を見てください。"));
            Assert.That(mail.Cc, Is.Empty);
            Assert.That(_errors, Is.Empty);
        }

        [Test]
        public async Task 更新は増えた人にだけ届き_同じ本文の保存では届かない()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await SaveAsync(module, M("2"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));

            //同じ人を 2 回入れても 1 通。前からいた人には届かない
            _sent.Clear();
            await SaveAsync(module, M("2") + "追記 " + M("4") + M("4"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "takahashi@example.com" }));

            //本文の文章だけ変えた保存
            _sent.Clear();
            await SaveAsync(module, M("2") + "追記の追記 " + M("4"));
            Assert.That(_sent, Is.Empty);
        }

        [Test]
        public async Task 消して保存し後でもう一度入れたらもう一度届く()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await SaveAsync(module, M("2"));
            await SaveAsync(module, "消した");
            Assert.That(_sent.Count, Is.EqualTo(1));

            await SaveAsync(module, M("2"));
            Assert.That(_sent.Count, Is.EqualTo(2));
        }

        [Test]
        public async Task 本文を送らない保存では届かない()
        {
            await SubmitUpdateAsync("1", M("2"));
            _sent.Clear();

            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await ((TextField)module.GetField("Title")!).SetValueAsync("見積 (改)");
            Assert.That(await module.SubmitAsync(), Is.True);
            await _notifier!.Sending;
            Assert.That(_sent, Is.Empty);
        }

        [Test]
        public async Task 実在しない人_無効な人_アドレスの無い人には届かない()
        {
            await SubmitUpdateAsync("1", M("2") + M("3") + M("5") + M("999") + M("abc") + M("99999999999999999999999"));
            Assert.That(_errors, Is.Empty);
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That(_errors, Is.Empty);
        }

        [Test]
        public async Task 全員は画面が読んだ候補の全員に届く()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await Body(module).GetMentionCandidatesAsync(string.Empty);
            //候補は営業の人 (1〜3 と 5)。自分 (1)・アドレスの無い人 (3)・無効な人 (5) には届かない。個別のメンションと重なった人 (2) は 1 通
            await SaveAsync(module, All + M("2"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            var submit = client.SubmitCalls.Last().Single();
            var data = submit.ExtendedData.OfType<MentionAllRecipientsData>().Single();
            Assert.That((data.ModuleName, data.RecordId, data.FieldName), Is.EqualTo(("Memo", "1", "Body")));
            Assert.That(data.Ids, Is.EqualTo(new[] { "1", "2", "3", "5" }));

            //「全員」が入ったままの次の保存では、画面は宛先を送らず、メールも届かない
            _sent.Clear();
            await SaveAsync(module, All + M("2") + "追記");
            Assert.That(client.SubmitCalls.Last().Single().ExtendedData.OfType<MentionAllRecipientsData>(), Is.Empty);
            Assert.That(_sent, Is.Empty);
        }

        [Test]
        public async Task 新規作成の全員は仮Idを採番後のIdに読み替えて届く()
        {
            var client = await ClientAsync();
            var module = await client.CreateNewAsync("Memo");
            await ((TextField)module.GetField("Dept")!).SetValueAsync("営業");
            await Body(module).GetMentionCandidatesAsync(string.Empty);
            await SaveAsync(module, All);
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
        }

        [Test]
        public async Task 候補を読んでいない画面の全員は届かず_個別のメンションは届く()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await SaveAsync(module, All + M("4"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "takahashi@example.com" }));
        }

        [Test]
        public async Task 全員が新しく入っていない保存に付いた宛先は使わない()
        {
            var recipients = new MentionAllRecipientsData { ModuleName = "Memo", RecordId = "1", FieldName = "Body", Ids = { "2", "4" } };
            //本文に「全員」が無い
            await SubmitUpdateAsync("1", "全員なし", recipients);
            Assert.That(_sent, Is.Empty);

            //新しく入った保存では使う
            await SubmitUpdateAsync("1", All, recipients);
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com", "takahashi@example.com" }));

            //前からある「全員」には使わない
            _sent.Clear();
            await SubmitUpdateAsync("1", All + "追記", recipients);
            Assert.That(_sent, Is.Empty);

            //別のレコード・別のフィールド宛ての宛先は使わない
            await SubmitUpdateAsync("1", "消した");
            await SubmitUpdateAsync("1", All, new MentionAllRecipientsData { ModuleName = "Memo", RecordId = "2", FieldName = "Body", Ids = { "2" } },
                new MentionAllRecipientsData { ModuleName = "Memo", RecordId = "1", FieldName = "Other", Ids = { "4" } });
            Assert.That(_sent, Is.Empty);
        }

        //一括取込 (結果の Id を使わない申告つきの追加) を 2 行ぶん保存する
        async Task SubmitImportAsync()
        {
            var submits = new List<ModuleSubmitData>();
            foreach (var title in new[] { "取込1", "取込2" })
            {
                var data = new ModuleData { Name = "Memo" };
                data.Fields["Title"] = new TextFieldData { Value = title };
                data.Fields["Body"] = new RichTextFieldData { Value = M("2") };
                submits.Add(new ModuleSubmitData { ModuleName = "Memo", NoTemporaryIdResolution = true, Add = { data } });
            }
            var results = await CreateIO().SubmitWithTransactionAsync(submits);
            Assert.That(results.Select(e => e.ExceptionMessage), Has.All.Empty);
            await _notifier!.Sending;
        }

        [Test]
        public async Task 一括取込は一行ずつ書いた行には届き_本体が一括INSERTにした行には届かない()
        {
            var threshold = ModuleDataIO.BulkAddThreshold;
            try
            {
                //既定 (一括 INSERT を使わない) では、取込の行も 1 行ずつ書くので届く
                ModuleDataIO.BulkAddThreshold = -1;
                await SubmitImportAsync();
                Assert.That(_sent.Count, Is.EqualTo(2));

                //一括 INSERT にした行は採番した Id が分からないので届かない
                _sent.Clear();
                ModuleDataIO.BulkAddThreshold = 2;
                await SubmitImportAsync();
                Assert.That(_sent, Is.Empty);
                Assert.That(_errors, Is.Empty);
            }
            finally
            {
                ModuleDataIO.BulkAddThreshold = threshold;
            }
        }

        [Test]
        public async Task 確定の前には送らず_確定の後に送る()
        {
            await SubmitUpdateAsync("1", M("2"));
            Assert.That(_db.SentWhenCommitting, Is.EqualTo(0));
            Assert.That(_sent.Count, Is.EqualTo(1));
            Assert.That(_notifier!.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public async Task 取り消された保存のメールは送らない()
        {
            _failAfterSave = true;
            var results = await SubmitUpdateAsync("1", M("2"));
            Assert.That(results.Single().ExceptionMessage, Is.Not.Empty);
            Assert.That(_sent, Is.Empty);
            Assert.That(_notifier!.PendingCount, Is.EqualTo(0));

            //巻き戻ったので、次の保存では「増えた人」としてもう一度出る
            _failAfterSave = false;
            await SubmitUpdateAsync("1", M("2"));
            Assert.That(_sent.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task メールの失敗は保存を失敗させずログに出す()
        {
            _senderThrows = true;
            var results = await SubmitUpdateAsync("1", M("2") + M("4"));
            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            Assert.That(_errors.Count, Is.EqualTo(2));
            Assert.That(_errors, Has.All.Contains("mail infrastructure down"));

            //再送はしない (保存は済んでいるので、次の保存では増えた人にならない)
            _senderThrows = false;
            await SubmitUpdateAsync("1", M("2") + M("4") + "追記");
            Assert.That(_sent, Is.Empty);
        }

        [Test]
        public async Task 一回の保存で送るのは上限まで()
        {
            var values = string.Join(",", Enumerable.Range(0, MentionNotifier.MaxMailsPerSubmit + 10).Select(i => $"('追加{i}', 'add{i}', '営業', 'add{i}@example.com', 1)"));
            await _db.ExecuteAsync(Ds, "INSERT INTO app_users (name, login, dept, email, is_active) VALUES " + values, new());
            //追加した人の Id は 6 から
            var html = string.Concat(Enumerable.Range(6, MentionNotifier.MaxMailsPerSubmit + 10).Select(i => M(i.ToString())));

            await SubmitUpdateAsync("1", html);
            Assert.That(_sent.Count, Is.EqualTo(MentionNotifier.MaxMailsPerSubmit));
            Assert.That(_errors.Single(), Does.Contain("10 mails were not sent"));
        }

        [Test]
        public async Task 裏で送る間のModuleDataIOは保存した人で開き_送り終えたら破棄する()
        {
            _useScope = true;
            await SubmitUpdateAsync("1", M("2") + M("4"));
            Assert.That(_sent.Count, Is.EqualTo(2));
            Assert.That(_scopeUsers, Is.EqualTo(new[] { "1" }));
            Assert.That(_scopeDisposed, Is.EqualTo(1));
        }

        [Test]
        public async Task 保存した人が別の人ならその人には届かず元の自分には届く()
        {
            _userId = "2";
            await SubmitUpdateAsync("1", M("1") + M("2"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "yamada@example.com" }));
            Assert.That(_sent.Single().Subject, Does.StartWith("佐藤 さんが"));
        }

        [Test]
        public async Task 通知メールを設定していないフィールドでは何もしない()
        {
            var body = _design.Modules.Find("Memo")!.Fields.OfType<RichTextFieldDesign>().Single();
            body.MentionMailField = string.Empty;
            await SubmitUpdateAsync("1", M("2"));
            Assert.That(_sent, Is.Empty);
            Assert.That(_notifier!.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public async Task HTMLの本文では保存した人と宛先の人の名前をエスケープする()
        {
            await _db.ExecuteAsync(Ds, "UPDATE app_users SET name = '<b>山田</b>' WHERE id = 1", new());
            var mail = _design.Modules.Find("Memo")!.Fields.OfType<MailFieldDesign>().Single();
            mail.IsBodyHtml = true;
            mail.Body = "<p>{MentionSender} → {MentionRecipient}</p>";

            await SubmitUpdateAsync("1", M("2"));
            Assert.That(_sent.Single().Body, Is.EqualTo("<p>&lt;b&gt;山田&lt;/b&gt; → 佐藤</p>"));
            Assert.That(_sent.Single().Subject, Does.StartWith("<b>山田</b> さんが"));
        }
    }
}
