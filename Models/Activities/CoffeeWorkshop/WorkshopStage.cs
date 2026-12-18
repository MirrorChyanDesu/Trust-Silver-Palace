namespace TrustSP.Models.Activities.CoffeeWorkshop
{
    /// <summary>
    /// 咖啡工坊线性流程状态。
    /// 入口「开始制作」在循环外只做一次；客人循环 = 客户需求 → 对应点击 → 控火 → 打发牛奶 → 下一位；
    /// 时间结束（结算页出现）→ 结算领奖 → 停止（不再回入口）。
    /// 控火/打发都看画面（huohou 锚点）：有判定条就长按空格做，没有就跳过，不靠关卡号预判。
    /// </summary>
    public enum WorkshopStage
    {
        Idle,
        Entry,          // 循环外：识别并点击「开始制作」→ 等进场（只做一次）
        ReadingOrder,   // 客户需求：识别订单栏 → 稳定 → 需求向量
        MakeCup,        // 对应点击：按需求点豆/杯/配料（翻页 + 亮灯认账）
        Heat,           // 控火：看画面有判定条 → 长按空格；无 → 跳过
        Froth,          // 打发牛奶：看画面有判定条/雪顶 → 点钮 + 长按空格；无 → 本单完成
        Settling,       // 结算：识别结算页 → 领奖 → Done
        Done,           // 结算领奖完成 → 主循环停止
        Error
    }
}
