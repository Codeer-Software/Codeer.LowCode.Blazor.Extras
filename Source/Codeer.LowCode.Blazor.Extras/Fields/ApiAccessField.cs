using Codeer.LowCode.Blazor.Components.Dialog;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Data;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.RequestInterfaces;
using Codeer.LowCode.Blazor.Script;
using System.Security.Cryptography;
using System.Text;

namespace Codeer.LowCode.Blazor.Extras.Fields
{
    /// <summary>
    /// 外からのアクセスの許可 (人ごと) のうち、キー (クライアント ID と秘密) の発行。許可そのものは、役割に指定した BooleanField が持つ。
    /// 秘密はここで作り、サーバーへ送るのは ID と秘密のハッシュだけ。保存は通常の Submit (権限はモジュールの条件がそのまま効く)。
    /// </summary>
    public class ApiAccessField(ApiAccessFieldDesign design) : FieldBase<ApiAccessFieldDesign>(design)
    {
        //発行の保存の間だけ持つ、送る値
        ApiAccessFieldData? _issuing;

        [ScriptHide]
        public override bool IsModified => _issuing != null;

        [ScriptHide]
        public override FieldDataBase? GetData() => _issuing?.Clone();

        /// <summary>発行の保存のときだけ送る (それ以外の保存では、秘密のハッシュに触らない)。</summary>
        [ScriptHide]
        public override FieldSubmitData GetSubmitData() => new() { FieldData = _issuing?.Clone() };

        [ScriptHide]
        public override Task InitializeDataAsync(FieldDataBase? fieldDataBase)
        {
            _issuing = null;
            //ID は発行で入れるものなので、手では書き換えさせない
            if (ModuleLayoutType != Repository.Design.ModuleLayoutType.Search && ClientIdField is { } clientId) clientId.IsViewOnly = true;
            return Task.CompletedTask;
        }

        [ScriptHide]
        public override Task SetDataAsync(FieldDataBase? fieldDataBase) => Task.CompletedTask;

        //新規の行に入っている ID は、ほかの行を写したもの (モジュールのコピー)。保存に載せると元の行の ID と重なるので、保存の前の検証で空に戻す
        //(発行は、この後で新しい ID を入れる)
        [ScriptHide]
        public override async Task<bool> ValidateInput()
        {
            if (Module?.IsNewData == true && _issuing == null && ClientIdField is { } clientId && !string.IsNullOrEmpty(clientId.Value))
                await clientId.InitializeDataAsync(new TextFieldData());
            return await base.ValidateInput();
        }

        TextField? ClientIdField => Module?.GetField(Design.ClientIdField) as TextField;

        [ScriptHide]
        public bool IsBusy { get; private set; }

        /// <summary>発行・作り直しができる画面か (キーを使う設定の、編集できる詳細画面だけ)。</summary>
        [ScriptHide]
        public bool CanIssue => Design.UsesKey && ClientIdField != null && Module?.ModuleLayoutType == Repository.Design.ModuleLayoutType.Detail && IsEnabled && !IsViewOnly;

        /// <summary>発行済みか。新規の行に入っている ID は、ほかの行を写したものなので使わない。</summary>
        internal bool HasClientId => Module?.IsNewData == false && !string.IsNullOrEmpty(ClientIdField?.Value);

        internal string ButtonCssClass => "btn " + Design.Variant.ToCssClass();

        /// <summary>発行したばかりの ID と秘密。画面が表示し終えたら消す (秘密は、ここ以外のどこにも残らない)。</summary>
        internal ApiAccessCredential? Issued { get; private set; }

        internal void ClearIssued() => Issued = null;

        /// <summary>
        /// 秘密を作って保存する。ID が無ければ ID も作り、有れば ID はそのまま秘密だけを替える (確認を出す)。
        /// 保存はモジュール全体の Submit なので、編集中のほかのフィールドも一緒に保存される (新規の行ならその場で追加される)。成功なら true。
        /// </summary>
        internal async Task<bool> IssueAsync()
        {
            if (Services.AppInfoService.IsDesignMode || IsBusy || !CanIssue) return false;
            IsBusy = true;
            NotifyStateChanged();
            try
            {
                if (!await Module!.ValidateInput())
                {
                    await Services.UIService.NotifyError(Properties.Resources.InvalidInput);
                    return false;
                }
                var before = ClientIdField!.Value;
                var (isRead, clientId) = await ReadClientIdAsync();
                if (!isRead)
                {
                    await Services.UIService.NotifyError(Properties.Resources.ApiAccess_Failed);
                    return false;
                }
                if (!string.IsNullOrEmpty(clientId))
                {
                    var action = Properties.Resources.ApiAccess_Reissue;
                    var answer = await Services.UIService.ShowMessageBox(string.Empty, Design.ReissueConfirmMessage,
                        [new DialogButton("btn btn-outline-danger", action), new DialogButton("btn btn-outline-secondary", Properties.Resources.Cancel)]);
                    if (answer != action) return false;
                }

                var credential = ApiAccessCredential.Create(clientId);
                _issuing = new ApiAccessFieldData { SecretHash = credential.SecretHash };
                await ClientIdField.SetValueAsync(credential.ClientId);
                if (!await SubmitAsync())
                {
                    //変更の無い状態に戻す (値を入れ直すと、空が長さ 0 の文字になって次の保存に載り、一意制約に当たる)
                    await ClientIdField.InitializeDataAsync(new TextFieldData { Value = before });
                    //保存が通った後の読み直しの失敗も、ここに来る。そのときは前の秘密がもう使えないので、「失敗」ではなく発行し直しを案内する
                    await Services.UIService.NotifyError(Properties.Resources.ApiAccess_SaveUnknown);
                    return false;
                }
                Issued = credential;
                return true;
            }
            finally
            {
                _issuing = null;
                IsBusy = false;
                NotifyStateChanged();
            }
        }

        //保存が通ったかは、本体の戻り値からは分からない (サーバーが断った・通信の失敗・保存の後の読み直しの失敗が、どれも false)。
        //保存の後の読み直しが通信に失敗したときは例外で返るので、それも同じに扱う
        async Task<bool> SubmitAsync()
        {
            try
            {
                return await Module!.SubmitAsync() == true;
            }
            catch
            {
                return false;
            }
        }

        //保存されている ID。画面に ID を置いていない・開いた後にほかの画面で発行した行でも、ID を作り直さないように、押したときに読む。
        //行を読めなかった (通信の失敗・ID を読めない権限) ときは、発行済みかが分からないので発行しない
        async Task<(bool IsRead, string? ClientId)> ReadClientIdAsync()
        {
            if (Module!.IsNewData) return (true, null);
            if (!ClientIdField!.HasUserReadPermission) return (false, null);
            var condition = new SearchCondition
            {
                ModuleName = Module.Design.Name,
                SelectFields = [SystemFieldNames.Id, Design.ClientIdField],
                Condition = new FieldValueMatchCondition { SearchTargetVariable = SystemFieldNames.Id + ".Value", Comparison = MatchComparison.Equal, Value = new StringValue { Value = Module.GetIdText() } },
            };
            var page = (await Services.ModuleDataService.GetListAsync([new GetListRequest { Condition = condition }])).FirstOrDefault();
            if (page?.Items.SingleOrDefault() is not { } row) return (false, null);
            //まだ発行していない行 (列が NULL) では、行に項目が入らない
            return (true, (row.Fields.GetValueOrDefault(Design.ClientIdField) as TextFieldData)?.Value);
        }
    }

    /// <summary>発行した ID と秘密。</summary>
    internal sealed record ApiAccessCredential(string ClientId, string Secret)
    {
        //認可サーバー (Extras.Server の ApiAccessStore) が、画面で発行したキーの ID をこの形で見分ける
        internal const string IdPrefix = "cli_";

        internal static ApiAccessCredential Create(string? clientId)
            => new(string.IsNullOrEmpty(clientId) ? IdPrefix + Guid.NewGuid().ToString("N") : clientId,
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_'));

        internal string SecretHash => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Secret))).ToLowerInvariant();

        //秘密をログに出さない
        public override string ToString() => ClientId;
    }
}
