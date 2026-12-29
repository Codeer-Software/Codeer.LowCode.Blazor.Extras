using Codeer.LowCode.Blazor.Designer.Extensibility;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.SystemSettings;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Designer.Setup
{
    /// <summary>
    /// セットアップの headless CLI verb (CCFD = Claude Code からも同じ生成を呼べる)。
    ///
    /// approval-setup:
    ///   &lt;designer.exe&gt; approval-setup "&lt;projectDir&gt;" [--data-source &lt;name&gt;] [--user-module AppUser]
    ///     [--user-name-field <表示名フィールド>] [--user-email-field Email] [--route standard|none] [--no-mail] [--no-pageframe] [--ddl-out "&lt;path.sql&gt;"]
    ///   (承認モジュール群を生成するだけ。申請書側 (ApprovalFlowField / OnBuildRoute) はデザイナで行う。
    ///    --no-mail = 通知メールを含めない。メール側の準備は先に mail-setup で行う)
    ///
    /// mail-setup:
    ///   &lt;designer.exe&gt; mail-setup "&lt;projectDir&gt;" [--no-history] [--history-name MailHistory]
    ///     [--no-history-detail] [--history-detail-name MailHistoryDetail] [--data-source &lt;name&gt;]
    ///     [--no-pageframe] [--ddl-out "&lt;path.sql&gt;"]
    ///
    /// edit-history-setup:
    ///   &lt;designer.exe&gt; edit-history-setup "&lt;projectDir&gt;" [--history-name EditHistory] [--data-source &lt;name&gt;]
    ///     [--user-module AppUser] [--user-name-field <表示名フィールド>] [--no-enum] [--no-pageframe] [--ddl-out "&lt;path.sql&gt;"]
    ///   (履歴モジュール (契約・復活ボタン・対象リンク同梱) と対象モジュール enum を生成するだけ。
    ///    対象モジュールへの EditHistoryField の配置はデザイナで行う。--no-enum = ModuleName を素の名前で運用)
    ///
    /// audit-log-setup:
    ///   &lt;designer.exe&gt; audit-log-setup "&lt;projectDir&gt;" [--module-name AuditLog] [--table audit_log] [--data-source &lt;name&gt;]
    ///     [--user-module AppUser] [--user-name-field <表示名フィールド>] [--no-pageframe] [--ddl-out "&lt;path.sql&gt;"]
    ///   (監査ログのテーブルを閲覧するモジュールと、テーブル作成 DDL (日時のインデックス込み) を生成するだけ。
    ///    記録の有効化はホストの appsettings。--table / --data-source は appsettings の AuditLog.Database と同じにする)
    ///
    /// tag-setup:
    ///   &lt;designer.exe&gt; tag-setup "&lt;projectDir&gt;" --target &lt;Module&gt; [--ddl-out "&lt;path.sql&gt;"]
    ///   (タグ付けモジュール &lt;Module&gt;Tags (OwnerId + タグ名) を生成し、対象モジュールに TagField Tags を足す (同名の結び付きなしの TagField は結び付ける)。
    ///    データソースは対象モジュールと同じ。画面への配置はデザイナで行う)
    ///
    /// api-access-setup:
    ///   &lt;designer.exe&gt; api-access-setup "&lt;projectDir&gt;" [--admin-field <管理者を表す BooleanField>] [--items key,login,rest,mcp,write] [--ddl-out "&lt;path.sql&gt;"]
    ///   (外からのアクセス (REST API・MCP) を人ごとに許す項目を、アプリ設定のログインユーザーのモジュールに足し、列を足す DDL を生成するだけ (未設定ならエラー)。
    ///    --admin-field を省くと、項目の権限の書き込み条件を設定し直すまで誰も許可を書き換えられない)
    ///
    /// --user-name-field の既定は UserModuleFields.DefaultDisplayNameField (Name があればそれ、無ければログインアカウント契約の DisplayName の役割)。
    /// DDL は実行しない (--ddl-out へ書き出し、適用は sql verb またはユーザーが行う)。
    /// 終了コード: 0 = 成功 / 2 = 失敗。
    /// </summary>
    internal static class SetupCli
    {
        internal const string ApprovalVerb = "approval-setup";
        internal const string MailVerb = "mail-setup";
        internal const string EditHistoryVerb = "edit-history-setup";
        internal const string AuditLogVerb = "audit-log-setup";
        internal const string TagVerb = "tag-setup";

        internal const string ApiAccessVerb = "api-access-setup";

        internal static void Register()
        {
            HeadlessCliVerbs.Register(ApprovalVerb, RunApproval);
            HeadlessCliVerbs.Register(MailVerb, RunMail);
            HeadlessCliVerbs.Register(EditHistoryVerb, RunEditHistory);
            HeadlessCliVerbs.Register(AuditLogVerb, RunAuditLog);
            HeadlessCliVerbs.Register(TagVerb, RunTag);
            HeadlessCliVerbs.Register(ApiAccessVerb, RunApiAccess);
        }

        static int RunTag(string[] args)
        {
            var named = args.Length < 2 ? new Dictionary<string, string>() : ParseNamed(args);
            if (args.Length < 2 || !named.TryGetValue("--target", out var target))
            {
                Console.Error.WriteLine($"usage: {TagVerb} \"<projectDir>\" --target <Module> [--ddl-out <path.sql>]");
                return 2;
            }
            var projectDir = Path.GetFullPath(args[1]);
            var designData = LoadDesignData(projectDir);
            //データソースは対象モジュールと同じ (空なら既定)
            var targetDataSource = designData.Modules.Find(target)?.DataSourceName;
            var (_, dataSourceType) = ResolveDataSource(projectDir, string.IsNullOrEmpty(targetDataSource) ? null : targetDataSource);

            var result = TagSetupService.Run(designData, projectDir, new TagSetupOptions { TargetModuleName = target }, dataSourceType);
            return Report(result, named.GetValueOrDefault("--ddl-out"));
        }

        static int RunApproval(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine($"usage: {ApprovalVerb} \"<projectDir>\" [--data-source <name>] [--user-module AppUser] ...");
                return 2;
            }
            var projectDir = Path.GetFullPath(args[1]);
            var named = ParseNamed(args);

            var designData = LoadDesignData(projectDir);
            var (dataSourceName, dataSourceType) = ResolveDataSource(projectDir, named.GetValueOrDefault("--data-source"));

            var options = new ApprovalSetupOptions
            {
                DataSourceName = dataSourceName,
                UserModuleName = named.GetValueOrDefault("--user-module",
                    string.IsNullOrEmpty(designData.AppSettings.CurrentUserModuleDesignName)
                        ? "AppUser" : designData.AppSettings.CurrentUserModuleDesignName),
                UserDisplayNameField = named.GetValueOrDefault("--user-name-field", UserModuleFields.DefaultDisplayNameField(designData, named.GetValueOrDefault("--user-module"))),
                UserEmailField = named.GetValueOrDefault("--user-email-field", "Email"),
                RouteMaster = named.GetValueOrDefault("--route", "standard").ToLowerInvariant() == "none"
                    ? ApprovalRouteMasterKind.None : ApprovalRouteMasterKind.Standard,
                UseTurnNotifyMail = !args.Contains("--no-mail") && !args.Contains("--no-turn-mail"),
                AddPageFrameLinks = !args.Contains("--no-pageframe"),
            };

            var result = ApprovalFlowSetupService.Run(designData, projectDir, options, dataSourceType);
            return Report(result, named.GetValueOrDefault("--ddl-out"));
        }

        static int RunMail(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine($"usage: {MailVerb} \"<projectDir>\" [--user-module AppUser] [--history-name MailHistory] ...");
                return 2;
            }
            var projectDir = Path.GetFullPath(args[1]);
            var named = ParseNamed(args);

            var designData = LoadDesignData(projectDir);
            var (dataSourceName, dataSourceType) = ResolveDataSource(projectDir, named.GetValueOrDefault("--data-source"));

            var options = new MailSetupOptions
            {
                CreateHistoryModule = !args.Contains("--no-history"),
                HistoryModuleName = named.GetValueOrDefault("--history-name", "MailHistory"),
                CreateHistoryDetailModule = !args.Contains("--no-history-detail"),
                HistoryDetailModuleName = named.GetValueOrDefault("--history-detail-name", "MailHistoryDetail"),
                DataSourceName = dataSourceName,
                AddPageFrameLink = !args.Contains("--no-pageframe"),
            };

            var result = MailSetupService.Run(designData, projectDir, options, dataSourceType);
            return Report(result, named.GetValueOrDefault("--ddl-out"));
        }

        static int RunEditHistory(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine($"usage: {EditHistoryVerb} \"<projectDir>\" [--history-name EditHistory] [--data-source <name>] [--user-module AppUser] ...");
                return 2;
            }
            var projectDir = Path.GetFullPath(args[1]);
            var named = ParseNamed(args);

            var designData = LoadDesignData(projectDir);
            var (dataSourceName, dataSourceType) = ResolveDataSource(projectDir, named.GetValueOrDefault("--data-source"));

            var options = new EditHistorySetupOptions
            {
                HistoryModuleName = named.GetValueOrDefault("--history-name", "EditHistory"),
                DataSourceName = dataSourceName,
                UserModuleName = named.GetValueOrDefault("--user-module",
                    string.IsNullOrEmpty(designData.AppSettings.CurrentUserModuleDesignName)
                        ? "AppUser" : designData.AppSettings.CurrentUserModuleDesignName),
                UserDisplayNameField = named.GetValueOrDefault("--user-name-field", UserModuleFields.DefaultDisplayNameField(designData, named.GetValueOrDefault("--user-module"))),
                CreateTargetModuleEnum = !args.Contains("--no-enum"),
                AddPageFrameLink = !args.Contains("--no-pageframe"),
            };

            var result = EditHistorySetupService.Run(designData, projectDir, options, dataSourceType);
            return Report(result, named.GetValueOrDefault("--ddl-out"));
        }

        static int RunAuditLog(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine($"usage: {AuditLogVerb} \"<projectDir>\" [--module-name AuditLog] [--table audit_log] [--data-source <name>] [--user-module AppUser] ...");
                return 2;
            }
            var projectDir = Path.GetFullPath(args[1]);
            var named = ParseNamed(args);

            var designData = LoadDesignData(projectDir);
            var (dataSourceName, dataSourceType) = ResolveDataSource(projectDir, named.GetValueOrDefault("--data-source"));

            var options = new AuditLogSetupOptions
            {
                ModuleName = named.GetValueOrDefault("--module-name", "AuditLog"),
                TableName = named.GetValueOrDefault("--table", "audit_log"),
                DataSourceName = dataSourceName,
                UserModuleName = named.GetValueOrDefault("--user-module",
                    string.IsNullOrEmpty(designData.AppSettings.CurrentUserModuleDesignName)
                        ? "AppUser" : designData.AppSettings.CurrentUserModuleDesignName),
                UserDisplayNameField = named.GetValueOrDefault("--user-name-field", UserModuleFields.DefaultDisplayNameField(designData, named.GetValueOrDefault("--user-module"))),
                AddPageFrameLink = !args.Contains("--no-pageframe"),
            };

            var result = AuditLogSetupService.Run(designData, projectDir, options, dataSourceType);
            return Report(result, named.GetValueOrDefault("--ddl-out"));
        }

        static int RunApiAccess(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine($"usage: {ApiAccessVerb} \"<projectDir>\" [--admin-field <BooleanField>] [--items key,login,rest,mcp,write] [--ddl-out <path.sql>]");
                return 2;
            }
            var projectDir = Path.GetFullPath(args[1]);
            var named = ParseNamed(args);

            var designData = LoadDesignData(projectDir);
            var userModule = ApiAccessSetupService.GetLoginUserModule(designData);
            var (_, dataSourceType) = ResolveDataSource(projectDir, userModule.DataSourceName);

            var options = new ApiAccessSetupOptions { AdminField = named.GetValueOrDefault("--admin-field", string.Empty) };
            //人ごとに許可するもの (省略したら全部)。選ばなかったものは、誰にも使わせない
            if (args.Contains("--items") && !named.ContainsKey("--items"))
            {
                Console.Error.WriteLine("--items: no value (key, login, rest, mcp, write)");
                return 2;
            }
            if (named.TryGetValue("--items", out var itemsText))
            {
                var items = itemsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var unknown = items.Except(["key", "login", "rest", "mcp", "write"]).ToList();
                if (unknown.Count != 0)
                {
                    Console.Error.WriteLine($"--items: unknown item(s): {string.Join(", ", unknown)} (key, login, rest, mcp, write)");
                    return 2;
                }
                options.UseKey = items.Contains("key");
                options.UseLogin = items.Contains("login");
                options.UseRest = items.Contains("rest");
                options.UseMcp = items.Contains("mcp");
                options.UseWrite = items.Contains("write");
            }
            var result = ApiAccessSetupService.Run(designData, projectDir, options, dataSourceType);
            return Report(result, named.GetValueOrDefault("--ddl-out"));
        }

        static Dictionary<string, string> ParseNamed(string[] args)
        {
            var named = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 2; i < args.Length - 1; i++)
            {
                if (args[i].StartsWith("--", StringComparison.Ordinal) && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    named[args[i]] = args[i + 1];
            }
            return named;
        }

        //GetDesignData は App.zip を読む形式のため、プロジェクトフォルダを一時 zip にして読む
        static DesignData LoadDesignData(string projectDir)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"clb_setup_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                ZipFile.CreateFromDirectory(projectDir, Path.Combine(tempDir, "App.zip"));
                return DesignDataFileManager.GetDesignData(tempDir, new DesignData());
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        //designer.settings.json の DataSources から名前と DB 種別を解決する (未指定は先頭)
        static (string Name, DataSourceType Type) ResolveDataSource(string projectDir, string? name)
        {
            var path = Path.Combine(projectDir, "designer.settings.json");
            if (!File.Exists(path)) return (name ?? string.Empty, DataSourceType.SQLite);

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("DataSources", out var sources) || sources.GetArrayLength() == 0)
                return (name ?? string.Empty, DataSourceType.SQLite);

            foreach (var source in sources.EnumerateArray())
            {
                var sourceName = source.GetProperty("Name").GetString() ?? string.Empty;
                if (name != null && sourceName != name) continue;

                var type = source.TryGetProperty("DataSourceType", out var t)
                    && Enum.TryParse<DataSourceType>(t.GetString(), out var parsed)
                        ? parsed : DataSourceType.SQLite;
                return (sourceName, type);
            }
            throw new InvalidOperationException($"DataSource not found: {name}");
        }

        static int Report(SetupResult result, string? ddlOutPath)
        {
            var report = new StringBuilder();
            report.AppendLine($"created: {string.Join(", ", result.CreatedModules)}");
            report.AppendLine($"skipped (existing): {string.Join(", ", result.SkippedModules)}");
            foreach (var note in result.Notes) report.AppendLine($"note: {note}");

            if (result.Ddl.Count > 0)
            {
                var ddl = string.Join(Environment.NewLine, result.Ddl);
                if (!string.IsNullOrEmpty(ddlOutPath))
                {
                    File.WriteAllText(ddlOutPath, ddl, new UTF8Encoding(true));
                    report.AppendLine($"ddl: {ddlOutPath} (実行してテーブルを作成してください)");
                }
                else
                {
                    report.AppendLine("ddl (実行してテーブルを作成してください):");
                    report.AppendLine(ddl);
                }
            }

            Console.WriteLine(report.ToString());
            return 0;
        }
    }
}
