namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// アクセストークンで守る口。トークンの宛先はこの口の URL に縛り、この口で効くスコープは Scopes にあるものだけになる。
    /// </summary>
    /// <param name="Path">口のパス (アプリのルートから。例: "/mcp"・"/api/v1")。このパスと、その下のパスを守る。</param>
    /// <param name="Scopes">この口で使えるスコープ (<see cref="OAuthScopes"/>)。</param>
    public sealed record OAuthResource(string Path, string[] Scopes);
}
