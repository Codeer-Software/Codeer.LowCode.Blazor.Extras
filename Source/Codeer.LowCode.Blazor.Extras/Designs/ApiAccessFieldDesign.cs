using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.DesignLogic.Location;
using Codeer.LowCode.Blazor.DesignLogic.Refactor;
using Codeer.LowCode.Blazor.Extras.Components;
using Codeer.LowCode.Blazor.Extras.Data;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Extras.Designs
{
    /// <summary>
    /// 外から (REST API・MCP) のアクセスを、人ごとに許す設定。ログインユーザーのモジュールに置く (1 行 = 1 人)。
    /// 許可は、役割に指定した BooleanField の値で決まる: つなぎ方 (キー・ログイン)、口 (REST・MCP)、書き込み。
    /// 役割は使うものだけ指定する。指定しない役割は、誰にも許さない (MCP だけを読むだけで使わせるアプリなら、ログインと MCP だけを指定する)。
    /// つなぎ方と口は 1 つずつ要る。同じ BooleanField を複数の役割に指定してよい (チェック 1 つで、ログインと MCP を一緒に許す)。
    /// 詳細画面では、キー (クライアント ID と秘密) を発行する・秘密を作り直すボタンになる。
    /// 秘密は画面が作り、サーバーへはハッシュだけを通常の保存で送る (発行の直後に 1 回だけ表示する)。
    /// 認可サーバー (Extras.Server の ApiAccessStore) が、このフィールドの列と役割から許可を確かめる。
    /// 許可の項目を本人が書き換えられると、自分に許可を出せる。許可の項目・クライアント ID・このフィールド (キーの発行) を書ける人を、
    /// 書き込み条件を持つ PermissionField かモジュールの UserWriteCondition で必ず絞る (デザインチェック)。
    /// </summary>
    [ToolboxIcon(PackIconMaterialKind = "KeyVariant")]
    [Designer(DisplayName = "$ApiAccessField")]
    [IgnoreBaseProperties(nameof(FieldDesignBase.IgnoreModification), nameof(FieldDesignBase.OnValidateInput), nameof(FieldDesignBase.IsFocusSkip), nameof(FieldDesignBase.OnFocusMoving), nameof(FieldDesignBase.NextFocusField))]
    public class ApiAccessFieldDesign() : FieldDesignBase(typeof(ApiAccessFieldDesign).FullName!)
    {
        /// <summary>デザインチェック指摘の番号。DesignCheckCode.Create で発行クラス名と結合して "クラス名:番号" になる。番号は固定(追加は末尾・欠番は再利用しない)。</summary>
        private const int CodeRequired = 1;
        private const int CodeNotUserModule = 2;
        private const int CodeUnprotected = 3;
        private const int CodeDuplicated = 4;
        private const int CodeNoTable = 5;
        private const int CodeNoRole = 6;

        /// <summary>キー (クライアント ID と秘密) でのアクセスを許すか (BooleanField)。空なら、キーは誰にも使わせない (クライアント ID と秘密の列も要らない)。</summary>
        [Designer(Index = 1, CandidateType = CandidateType.Field, DisplayName = "$ApiAccessAllowKeyField")]
        public string AllowKeyField { get; set; } = string.Empty;

        /// <summary>ログインして許可するアクセスを許すか (BooleanField)。空なら、誰にも使わせない。</summary>
        [Designer(Index = 2, CandidateType = CandidateType.Field, DisplayName = "$ApiAccessAllowLoginField")]
        public string AllowLoginField { get; set; } = string.Empty;

        /// <summary>REST API へのアクセスを許すか (BooleanField)。空なら、誰にも使わせない。</summary>
        [Designer(Index = 3, CandidateType = CandidateType.Field, DisplayName = "$ApiAccessAllowRestField")]
        public string AllowRestField { get; set; } = string.Empty;

        /// <summary>MCP へのアクセスを許すか (BooleanField)。空なら、誰にも使わせない。</summary>
        [Designer(Index = 4, CandidateType = CandidateType.Field, DisplayName = "$ApiAccessAllowMcpField")]
        public string AllowMcpField { get; set; } = string.Empty;

        /// <summary>書き込みを許すか (BooleanField)。オフなら読むだけ。空なら、誰も読むだけ。</summary>
        [Designer(Index = 5, CandidateType = CandidateType.Field, DisplayName = "$ApiAccessAllowWriteField")]
        public string AllowWriteField { get; set; } = string.Empty;

        /// <summary>
        /// クライアント ID のフィールド (TextField。列には一意制約を付ける)。値は発行のときに入り、画面では表示専用になる。
        /// 別のフィールドにしているのは、書き込み専用の列を持つフィールドは、フィールドごと読み出しに出ないため。
        /// </summary>
        [Designer(Index = 6, CandidateType = CandidateType.Field, DisplayName = "$ApiAccessClientIdField")]
        public string ClientIdField { get; set; } = string.Empty;

        /// <summary>秘密のハッシュの列 (書き込み専用。TEXT)。</summary>
        [Designer(Index = 7, CandidateType = CandidateType.DbColumn, DisplayName = "$ApiAccessDbColumnSecretHash"), DbColumn(nameof(ApiAccessFieldData.SecretHash), IsWriteOnly = true)]
        public string DbColumnSecretHash { get; set; } = string.Empty;

        /// <summary>発行するボタンの文字。</summary>
        [Designer(Index = 8, DisplayName = "$ApiAccessIssueText")]
        public string IssueText { get; set; } = "ID と秘密を発行";

        /// <summary>秘密を作り直すボタンの文字。</summary>
        [Designer(Index = 9, DisplayName = "$ApiAccessReissueText")]
        public string ReissueText { get; set; } = "秘密を作り直す";

        /// <summary>秘密を作り直す前の確認。</summary>
        [Designer(Index = 10, DisplayName = "$ApiAccessReissueConfirmMessage")]
        public string ReissueConfirmMessage { get; set; } = "秘密を作り直すと、今の秘密でつないでいるプログラムはすぐに使えなくなります。よろしいですか？";

        /// <summary>ボタンの色と形 (本体のボタンと同じ)。</summary>
        [Designer(Index = 11, DisplayName = "$ApiAccessVariant")]
        public ButtonVariant Variant { get; set; } = ButtonVariant.OutlinePrimary;

        /// <summary>キー (クライアント ID と秘密) を使う設定か。</summary>
        internal bool UsesKey => !string.IsNullOrWhiteSpace(AllowKeyField);

        public override string GetWebComponentTypeFullName() => typeof(ApiAccessFieldComponent).FullName!;
        public override string GetSearchWebComponentTypeFullName() => string.Empty;
        public override string GetSearchControlTypeFullName() => string.Empty;
        public override FieldBase CreateField() => new ApiAccessField(this);
        public override FieldDataBase? CreateData() => new ApiAccessFieldData();

        public override List<DesignCheckInfo> CheckDesign(DesignCheckContext context)
        {
            var result = base.CheckDesign(context);
            var module = context.GetModuleDesign();
            if (module == null) return result;

            void Add(int code, string member, string message) => result.Add(new FieldDesignCheckInfo
            {
                Code = DesignCheckCode.Create(typeof(ApiAccessFieldDesign), code),
                Location = new FieldDesignDataLocation { Module = context.OwnerModule, Field = Name, Member = member },
                Message = message,
            });

            var flags = new[]
            {
                (nameof(AllowKeyField), AllowKeyField), (nameof(AllowLoginField), AllowLoginField), (nameof(AllowRestField), AllowRestField),
                (nameof(AllowMcpField), AllowMcpField), (nameof(AllowWriteField), AllowWriteField),
            };
            //役割は使うものだけ指定する (指定しない役割は、誰にも許さない)。つなぎ方と口は 1 つずつ要る
            if (string.IsNullOrWhiteSpace(AllowKeyField) && string.IsNullOrWhiteSpace(AllowLoginField)) Add(CodeNoRole, nameof(AllowLoginField), Properties.Resources.ApiAccessCheck_NoConnection);
            if (string.IsNullOrWhiteSpace(AllowRestField) && string.IsNullOrWhiteSpace(AllowMcpField)) Add(CodeNoRole, nameof(AllowMcpField), Properties.Resources.ApiAccessCheck_NoResource);
            //キーを使うなら、クライアント ID と秘密の列が要る
            if (UsesKey)
            {
                foreach (var (member, value) in new[] { (nameof(ClientIdField), ClientIdField), (nameof(DbColumnSecretHash), DbColumnSecretHash) })
                {
                    if (string.IsNullOrWhiteSpace(value)) Add(CodeRequired, member, string.Format(Properties.Resources.ApiAccessCheck_RequiredFormat, member));
                }
            }

            foreach (var (member, field, type) in flags.Select(e => (e.Item1, e.Item2, typeof(BooleanFieldDesign))).Append((nameof(ClientIdField), ClientIdField, typeof(TextFieldDesign))))
            {
                context.CheckFieldFieldExistence(Name, member, field).AddTo(result);
                context.CheckFieldFieldInstanceType(Name, member, field, type).AddTo(result);
            }
            context.CheckFieldDbColumnExistence(Name, nameof(DbColumnSecretHash), DbColumnSecretHash).AddTo(result);

            //サーバーは、行の Id をログインユーザーの Id として使う
            if (module.Name != context.DesignData.AppSettings.CurrentUserModuleDesignName) Add(CodeNotUserModule, nameof(Name), Properties.Resources.ApiAccessCheck_NotUserModule);

            //許可の項目を本人が書き換えられると、自分に許可を出せる。キー (クライアント ID・秘密) をほかの人が作り直せると、その人として動ける
            if (!module.UserWriteCondition.HasEffectiveCondition())
            {
                //守りに数えるのは、操作する人 (CurrentUser) だけで決まる書き込み条件。行の値を見る条件は、新しい行では素通しになり、「その行が管理者か」の意味にもなる
                var rules = module.Fields.OfType<PermissionFieldDesign>()
                    .Where(e => e.WriteCondition.HasEffectiveCondition() && e.WriteCondition.Condition.IsCurrentUserOnly()).ToList();
                var targets = flags.Concat([(nameof(ClientIdField), ClientIdField), (nameof(Name), Name)]).Where(e => !string.IsNullOrWhiteSpace(e.Item2)).ToList();
                //条件が見る項目 (管理者の印) も守る (本人が書き換えられると、自分を管理者にしてから許可を出せる)。その条件が見る項目も、同じように辿る
                for (var i = 0; i < targets.Count; i++)
                {
                    foreach (var name in rules.Where(e => e.Targets(targets[i].Item2)).SelectMany(e => e.WriteCondition.Condition.GetCurrentUserFieldNames()))
                    {
                        if (name != SystemFieldNames.Id && targets.All(e => e.Item2 != name)) targets.Add((nameof(Name), name));
                    }
                }
                //同じ項目を複数の役割に指定していても、指摘は項目ごとに 1 つ
                foreach (var (member, field) in targets.DistinctBy(e => e.Item2))
                {
                    if (!rules.Any(e => e.Targets(field))) Add(CodeUnprotected, member, string.Format(Properties.Resources.ApiAccessCheck_UnprotectedFormat, field));
                }
            }

            var owners = context.DesignData.Modules.ToList().SelectMany(m => m.Fields.OfType<ApiAccessFieldDesign>(), (m, _) => m.Name).ToList();
            if (owners.Count > 1) Add(CodeDuplicated, nameof(Name), string.Format(Properties.Resources.ApiAccessCheck_DuplicatedFormat, string.Join(", ", owners)));

            if (string.IsNullOrWhiteSpace(module.DbTable) || module.Fields.OfType<QueryFieldDesign>().Any()) Add(CodeNoTable, nameof(Name), Properties.Resources.ApiAccessCheck_NoTable);
            return result;
        }

        public override RenameResult ChangeName(RenameContext context)
            => context.Builder(base.ChangeName(context))
                .AddField(AllowKeyField, x => AllowKeyField = x)
                .AddField(AllowLoginField, x => AllowLoginField = x)
                .AddField(AllowRestField, x => AllowRestField = x)
                .AddField(AllowMcpField, x => AllowMcpField = x)
                .AddField(AllowWriteField, x => AllowWriteField = x)
                .AddField(ClientIdField, x => ClientIdField = x)
                .Build();
    }
}
