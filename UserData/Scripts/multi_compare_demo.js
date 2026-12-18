// ═══ 多点比色:所有点颜色都对 → "找到了";有任一不符 → "没找到" ═══
const TOLERANCE = 20;
const POINTS = [
    { x: 210, y: 1069, color: "#18EFD6" },
    { x: 270, y: 1066, color: "#53F7ED" },
    { x: 285, y: 1069, color: "#53F7ED" },
];

const miss = [];
for (const p of POINTS) {
    if (!vision.CompareColor(p.x, p.y, p.color, TOLERANCE)) {
        miss.push(`(${p.x},${p.y})≠${p.color} 实际${vision.Pixel(p.x, p.y)}`);
    }
}
if (miss.length === 0) {
    log.info("✅ 多点比色: 全部命中 → 找到了");
    return "多点比色: 找到了";
}
log.error(`❌ 多点比色: ${miss.length} 点不符 → 没找到 | ${miss.join(" | ")}`);
return `多点比色: 没找到(${POINTS.length - miss.length}/${POINTS.length})`;
