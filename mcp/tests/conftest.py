import pathlib
import shutil
import time
import jwt
import pytest
from cryptography.hazmat.primitives.asymmetric import rsa

from hrc_mcp.settings import Settings


class _Key:
    def __init__(self, key):
        self.key = key


class FakeJwkClient:
    """与 jwt.PyJWKClient 同签名，直接给出测试公钥。"""

    def __init__(self, public_key):
        self._public = public_key

    def get_signing_key_from_jwt(self, token):
        return _Key(self._public)


@pytest.fixture(scope="session")
def rsa_key():
    return rsa.generate_private_key(public_exponent=65537, key_size=2048)


@pytest.fixture(scope="session")
def knowledge_dir(tmp_path_factory):
    """测试用知识库目录，布局与镜像里一致：解析器在根上，external/ 放与企微的差异，internal/ 放系统内部知识。
    解析器与候选原因库取 mcp/knowledge/ 里的真实文件；企微差异用测试自带的小 yaml。"""
    root = pathlib.Path(__file__).resolve().parents[1] / "knowledge"
    parsers = [root / "wecom_differences.py", root / "anomaly_causes.py"]
    causes = root / "internal" / "anomaly-causes.yaml"
    d = tmp_path_factory.mktemp("knowledge")
    for p in parsers:
        shutil.copy(p, d / p.name)
    (d / "external").mkdir()
    (d / "internal").mkdir()
    shutil.copy(pathlib.Path(__file__).parent / "knowledge" / "wecom-differences.yaml", d / "external" / "wecom-differences.yaml")
    shutil.copy(causes, d / "internal" / "anomaly-causes.yaml")
    return str(d)


@pytest.fixture(scope="session")
def ui_guide_dir():
    """操作手册目录：用 mcp/knowledge/ui-guide 里的真实手册，覆盖面更真实。"""
    return str(pathlib.Path(__file__).resolve().parents[1] / "knowledge" / "ui-guide")


@pytest.fixture
def settings(knowledge_dir, ui_guide_dir):
    return Settings(
        api_base="http://host:8080",
        issuer="http://10.0.0.10/auth",
        jwks_url="http://host:8080/auth/.well-known/jwks",
        resource_url="http://10.0.0.10/mcp",
        knowledge_dir=knowledge_dir,
        ui_guide_dir=ui_guide_dir,
    )


@pytest.fixture
def make_token(rsa_key, settings):
    def _make(**overrides):
        claims = {
            "iss": settings.issuer + "/",
            "sub": "11111111-2222-3333-4444-555555555555",
            "name": "测试用户",
            "aud": ["AttendanceHost"],
            "scope": "openid profile AttendanceHost",
            "client_id": "mcp_abc",
            "exp": int(time.time()) + 600,
            "iat": int(time.time()),
        }
        claims.update(overrides)
        return jwt.encode(claims, rsa_key, algorithm="RS256", headers={"kid": "test", "typ": "at+jwt"})

    return _make


@pytest.fixture
def mock_api():
    """respx 路由夹具：各工具测试只登记自己用到的端点。"""
    import respx
    import httpx
    with respx.mock(base_url="http://host:8080", assert_all_called=False) as router:
        # 月历与单日解释都会顺带取排班来源；没登记时给空，测试要具体来源时同一路径重新 mock 即覆盖
        router.get("/api/attendance/schedules").mock(return_value=httpx.Response(200, json={"items": []}))
        yield router
