using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// トークンの使用と失効の記録 (IDistributedCache)。トークンそのものは保存しない。
    /// 読み書きに失敗したら例外のまま上げる = その要求は通さない。
    /// </summary>
    internal sealed class OAuthTokenStore(TimeSpan refreshTokenLifetime, TimeSpan accessTokenLifetime)
    {
        /// <summary>使ったリフレッシュトークンをもう一度受ける時間 (応答を受け取れなかったクライアントのやり直し)。</summary>
        public static readonly TimeSpan RefreshTokenReuseLeeway = TimeSpan.FromSeconds(30);

        static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

        //同じ番号の「見てから書く」を、このプロセスの中で 1 つずつにする
        static readonly SemaphoreSlim[] _locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

        internal static IDistributedCache GetCache(IServiceProvider services)
            => services.GetService<IDistributedCache>()
                ?? throw new InvalidOperationException("The OAuth server needs an IDistributedCache. Register AddDistributedMemoryCache() (single instance) or a shared cache such as Redis (multiple instances).");

        /// <summary>1 回だけ使えるもの (認可コード・クライアントの証明の JWT) を使う。使い済みなら false。</summary>
        public static async Task<bool> TryUseOnceAsync(HttpContext http, string kind, string id, TimeSpan lifetime)
            => await UseAsync(http, $"oauth.{kind}.{Hash(id)}", DateTimeOffset.UtcNow, lifetime + Margin) == null;

        /// <summary>
        /// リフレッシュトークンを使い、次のリフレッシュトークンの番号を返す。使い済みなら、最初に使ってから <see cref="RefreshTokenReuseLeeway"/> 以内だけ、
        /// 最初の使用で決めた番号を返す (やり直しで出すトークンも同じ番号 = 片方を使った後のもう片方は再使用になる)。それ以外は null。
        /// </summary>
        public async Task<string?> UseRefreshTokenAsync(HttpContext http, string id, DateTimeOffset now)
        {
            var next = Guid.NewGuid().ToString("N");
            var used = await UseAsync(http, "oauth.refresh." + Hash(id), now, refreshTokenLifetime + Margin, next);
            if (used == null) return next;
            var (usedAt, first) = used.Value;
            return first.Length != 0 && now - usedAt <= RefreshTokenReuseLeeway ? first : null;
        }

        /// <summary>系列 (1 回の認可から続くトークン全部) を無効にする。</summary>
        public Task RevokeFamilyAsync(HttpContext http, string family)
            => SetAsync(GetCache(http.RequestServices), FamilyKey(family), [1], (refreshTokenLifetime > accessTokenLifetime ? refreshTokenLifetime : accessTokenLifetime) + Margin);

        public static async Task<bool> IsFamilyRevokedAsync(HttpContext http, string family)
            => await GetCache(http.RequestServices).GetAsync(FamilyKey(family)) != null;

        static string FamilyKey(string family) => "oauth.revoked." + Hash(family);

        //初めて使うなら使った時刻 (と添える値) を書いて null、使い済みなら最初に使った時刻と、そのとき添えた値
        static async Task<(DateTimeOffset At, string Value)?> UseAsync(HttpContext http, string key, DateTimeOffset now, TimeSpan lifetime, string value = "")
        {
            var cache = GetCache(http.RequestServices);
            var gate = _locks[(uint)key.GetHashCode() % _locks.Length];
            await gate.WaitAsync();
            try
            {
                var used = await cache.GetAsync(key);
                //読めない記録は「ずっと前に使った」とみなす
                if (used != null)
                {
                    return used.Length >= sizeof(long)
                        ? (DateTimeOffset.FromUnixTimeMilliseconds(BitConverter.ToInt64(used, 0)), Encoding.UTF8.GetString(used, sizeof(long), used.Length - sizeof(long)))
                        : (DateTimeOffset.MinValue, string.Empty);
                }
                await SetAsync(cache, key, [.. BitConverter.GetBytes(now.ToUnixTimeMilliseconds()), .. Encoding.UTF8.GetBytes(value)], lifetime);
                return null;
            }
            finally
            {
                gate.Release();
            }
        }

        static Task SetAsync(IDistributedCache cache, string key, byte[] value, TimeSpan lifetime)
            => cache.SetAsync(key, value, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime });

        static string Hash(string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    }
}
