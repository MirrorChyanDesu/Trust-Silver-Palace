using System.Collections.Generic;

namespace TrustSP.Models.Activities.CoffeeWorkshop
{
    /// <summary>单帧订单栏识别结果：每个槽的图标键/得分/是否空槽，以及聚合成的需求与真值合法性。</summary>
    public class RecognitionResult
    {
        public string[] SlotIcons { get; set; } = new string[4];   // 订单栏4个物品槽的模板键
        public double[] SlotScores { get; set; } = new double[4];
        public bool[] SlotEmpty { get; set; } = new bool[4];
        public CoffeeOrderDemand? Demand { get; set; }
        public int AcceptedSlots { get; set; }   // 过「接受」阈值的槽数（0=全拒收，多半是空栏/滑入过渡帧）
        public bool IsLegal { get; set; }        // 组合是否在 101 真值表内
        public string Note { get; set; } = string.Empty;
    }
}
