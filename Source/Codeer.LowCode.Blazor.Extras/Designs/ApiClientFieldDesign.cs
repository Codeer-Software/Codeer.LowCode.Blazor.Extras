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
    /// API・MCP につなぐプログラム (人がログインしないもの) の登録。1 行 = 1 つのプログラムのモジュールに置く。
    /// 詳細画面では、ID と秘密を発行する・秘密を作り直すボタンになる。
    /// 秘密は画面が作り、サーバーへはハッシュだけを通常の保存で送る (発行の直後に 1 回だけ表示する)。
    /// 認可サーバー (Extras.Server の ApiClientStore) が、このフィールドの列と役割からプログラムを確かめる。
    /// このモジュールに書ける人は、好きなユーザーとして動くプログラムを作れる。UserWriteCondition で書ける人を必ず絞る (デザインチェック)。
    /// </summary>
    [ToolboxIcon(PackIconMaterialKind = "KeyVariant")]
    [Designer(DisplayName = "$ApiClientField")]
    [IgnoreBaseProperties(nameof(FieldDesignBase.IgnoreModification), nameof(FieldDesignBase.OnValidateInput), nameof(FieldDesignBase.IsFocusSkip), nameof(FieldDesignBase.OnFocusMoving), nameof(FieldDesignBase.NextFocusField))]
    public class ApiClientFieldDesign() : FieldDesignBase(typeof(ApiClientFieldDesign).FullName!)
    {
        /// <summary>デザインチェック指摘の番号。DesignCheckCode.Create で発行クラス名と結合して "クラス名:番号" になる。番号は固定(追加は末尾・欠番は再利用しない)。</summary>
        private const int CodeRequired = 1;
        private const int CodeUserLink = 2;
        private const int CodeUserWriteCondition = 3;
        private const int CodeDuplicated = 4;
        private const int CodeNoTable = 5;

        /// <summary>プログラムの名前のフィールド。</summary>
        [Designer(Index = 1, CandidateType = CandidateType.Field, DisplayName = "$ApiClientNameField")]
        public string NameField { get; set; } = string.Empty;

        /// <summary>どのユーザーとして動くか (ログインユーザーモジュールへの LinkField。値は Id)。</summary>
        [Designer(Index = 2, CandidateType = CandidateType.Field, DisplayName = "$ApiClientUserField")]
        public string UserField { get; set; } = string.Empty;

        /// <summary>書き込みを許すか (BooleanField)。オフなら読むだけ。</summary>
        [Designer(Index = 3, CandidateType = CandidateType.Field, DisplayName = "$ApiClientAllowWriteField")]
        public string AllowWriteField { get; set; } = string.Empty;

        /// <summary>有効か (BooleanField)。オフにすると、発行済みのアクセストークンも使えない。</summary>
        [Designer(Index = 4, CandidateType = CandidateType.Field, DisplayName = "$ApiClientIsEnabledField")]
        public string IsEnabledField { get; set; } = string.Empty;

        /// <summary>
        /// クライアント ID のフィールド (TextField。列には一意制約を付ける)。値は発行のときに入り、画面では表示専用になる。
        /// 別のフィールドにしているのは、書き込み専用の列を持つフィールドは、フィールドごと読み出しに出ないため。
        /// </summary>
        [Designer(Index = 5, CandidateType = CandidateType.Field, DisplayName = "$ApiClientClientIdField")]
        public string ClientIdField { get; set; } = string.Empty;

        /// <summary>秘密のハッシュの列 (書き込み専用。TEXT)。</summary>
        [Designer(Index = 6, CandidateType = CandidateType.DbColumn, DisplayName = "$ApiClientDbColumnSecretHash"), DbColumn(nameof(ApiClientFieldData.SecretHash), IsWriteOnly = true)]
        public string DbColumnSecretHash { get; set; } = string.Empty;

        /// <summary>発行するボタンの文字。</summary>
        [Designer(Index = 7, DisplayName = "$ApiClientIssueText")]
        public string IssueText { get; set; } = "ID と秘密を発行";

        /// <summary>秘密を作り直すボタンの文字。</summary>
        [Designer(Index = 8, DisplayName = "$ApiClientReissueText")]
        public string ReissueText { get; set; } = "秘密を作り直す";

        /// <summary>秘密を作り直す前の確認。</summary>
        [Designer(Index = 9, DisplayName = "$ApiClientReissueConfirmMessage")]
        public string ReissueConfirmMessage { get; set; } = "秘密を作り直すと、今の秘密でつないでいるプログラムはすぐに使えなくなります。よろしいですか？";

        /// <summary>ボタンの色と形 (本体のボタンと同じ)。</summary>
        [Designer(Index = 10, DisplayName = "$ApiClientVariant")]
        public ButtonVariant Variant { get; set; } = ButtonVariant.OutlinePrimary;

        public override string GetWebComponentTypeFullName() => typeof(ApiClientFieldComponent).FullName!;
        public override string GetSearchWebComponentTypeFullName() => string.Empty;
        public override string GetSearchControlTypeFullName() => string.Empty;
        public override FieldBase CreateField() => new ApiClientField(this);
        public override FieldDataBase? CreateData() => new ApiClientFieldData();

        public override List<DesignCheckInfo> CheckDesign(DesignCheckContext context)
        {
            var result = base.CheckDesign(context);
            var module = context.GetModuleDesign();
            if (module == null) return result;

            void Add(int code, string member, string message) => result.Add(new FieldDesignCheckInfo
            {
                Code = DesignCheckCode.Create(typeof(ApiClientFieldDesign), code),
                Location = new FieldDesignDataLocation { Module = context.OwnerModule, Field = Name, Member = member },
                Message = message,
            });

            foreach (var (member, value) in new[]
            {
                (nameof(NameField), NameField), (nameof(UserField), UserField), (nameof(AllowWriteField), AllowWriteField), (nameof(IsEnabledField), IsEnabledField),
                (nameof(ClientIdField), ClientIdField), (nameof(DbColumnSecretHash), DbColumnSecretHash),
            })
            {
                if (string.IsNullOrWhiteSpace(value)) Add(CodeRequired, member, string.Format(Properties.Resources.ApiClientCheck_RequiredFormat, member));
            }

            foreach (var (member, field, type) in new[]
            {
                (nameof(NameField), NameField, typeof(DbValueFieldDesignBase)), (nameof(UserField), UserField, typeof(LinkFieldDesign)),
                (nameof(AllowWriteField), AllowWriteField, typeof(BooleanFieldDesign)), (nameof(IsEnabledField), IsEnabledField, typeof(BooleanFieldDesign)),
                (nameof(ClientIdField), ClientIdField, typeof(TextFieldDesign)),
            })
            {
                context.CheckFieldFieldExistence(Name, member, field).AddTo(result);
                context.CheckFieldFieldInstanceType(Name, member, field, type).AddTo(result);
            }
            context.CheckFieldDbColumnExistence(Name, nameof(DbColumnSecretHash), DbColumnSecretHash).AddTo(result);

            //サーバーは、リンクの値をログインユーザーの Id として使う
            if (module.Fields.FirstOrDefault(e => e.Name == UserField) is LinkFieldDesign user
                && (user.SearchCondition.ModuleName != context.DesignData.AppSettings.CurrentUserModuleDesignName || !IsIdVariable(context, user)))
                Add(CodeUserLink, nameof(UserField), string.Format(Properties.Resources.ApiClientCheck_UserLinkFormat, UserField));

            if (!HasCondition(module.UserWriteCondition?.Condition)) Add(CodeUserWriteCondition, nameof(Name), Properties.Resources.ApiClientCheck_UserWriteCondition);

            var owners = context.DesignData.Modules.ToList().SelectMany(m => m.Fields.OfType<ApiClientFieldDesign>(), (m, _) => m.Name).ToList();
            if (owners.Count > 1) Add(CodeDuplicated, nameof(Name), string.Format(Properties.Resources.ApiClientCheck_DuplicatedFormat, string.Join(", ", owners)));

            if (string.IsNullOrWhiteSpace(module.DbTable) || module.Fields.OfType<QueryFieldDesign>().Any()) Add(CodeNoTable, nameof(Name), Properties.Resources.ApiClientCheck_NoTable);
            return result;
        }

        static bool IsIdVariable(DesignCheckContext context, LinkFieldDesign link)
            => context.DesignData.Modules.Find(link.SearchCondition.ModuleName)?.Fields.OfType<IdFieldDesign>().Any(e => link.ValueVariable == e.Name + ".Value") == true;

        //評価されない条件 (値や変数が空で、本体が無いものとして扱うもの) しか無ければ「条件なし」
        static bool HasCondition(MatchConditionBase? condition) => condition switch
        {
            null => false,
            MultiMatchCondition multi => multi.Children.Any(HasCondition),
            FieldValueMatchConditionNonNull value => value.Value is not NullValue,
            FieldVariableMatchCondition variable => !string.IsNullOrEmpty(variable.Variable),
            _ => true,
        };

        public override RenameResult ChangeName(RenameContext context)
            => context.Builder(base.ChangeName(context))
                .AddField(NameField, x => NameField = x)
                .AddField(UserField, x => UserField = x)
                .AddField(AllowWriteField, x => AllowWriteField = x)
                .AddField(IsEnabledField, x => IsEnabledField = x)
                .AddField(ClientIdField, x => ClientIdField = x)
                .Build();
    }
}
