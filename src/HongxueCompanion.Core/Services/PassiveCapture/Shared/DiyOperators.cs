namespace HongxueCompanion.Core.Services.PassiveCapture;

internal readonly record struct DiySlot(byte Slot, byte Operator);

internal static class DiyOperators
{
    internal const int Slots = 12;
    internal static readonly (string CharId, string Name)[] Entries =
    [
        ("char_610_acfend", "Mechanist(卫戍协议)"), ("char_615_acspec", "Misery(卫戍协议)"),
        ("char_612_accast", "Pith(卫戍协议)"), ("char_614_acsupo", "Raidian(卫戍协议)"),
        ("char_609_acguad", "Sharp(卫戍协议)"), ("char_611_acnipe", "Stormeye(卫戍协议)"),
        ("char_613_acmedc", "Touch(卫戍协议)"), ("char_4182_oblvns", "丰川祥子"),
        ("char_1015_aglna2", "予愿安洁莉娜"), ("char_2023_ling", "令"),
        ("char_4087_ines", "伊内丝"), ("char_134_ifrit", "伊芙利特"),
        ("char_4194_rmixer", "信仰搅拌机"), ("char_1013_chen2", "假日威龙陈"),
        ("char_250_phatom", "傀影"), ("char_003_kalts", "凯尔希"),
        ("char_1052_kalts2", "凯尔希·思衡托"), ("char_2013_cerber", "刻俄柏"),
        ("char_4039_horn", "号角"), ("char_1043_leizi2", "司霆惊蛰"),
        ("char_4246_dminon", "国度"), ("char_1032_excu2", "圣约送葬人"),
        ("char_245_cello", "塑心"), ("char_4048_doroth", "多萝西"),
        ("char_4138_narant", "娜仁图亚"), ("char_4212_nasti", "娜斯提"),
        ("char_362_saga", "嵯峨"), ("char_4121_zuole", "左乐"),
        ("char_2014_nian", "年"), ("char_1502_crosly", "弑君者"),
        ("char_112_siege", "推进之王"), ("char_2012_typhon", "提丰"),
        ("char_1044_hsgma2", "斩业星熊"), ("char_1041_angel2", "新约能天使"),
        ("char_197_poca", "早露"), ("char_136_hsguma", "星熊"),
        ("char_2027_wang", "望"), ("char_4080_lin", "林"),
        ("char_4011_lessng", "止颂"), ("char_450_necras", "死芒"),
        ("char_311_mudrok", "泥岩"), ("char_377_gdglow", "澄闪"),
        ("char_456_ash", "灰烬"), ("char_1020_reed2", "焰影苇草"),
        ("char_1048_orchd2", "焰狐龙梓兰"), ("char_017_huang", "煌"),
        ("char_4141_marcil", "玛露西尔"), ("char_4235_thumpy", "珊比"),
        ("char_1033_swire2", "琳琅诗怀雅"), ("char_479_sleach", "琴柳"),
        ("char_4195_radian", "电弧"), ("char_1026_gvial2", "百炼嘉维尔"),
        ("char_4217_makoto", "结城理"), ("char_1035_wisdel", "维什戴尔"),
        ("char_1028_texas2", "缄默德克萨斯"), ("char_4056_titi", "缇缇"),
        ("char_103_angel", "能天使"), ("char_4123_ela", "艾拉"),
        ("char_213_mostma", "莫斯提马"), ("char_4152_morphs", "莫菲丝"),
        ("char_4117_ray", "莱伊"), ("char_300_phenxi", "菲亚梅塔"),
        ("char_4229_aphris", "谬因"), ("char_1050_chen3", "赤刃明霄陈"),
        ("char_608_acpion", "郁金香(卫戍协议)"), ("char_2024_chyue", "重岳"),
        ("char_172_svrash", "银灰"), ("char_147_shining", "闪灵"),
        ("char_225_haak", "阿"), ("char_4132_ascln", "阿斯卡纶"),
        ("char_010_chen", "陈"), ("char_617_sharp2", "领主·Sharp"),
        ("char_222_bpipe", "风笛"), ("char_1029_yato2", "麒麟R夜刀"),
        ("char_248_mgllan", "麦哲伦"), ("char_340_shwaz", "黑"),
    ];
}
