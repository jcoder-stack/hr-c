import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { RowData } from "@tanstack/react-table";
import { Download, RefreshCw, Rows3 } from "lucide-react";
import type { ReactNode } from "react";
import { useEffect, useRef, useState } from "react";
import type { DataTableInstance } from "@/components/data-table/use-data-table";
import { Button } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Input } from "@/components/ui/input";
import { Separator } from "@/components/ui/separator";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { cn } from "@/lib/utils";

/** 顶部条功能图标钮的共同外观：ghost 32px 方钮、静态色比正文更轻，hover 才提亮。 */
const UTILITY_ICON_CLASS = "size-8 text-muted-foreground";
const SEARCH_DEBOUNCE_MS = 400;

export interface DataTableToolbarProps<TData extends RowData> {
  table: DataTableInstance<TData>;
  /** 是否渲染内建搜索框；缺省 true。传了 `left` 时搜索框让位。 */
  search?: boolean;
  searchPlaceholder?: string;
  /** 左区自定义内容（如内联查询字段）；提供时替代内建搜索框。 */
  left?: ReactNode;
  /** 有选中行时替换整个左区的批量操作内容；缺席则选中时左区维持原样。 */
  bulk?: ReactNode;
  /** 刷新回调；缺席不渲染刷新按钮。`refreshing` 为 true 时图标旋转。 */
  onRefresh?: () => void;
  refreshing?: boolean;
  /** 导出插槽；缺席不渲染导出按钮，组件库不内置导出实现。 */
  onExport?: () => void;
  /** 页面级动作（如「新增」），primary 归它；与右侧功能图标组之间以竖线分隔。 */
  actions?: ReactNode;
  /** 左区搜索框之后的筛选控件（下拉等），与搜索框同属左区。 */
  filters?: ReactNode;
  /** 功能区最前的散件（如查询面板开合钮），排在刷新之前，与「改表格外观」的那几个分开。 */
  utilityLeading?: ReactNode;
  /** trailing 区：列显隐菜单等散件，并入右侧功能图标组。 */
  children?: ReactNode;
}

/** 表格卡片顶部条：左区三态（自定义内容/搜索框 ⇄ 批量操作），右区恒定
 * （actions │ utilityLeading · 刷新 · 导出 · 密度 · trailing）。Enter 立即提交搜索。 */
export function DataTableToolbar<TData extends RowData>(props: DataTableToolbarProps<TData>) {
  const L = useLocalization();
  const { state, SelectedCount } = props.table;
  const showSearch = props.search ?? true;

  // 即时值持有在组件本体而非条件子树：批量态会把整个左区换成 props.bulk，
  // 若把这份 state 放进搜索框所在的三元分支，批量态一进一出输入内容就丢了。
  const [searchInput, setSearchInput] = useState(state.params.filter);
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);
  const { commitSearch } = state;

  useEffect(() => () => clearTimeout(timer.current), []);

  const onSearchChange = (value: string) => {
    setSearchInput(value);
    clearTimeout(timer.current);
    timer.current = setTimeout(() => commitSearch(value), SEARCH_DEBOUNCE_MS);
  };

  const flushSearch = () => {
    clearTimeout(timer.current);
    commitSearch(searchInput);
  };

  const search = showSearch ? (
    <Input
      className="h-8 w-56"
      value={searchInput}
      placeholder={props.searchPlaceholder ?? L("Table:Search")}
      onChange={(e) => onSearchChange(e.target.value)}
      onKeyDown={(e) => e.key === "Enter" && flushSearch()}
    />
  ) : null;
  const idle =
    props.left ??
    (props.filters ? (
      <div className="flex flex-wrap items-center gap-2">
        {search}
        {props.filters}
      </div>
    ) : (
      search
    ));

  // 只有在给了 bulk 内容时才订阅选中态：没有批量内容的表，左区恒定，多挂一个订阅者没有意义。
  const left =
    props.bulk === undefined ? (
      idle
    ) : (
      <SelectedCount>{(count) => (count > 0 ? props.bulk : idle)}</SelectedCount>
    );

  return (
    <div className="flex flex-wrap items-center gap-2 border-b px-4 py-2">
      {left}
      <div className="ml-auto flex items-center gap-2">
        {props.actions}
        {props.actions ? <Separator orientation="vertical" className="mx-1 !h-5" /> : null}
        <div className="flex items-center gap-1">
          {props.utilityLeading}
          {props.onRefresh && (
            <Tooltip>
              <TooltipTrigger asChild>
                <Button
                  type="button"
                  variant="ghost"
                  size="icon"
                  className={UTILITY_ICON_CLASS}
                  aria-label={L("Table:Refresh")}
                  onClick={props.onRefresh}
                >
                  <RefreshCw className={cn(props.refreshing && "animate-spin")} />
                </Button>
              </TooltipTrigger>
              <TooltipContent>{L("Table:Refresh")}</TooltipContent>
            </Tooltip>
          )}
          {props.onExport && (
            <Tooltip>
              <TooltipTrigger asChild>
                <Button
                  type="button"
                  variant="ghost"
                  size="icon"
                  className={UTILITY_ICON_CLASS}
                  aria-label={L("Table:Export")}
                  onClick={props.onExport}
                >
                  <Download />
                </Button>
              </TooltipTrigger>
              <TooltipContent>{L("Table:Export")}</TooltipContent>
            </Tooltip>
          )}
          <DropdownMenu>
            <Tooltip>
              <TooltipTrigger asChild>
                <DropdownMenuTrigger asChild>
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    className={UTILITY_ICON_CLASS}
                    aria-label={L("Table:Density")}
                  >
                    <Rows3 />
                  </Button>
                </DropdownMenuTrigger>
              </TooltipTrigger>
              <TooltipContent>{L("Table:Density")}</TooltipContent>
            </Tooltip>
            <DropdownMenuContent align="end">
              <DropdownMenuRadioGroup
                value={state.density}
                onValueChange={(value) => {
                  // 收窄而非断言：菜单项之外的值（将来加档位忘了同步这里）宁可无声忽略，
                  // 也不要把非法字符串塞进状态机。
                  if (value === "comfortable" || value === "compact") state.setDensity(value);
                }}
              >
                <DropdownMenuRadioItem value="comfortable">
                  {L("Table:DensityComfortable")}
                </DropdownMenuRadioItem>
                <DropdownMenuRadioItem value="compact">
                  {L("Table:DensityCompact")}
                </DropdownMenuRadioItem>
              </DropdownMenuRadioGroup>
            </DropdownMenuContent>
          </DropdownMenu>
          {props.children}
        </div>
      </div>
    </div>
  );
}
