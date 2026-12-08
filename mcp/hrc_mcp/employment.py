def employed_on(emp: dict, day: str) -> bool:
    """员工在 day（YYYY-MM-DD）这天是否在职。
    与后端一致：入职日为空即从一开始就在职；离职日为空即仍在职，但人已离职时这种没收尾的段不算。"""
    left = emp.get("status") in (1, "Left")
    return any((not s.get("hireDate") or s["hireDate"][:10] <= day)
               and (s["leaveDate"][:10] >= day if s.get("leaveDate") else not left)
               for s in emp.get("employments") or [])
