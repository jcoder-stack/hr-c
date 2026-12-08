/** 姓名优先，取不到回退成员 id，都没有时给个占位符，避免 UI 出现空白。 */
export function displayUser(
  name: string | null | undefined,
  id: string | null | undefined,
): string {
  const trimmedName = name?.trim();
  if (trimmedName) {
    return trimmedName;
  }
  if (id) {
    return id;
  }
  return "—";
}
