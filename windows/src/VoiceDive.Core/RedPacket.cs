using System.Text.RegularExpressions;

namespace VoiceDive.Core;

/// <summary>Recognizes a single explicit request and the visible state. Never polls or dispatches by itself.</summary>
public static class RedPacket
{
    public static bool IsAsked(string text)
    {
        var t=Reflex.Normalize(text);
        return Regex.IsMatch(t,@"^(?:快|赶紧|快点|去|微信)*(?:抢|领|拆开|拆|开|打开|点开|收)(?:一下|个|这个|那个|微信|新|最新的|他的|她的|群里的)*红包(?:快|快点)?$") ||
               Regex.IsMatch(t,@"^(?:把)?(?:这个|那个|微信|群里的)*红包(?:抢|领|拆|打开|点开|收)(?:了|掉|一下)?$") ||
               t is "openredpacket" or "opentheredpacket" or "grabtheredpacket" or "grabredpacket" or "opentheredenvelope" or "grabtheredenvelope";
    }
    public static ScreenItem? Newest(IEnumerable<ScreenItem> items)
    {
        var all=items.ToArray();
        var done=all.Where(i=>i.Name.Length<14 && new[]{"已领取","已被领完","已过期","已退还","Opened","Expired"}.Any(i.Name.Contains)).ToArray();
        return all.Where(i => (i.Name is "微信红包" or "WeChat Red Packet" or "Red Packet") &&
            !done.Any(d=>Math.Abs(d.Frame.MinX-i.Frame.MinX)<160 && i.Frame.MidY-d.Frame.MidY is >=0 and <90)).MaxBy(i=>i.Frame.MidY);
    }
    public static ScreenItem? Chat(IEnumerable<ScreenItem> items) => items
        .Where(i=>new[]{"[微信红包]","［微信红包］","【微信红包】","[Red Packet]"}.Any(i.Name.Contains)).MinBy(i=>i.Frame.MidY);
    public static ScreenItem? Button(IEnumerable<ScreenItem> items) => items.FirstOrDefault(i=>i.Name.Trim() is "開" or "开" or "Open");
    public static string? Refusal(IEnumerable<ScreenItem> items) => items.FirstOrDefault(i=>i.Name.Length<40 &&
        new[]{"手慢了","派完了","已超过24小时","在手机上","手机微信"}.Any(i.Name.Contains))?.Name;
    public static string? Amount(IEnumerable<ScreenItem> items) => items.Select(i=>Regex.Match(i.Name,@"^[¥￥]?\s*(\d{1,5}\.\d{2})\s*元?$"))
        .FirstOrDefault(m=>m.Success)?.Groups[1].Value;
}
