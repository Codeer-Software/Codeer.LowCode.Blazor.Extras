using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using System.IO;

namespace Codeer.LowCode.Blazor.Extras.Designer.Setup
{
    /// <summary>
    /// API クライアント (人がログインせずに API・MCP へつなぐプログラム) の登録のセットアップ。
    /// 登録のモジュール (ApiClientField を置いたもの) をテンプレート (Example の ApiClient) から生成し、テーブル作成 DDL (クライアント ID の一意制約込み) を返す。それだけ。
    /// - 冪等: 同名モジュールか、ApiClientField を置いたモジュールが既にあれば生成しない
    /// - 書き込み可能ユーザー条件は、管理者を表すフィールドの指定が無ければ「誰も満たさない」にする (このモジュールに書ける人は、好きなユーザーとして動くプログラムを作れるため)
    /// - 管理者を表すフィールドの指定があれば、閲覧可能ユーザー条件も同じにする (連携の名前・動くユーザー・クライアント ID を、一般の利用者に見せない)
    /// - DDL は雛形として返す (実行は呼び出し側でユーザーの確認を挟む)
    /// </summary>
    public static class ApiClientSetupService
    {
        const string TemplateModuleName = "ApiClient";

        public static SetupResult Run(DesignData designData, string designDir, ApiClientSetupOptions options,
            DataSourceType dataSourceType, List<DbTableDefinition>? existingTables = null)
        {
            //動くユーザーのリンク先は、ログインユーザーのモジュールだけ (ほかのモジュールへのリンクはデザインチェックのエラーになる)
            var userModule = GetLoginUserModule(designData);
            if (options.UserModuleName != userModule.Name)
                throw new InvalidOperationException($"'{options.UserModuleName}' is not the login user module. The user module must be '{userModule.Name}' (CurrentUserModuleDesignName of the app settings).");

            var result = new SetupResult();
            var moduleName = options.ModuleName;

            //登録のモジュールはアプリに 1 つだけ
            var existing = designData.Modules.ToList().FirstOrDefault(e => e.Fields.OfType<ApiClientFieldDesign>().Any())?.Name;
            if (existing != null || designData.Modules.Find(moduleName) != null || File.Exists(Path.Combine(designDir, "Modules", $"{moduleName}.mod.json")))
            {
                result.SkippedModules.Add(existing ?? moduleName);
                return result;
            }

            //認可サーバーは表を SQL で直接読む
            if (!IsSupported(dataSourceType)) throw new InvalidOperationException($"Data source '{options.DataSourceName}' ({dataSourceType}) is not an SQL data source.");
            if (options.AdminField.Length != 0 && !userModule.Fields.OfType<BooleanFieldDesign>().Any(e => e.Name == options.AdminField))
                throw new InvalidOperationException($"'{options.AdminField}' is not a BooleanField of module '{options.UserModuleName}'.");

            var nameMap = new Dictionary<string, string> { [TemplateModuleName] = moduleName };
            if (options.UserModuleName != ModuleTemplateEngine.TemplateUserModule)
                nameMap[ModuleTemplateEngine.TemplateUserModule] = options.UserModuleName;

            var json = ModuleTemplateEngine.RewriteModuleJson(
                SetupTemplates.Load($"{TemplateModuleName}.mod.json"),
                moduleName, options.TableName, options.DataSourceName, nameMap, options.UserDisplayNameField);

            //型付きで読み直して正規化する (プロパティ名・型の崩れをここで検出し、デザイナ保存と同じ形で書き出す)
            var module = JsonConverterEx.DeserializeObject<ModuleDesign>(json)
                ?? throw new InvalidOperationException($"Broken template: {TemplateModuleName}");
            //登録できる人と読める人は、テンプレートの中身に頼らずにここで決める
            if (options.AdminField.Length != 0)
            {
                module.UserWriteCondition = CreateAdminCondition(options);
                module.UserReadCondition = CreateAdminCondition(options);
            }
            else
            {
                module.UserWriteCondition = CreateNobodyCondition(userModule);
                module.UserReadCondition = new ModuleMatchCondition();
            }
            if (dataSourceType == DataSourceType.Oracle) UseUpperCaseNames(module);
            ApprovalFlowSetupService.SaveDesignJson(designData, designDir, "Modules", $"{moduleName}.mod.json", module);
            var script = ModuleTemplateEngine.RewriteScript(SetupTemplates.Load($"{TemplateModuleName}.mod.cs"), nameMap);
            ApprovalFlowSetupService.SaveDesignFile(designDir, "Modules", $"{moduleName}.mod.cs", script);
            designData.Scripts[moduleName] = script;
            result.CreatedModules.Add(moduleName);

            var ddl = module.CreateDDL(dataSourceType, existingTables);
            result.Ddl.AddRange(ddl);
            if (ddl.Any(e => e.StartsWith("CREATE TABLE"))) result.Ddl.AddRange(CreateUniqueIndexDdl(module, dataSourceType));

            if (options.AddPageFrameLink)
            {
                ApprovalFlowSetupService.AddPageFrameLinks(designData, designDir,
                    new List<(string, string, Action<PageLink>?)> { ("API クライアント", moduleName, ConfigureList) }, result);
            }
            result.Notes.Add(CreateNextStepsNote(options));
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

        static ModuleMatchCondition CreateAdminCondition(ApiClientSetupOptions options) => new()
        {
            ModuleName = options.UserModuleName,
            Condition = new FieldValueMatchCondition
            {
                SearchTargetVariable = options.AdminField + ".Value", Comparison = MatchComparison.Equal, Value = new BooleanValue { Value = true },
            },
        };

        //誰も満たさない条件 (ユーザーの Id がこの値になることは無い)
        static ModuleMatchCondition CreateNobodyCondition(ModuleDesign userModule) => new()
        {
            ModuleName = userModule.Name,
            Condition = new FieldValueMatchCondition
            {
                SearchTargetVariable = (userModule.Fields.OfType<IdFieldDesign>().FirstOrDefault()?.Name ?? "Id") + ".Value",
                Comparison = MatchComparison.Equal, Value = new StringValue { Value = "__nobody__" },
            },
        };

        internal static bool IsSupported(DataSourceType type)
            => type is DataSourceType.SQLite or DataSourceType.PostgreSQL or DataSourceType.SQLServer or DataSourceType.MySQL or DataSourceType.Oracle;

        //Oracle は、引用符なしで作った表と列の名前を大文字にする。設計の名前は大文字・小文字まで同じでないと当たらない
        static void UseUpperCaseNames(ModuleDesign module)
        {
            module.DbTable = module.DbTable.ToUpperInvariant();
            foreach (var field in module.Fields.OfType<DbValueFieldDesignBase>()) field.DbColumn = field.DbColumn.ToUpperInvariant();
            var client = module.Fields.OfType<ApiClientFieldDesign>().Single();
            client.DbColumnSecretHash = client.DbColumnSecretHash.ToUpperInvariant();
        }

        //クライアント ID の一意制約。まだ発行していない行 (NULL) は何行あってもよい (SQL Server は NULL も 1 行しか許さないので、絞り込みを付ける)。
        //SQL Server と MySQL は、長さの決まった列に直してから張る
        static List<string> CreateUniqueIndexDdl(ModuleDesign module, DataSourceType dataSourceType)
        {
            var field = module.Fields.OfType<ApiClientFieldDesign>().Single();
            var column = module.Fields.OfType<TextFieldDesign>().Single(e => e.Name == field.ClientIdField).DbColumn;
            var table = module.DbTable;
            var create = $"CREATE UNIQUE INDEX ux_{table}_{column} ON {table} ({column})";
            return dataSourceType switch
            {
                DataSourceType.SQLServer => [$"ALTER TABLE {table} ALTER COLUMN {column} NVARCHAR(200);", $"{create} WHERE {column} IS NOT NULL;"],
                DataSourceType.MySQL => [$"ALTER TABLE {table} MODIFY {column} VARCHAR(200);", $"{create};"],
                _ => [$"{create};"],
            };
        }

        static void ConfigureList(PageLink link)
        {
            link.ListPageDesign.UseNavigateToCreate = true;
            if (link.ListPageDesign.ListFieldDesign is not ListFieldDesign list) return;
            list.CanNavigateToDetail = true;
            list.CanCreate = false;
            list.CanUpdate = false;
            list.CanDelete = true;
        }

        static string CreateNextStepsNote(ApiClientSetupOptions options)
            => $"""
                API クライアントの登録のモジュールを生成しました。次の手順で仕上げてください:
                1. 登録できる人: {(options.AdminField.Length == 0
                    ? $"今は誰も登録できません。{options.ModuleName} の UserWriteCondition を、管理者だけが満たす条件に変えてください。閲覧も管理者に絞ってください (今は、登録の内容 = 連携の名前・動くユーザー・クライアント ID を、ログインした全員が読めます。UserReadCondition に同じ条件を入れます)"
                    : $"{options.UserModuleName} の {options.AdminField} がオンの人だけが登録と閲覧をできます ({options.ModuleName} の UserWriteCondition と UserReadCondition)。{options.AdminField} を本人が書き換えられないことを確かめてください")}。
                   このモジュールに書ける人は、好きなユーザーとして動くプログラムを作れます。
                2. 動くユーザー: 連携ごとに専用のユーザーを作り、その連携に要る権限だけを付けます。管理者を選ばないでください。
                3. サーバー: ホストの appsettings で API・MCP の口を有効にします (docs/OAuthServer.md)。
                """;
    }
}
