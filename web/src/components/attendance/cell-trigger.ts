/**
 * 整格可点的单元格：员工列点格内任何位置（姓名旁、账号下方的空白）都打开这个人的抽屉，
 * 不必瞄准那几个字。
 *
 * 列的 `meta` 用 {@link CELL_TRIGGER_META}，格里的入口按钮带上 {@link cellTrigger}：按钮的
 * `::after` 铺满整个 td，悬停与焦点画在 td 上。同一格里另有按钮（分组的展开箭头）时给它
 * {@link ABOVE_CELL_TRIGGER}，否则会被铺满的那层盖住。
 *
 * 焦点用 outline 不用 ring：全局把 ring 压成 10% 光晕（前提是另有实边框），单元格没有边框。
 */
export const CELL_TRIGGER_META = {
  className:
    "relative has-[[data-cell-trigger]:hover]:bg-accent has-[[data-cell-trigger]:focus-visible]:outline-2 has-[[data-cell-trigger]:focus-visible]:-outline-offset-2 has-[[data-cell-trigger]:focus-visible]:outline-ring",
};

export const cellTrigger = {
  "data-cell-trigger": "",
  className: "after:absolute after:inset-0 focus-visible:outline-none",
} as const;

export const ABOVE_CELL_TRIGGER = "relative z-10";
