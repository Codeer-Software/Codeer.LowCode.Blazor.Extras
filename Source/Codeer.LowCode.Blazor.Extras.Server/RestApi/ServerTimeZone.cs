using System.Globalization;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>サーバーの時差。「UTC で保存する」でない日時は、この時差の時刻を時差なしで読み書きする。</summary>
    internal static class ServerTimeZone
    {
        /// <summary>IANA の名前 (Asia/Tokyo)。変換できなければ OS の名前。</summary>
        public static string Name
            => TimeZoneInfo.Local is { HasIanaId: false } local && TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id, out var name) ? name : TimeZoneInfo.Local.Id;

        /// <summary>今の時差 (+09:00)。</summary>
        public static string Offset => DateTimeOffset.Now.ToString("zzz", CultureInfo.InvariantCulture);
    }
}
