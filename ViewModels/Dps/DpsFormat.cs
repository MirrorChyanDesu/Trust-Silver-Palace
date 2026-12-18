namespace TrustSP.ViewModels.Dps
{
    /// <summary>DPS 面板数字格式化（显示单位跟随设置）。</summary>
    public static class DpsFormat
    {
        public static string Damage(double value, string unit)
        {
            if (unit == "万")
            {
                if (value >= 1e8) return Trim(value / 1e8) + "亿";
                if (value >= 1e4) return Trim(value / 1e4) + "万";
                return ((long)value).ToString("N0");
            }

            if (value >= 1e9) return Trim(value / 1e9) + "G";
            if (value >= 1e6) return Trim(value / 1e6) + "M";
            if (value >= 1e3) return Trim(value / 1e3) + "K";
            return ((long)value).ToString("N0");
        }

        public static string PerSecond(double dps, string unit) => Damage(dps, unit) + "/S";

        public static string Percent(double ratio) => ratio.ToString("0") + "%";

        /// <summary>收 double：兼容 DTO 里 ulong/double 的秒数，避免整型转换错误。</summary>
        public static string Duration(double totalSeconds)
        {
            var s = (long)System.Math.Max(0, totalSeconds);
            return $"{s / 60:D2}:{s % 60:D2}";
        }

        private static string Trim(double v)
            => v >= 100 ? v.ToString("F0")
             : v >= 10 ? v.ToString("F1").TrimEnd('0').TrimEnd('.')
             : v.ToString("F2").TrimEnd('0').TrimEnd('.');
    }
}
