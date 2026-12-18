// ═══ 找色(逐点):每点单独报 命中/未命中 ═══
// 来源格式 "210,1069,18efd6-000000" → 点(210,1069) 色 #18EFD6
// "-000000"=零偏色(像素级);游戏画面有压缩噪声,实际用容差比对
// 注意:两目标色间距≈64,容差须 <32 才不互相误判,建议 15~25
const TOLERANCE = 20;
const POINTS = [
    { x: 210, y: 1069, color: "#18EFD6" },
    { x: 270, y: 1066, color: "#53F7ED" },
    { x: 285, y: 1069, color: "#53F7ED" },
];

let ok = 0;
for (const p of POINTS) {
    if (vision.CompareColor(p.x, p.y, p.color, TOLERANCE)) {
        ok++;
        log.info(`✅ (${p.x},${p.y}) ${p.color} 命中`);
    } else {
        log.error(`❌ (${p.x},${p.y}) ${p.color} 未命中 | 实际色: ${vision.Pixel(p.x, p.y)}`);
    }
}
return `找色: ${ok}/${POINTS.length} 命中`;
