import { describe, expect, it } from "vitest";
import {
  excludedParentIds,
  flattenWithDepth,
} from "./department-tree";

const flat = [
  { id: "a", name: "总部" },
  { id: "b", name: "一车间", parentId: "a" },
  { id: "c", name: "一车间一班", parentId: "b" },
  { id: "d", name: "产品A生产部", parentId: "a" },
  { id: "orphan", name: "已删部门的下属", parentId: "gone" },
];

describe("flattenWithDepth", () => {
  it("orders parents before children with depth, and does not hang on a cycle", () => {
    expect(flattenWithDepth(flat).map((x) => [x.item.id, x.depth])).toEqual([
      ["a", 0],
      ["b", 1],
      ["c", 2],
      ["d", 1],
      ["orphan", 0],
    ]);
    const cyclic = [
      { id: "x", name: "X", parentId: "y" },
      { id: "y", name: "Y", parentId: "x" },
      { id: "z", name: "Z" },
    ];
    expect(flattenWithDepth(cyclic).map((x) => x.item.id).sort()).toEqual(["x", "y", "z"]);
  });
});

describe("excludedParentIds", () => {
  it("excludes the node itself and its whole subtree, only itself for a leaf", () => {
    expect([...excludedParentIds(flat, "b")].sort()).toEqual(["b", "c"]);
    expect([...excludedParentIds(flat, "c")]).toEqual(["c"]);
  });
});
