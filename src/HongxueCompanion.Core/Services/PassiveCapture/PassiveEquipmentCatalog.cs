namespace HongxueCompanion.Core.Services.PassiveCapture;

public static class PassiveEquipmentCatalog
{
    // act3autochess V3_1_1 trapChessDataDict, ordered by identifier.
    private static readonly (string Name, bool Elite)[] Items =
    [
        ("炎国短刀", false), // 312
        ("维式重锤", false), // 313
        ("灼燃维式重锤", false), // 314
        ("坚固维式重锤", false), // 315
        ("加速维式重锤", false), // 316
        ("战栗维式重锤", false), // 317
        ("阿戈尔重刃", false), // 318
        ("坚守盾牌", false), // 319
        ("奥术法阵", false), // 320
        ("歌利亚头盔", false), // 321
        ("萨尔贡浓茶", false), // 322
        ("迅捷作战粮", false), // 323
        ("蜂鸣器", false), // 324
        ("伪装服", false), // 325
        ("不屈弹射器", false), // 326
        ("护盾无人机", false), // 327
        ("谢拉格不融冰", false), // 328
        ("精准狙击镜", false), // 329
        ("突袭手雷", false), // 330
        ("盟约之币", false), // 331
        ("双模机械臂", false), // 332
        ("M3茧甲", false), // 333
        ("拟态物质", false), // 334
        ("人事部文档", false), // 335
        ("博士投影", false), // 336
        ("变形同构体", false), // 337
        ("寻呼模块", false), // 338
        ("信标", false), // 339
        ("精打细算玩偶", false), // 340
        ("见钱眼开玩偶", false), // 341
        ("简易通讯机", false), // 342
        ("紧急调度券", false), // 343
        ("天马之枪", false), // 344
        ("天马之盔", false), // 345
        ("卡西米尔竞技旗", false), // 346
        ("叙拉古正装", false), // 347
        ("驮兽储蓄罐", false), // 348
        ("随身身份牌", false), // 349
        ("源石溶剂", false), // 350
        ("炎国短刀", true), // 351
        ("维式重锤", true), // 352
        ("灼燃维式重锤", true), // 353
        ("坚固维式重锤", true), // 354
        ("加速维式重锤", true), // 355
        ("战栗维式重锤", true), // 356
        ("阿戈尔重刃", true), // 357
        ("坚守盾牌", true), // 358
        ("奥术法阵", true), // 359
        ("歌利亚头盔", true), // 360
        ("萨尔贡浓茶", true), // 361
        ("迅捷作战粮", true), // 362
        ("蜂鸣器", true), // 363
        ("伪装服", true), // 364
        ("不屈弹射器", true), // 365
        ("护盾无人机", true), // 366
        ("谢拉格不融冰", true), // 367
        ("精准狙击镜", true), // 368
        ("突袭手雷", true), // 369
        ("盟约之币", true), // 370
        ("双模机械臂", true), // 371
        ("M3茧甲", true), // 372
        ("博士投影", true), // 373
        ("精打细算玩偶", true), // 374
        ("见钱眼开玩偶", true), // 375
        ("简易通讯机", true), // 376
        ("紧急调度券", true), // 377
        ("卡西米尔竞技旗", true), // 378
        ("叙拉古正装", true), // 379
        ("驮兽储蓄罐", true), // 380
        ("随身身份牌", true), // 381
        ("源石溶剂", true), // 382
        ("虹彩活血饮料", false), // 383
        ("雪祀之衣", false), // 384
        ("卫戍推荐信", false), // 385
        ("聚合急救箱", false), // 386
        ("灵巧涡轮手套", false), // 387
        ("乌萨斯呼吸器", false), // 388
        ("多功能补剂", false), // 389
        ("伊比利亚骨刺刀", false), // 390
        ("定期存折", false), // 391
        ("莱塔尼亚小鼓", false), // 392
        ("可靠怀表", false), // 393
        ("一次性促销券", false), // 394
        ("投机骰子", false), // 395
        ("电流维式重锤", false), // 396
        ("佣兵名牌", false), // 397
        ("人事部记录", false), // 398
        ("瓶装烈性反应", false), // 399
        ("驱逐者警棍", false), // 400
        ("驱逐者瓦斯", false), // 401
        ("驱逐者防暴装备", true), // 402
        ("不退者之盾", false), // 403
        ("不退者力场", false), // 404
        ("不退者卫护系统", true), // 405
        ("动能加速器", false), // 406
        ("动能单手弩", false), // 407
        ("动能轰击弩", true), // 408
        ("汲取者之喙", false), // 409
        ("汲取者之心", false), // 410
        ("汲取者之镰", true), // 411
        ("终极维式重锤", false), // 412
        ("天马之耀", true), // 413
        ("虹彩活血饮料", true), // 414
        ("雪祀之衣", true), // 415
        ("卫戍推荐信", true), // 416
        ("聚合急救箱", true), // 417
        ("灵巧涡轮手套", true), // 418
        ("乌萨斯呼吸器", true), // 419
        ("多功能补剂", true), // 420
        ("伊比利亚骨刺刀", true), // 421
        ("莱塔尼亚小鼓", true), // 422
        ("可靠怀表", true), // 423
        ("一次性促销券", true), // 424
        ("电流维式重锤", true), // 425
        ("佣兵名牌", true), // 426
        ("瓶装烈性反应", true), // 427
    ];

    public static (string Name, bool Elite) Resolve(ushort id) => Items[id - CaptureContract.FirstEquipment];

    // Five fusions have their own catalogue entry instead of a second variant.
    internal static (ushort First, ushort Second)? Fusion(ushort id) => id switch
    {
        402 => (400, 401), 405 => (403, 404), 408 => (406, 407), 411 => (409, 410), 413 => (344, 345),
        _ => null
    };

    public static string Effect(ushort id, Models.Equipment item) =>
        (Resolve(id).Elite && Fusion(id) == null ? item.Elite : item.Normal).EffectDescription;
}
