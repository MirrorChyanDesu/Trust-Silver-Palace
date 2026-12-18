// ═══ 示例2:等环合满 → 打印元素(可接自己的动作) ═══
// 数据源:vision.HuanHe() → { Element, Full, Percent, Ratio }
//   Element: 光/灵/咒/暗/魂/相/?(未匹配)   Full: 判满(3帧防抖)
//   Percent: 0~1 进度估算                  Ratio: 白环原始占比

var timeoutMs = 20000;   // 最多等 20 秒
var interval  = 200;     // 每 200ms 查一次

log.info("开始等环合……");
var deadline = Date.now() + timeoutMs;
var last = "";
var done = false;

while (Date.now() < deadline) {
    var h = vision.HuanHe();          // null = 瞬时截帧失败,跳过这轮即可
    if (h != null) {
        var s = h.Element + " " + Math.round(h.Percent * 100) + "%";
        if (s !== last) {             // 状态变化才打印,不刷屏
            log.info("环合: " + s);
            last = s;
        }
        if (h.Full) {
            log.info("  环合已满! 元素=" + h.Element + " —— 在这里接你的动作");
            // ↓ 满了之后要做的事写在这,例如:
            // automation.Press("F");          // 按键
            // automation.Click(960, 540);     // 点中心平A
            done = true;
            break;
        }
    }
    sleep(interval);
}

if (!done) log.error("20 秒内环合没满,退出");
