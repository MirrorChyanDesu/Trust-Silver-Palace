using System.Collections.Generic;

namespace TrustSP.Models.Activities.CoffeeWorkshop
{
    /// <summary>一杯咖啡的订单需求向量：豆、杯、配料、头像。</summary>
    public class CoffeeOrderDemand
    {
        public int BeanId { get; set; }          // 0=无豆；否则 33620001/3/5/7
        public int CupId { get; set; }           // 0=无杯；1=小 2=中 3=大
        public List<int> AddInsIds { get; set; } = new();
        public string HeadIcon { get; set; } = string.Empty;  // 头像模板键

        public bool NeedsFroth => AddInsIds.Contains(33630008); // 含雪顶→必打发

        public override string ToString() =>
            $"豆={BeanId} 杯={CupId} 配料=[{string.Join(",", AddInsIds)}] 头像={HeadIcon}";
    }
}
