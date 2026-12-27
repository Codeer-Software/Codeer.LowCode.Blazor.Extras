using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.Server.RestApi;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Text;

namespace Codeer.LowCode.Blazor.Extras.Server.AI.Chat.DesignKnowledge
{
    /// <summary>
    /// デザイン定義 (DesignData) を AI が読める文章に要約する。JSON を丸ごと渡すと大きすぎるので、
    /// 業務の意味に効くものだけを抜く: モジュール名・表・データソース、フィールドの表示名と型と DB 列、候補値 (コード → 名称)、
    /// リンク (結合の相手とキー)、システム項目 (Id / 論理削除)、行の閲覧条件の有無、スクリプト。
    /// QueryField の SQL はデザインプロジェクトの .sql ファイルにあり実行エンジン専用のバッファに読まれるだけなので出さない (AI はスキーマと定義から自分で SQL を書く)。
    /// <para>
    /// showDbNames = DB の名前 (データソース・表・列) と、SQL を書くための注意 (論理削除の列・行の閲覧条件) を出すか。SQL を書く Agent だけ true。
    /// false のときに出すのは、本体が画面へ送るデザインと同じ範囲 (本体は画面へ送るデザインから DB の名前を伏せる)。
    /// isVisible = 一覧と詳細に出すモジュールの絞り (null なら全部)。出さないモジュールは「無い」のと同じ扱いにする。
    /// </para>
    /// </summary>
    internal static class DesignDescriber
    {
        /// <summary>現在のユーザーが使えるモジュールの一覧。できる操作が付く。</summary>
        /// <param name="modules">使えるモジュール (<see cref="AppMetadataBuilder.ListAsync"/>)</param>
        /// <param name="includesScreens">画面を使う相手への説明か (<see cref="AppMetadataBuilder"/>)</param>
        public static string ListModules(DesignData design, IReadOnlyList<ModuleMetadata> modules, bool includesScreens)
        {
            var visible = modules.ToDictionary(e => e.Name);
            return ListModules(design, showDbNames: false, module => visible.ContainsKey(module.Name), visible, includesScreens);
        }

        /// <summary>モジュール一覧 (小さい。プロンプトに常時入れられる量を目指す)。</summary>
        public static string ListModules(DesignData design, bool showDbNames = true, Func<ModuleDesign, bool>? isVisible = null)
            => ListModules(design, showDbNames, isVisible, null, includesScreens: true);

        static string ListModules(DesignData design, bool showDbNames, Func<ModuleDesign, bool>? isVisible, Dictionary<string, ModuleMetadata>? metadata, bool includesScreens)
        {
            var sb = new StringBuilder();
            sb.Append("モジュール (").Append(includesScreens ? "アプリの画面 / データの単位" : "データの単位").AppendLine(") の一覧。詳細は describe_module で取る。");
            foreach (var name in design.Modules.GetModuleNames())
            {
                var module = design.Modules.Find(name);
                if (module == null || isVisible?.Invoke(module) == false) continue;
                sb.Append("- ").Append(module.Name);
                AppendTitle(sb, design, module);
                if (includesScreens && string.IsNullOrEmpty(module.DbTable))
                    sb.Append(": 表なし (画面や集計のみ)");
                else if (showDbNames)
                    sb.Append(": 表 ").Append(module.DbTable).Append(string.IsNullOrEmpty(module.DataSourceName) ? "" : " @ " + module.DataSourceName);
                if (metadata != null && metadata[module.Name] is { HasRecords: not false } described) sb.Append(": ").Append(Operations(described));
                var links = module.Fields.OfType<LinkFieldDesign>().Select(l => l.SearchCondition.ModuleName)
                    .Where(n => !string.IsNullOrEmpty(n) && (isVisible == null || design.Modules.Find(n) is { } target && isVisible(target))).Distinct().ToList();
                if (links.Count > 0) sb.Append("; リンク先: ").Append(string.Join(", ", links));
                var urls = ModulePages.Urls(design.PageFrames, module);
                if (urls != null) sb.Append("; URL ").Append(urls.Value.List ?? urls.Value.Detail);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        static void AppendTitle(StringBuilder sb, DesignData design, ModuleDesign module)
        {
            var title = ModulePages.Title(design.PageFrames, module);
            if (title != null) sb.Append(" (").Append(title).Append(')');
        }

        //できる操作
        static string Operations(ModuleMetadata module)
        {
            var operations = new[] { (module.CanRead, "参照"), (module.CanCreate, "追加"), (module.CanUpdate, "更新"), (module.CanDelete, "削除") }.Where(e => e.Item1).Select(e => e.Item2).ToList();
            return module.CanRead && operations.Count == 1 ? "参照だけ" : string.Join("・", operations) + "できる";
        }

        /// <summary>現在のユーザーから見た 1 モジュールの詳細。読めない項目は出さず、値の制約が付く。見つからない・使えないなら null。</summary>
        public static async Task<string?> DescribeModuleAsync(DesignData design, string moduleName, int maxScriptChars, IMetadataAccess access, bool includesScreens)
        {
            var builder = new AppMetadataBuilder(design, design.PageFrames, access, includesScreens);
            ModuleDesign? module = null;
            foreach (var e in FindModules(design, moduleName))
            {
                if (!await builder.IsVisibleAsync(e)) continue;
                module = e;
                break;
            }
            if (module == null || await builder.DescribeAsync(module.Name) is not { } metadata) return null;

            //値を持つのに説明に無い項目は、読めないか、サーバーだけが使うもの。値を持たない部品 (ボタンなど) と保存されない項目は、画面を使う相手にだけ書く
            var fields = metadata.Fields!.ToDictionary(e => e.Name);
            var hidden = new HashSet<string>();
            foreach (var field in module.Fields.Where(e => !fields.ContainsKey(e.Name)))
                if (!includesScreens || FieldRules.HasColumn(field) || field is ModuleFieldDesign or IChildRecordsFieldDesign || metadata.CanRead && !await access.CanReadAsync(module, field)) hidden.Add(field.Name);
            return DescribeModule(design, module, maxScriptChars, showDbNames: false, isVisible: null, metadata, e => !hidden.Contains(e.Name));
        }

        static ModuleDesign? FindModule(DesignData design, string moduleName, Func<ModuleDesign, bool>? isVisible)
            => FindModules(design, moduleName).FirstOrDefault(e => isVisible?.Invoke(e) != false);

        //名前に当たるモジュール (同じ名前 → 大文字小文字の違い → 画面の呼び名の順)。先に当たれば残りのモジュールは読まない
        static IEnumerable<ModuleDesign> FindModules(DesignData design, string moduleName)
        {
            var names = design.Modules.GetModuleNames();
            return names.Where(e => e == moduleName)
                .Concat(names.Where(e => string.Equals(e, moduleName, StringComparison.OrdinalIgnoreCase)))
                .Select(design.Modules.Find).OfType<ModuleDesign>()
                .Concat(names.Select(design.Modules.Find).OfType<ModuleDesign>().Where(e => ModulePages.Title(design.PageFrames, e) == moduleName));
        }

        /// <summary>1 モジュールの詳細。見つからなければ null。</summary>
        public static string? DescribeModule(DesignData design, string moduleName, int maxScriptChars, bool showDbNames = true, Func<ModuleDesign, bool>? isVisible = null)
            => FindModule(design, moduleName, isVisible) is { } module ? DescribeModule(design, module, maxScriptChars, showDbNames, isVisible, null, null) : null;

        static string DescribeModule(DesignData design, ModuleDesign module, int maxScriptChars, bool showDbNames, Func<ModuleDesign, bool>? isVisible, ModuleMetadata? metadata, Func<FieldDesignBase, bool>? isShown)
        {
            var sb = new StringBuilder();
            sb.Append("# モジュール ").Append(module.Name);
            AppendTitle(sb, design, module);
            sb.AppendLine();
            //HasRecords が null = レコードを読み書きする口への説明 (レコードを持つモジュールしか出ない)
            if (metadata is not { HasRecords: null } && string.IsNullOrEmpty(module.DbTable))
                sb.AppendLine("表: なし (DB に保存しないモジュール)");
            else if (showDbNames)
                sb.Append("表: ").Append(module.DbTable).Append(string.IsNullOrEmpty(module.DataSourceName) ? "" : " (データソース " + module.DataSourceName + ")").AppendLine();

            //SQL を書くための注意。SQL を書かない Agent では、論理削除も行の条件も読み出しの側で効くので出さない
            if (showDbNames)
            {
                var logicalDelete = module.Fields.FirstOrDefault(f => f.Name == SystemFieldNames.LogicalDelete) as DbValueFieldDesignBase;
                if (logicalDelete != null && !string.IsNullOrEmpty(logicalDelete.DbColumn))
                    sb.Append("論理削除: 列 ").Append(logicalDelete.DbColumn).AppendLine(" が真の行は削除済みとして扱う (通常は集計から除く)");
                if (module.DataReadCondition?.Condition != null)
                    sb.AppendLine("行の閲覧条件: あり (画面ではユーザーに応じて行が絞られる。SQL では絞られないので注意)");
            }
            var urls = ModulePages.Urls(design.PageFrames, module);
            if (urls != null)
            {
                var idColumn = (module.Fields.FirstOrDefault(f => f.Name == SystemFieldNames.Id) as DbValueFieldDesignBase)?.DbColumn;
                sb.Append("画面 URL: ").Append(string.Join(" / ", new[] { ("一覧", urls.Value.List), ("詳細", urls.Value.Detail) }.Where(e => e.Item2 != null).Select(e => e.Item1 + " " + e.Item2)));
                if (showDbNames && !string.IsNullOrEmpty(idColumn) && urls.Value.Detail != null) sb.Append(" ({Id} は列 ").Append(idColumn).Append(" の値)");
                sb.AppendLine();
            }
            if (metadata is { HasRecords: not false }) AppendOperations(sb, metadata);

            sb.AppendLine();
            sb.AppendLine(showDbNames ? "## フィールド (名前 [表示名] 型, DB 列, 補足)" : "## フィールド (名前 [表示名] 型, 補足)");
            var facts = metadata?.Fields?.ToDictionary(e => e.Name);
            foreach (var field in module.Fields.Where(e => isShown?.Invoke(e) != false))
            {
                var type = field.GetType().Name.Replace("FieldDesign", "");
                var column = (field as DbValueFieldDesignBase)?.DbColumn;
                var display = facts?.GetValueOrDefault(field.Name)?.Label ?? (field as ValueFieldDesignBase)?.DisplayName;
                sb.Append("- ").Append(field.Name);
                if (!string.IsNullOrEmpty(display) && display != field.Name) sb.Append(" [").Append(display).Append(']');
                sb.Append(' ').Append(type);
                if (showDbNames && !string.IsNullOrEmpty(column)) sb.Append(", 列 ").Append(column);
                else if (showDbNames && FieldRules.IsMultiple(field)) sb.Append(", 列 ").Append(string.Join(", ", FieldRules.Columns(field).Select(e => $"{e.Column} ({e.Member!.Name})")));
                if (facts == null ? field is ValueFieldDesignBase { IsRequired: true } : facts.GetValueOrDefault(field.Name) is { Required: true }) sb.Append(", 必須");
                var candidates = facts != null && field is RadioGroupFieldDesign ? FieldRules.Candidates(design, module, field).Select(Text).ToList() : Candidates(design, field);
                if (candidates.Count > 0) sb.Append(", 候補値: ").Append(string.Join(", ", candidates));
                if (facts != null)
                {
                    if (facts.GetValueOrDefault(field.Name)?.Link is { } target) AppendLink(sb, target.Module, target.ValueField, target.DisplayField);
                }
                else if (field is LinkFieldDesign link && !string.IsNullOrEmpty(link.SearchCondition.ModuleName)
                    && (isVisible == null || design.Modules.Find(link.SearchCondition.ModuleName) is { } destination && isVisible(destination)))
                    AppendLink(sb, link.SearchCondition.ModuleName, string.IsNullOrEmpty(link.ValueVariable) ? SystemFieldNames.Id : link.ValueVariable, link.DisplayTextVariable);
                if (field is SemanticSearchFieldDesign { HasColumns: true } semantic)
                {
                    //現在のユーザーに見えない項目の名前は出さない
                    var sources = semantic.SourceFields.Where(e => facts == null || facts.ContainsKey(e)).ToList();
                    var text = semantic.SourceFields.Count == 0 ? " [入力項目全部]" : sources.Count == 0 ? string.Empty : $" [{string.Join(", ", sources)}]";
                    sb.Append(", 意味検索の項目 (Like にスペース区切りのキーワードで、文章にした項目").Append(text).Append(" を横断してすべての語を含む行に絞れる。値は読めない)");
                }
                else if (facts?.GetValueOrDefault(field.Name) is { } fact) AppendFacts(sb, fact);
                else if (facts != null && field is ValueFieldDesignBase && !FieldRules.IsSystem(field.Name)) sb.Append(", 保存されない (読み書きの対象ではない)");
                sb.AppendLine();
            }

            if (design.Scripts.TryGetValue(module.Name, out var script) && !string.IsNullOrWhiteSpace(script))
            {
                sb.AppendLine();
                sb.AppendLine("## スクリプト (画面のロジック。計算や状態の決まりが書いてある)");
                sb.AppendLine("```csharp");
                sb.AppendLine(script.Length > maxScriptChars ? script[..maxScriptChars] + "\n// … (以下省略)" : script.TrimEnd());
                sb.AppendLine("```");
            }
            return sb.ToString();
        }

        static void AppendOperations(StringBuilder sb, ModuleMetadata module)
        {
            sb.Append("操作: ").Append(Operations(module));
            if (module.Conditional) sb.Append(" (更新・削除できるかはレコードの内容でも変わる)");
            sb.AppendLine();
            sb.AppendLine(module.IdInput switch
            {
                IdInputs.Auto => "Id: 自動で決まる",
                IdInputs.Manual => "Id: 追加するときに fields の Id に書く",
                IdInputs.Composite => "Id: " + (module.IdFields == null ? "ほかの項目" : string.Join(", ", module.IdFields)) + " の値から決まる",
                _ => "Id: 無い (1 件ずつの参照・更新・削除はできない)",
            });
            if (module.Versioned && (module.CanUpdate || module.CanDelete)) sb.AppendLine("版: あり (更新・削除には、読んだときの version が要る)");
            if (module.MaxReadCount is { } count) sb.Append("一度に読める最大件数: ").Append(count).AppendLine();
        }

        //値の制約と、書けるか。型・必須・候補値・リンクはその前に出ている
        static void AppendFacts(StringBuilder sb, FieldMetadata field)
        {
            if (field.MaxLength is { } length) sb.Append(", ").Append(length).Append(" 文字まで");
            if (field.Min != null || field.Max != null) sb.Append(", 範囲 ").Append(Number(field.Min)).Append(" ～ ").Append(Number(field.Max));
            if (field.Decimals is { } decimals) sb.Append(decimals == 0 ? ", 整数" : $", 小数 {decimals} 桁まで");
            if (field.Type == FieldTypes.DateTime) sb.Append(field.Utc ? ", UTC の日時" : $", サーバーの現地時刻 ({ServerTimeZone.Name} {ServerTimeZone.Offset})");
            if (field is { Type: FieldTypes.Time, Utc: true }) sb.Append(", UTC の時刻");
            if (field.Keys is { Count: > 0 } keys) sb.Append(", キー: ").Append(string.Join(", ", keys.Select(e => e.Key)));
            if (field.File is { } file)
            {
                sb.Append(", ").Append(file.MaxSize).Append(" バイトまで");
                if (file.Extensions != null) sb.Append(", 拡張子 ").Append(string.Join(" ", file.Extensions));
            }
            if (field.Module != null) sb.Append(", 埋め込み → ").Append(field.Module);
            if (field.List is { } list)
            {
                if (list.Module != null) sb.Append(", 行 → ").Append(list.Module);
                var operations = new[] { (list.CanCreate, "追加"), (list.CanUpdate, "更新"), (list.CanDelete, "削除") }.Where(e => e.Item1).Select(e => e.Item2).ToList();
                if (operations.Count > 0) sb.Append(list.WholeReplace ? ", 書いた行が全部になる (書かない行は消える)" : ", 行を" + string.Join("・", operations) + "できる");
                if (list.PresetFields != null) sb.Append(", 行の ").Append(string.Join(", ", list.PresetFields)).Append(" は書かなくてよい (一覧の条件の値が入る)");
            }
            if (field.ReadOnly) sb.Append(", 書けない");
            if (field.CreateOnly) sb.Append(", 追加のときだけ書ける");
            if (field.Readable == false) sb.Append(", 値は読めない");
            if (field.Conditional) sb.Append(", 読める・書けるかはレコードの内容でも変わる");

            if (field.Members != null) sb.Append(", 値を複数持つ (値は { 名前: 値 }。条件・並び・集計では「").Append(field.Name).Append(".名前」と書く)");

            //列に JSON で持つ一覧の行の項目と、値を複数持つ項目の中の値
            foreach (var column in field.List?.Fields ?? field.Members ?? [])
            {
                sb.AppendLine().Append("  - ").Append(column.Name);
                if (column.Label != null) sb.Append(" [").Append(column.Label).Append(']');
                sb.Append(' ').Append(column.Type);
                if (column.Required) sb.Append(", 必須");
                if (column.Candidates != null) sb.Append(", 候補値: ").Append(string.Join(", ", column.Candidates.Select(e => e.Text == e.Value ? e.Value : $"{e.Value}={e.Text}")));
                AppendFacts(sb, column);
            }

            static string? Number(decimal? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        static void AppendLink(StringBuilder sb, string module, string? value, string? display)
        {
            sb.Append(", リンク → ").Append(module);
            if (!string.IsNullOrEmpty(value)) sb.Append('.').Append(value);
            if (!string.IsNullOrEmpty(display)) sb.Append(" (表示は ").Append(display).Append(')');
        }

        static string Text(FieldCandidate candidate) => candidate.Text == null ? candidate.Value : $"{candidate.Value}={candidate.Text}";

        /// <summary>候補値の一覧。"値=表示名" の形 (表示名の無い候補は値だけ)。</summary>
        public static List<string> Candidates(DesignData? design, FieldDesignBase field)
            => field is SelectFieldDesign ? FieldRules.Candidates(design, null, field).Select(Text).ToList() : [];
    }
}
