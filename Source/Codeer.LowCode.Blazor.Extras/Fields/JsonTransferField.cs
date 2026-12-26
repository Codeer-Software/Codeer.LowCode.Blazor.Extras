using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Script;

namespace Codeer.LowCode.Blazor.Extras.Fields
{
    /// <summary>
    /// 置いた画面 (モジュール) のデータを JSON で出し入れする。
    /// 出す: モジュールのデータ (Module.GetData) をそのまま JSON にする。
    /// 入れる: JSON をモジュールのデータとして読み、本体の Module.ApplyRecordAsync で画面に反映する (保存はしない)。
    ///   = 値は利用者の編集と同じ扱い (変更になる・連動する)。親の保存に乗る一覧 (従属レコード) は行を Id で突き合わせて差し替える。
    ///   システムの項目・リンク越しの項目・書き込み権限のない項目は反映しない (本体の規則)。JSON に書いていない項目は触らない。
    /// 本体の規則のままでは困る所は、本体に渡す前にデータから外す (TrimAsync に理由つきで並べてある):
    ///   今の値と同じ項目・画面に出ていない行のデータ・従属レコードとして宣言されていない行のデータ・全部の行を持っていない一覧 など。
    ///   添付ファイルも外す (JSON はファイルの中身を運ばない)。
    /// </summary>
    public class JsonTransferField(JsonTransferFieldDesign design)
        : FieldBase<JsonTransferFieldDesign>(design)
    {
        bool _isApplying;

        //ボタンの見た目
        internal bool ShowsCopy => Design.Action is JsonTransferAction.Copy or JsonTransferAction.Both or JsonTransferAction.All;
        internal bool ShowsPaste => Design.Action is JsonTransferAction.Paste or JsonTransferAction.Both or JsonTransferAction.All;
        internal bool ShowsSchema => Design.Action is JsonTransferAction.Schema or JsonTransferAction.All;
        internal string ButtonCssClass => "btn " + Design.Variant.ToCssClass();

        //値を持たないフィールド
        [ScriptHide]
        public override bool IsModified => false;
        [ScriptHide]
        public override FieldDataBase? GetData() => null;
        [ScriptHide]
        public override FieldSubmitData GetSubmitData() => new();
        [ScriptHide]
        public override Task SetDataAsync(FieldDataBase? fieldDataBase) => Task.CompletedTask;
        [ScriptHide]
        public override Task InitializeDataAsync(FieldDataBase? fieldDataBase) => Task.CompletedTask;

        /// <summary>画面の今のデータの JSON。</summary>
        internal async Task<string> GetJsonAsync()
        {
            if (Module == null) return string.Empty;
            //画面に出ている従属レコードで、まだ読んでいないもの (行の中のタグなど) は読んでから出す
            await LoadShownRecordsAsync(Module);
            var data = Module.GetData();
            await TrimAsync(Module, data, forApply: false);
            return JsonConverterEx.SerializeObject(data);
        }

        /// <summary>この画面の JSON の書き方 (Markdown)。使えないモジュールなら null。</summary>
        /// <param name="baseUri">アプリのアドレス</param>
        internal async Task<string?> CreateSchemaAsync(string baseUri) => Module == null ? null : await new AppDocument(Services, baseUri).CreateAsync(Module.Design.Name);

        /// <summary>JSON の内容を画面に反映する (保存はしない)。反映する前に確かめて、合わなければ何も変えずに理由を返す。</summary>
        internal async Task<JsonTransferResult> SetJsonAsync(string? json)
        {
            if (Module == null || Services.AppInfoService.IsDesignMode) return JsonTransferResult.Fail(Properties.Resources.JsonTransfer_NothingApplied);
            //使えなくしてある間・表示専用の画面・前の反映が終わっていない間は入れない
            if (!CanApply) return JsonTransferResult.Fail(Properties.Resources.JsonTransfer_Disabled);

            var data = string.IsNullOrWhiteSpace(json) ? null : JsonConverterEx.DeserializeObject<ModuleData>(json);
            if (data == null) return JsonTransferResult.Fail(Properties.Resources.JsonTransfer_InvalidJson);

            var moduleName = Module.Design.Name;
            if (!string.IsNullOrEmpty(data.Name) && data.Name != moduleName)
            {
                return JsonTransferResult.Fail(string.Format(Properties.Resources.JsonTransfer_ModuleMismatch, data.Name, moduleName));
            }

            var unknown = new List<string>();
            var mismatched = new List<string>();
            try
            {
                if (!Check(Module.Design, data, string.Empty, unknown, mismatched)) return JsonTransferResult.Fail(Properties.Resources.JsonTransfer_InvalidJson);
                RemoveFiles(data);
            }
            catch (Exception)
            {
                //データの中身が欠けている (行の入れ物が null など)
                return JsonTransferResult.Fail(Properties.Resources.JsonTransfer_InvalidJson);
            }
            if (unknown.Count != 0) return JsonTransferResult.Fail(string.Format(Properties.Resources.JsonTransfer_UnknownFields, string.Join(", ", unknown)));
            if (mismatched.Count != 0) return JsonTransferResult.Fail(string.Format(Properties.Resources.JsonTransfer_TypeMismatch, string.Join(", ", mismatched)));

            data.Name = moduleName;

            _isApplying = true;
            try
            {
                var same = (await TrimAsync(Module, data, forApply: true)).Same;
                var applied = await Module.ApplyRecordAsync(data, null);
                //今の値と同じ項目だけだったときは、何も変えずに成功
                if (applied == 0 && same == 0) return JsonTransferResult.Fail(Properties.Resources.JsonTransfer_NothingApplied);
                return JsonTransferResult.Success(Properties.Resources.JsonTransfer_Pasted);
            }
            catch (Exception e)
            {
                //反映の途中で失敗した (項目の連動のスクリプトの例外など)。途中まで反映されていることがある
                return JsonTransferResult.Fail(string.Format(Properties.Resources.JsonTransfer_Failed, e.Message));
            }
            finally
            {
                _isApplying = false;
                NotifyStateChanged();
            }
        }

        //モジュールの設計と突き合わせる (従属レコードの行の中まで)。画面に無い項目と、項目の型に合わないデータを、場所つきの名前で集める。
        //データとして成り立っていなければ (入れ物が null) false
        bool Check(ModuleDesign design, ModuleData data, string path, List<string> unknown, List<string> mismatched)
        {
            if (data.Fields == null) return false;
            foreach (var (name, fieldData) in data.Fields)
            {
                //本体が反映しない項目は見ない (出した JSON をそのまま入れられるように)
                if (OwnedRecordsExtensions.IsSystemOrLinkedField(name)) continue;
                var fieldDesign = design.Fields.FirstOrDefault(e => e.Name == name);
                if (fieldDesign == null) unknown.Add(path + name);
                //項目ごとの null は受け付けない (本体は「空にする」と読み、参照するだけの一覧なら全部の行を消す。値を空にするのは Value が null のデータ)
                else if (fieldData == null || !IsDataOf(fieldDesign, fieldData)) mismatched.Add(path + name);
            }

            var modules = Services.AppInfoService.GetDesignData().Modules;
            foreach (var declared in design.Fields.OfType<IOwnedRecordsFieldDesign>().SelectMany(e => e.GetOwnedRecords(modules)))
            {
                if (data.GetOwnedRows(declared.Name) is not { } rows) continue;
                var rowDesign = modules.Find(declared.Condition.ModuleName);
                if (rowDesign == null) continue;
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    var rowPath = $"{path}{declared.Name}[{i}].";
                    if (row == null) return false;
                    if (!string.IsNullOrEmpty(row.Name) && row.Name != rowDesign.Name) mismatched.Add(rowPath.TrimEnd('.'));
                    else if (!Check(rowDesign, row, rowPath, unknown, mismatched)) return false;
                }
            }
            return true;
        }

        //その項目のデータの型か。データを持たない項目 (ボタンなど) にデータが書いてあれば合わない
        static bool IsDataOf(FieldDesignBase design, FieldDataBase data)
        {
            var expected = design.CreateData()?.GetType();
            if (expected == null) return false;
            var actual = data.GetType();
            return expected.IsAssignableFrom(actual) || actual.IsAssignableFrom(expected);
        }

        /// <summary>入れられる状態か (ボタンの有効・無効も同じ条件)。</summary>
        internal bool CanApply => Module != null && IsEnabled && !Module.IsViewOnly && !_isApplying;

        //JSON に出る従属レコード (データを持つもの) のうち画面に出ているものを、行の中まで読み込んでおく (読んであればそのまま返るだけ)。
        //データを持たないもの (カレンダーなど) は JSON に出さないので読まない (読み直すと未保存の変更が消える)
        async Task LoadShownRecordsAsync(Module module)
        {
            foreach (var field in module.GetFields())
            {
                if (field is not IOwnedRecordsField owner || !field.IsInLayout() || field.GetData() is not IOwnedRecordsData) continue;
                foreach (var row in await owner.LoadOwnedRecordsAsync(field.Design.Name)) await LoadShownRecordsAsync(row);
            }
        }

        //データを、出し入れするものだけにする (行の中まで)。
        //出すとき・入れるとき: 画面 (レイアウト) に出ていない行のデータを外す。
        //入れる前 (forApply) はさらに、今の値と同じ項目・サーバーだけが書く項目・従属レコードとして宣言されていない行のデータ・
        //全部の行を持っていない一覧・親が参照する行 (埋め込み) の Id・新しい行の中の行のデータ を外す。
        //今ある行に当てた行のデータ (isRow) からは、今の値と同じ項目を外さない: 本体は値の項目を先に入れるので、その連動で一覧が読み直されると
        //(一覧の条件が見ている項目を変えた JSON)、行は新しい行として足される。外してあると、中身の欠けた行が足されてしまう。
        //戻り値 = 今と同じだったものの数と、今と違うものが残っているか
        async Task<(int Same, bool Changed)> TrimAsync(Module module, ModuleData data, bool forApply, bool isRow = false)
        {
            var same = 0;
            var changed = false;
            var modules = Services.AppInfoService.GetDesignData().Modules;
            foreach (var field in module.GetFields())
            {
                var name = field.Design.Name;
                if (!data.Fields.TryGetValue(name, out var fieldData)) continue;
                //書き込み権限のない項目は本体も入れない。先に外しておく (残すと、その違いを「変更あり」と数えてしまう)
                if (forApply && !field.HasUserWritePermission)
                {
                    data.Fields.Remove(name);
                    continue;
                }

                if (fieldData is not IOwnedRecordsData)
                {
                    if (!forApply || OwnedRecordsExtensions.IsSystemOrLinkedField(name)) continue;
                    if (IsExcluded(field.Design)) data.Fields.Remove(name);
                    //今の値と同じ項目は入れない (本体の値の項目は同じ値なら何もしないが、そうでないフィールドもある。同じ項目だけの JSON を成功で返すのにも使う)
                    else if (IsSame(field.GetData(), fieldData))
                    {
                        if (!isRow) data.Fields.Remove(name);
                        same++;
                    }
                    else changed = true;
                    continue;
                }

                //レイアウトに置いていない一覧は行を読み込んでいない (データは空の一覧)。入れると、本体は行を読んで「JSON に無い行」として全部外す
                if (!field.IsInLayout())
                {
                    data.Fields.Remove(name);
                    continue;
                }
                var own = (field.Design as IOwnedRecordsFieldDesign)?.GetOwnedRecords(modules).FirstOrDefault(e => e.Name == name);
                if (own == null || field is not IOwnedRecordsField owner || OwnedRecordsExtensions.IsSystemOrLinkedField(name))
                {
                    //従属レコードではない行のデータ (列の無い埋め込みは、本体が値として入れる = 中を確かめられず、中の一覧は今の行を全部消して作り直す) と、
                    //リンク越しの一覧 (ドット名。本体は従属レコードを名前で除かない) は入れない
                    if (forApply) data.Fields.Remove(name);
                    continue;
                }
                //全部の行を持っていない一覧 (ページで読む・件数で切る) は入れない。画面に無い行を「足す行」、JSON に無い行を「外す行」と読んでしまう
                if (forApply && !own.HoldsAllRecords)
                {
                    data.Fields.Remove(name);
                    continue;
                }

                var existing = await owner.LoadOwnedRecordsAsync(name);
                //取り出したときのままの一覧は入れない。保存していない行は Id で突き合わせられないので、入れると作り直される
                if (forApply && await IsSameRowsAsync(module, field, fieldData))
                {
                    data.Fields.Remove(name);
                    same++;
                    continue;
                }
                var rows = data.GetOwnedRows(name) ?? [];
                var rowDesign = modules.Find(own.Condition.ModuleName);
                var unchanged = new HashSet<Module>();
                foreach (var row in rows)
                {
                    //親が参照する行の Id は入れない (違う Id を書くと、本体は参照をそのレコードに付け替えてから内容を入れる)
                    if (forApply && own.IsReferencedByOwner) row.Fields.Remove(SystemFieldNames.Id);
                    var target = own.IsReferencedByOwner ? existing.FirstOrDefault() : Find(existing, row);
                    if (target != null)
                    {
                        var trimmed = await TrimAsync(target, row, forApply, isRow: true);
                        if (!trimmed.Changed) unchanged.Add(target);
                    }
                    else if (forApply)
                    {
                        //新しく足す行: 中の行のデータ (行の中の一覧・埋め込み) は入れない。行がまだ無いので、出ているか・付け替えにならないかを確かめられない。
                        //入れない種類の項目も外す
                        foreach (var key in row.Fields.Where(e => e.Value is IOwnedRecordsData
                            || rowDesign?.Fields.FirstOrDefault(f => f.Name == e.Key) is { } design && IsExcluded(design)).Select(e => e.Key).ToList()) row.Fields.Remove(key);
                    }
                }
                //行が今あるものと同じ (足す行・外す行・入れる項目が無い) なら、一覧ごと入れない (本体は行を差し替えた後に、変更が無くても再表示を呼ぶ。タグはそこで変更の連動を動かす)
                if (forApply && unchanged.Count == rows.Count && rows.Count == existing.Count)
                {
                    data.Fields.Remove(name);
                    same++;
                }
                else changed = true;
            }
            return (same, changed);
        }

        //入れない種類の項目: サーバーだけが書く項目 (承認フローの参照など。編集履歴の復元でも入れない) と、
        //値の書き方をこちらで決められない項目 (コネクターの添付。別のレコードの添付を指す値を入れることになる)
        static bool IsExcluded(FieldDesignBase design) => design is IEditHistoryExcludedFieldDesign || FieldRules.IsOpaque(design);

        //今取り出した行のデータと同じか (添付ファイルは比べない。入れる側では先に外してある)
        async Task<bool> IsSameRowsAsync(Module module, FieldBase field, FieldDataBase fieldData)
        {
            var name = field.Design.Name;
            if (field.GetData() is not { } rows) return false;
            var current = new ModuleData { Name = module.Design.Name, Fields = { [name] = rows } };
            await TrimAsync(module, current, forApply: false);
            RemoveFiles(current);
            return IsSame(current.Fields.GetValueOrDefault(name), fieldData);
        }

        static bool IsSame(FieldDataBase? current, FieldDataBase data)
            => current != null && JsonConverterEx.SerializeObject(current) == JsonConverterEx.SerializeObject(data);

        //行のデータに当たる、今ある行 (保存済みの行を Id で)
        static Module? Find(IReadOnlyList<Module> existing, ModuleData row)
        {
            var id = (row.Fields.GetValueOrDefault(SystemFieldNames.Id) as IdFieldData)?.Value;
            return string.IsNullOrEmpty(id) ? null : existing.FirstOrDefault(e => !e.IsNewData && e.GetIdText() == id);
        }

        //添付ファイルの項目を外す (従属レコードの行の中まで)。JSON はファイルの中身を運ばないので、名前とキーだけ入れても別のレコードのファイルを指すことになる
        static void RemoveFiles(ModuleData data)
        {
            foreach (var key in data.Fields.Where(e => e.Value is FileFieldData).Select(e => e.Key).ToList()) data.Fields.Remove(key);
            foreach (var fieldData in data.Fields.Values)
            {
                foreach (var row in (fieldData as IOwnedRecordsData)?.GetOwnedRows() ?? []) RemoveFiles(row);
            }
        }
    }

    /// <summary>JSON を画面に入れた結果。</summary>
    internal sealed class JsonTransferResult
    {
        /// <summary>反映できたか。</summary>
        public bool Ok { get; init; }

        /// <summary>利用者に見せる文言 (反映できなかったときは理由)。</summary>
        public string Message { get; init; } = string.Empty;

        internal static JsonTransferResult Success(string message) => new() { Ok = true, Message = message };
        internal static JsonTransferResult Fail(string message) => new() { Message = message };
    }
}
