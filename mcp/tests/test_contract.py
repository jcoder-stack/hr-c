import importlib.util
import pathlib

ROOT = pathlib.Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("check_contract", ROOT / "tools" / "check-contract.py")
check = importlib.util.module_from_spec(spec)
spec.loader.exec_module(check)

SWAGGER = {
    "paths": {
        "/api/attendance/employees": {"get": {
            "parameters": [{"name": "Filter", "in": "query"}, {"name": "MaxResultCount", "in": "query"}],
            "responses": {"200": {"content": {"application/json": {"schema": {"$ref": "#/components/schemas/PagedEmployee"}}}}},
        }},
        "/api/attendance/attendance-groups/{id}": {"get": {"parameters": [], "responses": {"200": {"content": {"application/json": {"schema": {"$ref": "#/components/schemas/Group"}}}}}}},
    },
    "components": {"schemas": {
        "PagedEmployee": {"type": "object", "properties": {"items": {"type": "array", "items": {"$ref": "#/components/schemas/Employee"}}}},
        "Employee": {"type": "object", "properties": {"id": {"type": "string"}, "departments": {"type": "array", "items": {"$ref": "#/components/schemas/Dept"}}}},
        "Dept": {"type": "object", "properties": {"path": {"type": "array", "items": {"type": "string"}}}},
        "Group": {"type": "object", "properties": {"name": {"type": "string"}}},
    }},
}


def test_resolve_path_matches_templates_and_prefers_an_exact_path():
    assert check.resolve_path(SWAGGER, "GET", "/api/attendance/attendance-groups/{id}") is not None
    assert check.resolve_path(SWAGGER, "GET", "/api/attendance/attendance-groups/00000000-0000-0000-0000-000000000000") is not None
    assert check.resolve_path(SWAGGER, "POST", "/api/attendance/employees") is None
    spec = {
        "paths": {
            "/api/x/{id}": {"get": {"parameters": [], "responses": {}}},
            "/api/x/by-employees": {"get": {"parameters": [{"name": "EmployeeIds", "in": "query"}], "responses": {}}},
        },
        "components": {"schemas": {}},
    }
    op = check.resolve_path(spec, "GET", "/api/x/by-employees")
    assert check.missing_query(op, ("EmployeeIds",)) == []


def test_missing_query_is_case_insensitive():
    op = check.resolve_path(SWAGGER, "GET", "/api/attendance/employees")
    assert check.missing_query(op, ("filter", "MaxResultCount", "Status")) == ["Status"]


def test_missing_fields_walks_refs_and_arrays():
    op = check.resolve_path(SWAGGER, "GET", "/api/attendance/employees")
    assert check.missing_fields(SWAGGER, op, ("items[].id", "items[].departments[].path", "items[].name", "totalCount")) == ["items[].name", "totalCount"]
