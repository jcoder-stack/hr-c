import httpx
import respx

from hrc_mcp.backend import HrcApi
from hrc_mcp.permissions import PermissionCache

BASE = "http://host:8080"
CONFIG = {
    "auth": {"grantedPolicies": {"Attendance.Employees": True, "Attendance.Shifts.Update": False}},
    "currentUser": {"id": "u1", "userName": "hr", "name": "HR 甲"},
}


@respx.mock
async def test_granted_returns_true_policies_cached_per_token_until_ttl():
    route = respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=CONFIG))
    cache = PermissionCache(HrcApi(BASE), ttl_seconds=60)

    first = await cache.granted("tok-a")
    second = await cache.granted("tok-a")
    other = await cache.granted("tok-b")

    assert first == {"Attendance.Employees"} and second == first and other == first
    assert route.call_count == 2

    expired = PermissionCache(HrcApi(BASE), ttl_seconds=0)
    await expired.granted("tok")
    await expired.granted("tok")
    assert route.call_count == 4
