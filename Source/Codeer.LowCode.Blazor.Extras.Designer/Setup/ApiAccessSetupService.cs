using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;

namespace Codeer.LowCode.Blazor.Extras.Designer.Setup
{
    /// <summary>
    /// API アクセス許可 (外からのアクセスを人ごとに許す設定) のセットアップ。
    /// ログインユーザーのモジュールに、許可の項目 (BooleanField。オプションで選んだものだけ)・クライアント ID (キーを使うとき)・ApiAccessField・それらを守る PermissionField を足し、列を足す DDL (クライアント ID の一意制約込み) を返す。それだけ。
    /// - 選ばなかった許可は項目を作らず、ApiAccessField の役割を空にする (= 誰にも許さない)。つなぎ方 (キー・ログイン) と口 (REST・MCP) は 1 つずつ要る
    /// - つなぎ方も口も 1 つずつなら、チェックは口の 1 つだけにする (つなぎ方の役割にも同じ項目を指定する)
    /// - 冪等: ApiAccessField を置いたモジュールが既にあれば何もしない
    /// - 足す名前のフィールドが既にあれば、何も書かずに例外
    /// - 足した項目を書ける人は、管理者を表すフィールドの指定が無ければ「誰も満たさない」にする (本人が書き換えられると、自分に許可を出せるため)。
    ///   指定があれば、そのフィールドも同じ条件で守る (本人が自分を管理者にできないように)。
    ///   PermissionField は書き込み条件だけ (ログインユーザーのモジュールには、読み取り条件を持つものを置けない)。ほかの項目を書ける人は変えない
    /// - レイアウトには置かない (画面のどこに出すかは、アプリが決める)
    /// - DDL は雛形として返す (実行は呼び出し側でユーザーの確認を挟む)
    /// </summary>
    public static class ApiAccessSetupService
    {
        internal const string FieldName = "ApiAccess";
        internal const string ClientIdFieldName = "ApiClientId";
        internal const string AllowKeyFieldName = "AllowApiKey";
        internal const string AllowLoginFieldName = "AllowApiLogin";
        internal const string AllowRestFieldName = "AllowRestApi";
        internal const string AllowMcpFieldName = "AllowMcp";
        internal const string AllowWriteFieldName = "AllowApiWrite";
        internal const string PermissionFieldName = "ApiAccessPermission";

        public static SetupResult Run(DesignData designData, string designDir, ApiAccessSetupOptions options,
            DataSourceType dataSourceType, List<DbTableDefinition>? existingTables = null)
        {
            var module = GetLoginUserModule(designData);
            var result = new SetupResult();

            //許可はアプリに 1 つだけ
            var existing = designData.Modules.ToList().FirstOrDefault(e => e.Fields.OfType<ApiAccessFieldDesign>().Any())?.Name;
            if (existing != null)
            {
                result.SkippedModules.Add(existing);
                return result;
            }

            //認可サーバーは表を SQL で直接読む
            if (!IsSupported(dataSourceType)) throw new InvalidOperationException($"Data source '{module.DataSourceName}' ({dataSourceType}) of module '{module.Name}' is not an SQL data source.");
            if (string.IsNullOrWhiteSpace(module.DbTable) || module.Fields.OfType<QueryFieldDesign>().Any())
                throw new InvalidOperationException($"The login user module '{module.Name}' has no table. API access can be set only on a module with a table.");

            if (options.AdminField.Length != 0 && !module.Fields.OfType<BooleanFieldDesign>().Any(e => e.Name == options.AdminField))
                throw new InvalidOperationException($"'{options.AdminField}' is not a BooleanField of module '{module.Name}'.");

            if (!options.UseKey && !options.UseLogin) throw new InvalidOperationException("Select the access with a key or the access by signing in (at least one).");
            if (!options.UseRest && !options.UseMcp) throw new InvalidOperationException("Select REST API or MCP (at least one).");

            //つなぎ方も口も 1 つずつなら、チェックは口の 1 つだけにする (つなぎ方の役割にも同じ項目を指定する)
            var isSingle = options.UseKey != options.UseLogin && options.UseRest != options.UseMcp;
            var flags = new (bool Use, string Name, string DisplayName, string Column)[]
            {
                (options.UseKey && !isSingle, AllowKeyFieldName, "キーでのアクセスを許可", "allow_api_key"),
                (options.UseLogin && !isSingle, AllowLoginFieldName, "ログインでのアクセスを許可", "allow_api_login"),
                (options.UseRest, AllowRestFieldName, "REST アクセスを許可", "allow_rest_api"),
                (options.UseMcp, AllowMcpFieldName, "MCP アクセスを許可", "allow_mcp"),
                (options.UseWrite, AllowWriteFieldName, "書き込みを許可", "allow_api_write"),
            };
            var added = new List<FieldDesignBase>();
            added.AddRange(flags.Where(e => e.Use).Select(e => new BooleanFieldDesign { Name = e.Name, DisplayName = e.DisplayName, DbColumn = e.Column }));
            //空は NULL で保存する (長さ 0 の文字にすると、2 人目で一意制約に当たる)
            if (options.UseKey) added.Add(new TextFieldDesign { Name = ClientIdFieldName, DisplayName = "クライアント ID", DbColumn = "api_client_id", TextEditEmptyType = TextEditEmptyType.Null });
            var resource = options.UseRest ? AllowRestFieldName : AllowMcpFieldName;
            added.Add(new ApiAccessFieldDesign
            {
                Name = FieldName,
                AllowKeyField = !options.UseKey ? string.Empty : isSingle ? resource : AllowKeyFieldName,
                AllowLoginField = !options.UseLogin ? string.Empty : isSingle ? resource : AllowLoginFieldName,
                AllowRestField = options.UseRest ? AllowRestFieldName : string.Empty,
                AllowMcpField = options.UseMcp ? AllowMcpFieldName : string.Empty,
                AllowWriteField = options.UseWrite ? AllowWriteFieldName : string.Empty,
                ClientIdField = options.UseKey ? ClientIdFieldName : string.Empty,
                DbColumnSecretHash = options.UseKey ? "api_secret_hash" : string.Empty,
            });
            //許可の項目と、キーの発行 (クライアント ID・秘密) を書ける人を絞る。
            //管理者を表すフィールドも対象にする (本人が書き換えられると、自分を管理者にしてから許可を出せる)
            added.Add(new PermissionFieldDesign
            {
                Name = PermissionFieldName,
                TargetFields = [.. added.Select(e => e.Name), .. options.AdminField.Length != 0 ? new[] { options.AdminField } : []],
                WriteCondition = options.AdminField.Length != 0 ? CreateAdminCondition(module, options.AdminField) : CreateNobodyCondition(module),
            });

            var used = added.Select(e => e.Name).Where(name => module.Fields.Any(e => e.Name == name)).ToList();
            if (used.Count != 0) throw new InvalidOperationException($"Module '{module.Name}' already has the field(s): {string.Join(", ", used)}. Rename them before running this setup.");

            if (dataSourceType == DataSourceType.Oracle) UseUpperCaseNames(added);
            module.Fields.AddRange(added);
            TagSetupService.Save(designData, designDir, module);
            result.Notes.Add($"'{module.Name}' に API アクセス許可の項目を足しました: {string.Join(", ", added.Select(e => e.Name))}");

            foreach (var field in added) result.Ddl.AddRange(SetupDbMapping.CreateAlterAddForField(module, field, dataSourceType, existingTables));
            if (options.UseKey) result.Ddl.AddRange(CreateUniqueIndexDdl(module, dataSourceType));

            result.Notes.Add(CreateNextStepsNote(module, options, [.. added.OfType<BooleanFieldDesign>().Select(e => e.Name)]));
            return result;
        }

        /// <summary>ログインユーザーのモジュール (アプリ設定の CurrentUserModuleDesignName)。決まっていなければ、何も書く前に例外。</summary>
        internal static ModuleDesign GetLoginUserModule(DesignData designData)
        {
            var name = designData.AppSettings.CurrentUserModuleDesignName;
            if (string.IsNullOrEmpty(name))
                throw new InvalidOperationException("The login user module (CurrentUserModuleDesignName of the app settings) is not set. Set it before running this setup.");
            return designData.Modules.Find(name)
                ?? throw new InvalidOperationException($"The login user module '{name}' (CurrentUserModuleDesignName of the app settings) does not exist.");
        }

        //項目の権限の条件は、操作する人 (CurrentUser) の項目で書く
        static ModuleMatchCondition CreateAdminCondition(ModuleDesign module, string adminField) => new()
        {
            ModuleName = module.Name,
            Condition = new FieldValueMatchCondition
            {
                SearchTargetVariable = $"{SystemFieldNames.CurrentUser}.{adminField}.Value", Comparison = MatchComparison.Equal, Value = new BooleanValue { Value = true },
            },
        };

        //誰も満たさない条件 (ユーザーの Id がこの値になることは無い)
        static ModuleMatchCondition CreateNobodyCondition(ModuleDesign module) => new()
        {
            ModuleName = module.Name,
            Condition = new FieldValueMatchCondition
            {
                SearchTargetVariable = $"{SystemFieldNames.CurrentUser}.{module.Fields.OfType<IdFieldDesign>().FirstOrDefault()?.Name ?? "Id"}.Value",
                Comparison = MatchComparison.Equal, Value = new StringValue { Value = "__nobody__" },
            },
        };

        internal static bool IsSupported(DataSourceType type)
            => type is DataSourceType.SQLite or DataSourceType.PostgreSQL or DataSourceType.SQLServer or DataSourceType.MySQL or DataSourceType.Oracle;

        //Oracle は、引用符なしで作った列の名前を大文字にする。設計の名前は大文字・小文字まで同じでないと当たらない
        static void UseUpperCaseNames(List<FieldDesignBase> fields)
        {
            foreach (var field in fields.OfType<DbValueFieldDesignBase>()) field.DbColumn = field.DbColumn.ToUpperInvariant();
            var access = fields.OfType<ApiAccessFieldDesign>().Single();
            access.DbColumnSecretHash = access.DbColumnSecretHash.ToUpperInvariant();
        }

        //クライアント ID の一意制約。まだ発行していない行 (NULL) は何行あってもよい (SQL Server は NULL も 1 行しか許さないので、絞り込みを付ける)。
        //SQL Server と MySQL は、長さの決まった列に直してから張る
        static List<string> CreateUniqueIndexDdl(ModuleDesign module, DataSourceType dataSourceType)
        {
            var field = module.Fields.OfType<ApiAccessFieldDesign>().Single();
            var column = module.Fields.OfType<TextFieldDesign>().Single(e => e.Name == field.ClientIdField).DbColumn;
            var table = module.DbTable;
            //表の名前にスキーマが付いていても、索引の名前に使えるようにする
            var create = $"CREATE UNIQUE INDEX ux_{table.Replace('.', '_')}_{column} ON {table} ({column})";
            return dataSourceType switch
            {
                DataSourceType.SQLServer => [$"ALTER TABLE {table} ALTER COLUMN {column} NVARCHAR(200);", $"{create} WHERE {column} IS NOT NULL;"],
                DataSourceType.MySQL => [$"ALTER TABLE {table} MODIFY {column} VARCHAR(200);", $"{create};"],
                _ => [$"{create};"],
            };
        }

        static string CreateNextStepsNote(ModuleDesign module, ApiAccessSetupOptions options, string[] flagNames)
        {
            var steps = new List<string>
            {
                $"DDL を実行して、{module.DbTable} に列を足す。",
                "許可を書ける人: " + (options.AdminField.Length != 0
                    ? $"{module.Name} の {options.AdminField} がオンの人だけが、許可の項目と {options.AdminField} を書き換え、キーを発行できます ({PermissionFieldName} の書き込み条件)"
                    : $"今は誰も許可を書き換えられません。{PermissionFieldName} の書き込み条件を、管理者だけが満たす条件 (CurrentUser の項目で書く) に設定し、条件が見る項目も対象に足してください")
                    + "。\n   許可の項目や、条件が見る項目 (管理者の印) を本人が書き換えられると、自分に許可を出せます。",
                $"{module.Name} の詳細のレイアウトに、許可の項目 ({string.Join("・", flagNames)}) を置く。"
                    + (options.UseKey ? $"\n   キーを発行するなら {ClientIdFieldName} と {FieldName} (キーを発行するボタン) も置く。" : string.Empty),
            };
            if (options.UseKey) steps.Add("人でない相手 (夜間のバッチ・ほかの業務システム) には、その連携のためのユーザーを作り、要る権限だけを付けて、キーを発行する。");
            steps.Add("サーバー: ホストの appsettings で API・MCP の口を有効にする (docs/OAuthServer.md)。");
            return "次の手順で仕上げてください:\n" + string.Join("\n", steps.Select((e, i) => $"{i + 1}. {e}"))
                + $"\nチェックの入っていない人は、外からはつなげません。選ばなかった許可 ({FieldName} の空の役割) は、誰にも使わせません。";
        }
    }
}
