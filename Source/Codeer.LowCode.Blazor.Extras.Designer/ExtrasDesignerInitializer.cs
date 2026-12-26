using Codeer.LowCode.Blazor.Extras.Designer.Controls;
using Codeer.LowCode.Blazor.Extras.Designer.Setup;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Designer;
using Codeer.LowCode.Blazor.Designer.Extensibility;
using Codeer.LowCode.Blazor.Jobs;
using Codeer.LowCode.Blazor.RequestInterfaces;
using ScriptObjects = Codeer.LowCode.Blazor.Extras.ScriptObjects;

namespace Codeer.LowCode.Blazor.Extras.Designer
{
    public static class ExtrasDesignerInitializer
    {
        public static void Initialize(BlazorRuntime blazorRuntime)
        {
            InitializeCore();
            blazorRuntime.InstallBundleCss("Codeer.LowCode.Blazor.Extras");
        }

        [Obsolete("Use Initialize(BlazorRuntime) instead. Without it, scoped CSS for Extras components is not installed.")]
        public static void Initialize() => InitializeCore();

        /// <summary>
        /// GUI 起動後の登録 (Tools メニュー: 承認フローのセットアップ / メール履歴モジュールの生成)。
        /// アプリの OnStartup で base.OnStartup(e) の後に呼ぶ (DesignerStandard.Setup と同じタイミング)。
        /// </summary>
        public static void Setup(DesignerEnvironment designerEnvironment)
            => ExtrasSetupMenus.AddAll(designerEnvironment);

        static void InitializeCore()
        {
            //load dll.
            typeof(TaskBoardFieldDesign).ToString();

            //headless CLI verb (approval-setup / mail-setup / edit-history-setup)。CCFD からも同じ生成を呼べる。
            //headless 分岐は base.OnStartup の先頭で走るため、ここ (base.OnStartup より前) で登録する
            SetupCli.Register();

            //script runtime types.
            DesignerApp.ScriptRuntimeTypeManager.AddType<CalendarViewMode>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<GanttViewMode>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<Marker>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<CrossTabCell>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<TagSearchMatch>();
            //JobTriggerField.GetJobStatus の戻り値と、その Status の enum (クライアントの ExtrasClientInitializer と同じ)
            DesignerApp.ScriptRuntimeTypeManager.AddType<Codeer.LowCode.Blazor.Extras.JobTrigger.JobTriggerStatusResponse>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<Codeer.LowCode.Blazor.Extras.JobTrigger.JobTriggerStatus>();

            //Extras のスクリプトオブジェクト/サービス (スクリプト補完・script-catalog 用)。
            //デザイナでは実行されないため依存はダミーでよい。差し替えたいアプリは
            //この後で同名の AddService を呼べば上書きできる (type.Name キーで後勝ち)。
            DesignerApp.ScriptRuntimeTypeManager.AddType(typeof(ScriptObjects.Excel));
            DesignerApp.ScriptRuntimeTypeManager.AddType<ScriptObjects.ExcelCellIndex>();
            DesignerApp.ScriptRuntimeTypeManager.AddService(new ScriptObjects.Toaster(null!));
            DesignerApp.ScriptRuntimeTypeManager.AddService(new ScriptObjects.WebApiService(null!, null!));
            DesignerApp.ScriptRuntimeTypeManager.AddType<ScriptObjects.WebApiResult>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<Codeer.LowCode.Blazor.Extras.Mail.MailSendResult>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<Codeer.LowCode.Blazor.Extras.Mail.MailSendFailure>();
            DesignerApp.ScriptRuntimeTypeManager.AddService(new ScriptObjects.BulkFileTransferService());
            DesignerApp.ScriptRuntimeTypeManager.AddService(new ScriptObjects.Clipboard());
            //new BulkFileReader<XXXModule>() のイディオム (モジュール名が ctor に渡る) で使える
            DesignerApp.ScriptRuntimeTypeManager.AddModuleGenericType(typeof(ScriptObjects.BulkFileReader));
            //承認フロー (経路のスクリプト組み立てと command API の応答)
            DesignerApp.ScriptRuntimeTypeManager.AddType<Extras.Approval.ApprovalRouteData>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<Extras.Approval.ApprovalStepData>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<Extras.Approval.ApprovalMemberData>();
            DesignerApp.ScriptRuntimeTypeManager.AddType<Extras.Approval.ApprovalActionResult>();

            //Job スクリプト (Jobs/名前.job.cs) の設計チェック・入力補完・script-catalog 用。サーバー (MailApi.UseInJobScripts / ExcelApi.UseInJobScripts) と同じ登録。
            //デザイナでは送らないので MailService は未結線のもの
            JobExecutor.AddScriptTypes(m => Extras.ScriptObjects.JobScriptTypes.Register(m, new ScriptObjects.MailService()));

            //custom property controls.
            PropertyTypeManager.AddPropertyControl<TaskBoardStatuses, TaskBoardStatusesPropertyControl>();
            PropertyTypeManager.AddPropertyControl<MappingColumns, MappingColumnsPropertyControl>();
            PropertyTypeManager.AddPropertyControl<CrossTabSetting, CrossTabSettingPropertyControl>();
            PropertyTypeManager.AddPropertyControl<MentionNotifiers, MentionNotifiersPropertyControl>();

            //リソースの有無の設計チェック。プロジェクトのフォルダは設計データからは分からないので、開いているプロジェクトのリソースを読む口 (headless の designcheck でも同じ) に聞く
            static IAppInfoService? FindApp() => (System.Windows.Application.Current?.TryFindResource("services") as IServiceProvider)?.GetService(typeof(IAppInfoService)) as IAppInfoService;
            AppMetadataFieldDesign.ResourceFolderExists = folder => FindApp()?.GetResourcePathsAsync(folder).GetAwaiter().GetResult() is not { Count: 0 };
            AppMetadataFieldDesign.ResourceExists = path =>
            {
                if (FindApp() is not { } app) return true;
                using var stream = app.GetResourceAsync(path).GetAwaiter().GetResult();
                return stream != null;
            };

            //AI 用フィールドドキュメント。.md は Extras 本体プロジェクトにあるが、WASM に配信しないため
            //このアセンブリに埋め込まれている (リンク EmbeddedResource)。FieldCatalog が
            //`.FieldDocs.<型名>.md` 規約で解決できるよう、探索先として登録する。
            FieldCatalog.AddDocAssembly(typeof(ExtrasDesignerInitializer).Assembly);

            //AI 用スクリプトオブジェクトドキュメント(Excel / WebApi / Toaster 等)も同様に
            //このアセンブリの埋め込みから登録する。
            foreach (var kv in ExtrasScriptObjectDocs.GetScriptObjectDocs())
                ScriptObjectCatalog.Add(kv.Key, kv.Value);

            //フィールドを持たない機能 (監査ログ) の AI 用仕様。SpecDocCatalog に登録すると ai-refresh が
            //_specs/<名前>.md に書き出す (CCFD はフィールドカタログに載らない機能をここから知る)
            ExtrasSpecDocs.Register();
        }
    }
}
