import type { ReactNode } from "react";
import { collectSubtreeIds, type TreeNode } from "@/components/tree/tree-helpers";

export interface DepartmentNodeData {
  id: string;
  code?: string;
  name: string;
  parentId?: string;
}

interface Forest {
  roots: DepartmentNodeData[];
  childrenOf: Map<string, DepartmentNodeData[]>;
}

/**
 * 沿 parentId 单链向上走：链条不落到真实根（无 parentId 或指向不存在/已删部门）就必然自我
 * 重复，重复处到起点这一段就是环。识别出这些节点，建树时才能把它们整体摘到根，不递归。
 */
function detectCycleMembers(
  items: DepartmentNodeData[],
  byId: Map<string, DepartmentNodeData>,
): Set<string> {
  const state = new Map<string, "visiting" | "done">();
  const cycleMembers = new Set<string>();
  for (const start of items) {
    if (state.has(start.id)) continue;
    const path: string[] = [];
    let current: DepartmentNodeData | undefined = start;
    while (current && !state.has(current.id)) {
      state.set(current.id, "visiting");
      path.push(current.id);
      current = current.parentId ? byId.get(current.parentId) : undefined;
    }
    if (current && state.get(current.id) === "visiting") {
      const cycleStart = path.indexOf(current.id);
      for (const id of path.slice(cycleStart)) cycleMembers.add(id);
    }
    for (const id of path) state.set(id, "done");
  }
  return cycleMembers;
}

/** 父级缺失或成环的节点整体挂到根；同级顺序保持输入顺序不重新排序——后端已按名称返回，
 *  二次排序只会让 HR 看到的顺序与别处不一致。 */
function buildForest(items: DepartmentNodeData[]): Forest {
  const byId = new Map(items.map((item) => [item.id, item] as const));
  const cycleMembers = detectCycleMembers(items, byId);
  const roots: DepartmentNodeData[] = [];
  const childrenOf = new Map<string, DepartmentNodeData[]>();
  for (const item of items) {
    const parentId = item.parentId;
    const hasValidParent = parentId !== undefined && byId.has(parentId);
    if (!hasValidParent || cycleMembers.has(item.id)) {
      roots.push(item);
      continue;
    }
    const siblings = childrenOf.get(parentId) ?? [];
    siblings.push(item);
    childrenOf.set(parentId, siblings);
  }
  return { roots, childrenOf };
}

function toTreeNode(
  item: DepartmentNodeData,
  childrenOf: Map<string, DepartmentNodeData[]>,
  renderLabel: (item: DepartmentNodeData) => ReactNode,
): TreeNode {
  const kids = childrenOf.get(item.id) ?? [];
  return {
    id: item.id,
    label: renderLabel(item),
    children: kids.length > 0 ? kids.map((child) => toTreeNode(child, childrenOf, renderLabel)) : undefined,
  };
}

function findNode(nodes: TreeNode[], id: string): TreeNode | undefined {
  for (const node of nodes) {
    if (node.id === id) return node;
    const found = findNode(node.children ?? [], id);
    if (found) return found;
  }
  return undefined;
}

/** 扁平部门列表建成 Tree 块要的节点树。父级缺失（被删或越权看不到）的挂到根；
 *  数据成环时环上节点也全部挂到根，保证每个部门都出现且不递归。 */
export function toDepartmentTreeNodes(
  items: DepartmentNodeData[],
  renderLabel: (item: DepartmentNodeData) => ReactNode,
): TreeNode[] {
  const { roots, childrenOf } = buildForest(items);
  return roots.map((root) => toTreeNode(root, childrenOf, renderLabel));
}

/** 编辑某部门时，父级下拉要排除自己与自己的子树，否则会造出环。 */
export function excludedParentIds(items: DepartmentNodeData[], selfId: string): Set<string> {
  const { roots, childrenOf } = buildForest(items);
  const nodes = roots.map((root) => toTreeNode(root, childrenOf, () => null));
  const target = findNode(nodes, selfId);
  return target ? new Set(collectSubtreeIds(target)) : new Set([selfId]);
}

/** 按层级顺序展开成带深度的扁平表，用于下拉里的缩进显示。 */
export function flattenWithDepth(
  items: DepartmentNodeData[],
): { item: DepartmentNodeData; depth: number }[] {
  const { roots, childrenOf } = buildForest(items);
  const result: { item: DepartmentNodeData; depth: number }[] = [];
  function walk(item: DepartmentNodeData, depth: number) {
    result.push({ item, depth });
    for (const child of childrenOf.get(item.id) ?? []) walk(child, depth + 1);
  }
  for (const root of roots) walk(root, 0);
  return result;
}

/** 下拉多选树用的节点：label 是纯字符串部门名，`filterTree` 的关键字匹配只认字符串 label。 */
export function toDepartmentTreeSelectNodes(items: DepartmentNodeData[]): TreeNode[] {
  return toDepartmentTreeNodes(items, (item) => item.name);
}
