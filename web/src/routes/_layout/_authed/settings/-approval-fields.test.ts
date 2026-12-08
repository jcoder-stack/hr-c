import { describe, expect, it } from "vitest";
import { controlOptions } from "@/routes/_layout/_authed/settings/-approval-fields";

const L = (key: string, ...args: string[]) => [key, ...args].join("|");

describe("controlOptions", () => {
  const group = {
    controls: [
      { id: "Text-1", title: "事由" },
      { id: "Selector-2", title: "类型" },
    ],
  };

  it.each([
    {
      name: "未读取过：只有已保存的 ID，标签就是 ID",
      group: undefined,
      saved: ["Text-9"],
      expected: [{ value: "Text-9", label: "Text-9" }],
    },
    {
      name: "读取到且包含已保存：不重复，按读取顺序",
      group,
      saved: ["Selector-2"],
      expected: [
        { value: "Text-1", label: "App::ApprovalFieldOption|事由|Text-1" },
        { value: "Selector-2", label: "App::ApprovalFieldOption|类型|Selector-2" },
      ],
    },
    {
      name: "已保存但未读到：补在读取到的控件之后",
      group,
      saved: ["Text-9"],
      expected: [
        { value: "Text-1", label: "App::ApprovalFieldOption|事由|Text-1" },
        { value: "Selector-2", label: "App::ApprovalFieldOption|类型|Selector-2" },
        { value: "Text-9", label: "App::ApprovalFieldNotInRecent|Text-9" },
      ],
    },
  ])("$name", ({ group: g, saved, expected }) => {
    expect(controlOptions(g, saved, L as never)).toEqual(expected);
  });
});
