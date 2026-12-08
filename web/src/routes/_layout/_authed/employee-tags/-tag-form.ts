import type { Localize } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import type {
  JcStackAttendanceDirectoryCreateUpdateEmployeeTagDto,
  JcStackAttendanceDirectoryEmployeeTagDto,
} from "@/api/models";
import { postApiAttendanceEmployeeTagsBody } from "@/api/schemas/employee-tag/employee-tag";

export interface TagFormValues {
  name: string;
  description: string;
  isActive: boolean;
}

export const EMPTY_TAG_VALUES: TagFormValues = { name: "", description: "", isActive: true };

export function toValues(record: JcStackAttendanceDirectoryEmployeeTagDto): TagFormValues {
  return {
    name: record.name ?? "",
    description: record.description ?? "",
    isActive: record.isActive ?? true,
  };
}

export function toInput(v: TagFormValues): JcStackAttendanceDirectoryCreateUpdateEmployeeTagDto {
  return {
    name: v.name,
    // 空说明栏发 undefined 而不是空串：库里留一个空字符串和「没填」在界面上长得一样，查起来却不同
    description: v.description === "" ? undefined : v.description,
    isActive: v.isActive,
  };
}

export function createTagSchema(L: Localize) {
  return postApiAttendanceEmployeeTagsBody.extend({
    name: z.string().min(1, L("Form:Required")),
    description: z.string(),
    isActive: z.boolean(),
  });
}

/** 企微同步来的标签在本系统只读（后端 `TagSource`），界面据此关掉全部写入入口。 */
export function isReadOnlyTag(record: JcStackAttendanceDirectoryEmployeeTagDto | undefined): boolean {
  return (record?.source ?? 0) !== 0;
}
