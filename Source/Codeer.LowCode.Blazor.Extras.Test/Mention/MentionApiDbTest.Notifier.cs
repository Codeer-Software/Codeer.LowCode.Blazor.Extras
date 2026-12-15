using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Mail;
using Codeer.LowCode.Blazor.Extras.Mention;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Mail;
using Codeer.LowCode.Blazor.Extras.Server.Mention;
using Codeer.LowCode.Blazor.Extras.Server.Notification;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Extras.Test.Mention
{
    /// <summary>
    /// メンションの通知の、メール以外の届け方 (Teams など。ホストが対応表に並べる IPersonalNotifier)。届け方は、呼ばれた内容を記録するだけのもの。
    /// 届け方の宛先は app_users の teams の列 (項目 Teams): 1 山田・2 佐藤・3 鈴木 (メールアドレスなし)・5 退職 (無効) にあり、4 高橋 (メールアドレスあり) には無い。
    /// </summary>
    public partial class MentionApiDbTest
    {
        //届け方が呼ばれた記録 (届け方の名前・渡された通知・渡された取り消しの合図)
        readonly List<(string Name, PersonalNotification Notification, CancellationToken Token)> _notified = new();
        //対応表が返す届け方 (名前 → 届け方。呼ばれるたびに同じものを返す)
        Dictionary<string, IPersonalNotifier> _notifiers = new();
        //Failed を返す宛先の人・Unknown を返す宛先の人・例外を投げる宛先の人
        readonly HashSet<string> _notifierFails = new();
        readonly HashSet<string> _notifierUnknowns = new();
        readonly HashSet<string> _notifierThrows = new();
        //届け方を止めておく栓 (null でなければ、完了するまで届け方が進まない)
        TaskCompletionSource? _notifierGate;

        //届け方の失敗の文言 (外部のサービスの文言には、アプリの登録の ID や宛先のアカウントが入ることがある。ログにだけ出す)
        const string NotifierFailure = "client 11111111-2222 could not notify sato@teams.example";

        class FakeNotifier(MentionApiDbTest owner, string name) : IPersonalNotifier
        {
            public async Task<PersonalNotifyResult> SendAsync(PersonalNotification notification, CancellationToken cancellationToken)
            {
                if (owner._notifierGate != null) await owner._notifierGate.Task;
                lock (owner._notified) owner._notified.Add((name, notification, cancellationToken));
                if (owner._notifierThrows.Contains(notification.RecipientUserId)) throw new InvalidOperationException("notifier down");
                if (owner._notifierFails.Contains(notification.RecipientUserId)) return new PersonalNotifyResult { Status = PersonalNotifyStatus.Failed, Message = NotifierFailure };
                if (owner._notifierUnknowns.Contains(notification.RecipientUserId)) return new PersonalNotifyResult { Status = PersonalNotifyStatus.Unknown, Message = "no response" };
                return new PersonalNotifyResult { Status = PersonalNotifyStatus.Sent };
            }
        }

        [SetUp]
        public void SetUpNotifier()
        {
            _notified.Clear();
            _notifiers = new();
            _notifierFails.Clear();
            _notifierUnknowns.Clear();
            _notifierThrows.Clear();
            _notifierGate = null;
        }

        [TearDown]
        public void TearDownNotifier() => _notifierGate?.TrySetResult();

        //ホストの届け方の対応表 (MentionNotifierTable.Create と同じ形。知らない名前は null)
        IPersonalNotifier? CreateNotifier(string name) => _notifiers.GetValueOrDefault(name);

        //対応表にその名前の届け方を並べて、API を作り直す
        void UseNotifiers(params string[] names)
        {
            _notifiers = names.ToDictionary(e => e, e => (IPersonalNotifier)new FakeNotifier(this, e));
            UseApi(new MailConfig { DefaultInfraName = "Fake" }, openScope: null, CreateNotifier);
        }

        RichTextFieldDesign BodyDesign => _design.Modules.Find("Memo")!.Fields.OfType<RichTextFieldDesign>().Single();

        void AddNotifier(string name = "Teams", string addressField = "Teams")
            => BodyDesign.MentionNotifiers.Items.Add(new MentionNotifierSetting { Name = name, AddressField = addressField });

        //通知メールを使わず、届け方 Teams だけを使うフィールドにする
        void UseNotifierOnly()
        {
            BodyDesign.MentionMailField = string.Empty;
            BodyDesign.MentionMailAddressField = string.Empty;
            AddNotifier();
        }

        async Task SeedTeamsAsync()
        {
            await _db.ExecuteAsync(Ds, "UPDATE app_users SET teams = login || '@teams.example' WHERE id IN (1, 2, 3, 5)", new());
        }

        string[] NotifiedTo(string name = "Teams")
        {
            lock (_notified) return _notified.Where(e => e.Name == name).Select(e => e.Notification.RecipientAddress).OrderBy(e => e).ToArray();
        }

        [Test]
        public async Task 届け方だけのフィールドは_新規作成で宛先の人ごとに1回呼ばれる()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            var client = await ClientAsync();
            var module = await client.CreateNewAsync("Memo");
            await ((TextField)module.GetField("Dept")!).SetValueAsync("営業");
            await ((TextField)module.GetField("Title")!).SetValueAsync("企画");
            //自分 (1) には送らない。届け方の宛先の無い人 (4) には送らない。メールアドレスの無い人 (3) にも届く
            await SaveAsync(module, "見て " + M("1") + M("2") + M("3") + M("4"));

            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example", "suzuki@teams.example" }));
            var (_, notification, token) = _notified.Single(e => e.Notification.RecipientUserId == "2");
            Assert.That(notification.Kind, Is.EqualTo("Mention"));
            Assert.That(notification.Kind, Is.EqualTo(PersonalNotificationKinds.Mention));
            Assert.That((notification.RecipientAddress, notification.RecipientDisplayName), Is.EqualTo(("sato@teams.example", "佐藤")));
            Assert.That((notification.SenderUserId, notification.SenderDisplayName), Is.EqualTo(("1", "山田")));
            //通知の元は、保存で Id の決まったレコード
            Assert.That((notification.ModuleName, notification.RecordId, notification.FieldName), Is.EqualTo(("Memo", "2", "Body")));
            Assert.That(token.CanBeCanceled, Is.False);
            //メールは送らない。要求は 1 回で、中身はメールのときと同じ (届け方の名前も宛先も、画面は送らない)
            Assert.That(_sent, Is.Empty);
            Assert.That(_errors, Is.Empty);
            Assert.That(_requests.Single().Ids, Is.EqualTo(new[] { "1", "2", "3", "4" }));
            Assert.That(client.SubmitCalls.Single().Single().ExtendedData, Is.Empty);
        }

        [Test]
        public async Task 届け方だけのフィールドは_更新で増えた人にだけ呼ばれる()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await SaveAsync(module, M("2"));
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example" }));

            //同じ人を 2 回入れても 1 回。前からいた人には届かない
            _notified.Clear();
            await SaveAsync(module, M("2") + "追記 " + M("3") + M("3"));
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "suzuki@teams.example" }));
            Assert.That(_requests.Last().Ids, Is.EqualTo(new[] { "3" }));

            //増えた人のいない保存では、要求を出さない
            _notified.Clear();
            _requests.Clear();
            await SaveAsync(module, M("2") + "追記の追記 " + M("3"));
            Assert.That(_requests, Is.Empty);
            Assert.That(_notified, Is.Empty);
        }

        [Test]
        public async Task 届け方だけのフィールドは_自動保存でも呼ばれる()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await Body(module).SetValueAsync(M("2"));
            Assert.That(await AutoSaveAsync(module), Is.True);
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example" }));

            _notified.Clear();
            await Body(module).SetValueAsync(M("2") + "追記" + M("3"));
            Assert.That(await AutoSaveAsync(module), Is.True);
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "suzuki@teams.example" }));
        }

        [Test]
        public async Task メールと届け方は_それぞれの宛先のある人に別々に届く()
        {
            AddNotifier();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2") + M("3") + M("4"));

            //2 = 両方。3 = メールアドレスが無いので届け方だけ。4 = 届け方の宛先が無いのでメールだけ (代わりにもう片方へ送ることはしない)
            var response = await NotifyAsync(Request("1", "2", "3", "4"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com", "takahashi@example.com" }));
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example", "suzuki@teams.example" }));
            Assert.That((response.AcceptedCount, response.NotifierAcceptedCount), Is.EqualTo((2, 2)));
            Assert.That(_errors, Is.Empty);
        }

        [Test]
        public async Task 届け方が2つあれば_届け方ごとの宛先の項目で届く()
        {
            UseNotifierOnly();
            AddNotifier("Slack", "Login");
            UseNotifiers("Teams", "Slack");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2") + M("4"));

            var response = await NotifyAsync(Request("1", "2", "4"));
            Assert.That(NotifiedTo("Teams"), Is.EqualTo(new[] { "sato@teams.example" }));
            Assert.That(NotifiedTo("Slack"), Is.EqualTo(new[] { "sato", "takahashi" }));
            Assert.That((response.AcceptedCount, response.NotifierAcceptedCount), Is.EqualTo((0, 3)));
        }

        [Test]
        public async Task 届け方も_実在しない人_無効な人_自分自身_本文に無い人には届かない()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            var ids = new[] { "1", "2", "5", "999", "abc", "99999999999999999999999" };
            await WriteBodyAsync("1", string.Concat(ids.Select(M)));

            //3 は届け方の宛先があるが、本文に無い
            var response = await NotifyAsync(Request("1", ids.Append("3").ToArray()));
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example" }));
            Assert.That(response.NotifierAcceptedCount, Is.EqualTo(1));
            Assert.That(_errors, Is.Empty);

            //書き込めるレコードでも、無いレコード・仮の Id では呼ばれない
            _notified.Clear();
            foreach (var recordId in new[] { "999", "abc", string.Empty })
            {
                Assert.That((await NotifyAsync(Request(recordId, "2"))).NotifierAcceptedCount, Is.EqualTo(0));
            }
            Assert.That(_notified, Is.Empty);
        }

        [Test]
        public async Task 届け方も_全員は今の本文に全員があるときだけ使う()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            var request = Request("1");
            request.AllIds = ["1", "2", "3", "5"];

            //本文に「全員」が無ければ、全員の宛先は使わない
            await WriteBodyAsync("1", "本文");
            await NotifyAsync(request);
            Assert.That(_notified, Is.Empty);

            //あれば使う (自分 = 1 と無効な人 = 5 は除く)
            await WriteBodyAsync("1", All);
            await NotifyAsync(request);
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example", "suzuki@teams.example" }));
        }

        [Test]
        public async Task 届け方も_画面の全員は読んだ候補の全員に届く()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            await Body(module).GetMentionCandidatesAsync(string.Empty);
            await SaveAsync(module, All);
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example", "suzuki@teams.example" }));
        }

        [Test]
        public async Task 届け方も_一回の要求で宛先にするのは上限まで()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            var count = MentionApi.MaxMailsPerRequest + 10;
            var values = string.Join(",", Enumerable.Range(0, count).Select(i => $"('追加{i}', 'add{i}', '営業', NULL, 1, 'add{i}@teams.example')"));
            await _db.ExecuteAsync(Ds, "INSERT INTO app_users (name, login, dept, email, is_active, teams) VALUES " + values, new());
            //追加した人の Id は 6 から
            var request = Request("1");
            request.AllIds = Enumerable.Range(6, count).Select(i => i.ToString()).ToList();
            await WriteBodyAsync("1", All);

            Assert.That((await NotifyAsync(request)).NotifierAcceptedCount, Is.EqualTo(MentionApi.MaxMailsPerRequest));
            Assert.That(_notified.Count, Is.EqualTo(MentionApi.MaxMailsPerRequest));
            //501 人目からは呼ばれない
            Assert.That(_notified.Select(e => e.Notification.RecipientUserId), Has.None.EqualTo((6 + MentionApi.MaxMailsPerRequest).ToString()));
            Assert.That(_errors.Single(), Does.Contain("10 recipients were skipped"));
        }

        [Test]
        public async Task 届け方の失敗と例外はログに出し_残りの人とメールを止めない()
        {
            AddNotifier();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            await _db.ExecuteAsync(Ds, "UPDATE app_users SET teams = 'takahashi@teams.example' WHERE id = 4", new());
            await _db.ExecuteAsync(Ds, "UPDATE app_users SET email = 'suzuki@example.com' WHERE id = 3", new());
            await WriteBodyAsync("1", M("2") + M("3") + M("4"));
            _notifierFails.Add("2");
            _notifierThrows.Add("3");

            var audit = new AuditContext();
            AuditContext.Current = audit;
            MentionNotifyResponse response;
            try
            {
                response = await NotifyAsync(Request("1", "2", "3", "4"));
            }
            finally
            {
                AuditContext.Current = null;
            }

            //失敗した人・例外になった人の後の人 (4) も呼ばれる。メールは 3 人とも送られる
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example", "suzuki@teams.example", "takahashi@teams.example" }));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com", "suzuki@example.com", "takahashi@example.com" }));
            //応答の数は受け付けた数 (送れたかは応答では分からない)
            Assert.That((response.AcceptedCount, response.NotifierAcceptedCount), Is.EqualTo((3, 3)));

            //失敗はサーバーのログに出る (届け方の名前・宛先の人のユーザー Id・理由)
            Assert.That(_errors.Count, Is.EqualTo(2));
            Assert.That(_errors.Single(e => e.Contains("user '2'")), Does.Contain("'Teams'").And.Contain("Failed").And.Contain(NotifierFailure));
            Assert.That(_errors.Single(e => e.Contains("user '3'")), Does.Contain("'Teams'").And.Contain("notifier down"));

            //失敗の理由は、画面への応答にも監査ログにも入らない
            Assert.That(JsonConverterEx.SerializeObject(response, indented: false), Does.Not.Contain("teams.example").And.Not.Contain("11111111"));
            Assert.That(audit.ComposeDetail(), Is.EqualTo("MentionMail=3; MentionNotifier:Teams=3"));
            Assert.That(audit.Event.Targets.Select(e => (e.Module, e.Id, e.Operation)),
                Is.EqualTo(new[] { ("Memo", (string?)"1", "MentionMail:Body"), ("Memo", (string?)"1", "MentionNotifier:Body") }));
        }

        [Test]
        public async Task 応答を受け取れなかった届け方の結果もログに出す()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2") + M("3"));
            _notifierUnknowns.Add("2");

            await NotifyAsync(Request("1", "2", "3"));
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example", "suzuki@teams.example" }));
            Assert.That(_errors.Single(), Does.Contain("user '2'").And.Contain("Unknown"));
        }

        [Test]
        public async Task メールの失敗で届け方を止めない()
        {
            AddNotifier();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2"));
            _senderThrows = true;

            await NotifyAsync(Request("1", "2"));
            Assert.That(_sent, Is.Empty);
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example" }));
            Assert.That(_errors.Single(), Does.Contain("mail infrastructure down"));
        }

        [Test]
        public async Task 届け方も応答の後に送り_遅い届け方でメールを待たせない()
        {
            AddNotifier();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2"));
            _notifierGate = new TaskCompletionSource();

            //届け方が止まっていても、応答は返る
            var response = await RespondAsync(Request("1", "2"));
            Assert.That((response.AcceptedCount, response.NotifierAcceptedCount), Is.EqualTo((1, 1)));

            //届け方が止まっている間に、メールは送り終える (届け方は 1 回の送信に分の単位で掛かることがある)
            for (var i = 0; i < 200 && SentCount() == 0; i++) await Task.Delay(25);
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That(_notified, Is.Empty);
            Assert.That(_mentionApi.Sending.IsCompleted, Is.False);

            _notifierGate.SetResult();
            await _mentionApi.Sending;
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example" }));

            int SentCount()
            {
                lock (_sent) return _sent.Count;
            }
        }

        [Test]
        public async Task 届け方の対応表を渡していないホストでは_届け方は呼ばれず_メールは今までどおり()
        {
            //SetUp の API は、対応表を渡していない (今までのホストの結線)
            AddNotifier();
            _notifiers["Teams"] = new FakeNotifier(this, "Teams");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2") + M("3"));

            var response = await NotifyAsync(Request("1", "2", "3"));
            await NotifyAsync(Request("1", "2", "3"));
            Assert.That(_notified, Is.Empty);
            Assert.That((response.AcceptedCount, response.NotifierAcceptedCount), Is.EqualTo((1, 0)));
            Assert.That(_sent.Select(e => e.To.Single()), Is.EqualTo(new[] { "sato@example.com", "sato@example.com" }));
            //ログには 1 回だけ出す
            Assert.That(_errors.Single(), Does.Contain("without createNotifier"));
        }

        [Test]
        public async Task 対応表に無い名前の届け方は送らずにログに出し_メールとほかの届け方は送る()
        {
            AddNotifier();
            AddNotifier("Slack", "Login");
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2"));

            var response = await NotifyAsync(Request("1", "2"));
            Assert.That(NotifiedTo("Teams"), Is.EqualTo(new[] { "sato@teams.example" }));
            Assert.That(NotifiedTo("Slack"), Is.Empty);
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That((response.AcceptedCount, response.NotifierAcceptedCount), Is.EqualTo((1, 1)));
            Assert.That(_errors.Single(), Does.Contain("'Slack' is not registered"));
        }

        [Test]
        public async Task 届け方の名前の前後の空白は除いて_対応表を引く()
        {
            //デザインの名前に前後の空白が入っていても (画面では見えない)、対応表には除いた名前を渡す。ログ・監査ログの名前も同じ
            BodyDesign.MentionMailField = string.Empty;
            BodyDesign.MentionMailAddressField = string.Empty;
            AddNotifier(" Teams\t");
            UseNotifiers("Teams");
            _notifierFails.Add("2");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2") + M("3"));
            var audit = new AuditContext();
            AuditContext.Current = audit;
            MentionNotifyResponse response;
            try
            {
                response = await NotifyAsync(Request("1", "2", "3"));
            }
            finally
            {
                AuditContext.Current = null;
            }

            Assert.That(response.NotifierAcceptedCount, Is.EqualTo(2));
            Assert.That(NotifiedTo("Teams"), Is.EqualTo(new[] { "sato@teams.example", "suzuki@teams.example" }));
            Assert.That(_errors.Single(), Does.Contain("by 'Teams' to user '2'"));
            Assert.That(audit.ComposeDetail(), Is.EqualTo("MentionNotifier:Teams=2"));
        }

        [Test]
        public async Task 対応表が例外を出した届け方は送らずにログに出し_メールは送る()
        {
            AddNotifier();
            UseApi(new MailConfig { DefaultInfraName = "Fake" }, openScope: null, _ => throw new InvalidOperationException("no settings"));
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2"));

            var response = await NotifyAsync(Request("1", "2"));
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That((response.AcceptedCount, response.NotifierAcceptedCount), Is.EqualTo((1, 0)));
            Assert.That(_errors.Single(), Does.Contain("'Teams' could not be created").And.Contain("no settings"));
        }

        [Test]
        public async Task 設定の揃っていない届け方は使わず_メールは送る()
        {
            //名前が空・宛先の項目が空・宛先の項目が一覧が読むモジュールに無い・宛先の項目が値を持たない
            AddNotifier(string.Empty, "Teams");
            AddNotifier("Teams", string.Empty);
            AddNotifier("Teams", "Nothing");
            AddNotifier("Teams", "Account");
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2"));

            var response = await NotifyAsync(Request("1", "2"));
            Assert.That(_notified, Is.Empty);
            Assert.That(SentTo(), Is.EqualTo(new[] { "sato@example.com" }));
            Assert.That((response.AcceptedCount, response.NotifierAcceptedCount), Is.EqualTo((1, 0)));
            Assert.That(_errors, Is.Empty);

            //通知メールも無ければ、何も送らない。画面は、揃った届け方が 1 つも無ければ要求を出さない
            BodyDesign.MentionMailField = string.Empty;
            _sent.Clear();
            Assert.That((await NotifyAsync(Request("1", "2"))).AcceptedCount, Is.EqualTo(0));
            Assert.That(_sent, Is.Empty);
            BodyDesign.MentionNotifiers.Items.RemoveAll(e => e.AddressField is "Nothing" or "Account");
            var client = await ClientAsync();
            var module = await client.OpenAsync("Memo", "1");
            _requests.Clear();
            await SaveAsync(module, M("2") + M("3"));
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task 届け方だけのフィールドの監査ログは_届け方の対象と受け付けた数()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2") + M("3"));
            var audit = new AuditContext();
            AuditContext.Current = audit;
            try
            {
                await NotifyAsync(Request("1", "2", "3"));
            }
            finally
            {
                AuditContext.Current = null;
            }
            var target = audit.Event.Targets.Single();
            Assert.That((target.Module, target.Id, target.Operation), Is.EqualTo(("Memo", "1", "MentionNotifier:Body")));
            //宛先そのものは残さない
            Assert.That(audit.ComposeDetail(), Is.EqualTo("MentionNotifier:Teams=2"));
        }

        [Test]
        public async Task 届け方の送信は_メールの送信履歴に書かない()
        {
            UseNotifierOnly();
            _notifiers["Teams"] = new FakeNotifier(this, "Teams");
            UseApi(new MailConfig { DefaultInfraName = "Fake", HistoryModuleName = "MailHistory" }, OpenScope, CreateNotifier);
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2"));

            await NotifyAsync(Request("1", "2"));
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example" }));
            //履歴は書かない。履歴用の接続も開かない
            Assert.That(await HistoryAsync(), Is.Empty);
            Assert.That(_scopeUsers, Is.Empty);
            Assert.That(_errors, Is.Empty);
        }

        [Test]
        public async Task 届け方だけのフィールドでも_書けない人と読めない人の要求では呼ばれない()
        {
            UseNotifierOnly();
            UseNotifiers("Teams");
            await SeedTeamsAsync();
            await WriteBodyAsync("1", M("2"));
            var memo = _design.Modules.Find("Memo")!;

            //モジュールに書けない人 (開発の 4) は拒否
            memo.UserWriteCondition.ModuleName = "AppUser";
            memo.UserWriteCondition.Condition = new FieldValueMatchCondition { SearchTargetVariable = "Dept.Value", Comparison = MatchComparison.Equal, Value = MultiTypeValue.Create("営業") };
            _userId = "4";
            Assert.That(async () => await NotifyAsync(Request("1", "2")), Throws.InstanceOf<LowCodeAccessDeniedException>());
            Assert.That(_notified, Is.Empty);

            //書けるが、そのレコードを読めない人 (自分の部署のメモだけ読める)
            memo.UserWriteCondition.Condition = null;
            memo.DataReadCondition.ModuleName = "Memo";
            memo.DataReadCondition.Condition = new FieldVariableMatchCondition { SearchTargetVariable = "Dept.Value", Variable = "CurrentUser.Dept.Value", Comparison = MatchComparison.Equal };
            Assert.That((await NotifyAsync(Request("1", "2"))).NotifierAcceptedCount, Is.EqualTo(0));
            Assert.That(_notified, Is.Empty);

            //同じ部署の人なら呼ばれる
            _userId = "3";
            Assert.That((await NotifyAsync(Request("1", "2"))).NotifierAcceptedCount, Is.EqualTo(1));
            Assert.That(NotifiedTo(), Is.EqualTo(new[] { "sato@teams.example" }));
        }
    }
}
