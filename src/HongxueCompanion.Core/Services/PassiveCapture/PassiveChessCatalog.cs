using System.Collections.Immutable;

namespace HongxueCompanion.Core.Services.PassiveCapture;

internal static class PassiveChessCatalog
{
    // Indexed by the normal identifier / 2. Rotated operators have no entry.
    private static readonly string[] Presets =
    [
        "折光", "车尔尼", "黑键", "卡涅利安", "艾雅法拉", "纯烬艾雅法拉",
        "折桠", "乌啾", "赫拉格", "维伊", "怒潮凛冬", "蓝毒",
        "海沫", "旅骨", "艾丽妮", "温蒂", "流明", "棘刺",
        "引星棘刺", "风絮", "余", "黍", "烛煌", "艾丝黛尔",
        "泡泡", "莎草", "森蚺", "佩佩", "极光", "雪猎",
        "耶拉", "初雪", "灵知", "圣聆初雪", "凛御银灰", "幽灵鲨",
        "深巡", "斯卡蒂", "歌蕾蒂娅", "归溟幽灵鲨", "乌尔比安", "浊心斯卡蒂",
        "克莱门莎", "水月", "砾", "野鬃", "瑕光", "远牙",
        "玛恩纳", "耀骑士临光", "薇薇安娜", "复奏", "奥斯塔", "忍冬",
        "伺夜", "铃兰", "贝洛内", "荒芜拉普兰德", "慕斯", "水灯心",
        "Miss.Christine", "涤火杰西卡", "白铁", "酒神", "维娜·维多利亚", "角峰",
        "哈洛德", "斥罪", "逻各斯", "空弦", "迷迭香", "真言",
        "灰喉", "吉星", "妮芙", "W", "霍尔海雅", "云迹",
        "隐德来希", "伊桑", "深靛", "卡达", "蛇屠箱", "罗比菈塔",
        "摆渡人", "塞雷娅", "遥", "魔王", "波登可", "史尔特尔",
        "承曦格雷伊", "锡人", "溯光星源", "宴", "山", "锏",
        "老鲤", "淬羽赫默", "夏栎", "杰克", "赫德雷", "夜莺",
        "霜叶", "历阵锐枪芬", "渡桥", "Mon3tr", "凯瑟琳", "可露希尔",
        "盟约·辅助干员", "“暴躁铁皮”", "拜松", "褐果", "风丸", "鸿雪",
        "仇白", "星极", "焰尾", "瑰盐", "烈夏", "至简",
        "陨星", "机械师", "异客", "塔露拉", "真理", "奥尔佳",
        "安洁莉娜", "夕", "冻河", "青枳", "铸铁", "华法琳",
        "拉普兰德", "蕾缪安", "星源", "寒檀", "地灵", "缪尔赛思",
        "阿米娅", "安哲拉", "帕拉斯", "截云", "诗怀雅", "镜匠",
    ];

    internal static (string OperatorName, bool IsElite)? Resolve(ushort chessId, ImmutableArray<DiySlot> diy = default)
    {
        if (chessId < Presets.Length * 2) return (Presets[chessId / 2], (chessId & 1) != 0);
        // DIY identifiers are two blocks, 288..299 normal and 300..311 golden.
        if (chessId >= 312 || diy.IsDefaultOrEmpty) return null;
        int index = (chessId - 288) % DiyOperators.Slots;
        foreach (var entry in diy)
            if (entry.Slot == index) return (DiyOperators.Entries[entry.Operator].Name, chessId >= 300);
        return null;
    }

    internal static Models.Facing? FacingOf(Piece piece) => piece.Direction switch
    {
        0 => Models.Facing.Up,
        1 => Models.Facing.Right,
        2 => Models.Facing.Down,
        3 => Models.Facing.Left,
        _ => null
    };

    internal static FieldSlot? Slot(Piece piece)
    {
        if (piece.BenchIndex is int col) return col is >= 0 and <= 9 ? new(9 - col, -1) : null;
        if (piece.Row is not (>= 2 and <= 5) || piece.Column is not (>= 3 and <= 9)) return null;
        return new(piece.Column.Value - 3, 5 - piece.Row.Value);
    }
}
