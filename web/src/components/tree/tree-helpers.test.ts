import { describe, expect, it } from "vitest";
import { filterTree, type TreeNode } from "@/components/tree/tree-helpers";

const nodes: TreeNode[] = [
  {
    id: "a",
    label: "总部",
    children: [
      { id: "b", label: "一车间", children: [{ id: "c", label: "一车间一班" }] },
      { id: "d", label: "产品A生产部" },
    ],
  },
  { id: "e", label: "行政部" },
];

function ids(list: TreeNode[]): string[] {
  return list.flatMap((node) => [node.id, ...ids(node.children ?? [])]);
}

describe("filterTree", () => {
  it("keeps the ancestor chain (expanded) of a match and the whole subtree of a matching node, drops other siblings", () => {
    const descendant = filterTree(nodes, "一班");
    expect(ids(descendant.nodes)).toEqual(["a", "b", "c"]);
    expect([...descendant.expanded].sort()).toEqual(["a", "b"]);

    const subtree = filterTree(nodes, "一车间");
    expect(ids(subtree.nodes)).toEqual(["a", "b", "c"]);
    expect([...subtree.expanded].sort()).toEqual(["a", "b"]);

    expect(ids(filterTree(nodes, "产品A").nodes)).toEqual(["a", "d"]);
  });

  it("returns the input untouched for a blank keyword, matches case-insensitively and ignores non-string labels", () => {
    const blank = filterTree(nodes, "  ");
    expect(blank.nodes).toBe(nodes);
    expect(blank.expanded).toEqual([]);

    const mixed: TreeNode[] = [
      { id: "x", label: "HR Ops" },
      { id: "y", label: null, children: [{ id: "z", label: "hr shared" }] },
    ];
    expect(ids(filterTree(mixed, "hr").nodes)).toEqual(["x", "y", "z"]);
  });
});
