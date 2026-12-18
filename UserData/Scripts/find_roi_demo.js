// ═══ 找图 + ROI 区域判定 ═══
// 图片位置: UserData\Templates\Js_picture\picture_example.png
// 脚本引用: "Js_picture/picture_example.png"(子目录用 / 分隔,别用 \)
const TPL = "Js_picture/picture_example.png";    // 模板文件(相对 Templates 目录)
const ROI = { x: 260, y: 1058, w: 35, h: 21 };   // 判定区域(1080P):命中中心须落在框内
const THRESHOLD = 0.8;                           // 匹配阈值,找不到可降到 0.7 再试

log.info(`找图 ${TPL} | ROI(${ROI.x},${ROI.y},${ROI.w},${ROI.h})`);
const hit = vision.Find(TPL, THRESHOLD);         // 全屏找最优一处,再用 ROI 校验
if (hit === null) {
    log.error(`❌ 没找到 ${TPL}`);
    return "找图: 没找到";
}
const inRoi = hit.CX >= ROI.x && hit.CX < ROI.x + ROI.w
           && hit.CY >= ROI.y && hit.CY < ROI.y + ROI.h;
if (inRoi) {
    log.info(`✅ 找到了: 中心(${hit.CX},${hit.CY}) 在 ROI 内`);
    return `找图: 找到了 (${hit.CX},${hit.CY})`;
}
log.error(`❌ 命中在 (${hit.CX},${hit.CY}),在 ROI 外 → 视为没找到`);
return "找图: 没找到(命中在 ROI 外)";
