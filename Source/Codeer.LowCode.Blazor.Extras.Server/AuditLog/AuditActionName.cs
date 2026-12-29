namespace Codeer.LowCode.Blazor.Extras.Server.AuditLog
{
    /// <summary>コントローラを通らない口の、監査ログの操作の名前。<see cref="AuditLogMiddleware"/> が読む (分類は <see cref="AuditAttribute"/>)。</summary>
    internal sealed record AuditActionName(string Name);
}
