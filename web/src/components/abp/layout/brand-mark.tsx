import { cn } from "@/lib/utils";

/**
 * 产品标识。换成自己的品牌时改这一个文件即可，侧栏与登录页都取它。
 *
 * 一笔到底的缺口圆环：圆心 (32,32)、半径 22，缺口在右上，即钟从 12 点走到 2 点留下的开口。
 * 读作「走过的这段算多少」，也读作 HR.C 的那个 C。
 *
 * 之所以只有一笔：上一版是「淡表盘 + 弧 + 两根指针」，32px 以上很好，但 16px 与 24px 下糊成
 * 一团 —— 而那正是 favicon 与侧栏图标轨的尺寸。加粗笔画只会让大尺寸也糊；问题在于元素太多。
 * 改动这个图形后，必须在 16 / 24 / 32 / 48px 四档各看一眼。
 *
 * 颜色走 token：砖取 primary、笔画取 primary-foreground，浅色是深蓝砖白笔画、暗色自动翻过来，
 * 组件不需要知道当前是什么主题。尺寸由外部 className 给（`size-*`），viewBox 保证不失真。
 */
export function BrandMark({ className }: { className?: string }) {
  return (
    <svg
      viewBox="0 0 64 64"
      fill="none"
      className={cn("size-8", className)}
      role="img"
      aria-label="HR.C"
    >
      <rect width={64} height={64} rx={16} className="fill-primary" />
      <path
        d="M43.66 13.34 A22 22 0 1 0 52.92 25.20"
        className="stroke-primary-foreground"
        strokeWidth={9}
        strokeLinecap="round"
      />
    </svg>
  );
}
