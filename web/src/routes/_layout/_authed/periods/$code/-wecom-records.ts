const TONE_DANGER = 1;
const TONE_MUTED = 2;
const MAKEUP_TEXT = "补卡";

export type CellAppearance = "danger" | "muted" | "makeup" | null;

/** 红与灰照文件的样式。补卡在文件里只是一段普通文字，HR 对照时要一眼看到，所以另给底色；
 *  文件已经标红或标灰的格子以文件为准，失效的补卡不该看着像有效的。 */
export function cellAppearance(cell: { value?: string | null; tone?: number | null } | undefined): CellAppearance {
  if (cell?.tone === TONE_DANGER) return "danger";
  if (cell?.tone === TONE_MUTED) return "muted";
  return cell?.value?.includes(MAKEUP_TEXT) ? "makeup" : null;
}

/** 第一列（时间、日期）钉在左边，列多时红格常在屏幕外，所以整行有红格就把它也标红，扫一眼这列就能定位；
 *  这一优先于它自身的灰（休息日）：休息日出的异常同样要找得到。 */
export function leadCellAppearance(
  cells: readonly { value?: string | null; tone?: number | null }[] | null | undefined,
): CellAppearance {
  if (cells?.some((cell) => cell.tone === TONE_DANGER)) return "danger";
  return cellAppearance(cells?.[0]);
}

export interface RawColumn {
  group?: string | null;
  name?: string | null;
}

export interface HeaderGroup {
  /** 没有分组的列（时间、姓名…）在上一行留空。 */
  label: string | null;
  span: number;
}

/** 相邻同组的列并成一格，得到两行表头的上一行。全表都没有分组时返回空，只画一行表头。 */
export function headerGroups(columns: readonly RawColumn[]): HeaderGroup[] {
  if (!columns.some((column) => column.group)) return [];
  const groups: HeaderGroup[] = [];
  for (const column of columns) {
    const label = column.group ?? null;
    const last = groups.at(-1);
    if (last && label !== null && last.label === label) last.span += 1;
    else groups.push({ label, span: 1 });
  }
  return groups;
}

/** 单元格里的图片地址。企微的「备注图片」可能一格多张；只认 http(s)，其余文本按原文显示。 */
export function imageLinks(value: string | null | undefined): string[] {
  if (!value) return [];
  const parts = value.split(/[\s,，;；]+/).filter(Boolean);
  return parts.length > 0 && parts.every((part) => /^https?:\/\//i.test(part)) ? parts : [];
}
