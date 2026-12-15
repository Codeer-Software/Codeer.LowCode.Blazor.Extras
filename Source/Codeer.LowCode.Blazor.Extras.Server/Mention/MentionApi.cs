using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Data;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Mail;
using Codeer.LowCode.Blazor.Extras.Mention;
using Codeer.LowCode.Blazor.Extras.Server.Api;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.Mail;
using Codeer.LowCode.Blazor.Extras.Server.Notification;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Net;

namespace Codeer.LowCode.Blazor.Extras.Server.Mention
{
    /// <summary>
    /// 共通の API で受けるメンションの通知 (RichTextField のメンションの通知メールと、メール以外の届け方 = Teams など)。
    /// 保存とは別の要求で、保存が成功した後に画面の RichTextField が送る (増えた人を決めるのは画面)。保存そのものには関わらない。
    /// 要求の値はどれも画面が送る値なので、確かめてから送る:
    /// <list type="bullet">
    /// <item>フィールド: 通知メール (MentionMailField) か、メール以外の届け方 (MentionNotifiers) を設定した RichTextField で、呼んだ人が書けること</item>
    /// <item>レコード: 呼んだ人が読めること</item>
    /// <item>本文: 増えた人の Id が、DB にある今の本文に入っていること (確定していない保存・巻き戻った保存の Id は本文に無いので送られない)。
    /// 「全員」の宛先は、今の本文に「全員」が入っているときだけ使う</item>
    /// <item>宛先 (メールと届け方で共通): 実在・有効・自分自身は除く・1 回の要求の上限。その上で、メールはメールアドレスのある人に、届け方はその届け方の宛先のある人に送る</item>
    /// </list>
    /// 「新しく増えたか」は確かめられない (要求が届く時点では、保存の前の本文はもう無い)。書ける人が要求を出し直せば、本文にいる人へもう一度送れる。
    /// メールの文面は MailField をひな型に、保存したレコードで {変数} を解決して作る (システムの権限で読む。呼んだ人の権限で文面が変わらない)。
    /// メール以外の届け方は、送る処理を持たない: 確かめた宛先を、ホストが対応表に並べた届け方 (<see cref="IPersonalNotifier"/>) に 1 人ずつ渡すだけ。
    /// 要求の中で行うのは、確かめることとメール・通知を作ることまで。送るのは応答を返した後 (裏)。応答は送り終えるのを待たない。
    /// メールと届け方は互いを待たずに送る (片方の遅れ・失敗でもう片方を止めない。片方で送れなかった人に、代わりにもう片方で送ることもしない)。
    /// 送信待ちの表は持たず、再送もしない (プロセスが止まれば、送り終えていない分は送られない)。1 通の失敗で残りを止めない (失敗はログ。メールはメールの送信履歴にも)。
    /// </summary>
    public sealed class MentionApi : IExtrasApiHandler
    {
        /// <summary>1 回の要求で宛先にする人数の上限 (書き換えた Id で大量のメール・通知を送らせないため)。メールと届け方で共通。超えた分は送らずにログに出す。</summary>
        public const int MaxMailsPerRequest = 500;

        //宛先の行を引くときに 1 回の問い合わせに入れる Id の数
        const int IdChunkSize = 100;

        //通知メールの文面に使える、保存した人の表示名の変数
        const string MentionSenderVariable = "MentionSender";

        //通知メールの文面に使える、宛先の人の表示名の変数
        const string MentionRecipientVariable = "MentionRecipient";

        //通知を設定した RichTextField (候補の一覧が読むモジュール・通知メールの文面の MailField・メール以外の届け方)。
        //Mail は通知メールの設定が揃っているときだけ (揃っていなければ null = メールは送らない)。Notifiers は使える届け方だけ (無ければ空)
        sealed record Target(ModuleDesign Module, RichTextFieldDesign Field, ModuleDesign ListModule, MailFieldDesign? Mail, IReadOnlyList<MentionNotifierSetting> Notifiers);

        //確かめた人 (表示名が空ならサブ表示名)。Addresses = 宛先の項目の名前 → その人の行の値 (メールアドレスの項目と、届け方ごとの宛先の項目。空の値も入る)
        sealed record Person(string Id, string DisplayName, Dictionary<string, string> Addresses)
        {
            public string Address(string fieldName) => Addresses.GetValueOrDefault(fieldName) ?? string.Empty;
        }

        //届け方 1 つの分の通知 (宛先の人ごとに 1 つ)
        sealed record NotifierJob(string Name, IPersonalNotifier Notifier, List<PersonalNotification> Notifications);

        //1 回の要求で出来上がったメールと通知 (応答を返した後に裏で送る)。要求の ModuleDataIO・DB の接続・監査の記録は持たない (応答の後は使えない)
        sealed record SendJob(string InfraName, List<MailMessage> Mails, MailHistorySource? Source, List<NotifierJob> Notifiers, string UserId, DesignData DesignData, ILogger? Logger);

        readonly MailConfig _mail;
        readonly Func<string, IMailSender?> _createSender;
        readonly Func<string, MentionMailScope>? _openScope;
        readonly Func<string, IPersonalNotifier?>? _createNotifier;
        readonly object _sendingSync = new();
        Task _sending = Task.CompletedTask;
        int _historySkippedLogged;
        int _notifierTableMissingLogged;

        /// <param name="mail">appsettings の Mail (通知メールの送信元と履歴モジュール)。</param>
        /// <param name="createSender">送信先の呼び名 → 送信インフラ (テンプレの MailSenderTable.Create)。</param>
        /// <param name="openScope">
        /// 裏で送る間に使う ModuleDataIO を開く (引数は通知の要求を出した人のユーザー Id)。メールの送信履歴 (Mail.HistoryModuleName) を書くのに使う。
        /// メールは応答を返した後に送るので、要求の ModuleDataIO はもう使えない。履歴を取らない (HistoryModuleName が空) なら呼ばない。
        /// null なら送信履歴は書かない (メールは送る。履歴を取る設定なのに null なら、ログに 1 回出す)。
        /// </param>
        public MentionApi(MailConfig mail, Func<string, IMailSender?> createSender, Func<string, MentionMailScope>? openScope = null)
            : this(mail, createSender, openScope, null)
        {
        }

        /// <param name="mail">appsettings の Mail (通知メールの送信元と履歴モジュール)。</param>
        /// <param name="createSender">送信先の呼び名 → 送信インフラ (テンプレの MailSenderTable.Create)。</param>
        /// <param name="openScope">裏で送る間に使う ModuleDataIO を開く (メールの送信履歴用。3 つの引数のコンストラクターと同じ)。メール以外の届け方には使わない。</param>
        /// <param name="createNotifier">
        /// 届け方の名前 (デザインの MentionNotifiers の Name) → メール以外の届け方 (Teams など)。届け方の対応表。
        /// 知らない名前には null を返す (その届け方は送らずに、ログに出す)。届け方はトークンなどを持ち回るので、呼ばれるたびに同じものを返す (ホストの側で持つ)。
        /// null なら、デザインに届け方の設定があっても何も送らない (ログに 1 回出す)。
        /// </param>
        public MentionApi(MailConfig mail, Func<string, IMailSender?> createSender, Func<string, MentionMailScope>? openScope, Func<string, IPersonalNotifier?>? createNotifier)
        {
            ArgumentNullException.ThrowIfNull(mail);
            ArgumentNullException.ThrowIfNull(createSender);
            _mail = mail;
            _createSender = createSender;
            _openScope = openScope;
            _createNotifier = createNotifier;
        }

        /// <summary>裏で送っている処理 (テスト用。送っていなければ完了済み)。</summary>
        internal Task Sending
        {
            get { lock (_sendingSync) return _sending; }
        }

        public string Feature => MentionApiNames.Feature;

        public AuditCategory GetAuditCategory(string action) => action switch
        {
            //メール・通知を外へ出す (メール送信の Mail.Send と同じ分類)
            MentionApiNames.Notify => AuditCategory.Export,
            _ => AuditCategory.Other,
        };

        public async Task<object?> ExecuteAsync(string action, string payload, ExtrasApiContext context)
        {
            switch (action)
            {
                case MentionApiNames.Notify:
                    return await NotifyAsync(ExtrasApi.ReadPayload<MentionNotifyRequest>(payload), context);
                default:
                    throw ExtrasApi.UnknownAction(Feature, action);
            }
        }

        async Task<MentionNotifyResponse> NotifyAsync(MentionNotifyRequest request, ExtrasApiContext context)
        {
            var response = new MentionNotifyResponse();

            //そのフィールドに書ける人だけ (モジュールの書き込み条件とフィールドの書き込み権限。行ごとの書き込み条件は見ない)
            var field = await FieldApiAuthorization.CheckWriteAsync<RichTextFieldDesign>(context.ModuleDataIO, request.ModuleName, request.FieldName, Resources.RichTextField_NotFound);
            var target = FindTarget(context.DesignData, request.ModuleName, field);
            if (target == null || string.IsNullOrEmpty(request.RecordId) || IdFieldData.IsTemporaryId(request.RecordId)) return response;
            //監査ログの対象: 通知メールを設定したフィールドは MentionMail、メール以外の届け方を設定したフィールドは MentionNotifier (両方なら 2 つ)
            if (target.Mail != null) context.Audit?.AddTarget(request.ModuleName, request.RecordId, $"MentionMail:{request.FieldName}");
            if (target.Notifiers.Count > 0) context.Audit?.AddTarget(request.ModuleName, request.RecordId, $"MentionNotifier:{request.FieldName}");

            //そのレコードを読める人だけ (呼んだ人の権限で読んで確かめる)
            if (!await CanReadAsync(context.ModuleDataIO, request.ModuleName, request.RecordId)) return response;

            //本文と文面の値はシステムの権限で読む (呼んだ人に見えない項目で文面が変わらない)
            var access = context.ModuleDataIO.CreateSystemAccess();
            var row = await access.GetWithOwnedRecordsAsync(request.ModuleName, request.RecordId, _ => false);
            if (row == null) return response;
            var html = (row.Fields.GetValueOrDefault(field.Name) as RichTextFieldData)?.Value ?? string.Empty;

            //増えた人は、今の本文に入っている Id だけ。「全員」の宛先は、今の本文に「全員」が入っているときだけ
            var inBody = MentionHtml.GetMentionedIds(html).ToHashSet();
            var ids = (request.Ids ?? []).Where(e => !string.IsNullOrEmpty(e) && inBody.Contains(e)).Distinct().ToList();
            if (MentionHtml.MentionsAll(html))
            {
                //重複は集合で見る。AllIds は画面が送る値で、書き換えれば何件でも入れられるので、一覧を 1 件ずつ探すと件数の 2 乗の手間になる
                var added = ids.ToHashSet();
                foreach (var id in request.AllIds ?? [])
                {
                    if (!string.IsNullOrEmpty(id) && added.Add(id)) ids.Add(id);
                }
            }
            //自分自身には送らない
            ids.Remove(context.UserId);
            if (ids.Count > MaxMailsPerRequest)
            {
                LogError(context, $"Mention notification: {ids.Count - MaxMailsPerRequest} recipients were skipped because one request can notify up to {MaxMailsPerRequest} people.");
                ids = ids.Take(MaxMailsPerRequest).ToList();
            }
            if (ids.Count == 0) return response;

            //宛先を確かめる (メールと届け方で共通)。アドレスでは、ここでは絞らない (メールアドレスが空の人にも、届け方の宛先があれば届け方では送る。逆も同じ)
            var (senderName, recipients) = await ReadRecipientsAsync(access, context, target, ids);
            if (recipients.Count == 0) return response;
            var mails = target.Mail == null ? [] : await BuildMailsAsync(access, context, target, target.Mail, row, senderName, recipients);
            var notifiers = BuildNotifierJobs(context, target, request, senderName, recipients);
            if (mails.Count == 0 && notifiers.Count == 0) return response;

            //送るのは応答を返した後 (裏)。ここでは受け付けた数を返す
            response.AcceptedCount = mails.Count;
            response.NotifierAcceptedCount = notifiers.Sum(e => e.Notifications.Count);
            //監査ログ: 通知メールを何通、届け方ごとに何件送ろうとしたか (宛先は残さない。送れたかは、ログとメールの送信履歴)
            if (mails.Count > 0) context.Audit?.AddCount("MentionMail", mails.Count);
            foreach (var notifier in notifiers) context.Audit?.AddCount($"MentionNotifier:{notifier.Name}", notifier.Notifications.Count);
            StartSending(new SendJob(target.Mail?.MailInfraName ?? string.Empty, mails, MailDispatcher.CreateSource(request.ModuleName, request.RecordId),
                notifiers, context.UserId, context.DesignData, context.Logger));
            return response;
        }

        //裏で送り始める (待たない)。要求が重なれば、要求ごとの送信が並んで走る
        void StartSending(SendJob job)
        {
            var culture = CultureInfo.CurrentCulture;
            var uiCulture = CultureInfo.CurrentUICulture;
            Task task;
            //要求の文脈 (監査ログの AuditContext.Current など) は引き継がない。応答を返した後の送信を、済んだ要求の記録に書き足さない
            using (ExecutionContext.SuppressFlow())
            {
                task = Task.Run(() =>
                {
                    CultureInfo.CurrentCulture = culture;
                    CultureInfo.CurrentUICulture = uiCulture;
                    return SendAsync(job);
                });
            }
            lock (_sendingSync) _sending = _sending.IsCompleted ? task : Task.WhenAll(_sending, task);
        }

        //メールと、届け方ごとの通知を、互いを待たずに送る。届け方は 1 回の送信に分の単位で掛かることがある (外部のサービスの流量の制限の待ち)。
        //メールの遅れ・失敗で届け方を止めず、届け方の遅れ・失敗でメールとほかの届け方を止めない
        async Task SendAsync(SendJob job)
        {
            var tasks = job.Notifiers.Select(notifier => Task.Run(() => SendNotificationsAsync(notifier, job.Logger))).ToList();
            if (job.Mails.Count > 0) tasks.Add(SendMailsAsync(job));
            await Task.WhenAll(tasks);
        }

        //届け方 1 つの分を、1 人ずつ送る。1 人の失敗・例外で残りを止めない。Sent 以外と例外はログだけ (再送しない)。
        //時間切れは掛けない (待ち直しは届け方の中の仕事)。取り消しの合図も持たないので None を渡す。例外は外へ出さない (待つ人がいない)。
        //結果の Message はログにだけ出す (外部のサービスの失敗の文言には、宛先のアカウントなどが入ることがある。画面への応答・監査ログには入れない)
        static async Task SendNotificationsAsync(NotifierJob job, ILogger? logger)
        {
            foreach (var notification in job.Notifications)
            {
                try
                {
                    var result = await job.Notifier.SendAsync(notification, CancellationToken.None);
                    if (result == null)
                    {
                        LogError(logger, $"Mention notification by '{job.Name}' to user '{notification.RecipientUserId}' failed: the notifier returned no result.");
                    }
                    else if (result.Status != PersonalNotifyStatus.Sent)
                    {
                        LogError(logger, $"Mention notification by '{job.Name}' to user '{notification.RecipientUserId}' failed: {result.Status}: {result.Message}");
                    }
                }
                catch (Exception ex)
                {
                    LogError(logger, $"Mention notification by '{job.Name}' to user '{notification.RecipientUserId}' failed: {ex.Message}");
                }
            }
        }

        //メールを 1 通ずつ送る。1 通の失敗で残りを止めない。失敗はログだけ (再送しない)。例外は外へ出さない (待つ人がいない)
        async Task SendMailsAsync(SendJob job)
        {
            try
            {
                await using var scope = OpenScope(job);
                var dispatcher = scope == null
                    ? new MailDispatcher(_mail, _createSender)
                    //履歴はシステムの記録なので、操作ユーザーの書き込み権限に依存しない口で書く (画面のメールと同じ)
                    : MailApi.CreateDispatcher(_mail, _createSender, data => scope.ModuleDataIO.CreateSystemAccess().AddAsync(data), job.DesignData,
                        e => LogError(job.Logger, $"Mention notification mail history failed: {e}"));
                foreach (var mail in job.Mails)
                {
                    try
                    {
                        var result = await dispatcher.SendAsync(job.InfraName, mail, job.Source);
                        if (!result.IsSuccess) LogError(job.Logger, $"Mention notification mail failed: {result.Failures.FirstOrDefault()?.Error}");
                    }
                    catch (Exception ex)
                    {
                        LogError(job.Logger, $"Mention notification mail failed: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                LogError(job.Logger, $"Mention notification mail failed: {ex.Message}");
            }
        }

        //メールの送信履歴を書く先を開く。履歴を取らない・開けないときは null (履歴は書かずに、メールは送る)
        MentionMailScope? OpenScope(SendJob job)
        {
            if (string.IsNullOrEmpty(_mail.HistoryModuleName)) return null;
            if (_openScope == null)
            {
                if (Interlocked.Exchange(ref _historySkippedLogged, 1) == 0)
                {
                    LogError(job.Logger, "Mention notification mail history is not written because MentionApi was created without openScope.");
                }
                return null;
            }
            try
            {
                return _openScope(job.UserId);
            }
            catch (Exception ex)
            {
                LogError(job.Logger, $"Mention notification mail history failed: {ex.Message}");
                return null;
            }
        }

        //通知の設定が揃っている RichTextField か (揃っていないものは送らない。設計チェックが指摘する)。
        //共通の条件 = メンションを使う・候補の一覧・一覧が読むモジュール。その上で、通知メールの設定か、メール以外の届け方の設定のどちらかが揃っていること (片方だけでよい)
        static Target? FindTarget(DesignData designData, string moduleName, RichTextFieldDesign field)
        {
            if (!field.UsesMention) return null;
            var module = designData.Modules.Find(moduleName);
            if (module == null) return null;
            if (module.Fields.FirstOrDefault(e => e.Name == field.MentionListField) is not ListFieldDesign list) return null;
            var listModule = designData.Modules.Find(list.SearchCondition.ModuleName);
            if (listModule == null) return null;

            //通知メール: 文面の MailField と、メールアドレスの項目
            var mail = field.UsesMentionMail && !string.IsNullOrEmpty(field.MentionMailAddressField)
                ? module.Fields.FirstOrDefault(e => e.Name == field.MentionMailField) as MailFieldDesign
                : null;
            //メール以外の届け方: 名前と、宛先の項目 (一覧が読むモジュールの、値を持つフィールド。そうでない設定は使わない = 宛先の行の読み込みに混ぜない)
            var notifiers = field.ActiveMentionNotifiers
                .Where(e => listModule.Fields.FirstOrDefault(f => f.Name == e.AddressField) is ValueFieldDesignBase)
                .ToList();
            return mail == null && notifiers.Count == 0 ? null : new Target(module, field, listModule, mail, notifiers);
        }

        //メール以外の届け方ごとに、その届け方の宛先のある人への通知を作る。届け方の宛先が空の人は、その届け方では送らない (エラーにしない)。
        //届け方は、ホストの対応表から名前で引く。対応表が無い・知らない名前の届け方は送らない (ログに出す。メールとほかの届け方は送る)
        List<NotifierJob> BuildNotifierJobs(ExtrasApiContext context, Target target, MentionNotifyRequest request, string senderName, List<Person> recipients)
        {
            var jobs = new List<NotifierJob>();
            foreach (var setting in target.Notifiers)
            {
                var notifications = new List<PersonalNotification>();
                foreach (var person in recipients)
                {
                    var address = person.Address(setting.AddressField);
                    if (address.Length == 0) continue;
                    notifications.Add(new PersonalNotification
                    {
                        Kind = PersonalNotificationKinds.Mention,
                        RecipientAddress = address,
                        RecipientUserId = person.Id,
                        RecipientDisplayName = person.DisplayName,
                        SenderUserId = context.UserId,
                        SenderDisplayName = senderName,
                        ModuleName = request.ModuleName,
                        RecordId = request.RecordId,
                        FieldName = request.FieldName,
                    });
                }
                if (notifications.Count == 0) continue;
                var notifier = FindNotifier(context, setting.Name);
                if (notifier != null) jobs.Add(new NotifierJob(setting.Name, notifier, notifications));
            }
            return jobs;
        }

        //届け方を、ホストの対応表から名前で引く (無ければ null)
        IPersonalNotifier? FindNotifier(ExtrasApiContext context, string name)
        {
            if (_createNotifier == null)
            {
                if (Interlocked.Exchange(ref _notifierTableMissingLogged, 1) == 0)
                {
                    LogError(context, "Mention notification: notifiers are set in the design, but nothing is sent by them because MentionApi was created without createNotifier.");
                }
                return null;
            }
            try
            {
                var notifier = _createNotifier(name);
                if (notifier == null) LogError(context, $"Mention notification: the notifier '{name}' is not registered in the host. It was skipped.");
                return notifier;
            }
            catch (Exception ex)
            {
                LogError(context, $"Mention notification: the notifier '{name}' could not be created. It was skipped: {ex.Message}");
                return null;
            }
        }

        //呼んだ人がそのレコードを読めるか (呼んだ人の権限の一覧読みで、その Id の行が返るか)
        static async Task<bool> CanReadAsync(ModuleDataIO io, string moduleName, string id)
        {
            try
            {
                return (await io.GetListAsync(IdCondition(moduleName, [id], [SystemFieldNames.Id]), 0)).Items.Count > 0;
            }
            catch (Exception ex) when (IsConvertError(ex))
            {
                //Id の列の型に合わない値 (画面が送る値なので、書き換えられる)
                return false;
            }
        }

        //宛先を確かめる (メールと届け方で共通): 実在して、有効な人だけ (要求の Id の順)。保存した人の表示名も一緒に読む
        static async Task<(string SenderName, List<Person> Recipients)> ReadRecipientsAsync(ModuleDataIOSystemAccess access, ExtrasApiContext context, Target target, List<string> ids)
        {
            var active = await ReadActiveUserIdsAsync(access, context.DesignData, ids);
            //宛先の人と保存した人の行 (候補の一覧が読むモジュール = ユーザーの表。システムの権限で読むので、一覧の検索条件・読み取り条件は効かない)
            var people = await ReadPeopleAsync(access, target, ids.Append(context.UserId).Where(e => !string.IsNullOrEmpty(e)).Distinct().ToList());
            var senderName = people.TryGetValue(context.UserId, out var sender) ? sender.DisplayName : string.Empty;
            var recipients = new List<Person>();
            foreach (var id in ids)
            {
                if (active.Contains(id) && people.TryGetValue(id, out var person)) recipients.Add(person);
            }
            return (senderName, recipients);
        }

        //メールアドレスのある人へのメールを作る
        async Task<List<MailMessage>> BuildMailsAsync(ModuleDataIOSystemAccess access, ExtrasApiContext context, Target target, MailFieldDesign mail, ModuleData row, string senderName, List<Person> recipients)
        {
            var mails = new List<MailMessage>();
            var addressField = target.Field.MentionMailAddressField;
            if (!recipients.Any(e => e.Address(addressField).Length > 0)) return mails;

            //文面のひな型 (MailField と同じ規則: 値が入っていれば値、空なら変数のフィールドの値)。{変数} は保存したレコードで解決する (リンクパス可)
            var rows = new List<ModuleData> { row };
            var paths = MailTemplateEngine.GetVariableNames(mail.Subject, mail.Body)
                .Concat([mail.SubjectVariable, mail.BodyVariable, mail.ReplyToVariable])
                .Where(e => !string.IsNullOrEmpty(e) && !IsMentionVariable(e))
                .Select(e => MailVariableResolver.ParseToken(e).FieldPath)
                .Where(e => !string.IsNullOrEmpty(e))
                .Distinct().ToList();
            await MailLinkPathLoader.LoadAsync(access.GetListAsync, context.DesignData, target.Module, rows, paths);
            var subjectTemplate = ResolveMailText(row, mail.SubjectVariable, mail.Subject);
            var bodyTemplate = ResolveMailText(row, mail.BodyVariable, mail.Body);
            var names = MailTemplateEngine.GetVariableNames(subjectTemplate, bodyTemplate).Where(e => !IsMentionVariable(e)).ToList();
            var variables = MailVariableResolver.Resolve(target.Module, row, names, context.DesignData.Modules.Find);
            var replyTo = ResolveMailText(row, mail.ReplyToVariable, mail.ReplyTo);

            foreach (var person in recipients)
            {
                //メールアドレスが空の人には、メールは送らない
                var address = person.Address(addressField);
                if (address.Length == 0) continue;
                var subjectVariables = WithMentionVariables(variables, senderName, person.DisplayName, encode: false);
                var bodyVariables = WithMentionVariables(variables, senderName, person.DisplayName, encode: mail.IsBodyHtml);
                mails.Add(new MailMessage
                {
                    //宛先はメンションされた人だけ (MailField の宛先・Cc・Bcc は使わない)。差出人は送信インフラ設定のシステム送信者
                    To = { address },
                    Subject = MailTemplateEngine.Fill(subjectTemplate, subjectVariables),
                    Body = MailTemplateEngine.Fill(bodyTemplate, bodyVariables),
                    IsBodyHtml = mail.IsBodyHtml,
                    ReplyTo = replyTo,
                });
            }
            return mails;
        }

        static bool IsMentionVariable(string name)
            => name == MentionSenderVariable || name == MentionRecipientVariable;

        //保存した人・宛先の人の表示名の変数を足す (HTML の本文に入れるときはエスケープする。名前はユーザーが入力した値)
        static Dictionary<string, string> WithMentionVariables(Dictionary<string, string> variables, string senderName, string recipientName, bool encode)
            => new(variables)
            {
                [MentionSenderVariable] = encode ? WebUtility.HtmlEncode(senderName) : senderName,
                [MentionRecipientVariable] = encode ? WebUtility.HtmlEncode(recipientName) : recipientName,
            };

        //有効なユーザーの Id (ユーザーのモジュールに行があり、ログインアカウント契約の有効フラグが偽でない。論理削除の行は読めないので入らない)
        static async Task<HashSet<string>> ReadActiveUserIdsAsync(ModuleDataIOSystemAccess access, DesignData designData, List<string> ids)
        {
            var result = new HashSet<string>();
            var userModule = designData.Modules.Find(designData.AppSettings.CurrentUserModuleDesignName);
            if (userModule == null) return result;
            var isActive = userModule.Fields.OfType<LoginAccountContractFieldDesign>().FirstOrDefault()?.IsActive ?? string.Empty;
            var selectFields = new List<string> { SystemFieldNames.Id };
            if (!string.IsNullOrEmpty(isActive)) selectFields.Add(isActive);
            foreach (var row in await ReadByIdsAsync(access, userModule.Name, ids, selectFields))
            {
                if (!string.IsNullOrEmpty(isActive))
                {
                    var data = row.Fields.GetValueOrDefault(isActive);
                    if (!LoginAccountStore.IsActiveValue(data?.GetType().GetProperty("Value")?.GetValue(data))) continue;
                }
                result.Add(ModuleDataValues.GetId(row));
            }
            return result;
        }

        //Id → 人 (表示名と、宛先の項目の値 = メールアドレスと、届け方ごとの宛先)
        static async Task<Dictionary<string, Person>> ReadPeopleAsync(ModuleDataIOSystemAccess access, Target target, List<string> ids)
        {
            var field = target.Field;
            //宛先の項目: 通知メールを送るならメールアドレスの項目、届け方ごとの宛先の項目
            var addressFields = target.Notifiers.Select(e => e.AddressField)
                .Prepend(target.Mail == null ? string.Empty : field.MentionMailAddressField)
                .Where(e => !string.IsNullOrEmpty(e)).Distinct().ToList();
            var selectFields = new[] { SystemFieldNames.Id, field.MentionDisplayNameField, field.MentionDisplayNameSubField }.Concat(addressFields)
                .Where(e => !string.IsNullOrEmpty(e)).Distinct().ToList();
            var result = new Dictionary<string, Person>();
            foreach (var row in await ReadByIdsAsync(access, target.ListModule.Name, ids, selectFields))
            {
                var displayName = Text(row, field.MentionDisplayNameField);
                if (displayName.Length == 0) displayName = Text(row, field.MentionDisplayNameSubField);
                var id = ModuleDataValues.GetId(row);
                result[id] = new Person(id, displayName, addressFields.ToDictionary(e => e, e => Text(row, e).Trim()));
            }
            return result;
        }

        //Id で行を読む。Id は画面が送る値・本文の HTML に入っている値で、利用者が書き換えられるので、Id の列の型に合わない値 (整数の Id に "abc" など) が混ざることがある。
        //本体は SQL を組むときに値を列の型へ変換し、合わない値では例外を出す (DB に問い合わせる前)。そのときは 1 つずつ読んで、合わない値だけ飛ばす
        static async Task<List<ModuleData>> ReadByIdsAsync(ModuleDataIOSystemAccess access, string moduleName, List<string> ids, List<string> selectFields)
        {
            var rows = new List<ModuleData>();
            foreach (var chunk in ids.Chunk(IdChunkSize))
            {
                try
                {
                    rows.AddRange(await ReadByIdsCoreAsync(access, moduleName, chunk, selectFields));
                }
                catch (Exception ex) when (IsConvertError(ex))
                {
                    foreach (var id in chunk)
                    {
                        try
                        {
                            rows.AddRange(await ReadByIdsCoreAsync(access, moduleName, [id], selectFields));
                        }
                        catch (Exception one) when (IsConvertError(one)) { }
                    }
                }
            }
            return rows;
        }

        static bool IsConvertError(Exception ex) => ex is FormatException or OverflowException or InvalidCastException;

        static async Task<List<ModuleData>> ReadByIdsCoreAsync(ModuleDataIOSystemAccess access, string moduleName, string[] ids, List<string> selectFields)
        {
            var rows = new List<ModuleData>();
            var condition = IdCondition(moduleName, ids, selectFields);
            for (var pageIndex = 0; ; pageIndex++)
            {
                var page = await access.GetListAsync(condition, pageIndex);
                rows.AddRange(page.Items);
                if (pageIndex + 1 >= page.PageCount || page.Items.Count == 0) break;
            }
            return rows;
        }

        //Id がどれかに一致する行
        static SearchCondition IdCondition(string moduleName, string[] ids, List<string> selectFields) => new()
        {
            ModuleName = moduleName,
            LimitCount = null,
            Condition = new MultiMatchCondition
            {
                IsOrMatch = true,
                Children = ids.Select(id => (MatchConditionBase)new FieldValueMatchCondition
                {
                    SearchTargetVariable = $"{SystemFieldNames.Id}.Value",
                    Comparison = MatchComparison.Equal,
                    Value = MultiTypeValue.Create(id),
                }).ToList(),
            },
            SelectFields = selectFields,
        };

        static string Text(ModuleData row, string fieldName)
            => string.IsNullOrEmpty(fieldName) ? string.Empty : MailVariableResolver.GetValueText(row, fieldName);

        //値優先: 値が入っていればそれを使い、空なら変数を解決する (MailField と同じ規則)
        static string ResolveMailText(ModuleData data, string variable, string literal)
            => !string.IsNullOrEmpty(literal) ? literal
                : string.IsNullOrEmpty(variable) ? string.Empty
                : MailVariableResolver.GetValueText(data, variable);

        static void LogError(ExtrasApiContext context, string message)
            => LogError(context.Logger, message);

        static void LogError(ILogger? logger, string message)
            => logger?.LogError("{Error}", message);
    }
}
