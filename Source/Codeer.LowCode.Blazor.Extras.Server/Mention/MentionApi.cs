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
    /// 共通の API で受けるメンションの通知 (RichTextField のメンションの通知メール)。
    /// 保存とは別の要求で、保存が成功した後に画面の RichTextField が送る (増えた人を決めるのは画面)。保存そのものには関わらない。
    /// 要求の値はどれも画面が送る値なので、確かめてから送る:
    /// <list type="bullet">
    /// <item>フィールド: 通知メールを設定した RichTextField (MentionMailField) で、呼んだ人が書けること</item>
    /// <item>レコード: 呼んだ人が読めること</item>
    /// <item>本文: 増えた人の Id が、DB にある今の本文に入っていること (確定していない保存・巻き戻った保存の Id は本文に無いので送られない)。
    /// 「全員」の宛先は、今の本文に「全員」が入っているときだけ使う</item>
    /// <item>宛先: 実在・有効・自分自身は除く・アドレスあり・1 回の要求の上限</item>
    /// </list>
    /// 「新しく増えたか」は確かめられない (要求が届く時点では、保存の前の本文はもう無い)。書ける人が要求を出し直せば、本文にいる人へもう一度送れる。
    /// 文面は MailField をひな型に、保存したレコードで {変数} を解決して作る (システムの権限で読む。呼んだ人の権限で文面が変わらない)。
    /// 要求の中で行うのは、確かめることとメールを作ることまで。送るのは応答を返した後 (裏)。応答は送り終えるのを待たない。
    /// 送信待ちの表は持たず、再送もしない (プロセスが止まれば、送り終えていない分は送られない)。1 通の失敗で残りを止めない (失敗はログとメールの送信履歴)。
    /// </summary>
    public sealed class MentionApi : IExtrasApiHandler
    {
        /// <summary>1 回の要求で宛先にする人数の上限 (書き換えた Id で大量のメールを送らせないため)。超えた分は送らずにログに出す。</summary>
        public const int MaxMailsPerRequest = 500;

        //宛先の行を引くときに 1 回の問い合わせに入れる Id の数
        const int IdChunkSize = 100;

        //通知メールの文面に使える、保存した人の表示名の変数
        const string MentionSenderVariable = "MentionSender";

        //通知メールの文面に使える、宛先の人の表示名の変数
        const string MentionRecipientVariable = "MentionRecipient";

        //通知メールを設定した RichTextField (文面の MailField・候補の一覧が読むモジュール)
        sealed record Target(ModuleDesign Module, RichTextFieldDesign Field, MailFieldDesign Mail, ModuleDesign ListModule);

        //宛先の人 (アドレスが空の人も入る。表示名が空ならサブ表示名)
        sealed record Person(string Address, string DisplayName);

        //1 回の要求で出来上がったメール (応答を返した後に裏で送る)。要求の ModuleDataIO・DB の接続・監査の記録は持たない (応答の後は使えない)
        sealed record SendJob(string InfraName, List<MailMessage> Mails, MailHistorySource? Source, string UserId, DesignData DesignData, ILogger? Logger);

        readonly MailConfig _mail;
        readonly Func<string, IMailSender?> _createSender;
        readonly Func<string, MentionMailScope>? _openScope;
        readonly object _sendingSync = new();
        Task _sending = Task.CompletedTask;
        int _historySkippedLogged;

        /// <param name="mail">appsettings の Mail (通知メールの送信元と履歴モジュール)。</param>
        /// <param name="createSender">送信先の呼び名 → 送信インフラ (テンプレの MailSenderTable.Create)。</param>
        /// <param name="openScope">
        /// 裏で送る間に使う ModuleDataIO を開く (引数は通知の要求を出した人のユーザー Id)。メールの送信履歴 (Mail.HistoryModuleName) を書くのに使う。
        /// メールは応答を返した後に送るので、要求の ModuleDataIO はもう使えない。履歴を取らない (HistoryModuleName が空) なら呼ばない。
        /// null なら送信履歴は書かない (メールは送る。履歴を取る設定なのに null なら、ログに 1 回出す)。
        /// </param>
        public MentionApi(MailConfig mail, Func<string, IMailSender?> createSender, Func<string, MentionMailScope>? openScope = null)
        {
            ArgumentNullException.ThrowIfNull(mail);
            ArgumentNullException.ThrowIfNull(createSender);
            _mail = mail;
            _createSender = createSender;
            _openScope = openScope;
        }

        /// <summary>裏で送っている処理 (テスト用。送っていなければ完了済み)。</summary>
        internal Task Sending
        {
            get { lock (_sendingSync) return _sending; }
        }

        public string Feature => MentionApiNames.Feature;

        public AuditCategory GetAuditCategory(string action) => action switch
        {
            //メールを外へ出す (メール送信の Mail.Send と同じ分類)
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
            context.Audit?.AddTarget(request.ModuleName, request.RecordId, $"MentionMail:{request.FieldName}");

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

            var mails = await BuildMailsAsync(access, context, target, request.RecordId, row, ids);
            if (mails.Count == 0) return response;

            //送るのは応答を返した後 (裏)。ここでは受け付けた数を返す
            response.AcceptedCount = mails.Count;
            //監査ログ: 通知メールを何通送ろうとしたか (宛先は残さない。送れたかは、ログとメールの送信履歴)
            context.Audit?.AddCount("MentionMail", mails.Count);
            StartSending(new SendJob(target.Mail.MailInfraName, mails, MailDispatcher.CreateSource(request.ModuleName, request.RecordId),
                context.UserId, context.DesignData, context.Logger));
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

        //1 通ずつ送る。1 通の失敗で残りを止めない。失敗はログだけ (再送しない)。例外は外へ出さない (待つ人がいない)
        async Task SendAsync(SendJob job)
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

        //通知メールの設定が揃っている RichTextField か (揃っていないものは送らない。設計チェックが指摘する)
        static Target? FindTarget(DesignData designData, string moduleName, RichTextFieldDesign field)
        {
            if (!field.UsesMentionMail || string.IsNullOrEmpty(field.MentionMailAddressField)) return null;
            var module = designData.Modules.Find(moduleName);
            if (module == null) return null;
            if (module.Fields.FirstOrDefault(e => e.Name == field.MentionMailField) is not MailFieldDesign mail) return null;
            if (module.Fields.FirstOrDefault(e => e.Name == field.MentionListField) is not ListFieldDesign list) return null;
            var listModule = designData.Modules.Find(list.SearchCondition.ModuleName);
            return listModule == null ? null : new Target(module, field, mail, listModule);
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

        //宛先を確かめて、メールを作る
        async Task<List<MailMessage>> BuildMailsAsync(ModuleDataIOSystemAccess access, ExtrasApiContext context, Target target, string recordId, ModuleData row, List<string> ids)
        {
            var mails = new List<MailMessage>();
            var mail = target.Mail;
            var active = await ReadActiveUserIdsAsync(access, context.DesignData, ids);
            //宛先の人と保存した人の行 (候補の一覧が読むモジュール = ユーザーの表。システムの権限で読むので、一覧の検索条件・読み取り条件は効かない)
            var people = await ReadPeopleAsync(access, target, ids.Append(context.UserId).Where(e => !string.IsNullOrEmpty(e)).Distinct().ToList());
            var senderName = people.TryGetValue(context.UserId, out var sender) ? sender.DisplayName : string.Empty;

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

            foreach (var id in ids)
            {
                //実在しない・有効でない・アドレスが空の人には送らない
                if (!active.Contains(id) || !people.TryGetValue(id, out var person) || string.IsNullOrEmpty(person.Address)) continue;
                var subjectVariables = WithMentionVariables(variables, senderName, person.DisplayName, encode: false);
                var bodyVariables = WithMentionVariables(variables, senderName, person.DisplayName, encode: mail.IsBodyHtml);
                mails.Add(new MailMessage
                {
                    //宛先はメンションされた人だけ (MailField の宛先・Cc・Bcc は使わない)。差出人は送信インフラ設定のシステム送信者
                    To = { person.Address },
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

        //Id → 人 (アドレスと表示名)
        static async Task<Dictionary<string, Person>> ReadPeopleAsync(ModuleDataIOSystemAccess access, Target target, List<string> ids)
        {
            var field = target.Field;
            var selectFields = new[] { SystemFieldNames.Id, field.MentionMailAddressField, field.MentionDisplayNameField, field.MentionDisplayNameSubField }
                .Where(e => !string.IsNullOrEmpty(e)).Distinct().ToList();
            var result = new Dictionary<string, Person>();
            foreach (var row in await ReadByIdsAsync(access, target.ListModule.Name, ids, selectFields))
            {
                var displayName = Text(row, field.MentionDisplayNameField);
                if (displayName.Length == 0) displayName = Text(row, field.MentionDisplayNameSubField);
                result[ModuleDataValues.GetId(row)] = new Person(Text(row, field.MentionMailAddressField).Trim(), displayName);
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
