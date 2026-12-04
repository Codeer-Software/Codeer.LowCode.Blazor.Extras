using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Data;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Mail;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.Mail;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.Utils;
using System.Net;

namespace Codeer.LowCode.Blazor.Extras.Server.Mention
{
    /// <summary>
    /// RichTextField のメンションの通知メール (ホストの ModuleDataIO に登録するインターセプタ)。
    /// <list type="bullet">
    /// <item>保存: 通知メールを設定した RichTextField (MentionMailField) の本文を保存の前後で比べ、新しく増えたメンションの人を宛先にする
    /// (追加した行は本文の全員。「全員」は、新しく入ったときだけ画面が送った候補の Id)。宛先は確かめる (実在・有効・自分自身は除く・アドレスあり・1 回の保存の上限)。
    /// 文面は MailField をひな型に、保存したレコードで {変数} を解決して作る。ここでは送らず、出来上がったメールを控えるだけ</item>
    /// <item>確定の後: ホストが DB の接続の確定の後に <see cref="OnCommitted"/> を呼ぶと、控えたメールを裏で送る (保存の応答は待たせない)。
    /// 取り消しでは <see cref="OnRolledBack"/> で捨てる (巻き戻った保存のメールは送らない)。送信待ちの表は持たないので、送る前にサーバーが止まると送られない。再送もしない</item>
    /// </list>
    /// インターセプタの next() が戻った時点では保存は確定していない (確定するのは本体で、インターセプタが全部戻った後) ので、送るのは確定の通知を受けてから。
    /// メールの失敗は保存を失敗させない (ログだけ)。宛先を確かめる・文面を作るための読み出しの失敗は保存の失敗 (同じトランザクションの DB の失敗は握れない)。
    /// 一括 INSERT の行は通知しない。送信に載っていない更新 (ほかの拡張の内部書き込み) も、保存の前の本文を読んでいないので通知しない。
    /// 読み出しの後処理・条件の前処理には関わらない (素通し)。ModuleDataIO ごと (要求ごと) に 1 つ作る。
    /// </summary>
    public sealed class MentionNotifier : IModuleDataIOInterceptor
    {
        /// <summary>1 回の保存で送る通知メールの上限 (書き換えた HTML や Id で大量のメールを送らせないため)。超えた分は送らずにログに出す。</summary>
        public const int MaxMailsPerSubmit = 500;

        //宛先の行を引くときに 1 回の問い合わせに入れる Id の数
        const int IdChunkSize = 100;

        //通知メールを設定した RichTextField 1 つ (文面の MailField・候補の一覧が読むモジュール)
        sealed record Target(ModuleDesign Module, RichTextFieldDesign Field, MailFieldDesign Mail, ModuleDesign ListModule);

        //宛先の人 (アドレスが空の人も入る。表示名が空ならサブ表示名)
        sealed record Person(string Address, string DisplayName);

        //出来上がったメール (確定の後に送る)
        sealed record PendingMail(string InfraName, MailMessage Message, MailHistorySource? Source);

        //通知する 1 件 (レコードの 1 つの RichTextField と、増えたメンションの人)
        sealed record Request(Target Target, string RecordId, ModuleData Row, List<string> Ids);

        readonly DesignData _designData;
        readonly MailConfig _mail;
        readonly Func<string, IMailSender?> _createSender;
        readonly Func<string, Task<MentionMailScope>>? _openScope;
        readonly Action<string>? _logError;
        readonly Dictionary<string, List<Target>> _targets;
        readonly List<PendingMail> _pending = new();
        string _userId = string.Empty;

        /// <param name="designData">デザイン。</param>
        /// <param name="mail">appsettings の Mail。</param>
        /// <param name="createSender">送信先の呼び名 → 送信インフラ (テンプレの MailSenderTable.Create)。</param>
        /// <param name="openScope">
        /// 裏で送る間に使う ModuleDataIO を開く (引数は保存した人のユーザー Id)。メールの送信履歴 (Mail.HistoryModuleName) を書くのに使う。
        /// null なら送信履歴は書かない (メールは送る)。
        /// </param>
        /// <param name="logError">送れなかった・上限を超えた、などの記録先。</param>
        public MentionNotifier(DesignData designData, MailConfig mail, Func<string, IMailSender?> createSender,
            Func<string, Task<MentionMailScope>>? openScope = null, Action<string>? logError = null)
        {
            ArgumentNullException.ThrowIfNull(designData);
            ArgumentNullException.ThrowIfNull(mail);
            ArgumentNullException.ThrowIfNull(createSender);
            _designData = designData;
            _mail = mail;
            _createSender = createSender;
            _openScope = openScope;
            _logError = logError;
            _targets = FindTargets(designData);
        }

        /// <summary>裏で送っている処理 (テスト用。送っていなければ完了済み)。</summary>
        internal Task Sending { get; private set; } = Task.CompletedTask;

        /// <summary>控えているメールの数 (テスト用)。</summary>
        internal int PendingCount
        {
            get { lock (_pending) return _pending.Count; }
        }

        /// <summary>
        /// 保存が確定した。控えたメールを裏で送る (待たない)。ホストが DB の接続の確定 (DbAccessor.CommitAsync) の後に呼ぶ。
        /// 確定は 1 回とは限らない (Job スクリプトは何度でも確定できる) ので、呼ばれるたびに、そこまでに控えた分を送って空にする。控えが無ければ何もしない。
        /// </summary>
        public void OnCommitted()
        {
            List<PendingMail> mails;
            lock (_pending)
            {
                if (_pending.Count == 0) return;
                mails = _pending.ToList();
                _pending.Clear();
            }
            var userId = _userId;
            var previous = Sending;
            //要求の文脈 (監査ログなど) は引き継がない。応答を返した後の送信を、済んだ要求の記録に書き足さない
            using (ExecutionContext.SuppressFlow())
            {
                Sending = Task.Run(async () =>
                {
                    await previous;
                    await SendAsync(mails, userId);
                });
            }
        }

        /// <summary>保存を取り消した。控えたメールを捨てる。ホストが DB の接続の取り消し・破棄で呼ぶ (確定の後に呼んでも、控えは空なので何もしない)。</summary>
        public void OnRolledBack()
        {
            lock (_pending) _pending.Clear();
        }

        public async Task<List<ModuleSubmitResult>> SubmitAsync(ModuleDataIO io, SubmitContext context, List<ModuleSubmitData> transactionData, Func<Task<List<ModuleSubmitResult>>> next)
        {
            if (_targets.Count == 0) return await next();

            var access = io.CreateSystemAccess();
            //更新する行の、保存の前の本文 (増えたメンションを出すのに要る)。通知メールを設定した RichTextField を送ってきた行だけ読む
            var before = new Dictionary<(string Module, string Id, string Field), string>();
            try
            {
                foreach (var data in transactionData.SelectMany(e => e.Update))
                {
                    if (!_targets.TryGetValue(data.Name, out var targets)) continue;
                    var touched = targets.Where(e => data.Fields.ContainsKey(e.Field.Name)).ToList();
                    var id = ModuleDataValues.GetId(data);
                    if (touched.Count == 0 || string.IsNullOrEmpty(id) || IdFieldData.IsTemporaryId(id)) continue;
                    var row = await access.GetWithOwnedRecordsAsync(data.Name, id, _ => false);
                    if (row == null) continue;
                    foreach (var target in touched) before[(data.Name, id, target.Field.Name)] = Html(row, target.Field.Name);
                }
            }
            catch (Exception ex) when (ex is not LowCodeAccessDeniedException)
            {
                return Fail(transactionData, ex);
            }
            var allRecipients = transactionData.SelectMany(e => e.ExtendedData.OfType<MentionAllRecipientsData>()).ToList();

            var results = await next();
            if (results.Count != transactionData.Count || results.Any(r => !string.IsNullOrEmpty(r.ExceptionMessage))) return results;

            try
            {
                var requests = await CollectRequestsAsync(io, access, context.ChangedRecords, before, allRecipients, results);
                if (requests.Count == 0) return results;
                var mails = await BuildMailsAsync(access, requests);
                if (mails.Count == 0) return results;
                lock (_pending) _pending.AddRange(mails);
                //監査ログ: 通知メールを何通送ることにしたか (宛先は残さない)。送るのは応答の後なので、成否はここには載らない
                AuditLog.AuditContext.Current?.AddCount("MentionMail", mails.Count);
            }
            catch (Exception ex) when (ex is not LowCodeAccessDeniedException)
            {
                return Fail(transactionData, ex);
            }
            return results;
        }

        public Task GetListAsync(ModuleDataIO io, SearchCondition condition, Paging<ModuleData> result) => Task.CompletedTask;

        //宛先を確かめる・文面を作るための読み出しの失敗は、結果の ExceptionMessage で返す (本体がロールバックする)。
        //同じトランザクションの DB の失敗は握れない (PostgreSQL は以後の文が全部失敗し、握ると保存が黙って消える)
        List<ModuleSubmitResult> Fail(List<ModuleSubmitData> transactionData, Exception ex)
        {
            _logError?.Invoke($"Mention notification failed: {ex}");
            return transactionData.Select(e => new ModuleSubmitResult { SourceId = e.Id, DestinationId = e.Id, ExceptionMessage = ex.Message, Exception = ex }).ToList();
        }

        //通知メールを設定した RichTextField を、モジュール名ごとに並べる (設定が揃っていないものは対象にしない。設計チェックが指摘する)
        static Dictionary<string, List<Target>> FindTargets(DesignData designData)
        {
            var result = new Dictionary<string, List<Target>>();
            foreach (var module in designData.Modules.ToList())
            {
                foreach (var field in module.Fields.OfType<RichTextFieldDesign>().Where(e => e.UsesMentionMail))
                {
                    if (module.Fields.FirstOrDefault(e => e.Name == field.MentionMailField) is not MailFieldDesign mail) continue;
                    if (module.Fields.FirstOrDefault(e => e.Name == field.MentionListField) is not ListFieldDesign list) continue;
                    var listModule = designData.Modules.Find(list.SearchCondition.ModuleName);
                    if (listModule == null || string.IsNullOrEmpty(field.MentionMailAddressField)) continue;
                    if (!result.TryGetValue(module.Name, out var targets)) result[module.Name] = targets = new List<Target>();
                    targets.Add(new Target(module, field, mail, listModule));
                }
            }
            return result;
        }

        //本体が記録した「この保存で変更したレコード」から、通知する (レコード・フィールド・増えた人) を出す
        async Task<List<Request>> CollectRequestsAsync(ModuleDataIO io, ModuleDataIOSystemAccess access, IReadOnlyList<ChangedRecord> changedRecords,
            Dictionary<(string Module, string Id, string Field), string> before, List<MentionAllRecipientsData> allRecipients, List<ModuleSubmitResult> results)
        {
            var requests = new List<Request>();
            if (!changedRecords.Any(e => _targets.ContainsKey(e.ModuleName))) return requests;

            //保存した人 (自分自身には送らない・裏で送るときの ModuleDataIO のユーザー)。Job スクリプトでは実行ユーザー
            var currentUser = await io.AuthorizationChecker.GetCurrentUserAsync();
            _userId = currentUser == null ? string.Empty : ModuleDataValues.GetId(currentUser);

            //「全員」の宛先のレコードの Id は、未保存のレコードでは仮 Id。保存の結果で採番後の Id に読み替える
            var temporaryIds = results.SelectMany(e => e.TemporaryIdMap).GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First().Value);
            string RealId(string id) => temporaryIds.TryGetValue(id, out var real) ? real : id;

            var done = new HashSet<(string Module, string Id, string Field)>();
            foreach (var changed in changedRecords)
            {
                if (changed.Kind != ChangedRecordKind.Add && changed.Kind != ChangedRecordKind.Update) continue;
                //一括 INSERT の行は通知しない (DB が採番した行は Id も分からない)
                if (changed.IsBulkInsert || string.IsNullOrEmpty(changed.Id)) continue;
                if (!_targets.TryGetValue(changed.ModuleName, out var targets)) continue;

                ModuleData? row = null;
                foreach (var target in targets.Where(e => changed.FieldNames.Contains(e.Field.Name)))
                {
                    var key = (changed.ModuleName, changed.Id, target.Field.Name);
                    var beforeHtml = string.Empty;
                    //更新は保存の前の本文と比べる。読んでいない更新 (送信に載っていない内部書き込み・Id を変えた更新) は比べられないので通知しない
                    if (changed.Kind == ChangedRecordKind.Update && !before.TryGetValue(key, out beforeHtml!)) continue;
                    if (!done.Add(key)) continue;

                    row ??= await access.GetWithOwnedRecordsAsync(changed.ModuleName, changed.Id, _ => false);
                    if (row == null) break;
                    var afterHtml = Html(row, target.Field.Name);

                    var ids = MentionHtml.GetMentionedIds(afterHtml).Except(MentionHtml.GetMentionedIds(beforeHtml)).ToList();
                    //「全員」は新しく入ったときだけ。宛先は画面が送った候補の Id (入っていない保存に Id が付いていても使わない)
                    if (MentionHtml.MentionsAll(afterHtml) && !MentionHtml.MentionsAll(beforeHtml))
                    {
                        foreach (var id in allRecipients
                                     .Where(e => e.ModuleName == changed.ModuleName && e.FieldName == target.Field.Name && RealId(e.RecordId) == changed.Id)
                                     .SelectMany(e => e.Ids))
                        {
                            if (!string.IsNullOrEmpty(id) && !ids.Contains(id)) ids.Add(id);
                        }
                    }
                    ids.Remove(_userId);
                    if (ids.Count > 0) requests.Add(new Request(target, changed.Id, row, ids));
                }
            }
            return requests;
        }

        //宛先を確かめて、メールを作る (送らない)
        async Task<List<PendingMail>> BuildMailsAsync(ModuleDataIOSystemAccess access, List<Request> requests)
        {
            var mails = new List<PendingMail>();
            var skipped = 0;
            var active = await ReadActiveUserIdsAsync(access, requests.SelectMany(e => e.Ids).Distinct().ToList());
            foreach (var request in requests)
            {
                var target = request.Target;
                var mail = target.Mail;
                //宛先の人と保存した人の行 (候補の一覧が読むモジュール = ユーザーの表。システムの権限で読むので、一覧の検索条件・読み取り条件は効かない)
                var people = await ReadPeopleAsync(access, target, request.Ids.Append(_userId).Where(e => !string.IsNullOrEmpty(e)).Distinct().ToList());
                var senderName = people.TryGetValue(_userId, out var sender) ? sender.DisplayName : string.Empty;

                //文面のひな型 (MailField と同じ規則: 値が入っていれば値、空なら変数のフィールドの値)。{変数} は保存したレコードで解決する (リンクパス可)
                var rows = new List<ModuleData> { request.Row };
                var paths = MailTemplateEngine.GetVariableNames(mail.Subject, mail.Body)
                    .Concat([mail.SubjectVariable, mail.BodyVariable, mail.ReplyToVariable])
                    .Where(e => !string.IsNullOrEmpty(e) && !IsMentionVariable(e))
                    .Select(e => MailVariableResolver.ParseToken(e).FieldPath)
                    .Where(e => !string.IsNullOrEmpty(e))
                    .Distinct().ToList();
                await MailLinkPathLoader.LoadAsync(access.GetListAsync, _designData, target.Module, rows, paths);
                var subjectTemplate = ResolveMailText(request.Row, mail.SubjectVariable, mail.Subject);
                var bodyTemplate = ResolveMailText(request.Row, mail.BodyVariable, mail.Body);
                var names = MailTemplateEngine.GetVariableNames(subjectTemplate, bodyTemplate).Where(e => !IsMentionVariable(e)).ToList();
                var variables = MailVariableResolver.Resolve(target.Module, request.Row, names, _designData.Modules.Find);
                var replyTo = ResolveMailText(request.Row, mail.ReplyToVariable, mail.ReplyTo);

                foreach (var id in request.Ids)
                {
                    //実在しない・有効でない・アドレスが空の人には送らない
                    if (!active.Contains(id) || !people.TryGetValue(id, out var person) || string.IsNullOrEmpty(person.Address)) continue;
                    if (mails.Count >= MaxMailsPerSubmit)
                    {
                        skipped++;
                        continue;
                    }
                    var subjectVariables = WithMentionVariables(variables, senderName, person.DisplayName, encode: false);
                    var bodyVariables = WithMentionVariables(variables, senderName, person.DisplayName, encode: mail.IsBodyHtml);
                    mails.Add(new PendingMail(mail.MailInfraName, new MailMessage
                    {
                        //宛先はメンションされた人だけ (MailField の宛先・Cc・Bcc は使わない)。差出人は送信インフラ設定のシステム送信者
                        To = { person.Address },
                        Subject = MailTemplateEngine.Fill(subjectTemplate, subjectVariables),
                        Body = MailTemplateEngine.Fill(bodyTemplate, bodyVariables),
                        IsBodyHtml = mail.IsBodyHtml,
                        ReplyTo = replyTo,
                    }, MailDispatcher.CreateSource(target.Module.Name, request.RecordId)));
                }
            }
            if (skipped > 0)
                _logError?.Invoke($"Mention notification: {skipped} mails were not sent because one save can send up to {MaxMailsPerSubmit} mails.");
            return mails;
        }

        static bool IsMentionVariable(string name)
            => name == RichTextFieldDesign.MentionSenderVariable || name == RichTextFieldDesign.MentionRecipientVariable;

        //保存した人・宛先の人の表示名の変数を足す (HTML の本文に入れるときはエスケープする。名前はユーザーが入力した値)
        static Dictionary<string, string> WithMentionVariables(Dictionary<string, string> variables, string senderName, string recipientName, bool encode)
            => new(variables)
            {
                [RichTextFieldDesign.MentionSenderVariable] = encode ? WebUtility.HtmlEncode(senderName) : senderName,
                [RichTextFieldDesign.MentionRecipientVariable] = encode ? WebUtility.HtmlEncode(recipientName) : recipientName,
            };

        //有効なユーザーの Id (ユーザーのモジュールに行があり、ログインアカウント契約の有効フラグが偽でない。論理削除の行は読めないので入らない)
        async Task<HashSet<string>> ReadActiveUserIdsAsync(ModuleDataIOSystemAccess access, List<string> ids)
        {
            var result = new HashSet<string>();
            var userModule = _designData.Modules.Find(_designData.AppSettings.CurrentUserModuleDesignName);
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
        async Task<Dictionary<string, Person>> ReadPeopleAsync(ModuleDataIOSystemAccess access, Target target, List<string> ids)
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

        //Id で行を読む。本文の HTML に入っている Id は利用者が書き換えられるので、Id の列の型に合わない値 (整数の Id に "abc" など) が混ざることがある。
        //本体は SQL を組むときに値を列の型へ変換し、合わない値では例外を出す (DB に問い合わせる前)。そのときは 1 つずつ読んで、合わない値だけ飛ばす (保存を失敗させない)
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
            var condition = new SearchCondition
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
            for (var pageIndex = 0; ; pageIndex++)
            {
                var page = await access.GetListAsync(condition, pageIndex);
                rows.AddRange(page.Items);
                if (pageIndex + 1 >= page.PageCount || page.Items.Count == 0) break;
            }
            return rows;
        }

        //本文の HTML
        static string Html(ModuleData row, string fieldName)
            => (row.Fields.GetValueOrDefault(fieldName) as RichTextFieldData)?.Value ?? string.Empty;

        static string Text(ModuleData row, string fieldName)
            => string.IsNullOrEmpty(fieldName) ? string.Empty : MailVariableResolver.GetValueText(row, fieldName);

        //値優先: 値が入っていればそれを使い、空なら変数を解決する (MailField と同じ規則)
        static string ResolveMailText(ModuleData data, string variable, string literal)
            => !string.IsNullOrEmpty(literal) ? literal
                : string.IsNullOrEmpty(variable) ? string.Empty
                : MailVariableResolver.GetValueText(data, variable);

        //確定の後に裏で送る。1 通の失敗で残りを止めない。失敗はログだけ (再送しない)
        async Task SendAsync(List<PendingMail> mails, string userId)
        {
            try
            {
                await using var scope = _openScope == null ? null : await _openScope(userId);
                void LogHistoryError(string e) => _logError?.Invoke($"Mention notification mail history failed: {e}");
                var dispatcher = scope == null
                    ? new MailDispatcher(_mail, _createSender)
                    //履歴はシステムの記録なので、操作ユーザーの書き込み権限に依存しない口で書く (画面のメールと同じ)
                    : MailApi.CreateDispatcher(_mail, _createSender, data => scope.ModuleDataIO.CreateSystemAccess().AddAsync(data), _designData, LogHistoryError);
                foreach (var mail in mails)
                {
                    try
                    {
                        var result = await dispatcher.SendAsync(mail.InfraName, mail.Message, mail.Source);
                        if (!result.IsSuccess) _logError?.Invoke($"Mention notification mail failed: {result.Failures.FirstOrDefault()?.Error}");
                    }
                    catch (Exception ex)
                    {
                        _logError?.Invoke($"Mention notification mail failed: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                _logError?.Invoke($"Mention notification mail failed: {ex.Message}");
            }
        }
    }
}
