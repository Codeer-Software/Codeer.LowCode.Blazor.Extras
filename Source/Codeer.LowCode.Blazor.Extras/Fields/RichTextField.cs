using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataLogic;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Api;
using Codeer.LowCode.Blazor.Extras.Data;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Mention;
using Codeer.LowCode.Blazor.Extras.Services;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.RequestInterfaces;
using Codeer.LowCode.Blazor.Script;
using Microsoft.Extensions.DependencyInjection;

namespace Codeer.LowCode.Blazor.Extras.Fields
{
    public class RichTextField(RichTextFieldDesign design)
        : ValueFieldBase<RichTextFieldDesign, RichTextFieldData, string>(design)
    {
        /// <summary>候補に出す数。</summary>
        internal const int MentionCandidateLimit = 10;

        /// <summary>打った文字の長さの上限 (画面の richtext-interop.js の MAX_MENTION_QUERY と同じ)。超えたら候補なし。</summary>
        internal const int MaxMentionTextLength = 50;

        //候補を前回読んだときの一覧の検索条件 (編集中のレコードの値・CurrentUser.〜 を入れたもの)。変わっていれば読み直す
        string? _mentionCondition;
        //読んだ候補 (一覧の並びのまま。絞り込む前の全員)。一覧フィールドには読ませず、ここに持つ (行ごとの Module は作らない)
        List<MentionCandidate> _mentionPeople = new();
        //候補を読んでいる最中の処理 (読んでいる間に来た問い合わせは、これが終わるのを待つ)
        Task? _mentionLoading;
        //読んでも行が無かった・読み込みが例外になったときの検索条件。同じ条件のままなら打つたびには読み直さず、@ を打ち直したとき (打った文字が空) にだけ読み直す。
        //行が無いときも含めるのは、Web のホストでは通信の失敗が例外にならず空の結果で返るため (失敗と「該当者なし」を見分けられない)
        string? _mentionFailedCondition;

        /// <summary>今の値に入っているメンションの人の Id (重複を除き、本文の順)。</summary>
        public string[] MentionedIds => MentionHtml.GetMentionedIds(Value);

        /// <summary>今の値に「全員」のメンションが入っているか。</summary>
        public bool MentionsAll => MentionHtml.MentionsAll(Value);

        //保存で増えたメンションの控え (保存の要求を作るときに取り、保存が成功したら通知の要求にして送る)
        sealed record MentionChange(string RecordId, bool IsNewRecord, List<string> Ids, List<string> AllIds);
        MentionChange? _mentionChange;
        //控えを取った処理の流れ (保存の要求を作った処理と、その中で待った処理) の印。その流れの中でだけ、取った控えが見える。
        //通常の保存は「保存の要求を作る → 保存 → 読み直し」が 1 つの流れなので、成功の後の読み直しでは見える。
        //保存が失敗した後の読み直し・保存せずに保存の要求だけ作った後の読み直しは別の流れで、見えない
        readonly AsyncLocal<MentionChange?> _mentionSubmitFlow = new();

        /// <summary>通知の要求を送っている処理 (テスト用。送っていなければ完了済み)。画面は応答を待たない。</summary>
        internal Task MentionNotifying { get; private set; } = Task.CompletedTask;

        //通知を送る設定 (通知メールか、メール以外の届け方) のとき、保存の要求を作るたびに、この保存で増えるメンションを控える (保存の要求には何も足さない)。
        //増えた人 = 今の本文にいて、開いたとき (前に保存したとき) の本文にいなかった人。
        //「全員」は、新しく入ったときだけ、最後に読んだ候補の全員の Id を宛先にする (サーバーは一覧の検索条件を再現できないので、候補を読んだ画面が伝える。
        //候補を読んでいなければ「全員」の通知は出ない)。
        //送るのは保存が成功した後 = 通常の保存は読み直し (InitializeDataAsync)、自動保存は AcceptChanges (本体は通常の保存の成功をフィールドに知らせない)
        [ScriptHide]
        public override FieldSubmitData GetSubmitData()
        {
            _mentionChange = CreateMentionChange();
            _mentionSubmitFlow.Value = _mentionChange;
            return base.GetSubmitData();
        }

        MentionChange? CreateMentionChange()
        {
            if (!Design.UsesMentionNotification || Services.AppInfoService.IsDesignMode) return null;
            var ids = MentionHtml.GetMentionedIds(Current.Value).Except(MentionHtml.GetMentionedIds(Source.Value)).ToList();
            var allIds = MentionHtml.MentionsAll(Current.Value) && !MentionHtml.MentionsAll(Source.Value)
                ? _mentionPeople.Select(e => e.Id).ToList()
                : new List<string>();
            if (ids.Count == 0 && allIds.Count == 0) return null;
            return new MentionChange(RecordId(), Module.IsNewData, ids, allIds);
        }

        string RecordId() => Module.GetField<IdField>(SystemFieldNames.Id)?.Value ?? string.Empty;

        //通常の保存が成功すると、本体は同じモジュールを読み直す (失敗したときは読み直さない)。
        //控えがあり、読み直した本文に増えた人が入っていれば、保存が成功したものとして通知の要求を出す。控えは、当たっても外れてもここで捨てる
        [ScriptHide]
        public override async Task InitializeDataAsync(FieldDataBase? data)
        {
            await base.InitializeDataAsync(data);
            var change = _mentionChange;
            _mentionChange = null;
            if (change == null) return;

            //控えを取った保存の流れの中の読み直しでだけ使う。保存が失敗した後・保存せずに保存の要求だけ作った後に、
            //別の操作で読み直したときは出さない (読み直した本文に同じ人がいても、この画面の保存で増えたのではない)
            if (!ReferenceEquals(_mentionSubmitFlow.Value, change)) return;

            //別のレコードを読んだときは出さない (新規作成は Id が決まるのが保存の後なので比べない)
            var recordId = RecordId();
            if (!change.IsNewRecord && change.RecordId != recordId) return;
            var inBody = MentionHtml.GetMentionedIds(Value).ToHashSet();
            var ids = change.Ids.Where(inBody.Contains).ToList();
            var allIds = MentionHtml.MentionsAll(Value) ? change.AllIds : new List<string>();
            NotifyMention(recordId, ids, allIds);
        }

        //自動保存が成功すると、本体は読み直さずにここを呼ぶ
        [ScriptHide]
        public override void AcceptChanges(SubmitAcceptInfo info)
        {
            base.AcceptChanges(info);
            var change = _mentionChange;
            _mentionChange = null;
            if (change != null) NotifyMention(RecordId(), change.Ids, change.AllIds);
        }

        //通知の要求を出す。応答は待たない (保存の操作を待たせない)。失敗しても画面には知らせない (保存は成功している。サーバーのログに出る)
        void NotifyMention(string recordId, List<string> ids, List<string> allIds)
        {
            if (ids.Count == 0 && allIds.Count == 0) return;
            if (string.IsNullOrEmpty(recordId) || IdFieldData.IsTemporaryId(recordId)) return;
            //このモジュールを読めない人 (投函専用のフォーム) は出さない。サーバーは、レコードを読めない人の要求では送らない (拒否する)
            if (!Module.Design.HasUserReadPermission(Services)) return;
            var http = Services.Provider?.GetService<IHttpService>();
            if (!ExtrasTransport.CanSend(http)) return;
            var request = new MentionNotifyRequest
            {
                ModuleName = Module.Design.Name,
                RecordId = recordId,
                FieldName = Design.Name,
                Ids = ids,
                AllIds = allIds,
            };
            var previous = MentionNotifying;
            MentionNotifying = SendAsync();

            async Task SendAsync()
            {
                try
                {
                    await previous;
                    await ExtrasTransport.CallAsync<MentionNotifyResponse>(http, MentionApiNames.Feature, MentionApiNames.Notify, request, loading: false, onError: (_, _) => { });
                }
                catch (Exception)
                {
                }
            }
        }

        [ScriptHide]
        public override async Task<bool> ValidateInput()
        {
            if (Design.IsRequired && string.IsNullOrWhiteSpace(Value))
            {
                SetError(Properties.Resources.InputError);
                return false;
            }
            return await base.ValidateInput();
        }

        /// <summary>
        /// 打った文字に合うメンションの候補。候補は <see cref="RichTextFieldDesign.MentionListField"/> の一覧が読む行で、サーバーの専用の処理は無い。
        /// 一覧の検索条件 (と、一覧が読むモジュールの権限) だけを借りて、行のデータをここで読む。一覧フィールドには読ませない (行ごとの Module を作らない。一覧の行は空のまま)。
        /// 読むのは最初の問い合わせと、一覧の検索条件が前回と変わったときだけ (打つたびには読まない)。絞り込みは手元の候補に当てる。
        /// 読み込みに失敗したとき・読んでも行が無かったときは候補なし (例外は出さない)。同じ条件のままなら、次に読み直すのは @ を打ち直したとき。
        /// メンションを使わない (候補の一覧を指定していない)・デザインモード・一覧が無い・一覧が読み込みを止めている (AllowLoad が false) ときは候補なし。
        /// </summary>
        internal async Task<MentionCandidates> GetMentionCandidatesAsync(string text)
        {
            var result = new MentionCandidates();
            if (!Design.UsesMention || Services.AppInfoService.IsDesignMode) return result;
            text ??= string.Empty;
            if (text.Length > MaxMentionTextLength) return result;

            var people = await LoadMentionPeopleAsync(retryFailed: text.Length == 0);
            result.HasPeople = people.Count > 0;
            foreach (var candidate in people)
            {
                if (text.Length > 0 && !Contains(candidate.DisplayName, text) && !Contains(candidate.DisplayNameSub, text)) continue;
                result.Items.Add(candidate);
                if (result.Items.Count == MentionCandidateLimit) break;
            }
            return result;

            static bool Contains(string value, string text) => value.Contains(text, StringComparison.OrdinalIgnoreCase);
        }

        //候補にする全員。読むかどうかの判定は本体の ListField.ReloadAsync と同じ (読めない人・仮 Id の条件では問い合わせない)
        async Task<IReadOnlyList<MentionCandidate>> LoadMentionPeopleAsync(bool retryFailed)
        {
            //読んでいる間に来た問い合わせは、読み終わるのを待ってから条件を比べる (同じ条件を二重に読まない)
            while (_mentionLoading != null)
            {
                try { await _mentionLoading; } catch { }
            }

            var list = Module.GetField<ListField>(Design.MentionListField);
            if (list == null || list.Design is not ListFieldDesign) return [];

            //読み込みを止めた一覧 (AllowLoad が false) とデータソースの無いモジュールの一覧は、本体が検索条件を返さない。
            //行のレイアウトの項目だけを読む指定は、この条件に入っている
            var condition = list.GetSearchCondition();
            if (condition == null) return [];

            var key = JsonConverterEx.SerializeObject(condition, false);
            if (key == _mentionCondition) return _mentionPeople;
            //前回この条件で読めなかった (失敗か、行が無かった)。打つたびには読み直さない
            if (key == _mentionFailedCondition && !retryFailed) return [];

            _mentionCondition = null;
            _mentionFailedCondition = null;
            _mentionPeople = new();

            //一覧のモジュールを読めない人は問い合わせない (サーバーに投げるとエラーになる)
            var listModule = Services.AppInfoService.GetDesignData().Modules.Find(condition.ModuleName);
            if (listModule == null || !listModule.HasUserReadPermission(Services)) return [];
            //未保存のレコードの仮 Id が条件に入っているときは読まない
            if (condition.GetFieldValueConditions().Any(e => IdFieldData.IsTemporaryId(e.Value.GetValue()?.ToString()))) return [];

            var loading = ReadMentionPeopleAsync(condition, listModule);
            _mentionLoading = loading;
            try
            {
                var people = await loading;
                //行が無いときは「読んだ」と覚えない (通信の失敗かもしれない)。@ を打ち直したときにもう一度読む
                if (people == null)
                {
                    _mentionFailedCondition = key;
                    return [];
                }
                _mentionPeople = people;
                _mentionCondition = key;
                return people;
            }
            catch (Exception)
            {
                //読み込みの失敗 (通信の失敗など) では候補を出さない。打っている最中の画面を例外で止めない
                _mentionFailedCondition = key;
                return [];
            }
            finally
            {
                _mentionLoading = null;
            }
        }

        //一覧の検索条件で行のデータを読み、候補にする。行が 1 つも返らなければ null
        async Task<List<MentionCandidate>?> ReadMentionPeopleAsync(SearchCondition condition, ModuleDesign listModule)
        {
            var page = (await Services.ModuleDataService.GetListAsync([new GetListRequest { Condition = condition, PageIndex = 0 }])).FirstOrDefault();
            if (page == null || page.Items.Count == 0) return null;

            var idField = listModule.Fields.OfType<IdFieldDesign>().FirstOrDefault()?.Name ?? string.Empty;
            var people = new List<MentionCandidate>();
            foreach (var row in page.Items)
            {
                var candidate = ToCandidate(row, idField);
                if (candidate != null) people.Add(candidate);
            }
            return people;
        }

        //行のデータを候補にする。Id の無い行と、表示名もサブ表示名も空の行は候補にしない
        MentionCandidate? ToCandidate(ModuleData row, string idField)
        {
            var id = row.Fields.TryGetValue(idField, out var idData) ? (idData as IdFieldData)?.Value : null;
            if (string.IsNullOrEmpty(id) || IdFieldData.IsTemporaryId(id)) return null;
            var displayNameSub = Text(row, Design.MentionDisplayNameSubField);
            var displayName = Text(row, Design.MentionDisplayNameField);
            if (displayName.Length == 0) displayName = displayNameSub;
            if (displayName.Length == 0) return null;
            return new MentionCandidate { Id = id, DisplayName = displayName, DisplayNameSub = displayNameSub };
        }

        //行の項目の値 (行のレイアウトに置いていない項目は読まれないので空)
        static string Text(ModuleData row, string fieldName)
        {
            if (string.IsNullOrEmpty(fieldName)) return string.Empty;
            if (!row.Fields.TryGetValue(fieldName, out var data) || data == null) return string.Empty;
            if (data is TextFieldData text) return text.Value ?? string.Empty;
            return row.TryGetVariableValue($"{fieldName}.Value", out var value) ? value?.ToString() ?? string.Empty : string.Empty;
        }
    }
}
