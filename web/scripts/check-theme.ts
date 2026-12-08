/**
 * 主题校验：读 src/styles.css 的两套令牌，跑对比度与明度序两组断言。
 *
 * 为什么两组都要：明度序那一组查不出对比度问题，对比度也查不出明度序问题。曾有一版暗色侧栏
 * 比内容区还亮、当前项比轨还暗，读起来当前项是个洞 —— 而那一版每一对对比度都是达标的。
 *
 * 用法：bun run check:theme
 */
import { readFileSync } from "node:fs";

type Oklch = { l: number; c: number; h: number };
type Rgb = [number, number, number];

const THRESHOLD_TEXT = 4.5;
const THRESHOLD_NON_TEXT = 3.0;
/** 徽标是「文字压在自己那层 15% 淡底上」，用户读到的是药丸内部那组对比，不是文字对卡片。 */
const PILL_ALPHA = 0.15;

function parseBlock(css: string, selector: string): Map<string, Oklch> {
  const start = css.indexOf(`${selector} {`);
  if (start < 0) throw new Error(`styles.css 里找不到 ${selector}`);
  const end = css.indexOf("\n}", start);
  const body = css.slice(start, end);
  const out = new Map<string, Oklch>();
  for (const m of body.matchAll(/--([\w-]+):\s*oklch\(([\d.]+)\s+([\d.]+)\s+([\d.]+)\)/g)) {
    out.set(m[1], { l: Number(m[2]), c: Number(m[3]), h: Number(m[4]) });
  }
  return out;
}

function oklchToRgb({ l, c, h }: Oklch): Rgb {
  const a = c * Math.cos((h * Math.PI) / 180);
  const b = c * Math.sin((h * Math.PI) / 180);
  const l_ = (l + 0.3963377774 * a + 0.2158037573 * b) ** 3;
  const m_ = (l - 0.1055613458 * a - 0.0638541728 * b) ** 3;
  const s_ = (l - 0.0894841775 * a - 1.291485548 * b) ** 3;
  const lin = [
    4.0767416621 * l_ - 3.3077115913 * m_ + 0.2309699292 * s_,
    -1.2684380046 * l_ + 2.6097574011 * m_ - 0.3413193965 * s_,
    -0.0041960863 * l_ - 0.7034186147 * m_ + 1.707614701 * s_,
  ];
  return lin.map((v) => {
    const x = Math.max(0, Math.min(1, v));
    return Math.round((x <= 0.0031308 ? 12.92 * x : 1.055 * x ** (1 / 2.4) - 0.055) * 255);
  }) as Rgb;
}

function luminance([r, g, b]: Rgb): number {
  const f = (v: number) => {
    const x = v / 255;
    return x <= 0.04045 ? x / 12.92 : ((x + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b);
}

function contrast(a: Rgb, b: Rgb): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
}

function over(fg: Rgb, bg: Rgb, alpha: number): Rgb {
  return fg.map((v, i) => Math.round(v * alpha + bg[i] * (1 - alpha))) as Rgb;
}

/** [前景, 背景, 门槛] —— 门槛按 WCAG：文字 4.5，非文本控件边界 3.0。 */
const PAIRS: Array<[string, string, number]> = [
  ["foreground", "background", THRESHOLD_TEXT],
  ["foreground", "card", THRESHOLD_TEXT],
  ["muted-foreground", "card", THRESHOLD_TEXT],
  ["muted-foreground", "muted", THRESHOLD_TEXT],
  ["secondary-foreground", "secondary", THRESHOLD_TEXT],
  ["accent-foreground", "accent", THRESHOLD_TEXT],
  ["primary-foreground", "primary", THRESHOLD_TEXT],
  ["primary-foreground", "primary-hover", THRESHOLD_TEXT],
  ["highlight-foreground", "highlight", THRESHOLD_TEXT],
  ["destructive-foreground", "destructive", THRESHOLD_TEXT],
  ["foreground", "row-selected", THRESHOLD_TEXT],
  ["sidebar-foreground", "sidebar", THRESHOLD_TEXT],
  ["sidebar-muted-foreground", "sidebar", THRESHOLD_TEXT],
  ["sidebar-accent-foreground", "sidebar-accent", THRESHOLD_TEXT],
  ["shift-1-foreground", "shift-1", THRESHOLD_TEXT],
  ["shift-2-foreground", "shift-2", THRESHOLD_TEXT],
  ["shift-3-foreground", "shift-3", THRESHOLD_TEXT],
  ["shift-4-foreground", "shift-4", THRESHOLD_TEXT],
  ["shift-5-foreground", "shift-5", THRESHOLD_TEXT],
  ["shift-6-foreground", "shift-6", THRESHOLD_TEXT],
  ["shift-7-foreground", "shift-7", THRESHOLD_TEXT],
  ["shift-8-foreground", "shift-8", THRESHOLD_TEXT],
  // 焦点实边框与主按钮的边界：承担对比度的是它们，不是那圈半透明光晕
  ["ring", "card", THRESHOLD_NON_TEXT],
  ["ring", "background", THRESHOLD_NON_TEXT],
  ["primary", "card", THRESHOLD_NON_TEXT],
  ["sidebar-indicator", "sidebar-accent", THRESHOLD_NON_TEXT],
];

const STATUSES = ["success", "warning", "error", "info", "neutral"] as const;

/**
 * 半透明的组件状态色。令牌两两相比查不出这类问题 —— 单选 toggle 的选中态曾经只有 1.05:1，
 * 而当时每一对令牌都达标，因为那个值是组件用 `bg-accent` 算出来的，不是某个令牌本身。
 *
 * [标签, 前景令牌, 透明度, 背景令牌, 门槛]
 */
const ALPHA_PAIRS: Array<[string, string, number, string, number]> = [
  // 单选 toggle 选中态的墨边（styles.css 的 radiogroup 规则）。浅色压在抽屉/页底上最不利。
  ["单选 toggle 选中描边", "foreground", 0.55, "background", THRESHOLD_NON_TEXT],
];

type Failure = { theme: string; what: string; got: string; want: string };

function checkTheme(name: string, t: Map<string, Oklch>): Failure[] {
  const fails: Failure[] = [];
  const rgb = (k: string): Rgb => {
    const v = t.get(k);
    if (!v) throw new Error(`${name} 缺令牌 --${k}`);
    return oklchToRgb(v);
  };
  const lum = (k: string): number => {
    const v = t.get(k);
    if (!v) throw new Error(`${name} 缺令牌 --${k}`);
    return v.l;
  };

  for (const [fg, bg, need] of PAIRS) {
    const r = contrast(rgb(fg), rgb(bg));
    if (r < need) {
      fails.push({ theme: name, what: `${fg} / ${bg}`, got: r.toFixed(2), want: `≥ ${need}` });
    }
  }
  for (const s of STATUSES) {
    const c = rgb(`status-${s}`);
    const r = contrast(c, over(c, rgb("card"), PILL_ALPHA));
    if (r < THRESHOLD_TEXT) {
      fails.push({
        theme: name,
        what: `药丸 ${s}（文字压在自己的 15% 淡底上）`,
        got: r.toFixed(2),
        want: `≥ ${THRESHOLD_TEXT}`,
      });
    }
  }
  for (const [label, fg, alpha, bg, need] of ALPHA_PAIRS) {
    const composited = over(rgb(fg), rgb(bg), alpha);
    const r = contrast(composited, rgb(bg));
    if (r < need) {
      fails.push({ theme: name, what: label, got: r.toFixed(2), want: `≥ ${need}` });
    }
  }
  // 明度序：导航轨比内容沉，当前项比轨浮。见 styles.css 顶部第 3 条。
  if (!(lum("sidebar") < lum("background") && lum("background") < lum("card"))) {
    fails.push({
      theme: name,
      what: "明度序 sidebar < background < card",
      got: `${lum("sidebar")} / ${lum("background")} / ${lum("card")}`,
      want: "递增",
    });
  }
  if (!(lum("sidebar-accent") > lum("sidebar"))) {
    fails.push({
      theme: name,
      what: "明度序 sidebar-accent > sidebar",
      got: `${lum("sidebar-accent")} / ${lum("sidebar")}`,
      want: "当前项比轨浮",
    });
  }
  return fails;
}

const css = readFileSync(new URL("../src/styles.css", import.meta.url), "utf8");
const themes: Array<[string, Map<string, Oklch>]> = [
  ["浅色", parseBlock(css, ":root")],
  ["暗色", parseBlock(css, ".dark")],
];

const checks = themes.length * (PAIRS.length + STATUSES.length + ALPHA_PAIRS.length + 2);
const fails = themes.flatMap(([name, t]) => checkTheme(name, t));

if (fails.length === 0) {
  console.log(`主题校验通过：${checks} 项，两个主题。`);
  process.exit(0);
}
console.error(`主题校验失败：${checks} 项里有 ${fails.length} 项不达标。\n`);
for (const f of fails) {
  console.error(`  [${f.theme}] ${f.what}\n      实测 ${f.got}，要求 ${f.want}`);
}
process.exit(1);
