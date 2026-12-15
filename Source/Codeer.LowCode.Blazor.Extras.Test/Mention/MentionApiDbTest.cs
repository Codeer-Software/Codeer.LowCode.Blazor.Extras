using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Api;
using Codeer.LowCode.Blazor.Extras.Data;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Mail;
using Codeer.LowCode.Blazor.Extras.Mention;
using Codeer.LowCode.Blazor.Extras.Server.Api;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.Extras.Server.Mail;
using Codeer.LowCode.Blazor.Extras.Server.Mention;
using Codeer.LowCode.Blazor.Extras.Server.Notification;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using Codeer.LowCode.Blazor.Utils;
using Microsoft.Extensions.Logging;
using System.Reflection;
using Module = Codeer.LowCode.Blazor.OperatingModel.Module;

namespace Codeer.LowCode.Blazor.Extras.Test.Mention
{
    /// <summary>
    /// メンションの通知メール (画面の RichTextField → 共通の API の Mention.Notify → MentionApi)。実 DB (SQLite) で、クライアントの Module の保存から、
    /// 保存が成功した後に画面が出す通知の要求、サーバーが確かめて送るところまでを通す (共通の API は ExtrasTransport.Handler で直結)。
    /// サーバーは応答を返した後に裏で送るので、テストは裏の送信 (MentionApi.Sending) が終わるのを待ってから確かめる。
    /// ユーザー: 1 山田 (営業・保存する人) / 2 佐藤 (営業) / 3 鈴木 (営業・アドレスなし) / 4 高橋 (開発) / 5 退職 (営業・無効)。メモ 1 = 営業。
    /// </summary>
    public partial class MentionApiDbTest : IAuthenticationContext
    {
        const string Ds = "Main";
        string _dbFile = string.Empty;
        DbAccessor _db = null!;
        DesignData _design = null!;
        ExtrasApi _api = null!;
        MentionApi _mentionApi = null!;
        Func<ExtrasRequest, Task<ExtrasResponse?>>? _savedHandler;
        readonly List<MailMessage> _sent = new();
        readonly List<string> _errors = new();
        readonly List<MentionNotifyRequest> _requests = new();
        bool _senderThrows;
        //送信インフラを止めておく栓 (null でなければ、完了するまで送信が進まない)
        TaskCompletionSource? _senderGate;
        //裏の送信のために開いた接続 (開いた人のユーザー Id) と、閉じた数
        readonly List<string> _scopeUsers = new();
        int _scopeClosed;
        bool _failSave;
        //保存の要求がサーバーで処理されている間に 1 回だけ呼ぶ処理 (保存を待っている間の画面の操作の代わり)
        Func<Task>? _duringSave;
        string _userId = "1";

        public Task<string> GetCurrentUserIdAsync() => Task.FromResult(_userId);

        class FakeMailSender(MentionApiDbTest owner) : IMailSender
        {
            public int MaxBulkCount => 10000;

            public async Task<MailSendResult> SendAsync(MailMessage message)
            {
                if (owner._senderGate != null) await owner._senderGate.Task;
                if (owner._senderThrows) throw new InvalidOperationException("mail infrastructure down");
                lock (owner._sent) owner._sent.Add(message);
                return new MailSendResult { TotalCount = 1, SuccessCount = 1 };
            }

            public Task<MailSendResult> SendBulkAsync(MailBulkTemplate template, List<MailBulkRecipient> recipients)
                => throw new NotSupportedException();
        }

        //本体の保存が済んだ後で失敗にする (保存は取り消される)
        class FailSave(MentionApiDbTest owner) : IModuleDataIOInterceptor
        {
            public async Task<List<ModuleSubmitResult>> SubmitAsync(ModuleDataIO io, SubmitContext context, List<ModuleSubmitData> transactionData, Func<Task<List<ModuleSubmitResult>>> next)
            {
                var duringSave = owner._duringSave;
                owner._duringSave = null;
                if (duringSave != null) await duringSave();
                var results = await next();
                if (owner._failSave) foreach (var result in results) result.ExceptionMessage = "failed after save";
                return results;
            }

            public Task GetListAsync(ModuleDataIO io, SearchCondition condition, Paging<ModuleData> result) => Task.CompletedTask;
        }

        class ErrorLogger(List<string> errors) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (errors) errors.Add(formatter(state, exception));
            }
        }

        //裏の送信のために開いた接続の持ち主 (送り終えたら閉じられる)
        class ScopeOwner(MentionApiDbTest owner) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                Interlocked.Increment(ref owner._scopeClosed);
                return ValueTask.CompletedTask;
            }
        }

        [SetUp]
        public async Task SetUp()
        {
            DbAccessor.ClearTableDefinitionCache();
            _sent.Clear();
            _errors.Clear();
            _requests.Clear();
            _senderThrows = false;
            _senderGate = null;
            _scopeUsers.Clear();
            _scopeClosed = 0;
            _failSave = false;
            _duringSave = null;
            _userId = "1";
            _dbFile = Path.Combine(Path.GetTempPath(), $"mention_api_test_{Guid.NewGuid():N}.db");
            _db = new DbAccessor([new DataSource { Name = Ds, DataSourceType = DataSourceType.SQLite, ConnectionString = $"Data Source={_dbFile}" }]);
            await _db.ExecuteAsync(Ds, "CREATE TABLE app_users (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT, login TEXT, dept TEXT, email TEXT, is_active INTEGER, teams TEXT)", new());
            await _db.ExecuteAsync(Ds, "CREATE TABLE memos (id INTEGER PRIMARY KEY AUTOINCREMENT, dept TEXT, title TEXT, body TEXT)", new());
            await _db.ExecuteAsync(Ds, "CREATE TABLE mail_histories (id INTEGER PRIMARY KEY AUTOINCREMENT, sent_at DATETIME, mail_infra_name TEXT, subject TEXT, total_count INTEGER, success_count INTEGER, failure_details TEXT, source_module TEXT, source_id TEXT)", new());
            await _db.ExecuteAsync(Ds, "INSERT INTO app_users (name, login, dept, email, is_active) VALUES " +
                "('山田', 'yamada', '営業', 'yamada@example.com', 1), ('佐藤', 'sato', '営業', 'sato@example.com', 1), ('鈴木', 'suzuki', '営業', NULL, 1), " +
                "('高橋', 'takahashi', '開発', 'takahashi@example.com', 1), ('退職', 'taishoku', '営業', 'taishoku@example.com', 0)", new());
            await _db.ExecuteAsync(Ds, "INSERT INTO memos (dept, title, body) VALUES ('営業', '見積', '')", new());
            CreateDesign();

            //画面の要求は、共通の口の Handler でこの API に直結する。サーバーは応答を返した後に裏で送るので、送り終えるのも待つ
            UseApi(new MailConfig { DefaultInfraName = "Fake" }, openScope: null);
            _savedHandler = ExtrasTransport.Handler;
            ExtrasTransport.Handler = async request =>
            {
                if (request.Feature == MentionApiNames.Feature) _requests.Add(ExtrasApi.ReadPayload<MentionNotifyRequest>(request.Payload));
                var response = await _api.ExecuteAsync(request, CreateContext());
                await _mentionApi.Sending;
                return response;
            };
        }

        //ホストの ExtrasApiTable と同じ 1 行 (メール以外の届け方の対応表を渡すのは、届け方のテストだけ)
        void UseApi(MailConfig mail, Func<string, MentionMailScope>? openScope, Func<string, IPersonalNotifier?>? createNotifier = null)
        {
            _mentionApi = createNotifier == null
                ? new MentionApi(mail, _ => new FakeMailSender(this), openScope)
                : new MentionApi(mail, _ => new FakeMailSender(this), openScope, createNotifier);
            _api = new ExtrasApi { Handlers = { _mentionApi } };
        }

        //裏の送信のために、要求を出した人の ModuleDataIO を開く (ホストは DataService を新しく作る)
        MentionMailScope OpenScope(string userId)
        {
            lock (_scopeUsers) _scopeUsers.Add(userId);
            return new MentionMailScope(CreateIO(), new ScopeOwner(this));
        }

        [TearDown]
        public async Task TearDown()
        {
            ExtrasTransport.Handler = _savedHandler;
            _senderGate?.TrySetResult();
            await _mentionApi.Sending;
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
            user.Fields.Add(new TextFieldDesign { Name = "Teams", DbColumn = "teams" });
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

            //メールの送信履歴のモジュール (Mail.HistoryModuleName に指定したときだけ使う。役割は予約名のフィールド)
            var history = new ModuleDesign { Name = "MailHistory", DataSourceName = Ds, DbTable = "mail_histories" };
            history.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            history.Fields.Add(new DateTimeFieldDesign { Name = "SentAt", DbColumn = "sent_at" });
            history.Fields.Add(new TextFieldDesign { Name = "MailInfraName", DbColumn = "mail_infra_name" });
            history.Fields.Add(new TextFieldDesign { Name = "Subject", DbColumn = "subject" });
            history.Fields.Add(new NumberFieldDesign { Name = "TotalCount", DbColumn = "total_count" });
            history.Fields.Add(new NumberFieldDesign { Name = "SuccessCount", DbColumn = "success_count" });
            history.Fields.Add(new TextFieldDesign { Name = "FailureDetails", DbColumn = "failure_details" });
            history.Fields.Add(new TextFieldDesign { Name = "SourceModule", DbColumn = "source_module" });
            history.Fields.Add(new TextFieldDesign { Name = "SourceId", DbColumn = "source_id" });
            _design.AddModule(history);
        }

        //要求ごとに ModuleDataIO を作る (ホストと同じ)
        ModuleDataIO CreateIO()
        {
            var io = new ModuleDataIO(_design, this, _db, new TemporaryFileManager(_db, [], new List<IFileStorage>()));
            io.AddInterceptor(new FailSave(this));
            return io;
        }

        ExtrasApiContext CreateContext() => new()
        {
            ModuleDataIO = CreateIO(),
            DesignData = _design,
            DbAccess = _db,
            UserId = _userId,
            Logger = new ErrorLogger(_errors),
        };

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

        //本文を入れて保存し、画面が出した通知の要求が終わるのを待つ
        async Task SaveAsync(Module module, string html)
        {
            await Body(module).SetValueAsync(html);
            Assert.That(await module.SubmitAsync(), Is.True);
            await Body(module).MentionNotifying;
        }

        //本体の自動保存 (AutoSubmitField が呼ぶ軽量 Submit。本体の internal) をそのまま呼び、画面が出した通知の要求が終わるのを待つ
        static async Task<bool?> AutoSaveAsync(Module module)
        {
            var method = typeof(Module).GetMethod("SubmitLightweightAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var result = await (Task<bool?>)method.Invoke(module, null)!;
            await Body(module).MentionNotifying;
            return result;
        }

        //画面を通さずに本文を保存する (スクリプト・ジョブと同じ。通知の要求は出ない)
        async Task WriteBodyAsync(string id, string html)
        {
            var data = new ModuleData { Name = "Memo" };
            data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["Body"] = new RichTextFieldData { Value = html };
            var results = await CreateIO().SubmitWithTransactionAsync([new ModuleSubmitData { ModuleName = "Memo", Id = id, Update = { data } }]);
            Assert.That(results.Single().ExceptionMessage, Is.Empty);
        }

        //通知の要求を直接出し (画面が送る値を書き換えた要求)、サーバーが裏で送り終えるのを待つ
        async Task<MentionNotifyResponse> NotifyAsync(MentionNotifyRequest request)
        {
            var response = await RespondAsync(request);
            await _mentionApi.Sending;
            return response;
        }

        //通知の要求を直接出し、応答だけを受け取る (サーバーが裏で送り終えるのは待たない)
        async Task<MentionNotifyResponse> RespondAsync(MentionNotifyRequest request)
        {
            var response = await _api.ExecuteAsync(new ExtrasRequest
            {
                Feature = MentionApiNames.Feature,
                Action = MentionApiNames.Notify,
                Payload = JsonConverterEx.SerializeObject(request, indented: false),
            }, CreateContext());
            return JsonConverterEx.DeserializeObject<MentionNotifyResponse>(response!.Payload)!;
        }

        async Task<List<IDictionary<string, object>>> HistoryAsync()
            => await _db.QueryAsync(Ds, "SELECT * FROM mail_histories ORDER BY id", new());

        static MentionNotifyRequest Request(string recordId, params string[] ids)
            => new() { ModuleName = "Memo", RecordId = recordId, FieldName = "Body", Ids = ids.ToList() };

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
            //要求は 1 回。レコードの Id は保存で決まった Id
            var request = _requests.Single();
            Assert.That((request.ModuleName, request.RecordId, request.FieldName), Is.EqualTo(("Memo", "2", "Body")));
            Assert.That(request.Ids, Is.EqualTo(new[] { "1", "2", "4" }));
            //保存の要求には何も足さない
            Assert.That(client.SubmitCalls.Single().Single().ExtendedData, Is.Empty);
        }

        [Test]
        public async Task 更新は増えた人にだけ届き_増えた人のいない保存では要求を出さない()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await SaveAsync(module, M("2"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));

            //同じ人を 2 回入れても 1 通。前からいた人には届かない
            _sent.Clear();
            await SaveAsync(module, M("2") + "追記 " + M("4") + M("4"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "takahashi@example.com" }));
            Assert.That(_requests.Last().Ids, Is.EqualTo(new[] { "4" }));

            //本文の文章だけ変えた保存・ほかの項目だけ変えた保存
            _sent.Clear();
            _requests.Clear();
            await SaveAsync(module, M("2") + "追記の追記 " + M("4"));
            await ((TextField)module.GetField("Title")!).SetValueAsync("見積 (改)");
            Assert.That(await module.SubmitAsync(), Is.True);
            await Body(module).MentionNotifying;
            Assert.That(_requests, Is.Empty);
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
        public async Task 保存が失敗したときは要求を出さず_次に成功した保存で出す()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            _failSave = true;
            await Body(module).SetValueAsync(M("2"));
            Assert.That(await module.SubmitAsync(), Is.False);
            await Body(module).MentionNotifying;
            Assert.That(_requests, Is.Empty);

            //保存されていないレコードを読み直しても出さない (読み直した本文に増えた人がいない)
            await module.ReloadAsync();
            await Body(module).MentionNotifying;
            Assert.That(_requests, Is.Empty);

            _failSave = false;
            await SaveAsync(module, M("2"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
        }

        [Test]
        public async Task 保存が失敗した後の読み直しでは_ほかの人が同じ人を入れていても要求を出さない()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            _failSave = true;
            await Body(module).SetValueAsync(M("2"));
            Assert.That(await module.SubmitAsync(), Is.False);
            _failSave = false;

            //その間に、ほかの人が同じ人を入れた本文を保存した。読み直した本文に 2 はいるが、この画面の保存で増えたのではない
            await WriteBodyAsync("1", M("2"));
            await module.ReloadAsync();
            await Body(module).MentionNotifying;
            Assert.That(_requests, Is.Empty);
            Assert.That(_sent, Is.Empty);
        }

        [Test]
        public async Task 新規作成の保存が失敗した後に_同じ画面で別のレコードを読んでも要求を出さない()
        {
            await WriteBodyAsync("1", M("2"));
            var client = await ClientAsync();
            var module = await client.CreateNewAsync("Memo");
            await ((TextField)module.GetField("Dept")!).SetValueAsync("営業");
            _failSave = true;
            await Body(module).SetValueAsync(M("2"));
            Assert.That(await module.SubmitAsync(), Is.False);
            _failSave = false;

            //新規作成の控えは、レコードの Id を比べられない (Id が決まるのは保存の後)。同じ画面に、同じ人のいる別のレコードを読む
            await module.GetField<IdField>("Id")!.SetValueAsync("1");
            await module.ReloadAsync();
            await Body(module).MentionNotifying;
            Assert.That(Body(module).MentionedIds, Is.EqualTo(new[] { "2" }));
            Assert.That(_requests, Is.Empty);
            Assert.That(_sent, Is.Empty);
        }

        [Test]
        public async Task 保存せずに保存の要求だけ作った後の読み直しでは要求を出さない()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await Body(module).SetValueAsync(M("2"));
            //ジョブに画面の内容を渡すとき (JobTriggerField の UseSubmitData) と同じ: 保存の要求を作る処理 (保存はしない) が終わった後に、別の操作で読み直す
            await RunJobAsync();

            async Task RunJobAsync()
            {
                module.GetSubmitData();
                await Task.Yield();
            }

            await WriteBodyAsync("1", M("2"));
            await module.ReloadAsync();
            await Body(module).MentionNotifying;
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task 保存の要求を作った流れの中で_別の口で保存して読み直したときは要求を出す()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await Body(module).SetValueAsync(M("2"));

            //承認フローの申請と同じ流れ: 保存の要求を作り、サーバーの別の口がそれを保存し、同じ流れの中でレコードを読み直す
            await SubmitByOtherRouteAsync();
            await Body(module).MentionNotifying;
            Assert.That(_requests.Single().Ids, Is.EqualTo(new[] { "2" }));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));

            async Task SubmitByOtherRouteAsync()
            {
                var submit = module.GetSubmitData();
                var results = await CreateIO().SubmitWithTransactionAsync([submit]);
                Assert.That(results.Single().ExceptionMessage, Is.Empty);
                await module.ReloadAsync();
            }
        }

        [Test]
        public async Task 自動保存は読み直さずに受け入れたところで要求を出す()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await Body(module).SetValueAsync(M("2"));
            Assert.That(await AutoSaveAsync(module), Is.True);
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));

            //同じ控えで 2 回は出さない
            module.AcceptChanges(new SubmitAcceptInfo());
            await Body(module).MentionNotifying;
            Assert.That(_requests.Count, Is.EqualTo(1));

            //続けて文章だけ足した自動保存では出さない。人を足した自動保存では、足した人にだけ出す
            _sent.Clear();
            _requests.Clear();
            await Body(module).SetValueAsync(M("2") + "追記");
            Assert.That(await AutoSaveAsync(module), Is.True);
            Assert.That(_requests, Is.Empty);
            await Body(module).SetValueAsync(M("2") + "追記" + M("4"));
            Assert.That(await AutoSaveAsync(module), Is.True);
            Assert.That(SentTo(), Is.EqualTo(new[] { "takahashi@example.com" }));
        }

        [Test]
        public async Task 自動保存を待っている間に入れた人には_その本文が保存された自動保存で届く()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await Body(module).SetValueAsync(M("2"));
            //保存の要求が処理されている間に、利用者が次の人を入れる (この本文はまだ保存されない)
            _duringSave = () => Body(module).SetValueAsync(M("2") + M("4"));
            Assert.That(await AutoSaveAsync(module), Is.True);
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That(_requests.Single().Ids, Is.EqualTo(new[] { "2" }));

            //続きを書いて、次の自動保存で本文が保存される。待っている間に入れた人 (4) にここで届く。前に届いた人 (2) には届かない
            _sent.Clear();
            _requests.Clear();
            await Body(module).SetValueAsync(M("2") + M("4") + "続き");
            Assert.That(await AutoSaveAsync(module), Is.True);
            Assert.That(SentTo(), Is.EqualTo(new[] { "takahashi@example.com" }));
            Assert.That(_requests.Single().Ids, Is.EqualTo(new[] { "4" }));

            //その後の自動保存では、もう誰にも出さない
            _sent.Clear();
            _requests.Clear();
            await Body(module).SetValueAsync(M("2") + M("4") + "続きの続き");
            Assert.That(await AutoSaveAsync(module), Is.True);
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task 自動保存を待っている間に入れた人には_ほかの項目の変更で起きた自動保存でも届く()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await Body(module).SetValueAsync(M("2"));
            _duringSave = () => Body(module).SetValueAsync(M("2") + M("4"));
            Assert.That(await AutoSaveAsync(module), Is.True);
            _sent.Clear();
            _requests.Clear();

            //本体は、待っている間に変わった本文を「まだ保存していない」として持ち続け、次の自動保存で送る
            await ((TextField)module.GetField("Title")!).SetValueAsync("見積 (改)");
            Assert.That(await AutoSaveAsync(module), Is.True);
            Assert.That(client.SubmitCalls.Last().Single().Update.Single().Fields.ContainsKey("Body"), Is.True);
            Assert.That(SentTo(), Is.EqualTo(new[] { "takahashi@example.com" }));
            Assert.That(_requests.Single().Ids, Is.EqualTo(new[] { "4" }));
        }

        //一覧のセルに本文を置いた親 (ボード 1 = 営業のメモを行にする)
        async Task<(Module Board, Func<RichTextField> RowBody)> OpenBoardAsync(DbClientServices client)
        {
            await _db.ExecuteAsync(Ds, "CREATE TABLE boards (id INTEGER PRIMARY KEY AUTOINCREMENT, dept TEXT)", new());
            await _db.ExecuteAsync(Ds, "INSERT INTO boards (dept) VALUES ('営業')", new());
            var board = new ModuleDesign { Name = "Board", DataSourceName = Ds, DbTable = "boards" };
            board.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            board.Fields.Add(new TextFieldDesign { Name = "Dept", DbColumn = "dept" });
            board.Fields.Add(new ListFieldDesign
            {
                Name = "Memos",
                CanUpdate = true,
                SearchCondition = new SearchCondition
                {
                    ModuleName = "Memo",
                    LimitCount = null,
                    Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = "Dept.Value", Variable = "Dept.Value", Comparison = MatchComparison.Equal }),
                },
            });
            board.DetailLayouts[""] = new DetailLayoutDesign { DataOnlyFields = { "Dept", "Memos" } };
            _design.AddModule(board);
            _design.Modules.Find("Memo")!.ListLayouts[""] = new ListLayoutDesign { Elements = [[new ListElement { FieldName = "Title" }, new ListElement { FieldName = "Body" }]] };

            var module = await client.OpenAsync("Board", "1");
            var list = (ListField)module.GetField("Memos")!;
            await list.ReloadAsync();
            Assert.That(list.Rows.Count, Is.EqualTo(1));
            return (module, () => Body(((ListField)module.GetField("Memos")!).Rows.Single()));
        }

        [Test]
        public async Task 一覧のセルの中の本文は_通常の保存では届かない()
        {
            var client = await ClientAsync();
            var (board, rowBody) = await OpenBoardAsync(client);
            await rowBody().SetValueAsync(M("2"));
            Assert.That(await board.SubmitAsync(), Is.True);
            await rowBody().MentionNotifying;

            //行の本文は保存されるが、親の保存で行のモジュールが作り直されるので、通知の要求は出ない
            Assert.That(rowBody().Value, Is.EqualTo(M("2")));
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task 一覧のセルの中の本文は_自動保存では届く()
        {
            var client = await ClientAsync();
            var (board, rowBody) = await OpenBoardAsync(client);
            var body = rowBody();
            await body.SetValueAsync(M("2"));
            var method = typeof(Module).GetMethod("SubmitLightweightAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.That(await (Task<bool?>)method.Invoke(board, null)!, Is.True);
            await body.MentionNotifying;

            //自動保存は行のモジュールを作り直さないので、行の本文が控えを持ったまま保存の成功を受け取る。要求は行のモジュールのレコードで出る
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            var request = _requests.Single();
            Assert.That((request.ModuleName, request.RecordId, request.FieldName), Is.EqualTo(("Memo", "1", "Body")));
        }

        [Test]
        public async Task 読めないモジュールの保存では要求を出さない()
        {
            //投函専用のフォーム (書けるが読めない)。本体は保存した行を読み戻さず、送った内容を入れ直す。サーバーは読めない人の要求では送らないので、画面も出さない
            var memo = _design.Modules.Find("Memo")!;
            memo.UserReadCondition.ModuleName = "AppUser";
            memo.UserReadCondition.Condition = new FieldValueMatchCondition { SearchTargetVariable = "Dept.Value", Comparison = MatchComparison.Equal, Value = MultiTypeValue.Create("開発") };
            var client = await ClientAsync();
            var module = await client.CreateNewAsync("Memo");
            await ((TextField)module.GetField("Dept")!).SetValueAsync("営業");
            await SaveAsync(module, M("2"));
            Assert.That(_requests, Is.Empty);
            Assert.That(_sent, Is.Empty);

            //要求を直接出しても送らない (読めない人は拒否)
            Assert.That(async () => await NotifyAsync(Request("2", "2")), Throws.InstanceOf<LowCodeAccessDeniedException>());
            Assert.That(_sent, Is.Empty);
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
            Assert.That(_requests.Single().AllIds, Is.EqualTo(new[] { "1", "2", "3", "5" }));

            //「全員」が入ったままの次の保存では、画面は要求を出さない
            _sent.Clear();
            _requests.Clear();
            await SaveAsync(module, All + M("2") + "追記");
            Assert.That(_requests, Is.Empty);
            Assert.That(_sent, Is.Empty);
        }

        [Test]
        public async Task 新規作成の全員は保存で決まったIdのレコードで届く()
        {
            var client = await ClientAsync();
            var module = await client.CreateNewAsync("Memo");
            await ((TextField)module.GetField("Dept")!).SetValueAsync("営業");
            await Body(module).GetMentionCandidatesAsync(string.Empty);
            await SaveAsync(module, All);
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That(_requests.Single().RecordId, Is.EqualTo("2"));
        }

        [Test]
        public async Task 候補を読んでいない画面の全員は届かず_個別のメンションは届く()
        {
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await SaveAsync(module, All + M("4"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "takahashi@example.com" }));
            Assert.That(_requests.Single().AllIds, Is.Empty);
        }

        [Test]
        public async Task 画面を通さない保存では届かない()
        {
            await WriteBodyAsync("1", M("2"));
            Assert.That(_requests, Is.Empty);
            Assert.That(_sent, Is.Empty);
        }

        [Test]
        public async Task 要求のIdは今の本文に入っているものだけ使う()
        {
            await WriteBodyAsync("1", M("2"));
            //本文にいない人 (4) は送らない。「全員」が本文に無ければ、全員の宛先も使わない
            var request = Request("1", "2", "4");
            request.AllIds = ["4"];
            Assert.That((await NotifyAsync(request)).AcceptedCount, Is.EqualTo(1));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));

            //本文に「全員」があれば使う
            _sent.Clear();
            await WriteBodyAsync("1", All);
            Assert.That((await NotifyAsync(request)).AcceptedCount, Is.EqualTo(1));
            Assert.That(SentTo(), Is.EqualTo(new[] { "takahashi@example.com" }));
        }

        [Test]
        public async Task 実在しない人_無効な人_アドレスの無い人には届かない()
        {
            var ids = new[] { "2", "3", "5", "999", "abc", "99999999999999999999999" };
            await WriteBodyAsync("1", string.Concat(ids.Select(M)));
            Assert.That((await NotifyAsync(Request("1", ids))).AcceptedCount, Is.EqualTo(1));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That(_errors, Is.Empty);
        }

        [Test]
        public async Task 無いレコード_仮のId_型に合わないIdの要求では送らない()
        {
            await WriteBodyAsync("1", M("2"));
            foreach (var recordId in new[] { "999", "abc", string.Empty, IdFieldData.NewId().Value })
            {
                Assert.That((await NotifyAsync(Request(recordId!, "2"))).AcceptedCount, Is.EqualTo(0));
            }
            Assert.That(_sent, Is.Empty);
        }

        [Test]
        public async Task 人のIdの無い要求でも失敗しない()
        {
            await WriteBodyAsync("1", M("2"));
            //画面は必ず配列で送るが、要求は書き換えられる
            var response = await _api.ExecuteAsync(new ExtrasRequest
            {
                Feature = MentionApiNames.Feature,
                Action = MentionApiNames.Notify,
                Payload = "{\"ModuleName\":\"Memo\",\"RecordId\":\"1\",\"FieldName\":\"Body\",\"Ids\":null,\"AllIds\":null}",
            }, CreateContext());
            Assert.That(JsonConverterEx.DeserializeObject<MentionNotifyResponse>(response!.Payload)!.AcceptedCount, Is.EqualTo(0));
        }

        [Test]
        public async Task 書けない人と読めない人の要求では送らない()
        {
            await WriteBodyAsync("1", M("2"));
            var memo = _design.Modules.Find("Memo")!;

            //モジュールに書けない人 (開発の 4) は拒否
            memo.UserWriteCondition.ModuleName = "AppUser";
            memo.UserWriteCondition.Condition = new FieldValueMatchCondition { SearchTargetVariable = "Dept.Value", Comparison = MatchComparison.Equal, Value = MultiTypeValue.Create("営業") };
            _userId = "4";
            Assert.That(async () => await NotifyAsync(Request("1", "2")), Throws.InstanceOf<LowCodeAccessDeniedException>());
            Assert.That(_sent, Is.Empty);

            //書けるが、そのレコードを読めない人 (自分の部署のメモだけ読める)
            memo.UserWriteCondition.Condition = null;
            memo.DataReadCondition.ModuleName = "Memo";
            memo.DataReadCondition.Condition = new FieldVariableMatchCondition { SearchTargetVariable = "Dept.Value", Variable = "CurrentUser.Dept.Value", Comparison = MatchComparison.Equal };
            Assert.That((await NotifyAsync(Request("1", "2"))).AcceptedCount, Is.EqualTo(0));
            Assert.That(_sent, Is.Empty);

            //同じ部署の人なら送る
            _userId = "1";
            Assert.That((await NotifyAsync(Request("1", "2"))).AcceptedCount, Is.EqualTo(1));
        }

        [Test]
        public async Task 無いフィールドの要求は拒否し_通知メールを設定していないフィールドでは送らない()
        {
            await WriteBodyAsync("1", M("2"));
            var request = Request("1", "2");
            request.FieldName = "Title";
            Assert.That(async () => await NotifyAsync(request), Throws.InstanceOf<LowCodeException>());

            var body = _design.Modules.Find("Memo")!.Fields.OfType<RichTextFieldDesign>().Single();
            body.MentionMailField = string.Empty;
            Assert.That((await NotifyAsync(Request("1", "2"))).AcceptedCount, Is.EqualTo(0));
            Assert.That(_sent, Is.Empty);

            //画面も要求を出さない
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await SaveAsync(module, M("2") + M("4"));
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task メールの失敗はログに出し_残りを止めない()
        {
            await WriteBodyAsync("1", M("2") + M("4"));
            _senderThrows = true;
            //応答の数は受け付けた数 (送れたかは応答では分からない)
            Assert.That((await NotifyAsync(Request("1", "2", "4"))).AcceptedCount, Is.EqualTo(2));
            Assert.That(_sent, Is.Empty);
            Assert.That(_errors.Count, Is.EqualTo(2));
            Assert.That(_errors, Has.All.Contains("mail infrastructure down"));
        }

        [Test]
        public async Task 監査ログには受け付けた数を残す()
        {
            await WriteBodyAsync("1", M("2") + M("4"));
            _senderThrows = true;
            var audit = new AuditContext();
            AuditContext.Current = audit;
            try
            {
                await NotifyAsync(Request("1", "2", "4"));
            }
            finally
            {
                AuditContext.Current = null;
            }
            var target = audit.Event.Targets.Single();
            Assert.That((target.Module, target.Id, target.Operation), Is.EqualTo(("Memo", "1", "MentionMail:Body")));
            //裏の送信は済んだ要求の記録に書き足さないので、送れなくても数は受け付けた数のまま
            Assert.That(audit.ComposeDetail(), Is.EqualTo("MentionMail=2"));
            Assert.That(_errors.Count, Is.EqualTo(2));
        }

        [Test]
        public async Task 応答は送り終えるのを待たずに返す()
        {
            await WriteBodyAsync("1", M("2") + M("4"));
            _senderGate = new TaskCompletionSource();

            //送信インフラが止まっていても、応答は返る (受け付けた数)
            var response = await RespondAsync(Request("1", "2", "4"));
            Assert.That(response.AcceptedCount, Is.EqualTo(2));
            Assert.That(_mentionApi.Sending.IsCompleted, Is.False);
            Assert.That(_sent, Is.Empty);

            //送信インフラが動けば、裏で送り終える
            _senderGate.SetResult();
            await _mentionApi.Sending;
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com", "takahashi@example.com" }));
            Assert.That(_errors, Is.Empty);
        }

        [Test]
        public async Task 要求が重なっても_それぞれの要求の分を送り終える()
        {
            await WriteBodyAsync("1", M("2") + M("4"));
            _senderGate = new TaskCompletionSource();
            await RespondAsync(Request("1", "2"));
            await RespondAsync(Request("1", "4"));
            Assert.That(_sent, Is.Empty);

            _senderGate.SetResult();
            await _mentionApi.Sending;
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com", "takahashi@example.com" }));
        }

        [Test]
        public async Task 送信履歴は_裏で開いた接続に書き_送り終えたら閉じる()
        {
            UseApi(new MailConfig { DefaultInfraName = "Fake", HistoryModuleName = "MailHistory" }, OpenScope);
            await WriteBodyAsync("1", M("2") + M("4"));
            _senderGate = new TaskCompletionSource();

            //応答を返した時点では、履歴はまだ無い
            await RespondAsync(Request("1", "2", "4"));
            Assert.That(await HistoryAsync(), Is.Empty);

            _senderGate.SetResult();
            await _mentionApi.Sending;
            Assert.That(_errors, Is.Empty);
            //接続は要求を出した人で 1 回開き、送り終えたら閉じる
            Assert.That(_scopeUsers, Is.EqualTo(new[] { "1" }));
            Assert.That(_scopeClosed, Is.EqualTo(1));
            //履歴は 1 通に 1 行。送信元は本文のあるレコード
            var history = await HistoryAsync();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history.Select(e => $"{e["source_module"]}:{e["source_id"]}:{e["success_count"]}"), Has.All.EqualTo("Memo:1:1"));
        }

        [Test]
        public async Task 履歴を取る設定で接続を開く口が無ければ_履歴は書かずに送り_ログに一回だけ出す()
        {
            UseApi(new MailConfig { DefaultInfraName = "Fake", HistoryModuleName = "MailHistory" }, openScope: null);
            await WriteBodyAsync("1", M("2"));

            await NotifyAsync(Request("1", "2"));
            await NotifyAsync(Request("1", "2"));
            Assert.That(_sent.Count, Is.EqualTo(2));
            Assert.That(await HistoryAsync(), Is.Empty);
            Assert.That(_errors.Single(), Does.Contain("without openScope"));
        }

        [Test]
        public async Task 接続を開けなくても_履歴は書かずに送る()
        {
            UseApi(new MailConfig { DefaultInfraName = "Fake", HistoryModuleName = "MailHistory" }, _ => throw new InvalidOperationException("cannot open"));
            await WriteBodyAsync("1", M("2"));

            await NotifyAsync(Request("1", "2"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That(await HistoryAsync(), Is.Empty);
            Assert.That(_errors.Single(), Does.Contain("cannot open"));
        }

        [Test]
        public async Task 履歴を取らない設定なら_接続を開かない()
        {
            UseApi(new MailConfig { DefaultInfraName = "Fake" }, OpenScope);
            await WriteBodyAsync("1", M("2"));

            await NotifyAsync(Request("1", "2"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That(_scopeUsers, Is.Empty);
        }

        [Test]
        public async Task 一回の要求で宛先にするのは上限まで()
        {
            var count = MentionApi.MaxMailsPerRequest + 10;
            var values = string.Join(",", Enumerable.Range(0, count).Select(i => $"('追加{i}', 'add{i}', '営業', 'add{i}@example.com', 1)"));
            await _db.ExecuteAsync(Ds, "INSERT INTO app_users (name, login, dept, email, is_active) VALUES " + values, new());
            //追加した人の Id は 6 から
            var request = Request("1");
            request.AllIds = Enumerable.Range(6, count).Select(i => i.ToString()).ToList();
            await WriteBodyAsync("1", All);

            Assert.That((await NotifyAsync(request)).AcceptedCount, Is.EqualTo(MentionApi.MaxMailsPerRequest));
            Assert.That(_sent.Count, Is.EqualTo(MentionApi.MaxMailsPerRequest));
            Assert.That(_errors.Single(), Does.Contain("10 recipients were skipped"));
        }

        [Test]
        public async Task 全員の宛先が大量でも_重複を除いて上限までにし_時間をかけない()
        {
            //AllIds は画面が送る値で、書き換えれば何件でも入れられる。重複を 1 件ずつ探すと件数の 2 乗の手間になり、1 つの要求がサーバーの処理を長くふさぐ
            const int count = 100000;
            var request = Request("1");
            request.AllIds = new[] { "2", "2" }.Concat(Enumerable.Range(1000001, count).Select(i => i.ToString())).ToList();
            await WriteBodyAsync("1", All);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var response = await NotifyAsync(request);
            watch.Stop();

            //上限までに入る実在の人は 2 だけ (重複は 1 人に数える)
            Assert.That(response.AcceptedCount, Is.EqualTo(1));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That(_errors.Single(), Does.Contain($"{count + 1 - MentionApi.MaxMailsPerRequest} recipients were skipped"));
            //件数の 2 乗の手間なら数十秒かかる
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        }

        [Test]
        public async Task 保存した人が別の人ならその人には届かず元の自分には届く()
        {
            var client = await ClientAsync("2");
            var module = await client.OpenAsync("Memo", "1");
            await SaveAsync(module, M("1") + M("2"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "yamada@example.com" }));
            Assert.That(_sent.Single().Subject, Does.StartWith("佐藤 さんが"));
        }

        [Test]
        public async Task HTMLの本文では保存した人と宛先の人の名前をエスケープする()
        {
            await _db.ExecuteAsync(Ds, "UPDATE app_users SET name = '<b>山田</b>' WHERE id = 1", new());
            var mail = _design.Modules.Find("Memo")!.Fields.OfType<MailFieldDesign>().Single();
            mail.IsBodyHtml = true;
            mail.Body = "<p>{MentionSender} → {MentionRecipient}</p>";

            await WriteBodyAsync("1", M("2"));
            await NotifyAsync(Request("1", "2"));
            Assert.That(_sent.Single().Body, Is.EqualTo("<p>&lt;b&gt;山田&lt;/b&gt; → 佐藤</p>"));
            Assert.That(_sent.Single().Subject, Does.StartWith("<b>山田</b> さんが"));
        }
    }
}
