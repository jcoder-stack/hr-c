# HR.C 客户端一行安装（Windows）：装根证书 → 把 MCP 登记进本机已装的客户端（Claude Code、Codex）。
# 网关按请求地址填好 __HRC_HOST__ / __HRC_SCHEME__ 后提供，HR 在 PowerShell 里直接：
#   irm http://<HR.C 地址>/setup/install.ps1 | iex
# 本机一个客户端都没有时脚本只装证书并打印 MCP 地址；要顺带装 Claude Code 先 $env:HRC_INSTALL_CLAUDE = '1'
# 网关的 HTTPS 端口不是 443 时先指定：
#   $env:HRC_URL = 'https://<HR.C 地址>:8443'; irm http://<HR.C 地址>:8088/setup/install.ps1 | iex
$ErrorActionPreference = 'Stop'

$HrcHost = '__HRC_HOST__'
$HrcScheme = '__HRC_SCHEME__'
$HrcUrl = $env:HRC_URL
if (-not $HrcUrl) {
  if ($HrcHost -match ':') { throw '网关地址带端口，脚本猜不出 HTTPS 端口：先 $env:HRC_URL = "https://主机:端口" 再重跑' }
  $HrcUrl = "https://$HrcHost"
}
$HrcUrl = $HrcUrl.TrimEnd('/')
$McpUrl = "$HrcUrl/mcp"

Write-Host "`n== 1/3 根证书 =="
$pem = Join-Path $env:TEMP 'hrc-rootCA.pem'
Invoke-WebRequest -UseBasicParsing -Uri "${HrcScheme}://$HrcHost/setup/rootCA.pem" -OutFile $pem
$cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($pem)
$sha256 = ([System.Security.Cryptography.SHA256]::Create().ComputeHash($cert.RawData) | ForEach-Object { $_.ToString('X2') }) -join ':'
Write-Host "  $($cert.Subject)"
Write-Host "  SHA256: $sha256"
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
# 管理员装到本机、全部用户生效；普通用户装到当前用户，Windows 会弹一次安全警告
$location = if ($isAdmin) { 'LocalMachine' } else { 'CurrentUser' }
$store = New-Object System.Security.Cryptography.X509Certificates.X509Store('Root', $location)
$store.Open('ReadWrite')
if ($store.Certificates.Find('FindByThumbprint', $cert.Thumbprint, $false).Count -gt 0) {
  Write-Host "  已在 $location 信任列表里，跳过"
} else {
  if (-not $isAdmin) { Write-Host '  Windows 会弹出安全警告，核对上面的指纹后点「是」' }
  $store.Add($cert)
  Write-Host "  已装入 $location 的受信任的根证书颁发机构"
}
$store.Close()

Write-Host "`n== 2/3 登记 MCP =="
$env:Path = "$env:USERPROFILE\.local\bin;$env:Path"
# 原生命令写 stderr 在 Windows PowerShell 里会被当成错误中止，这一段放宽
$ErrorActionPreference = 'Continue'
$registered = $false
if ($env:HRC_INSTALL_CLAUDE -eq '1' -and -not (Get-Command claude -ErrorAction SilentlyContinue)) {
  Write-Host '  安装 Claude Code…'
  Invoke-Expression (Invoke-RestMethod -Uri 'https://claude.ai/install.ps1')
  if (-not (Get-Command claude -ErrorAction SilentlyContinue)) { throw 'Claude Code 装完后仍找不到 claude 命令，请新开一个 PowerShell 重跑本脚本' }
}
if (Get-Command claude -ErrorAction SilentlyContinue) {
  # 用户级配置：在任何目录打开 claude 都能用；重复执行本脚本只会覆盖同名条目
  & claude mcp remove --scope user hrc 2>&1 | Out-Null
  & claude mcp add --scope user --transport http hrc $McpUrl 2>&1 | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "claude mcp add 失败（退出码 $LASTEXITCODE）" }
  $line = (& claude mcp list 2>&1 | Out-String) -split "`n" | Where-Object { $_ -match '^hrc: ' } | Select-Object -First 1
  if ($line -match 'Connected|Needs authentication') {
    Write-Host '  Claude Code：已登记并连上。运行 claude，输入 /mcp，选 hrc 登录一次'
  } else {
    Write-Host "  Claude Code：已登记，但连接检查未通过：$line"
  }
  $registered = $true
}
if (Get-Command codex -ErrorAction SilentlyContinue) {
  & codex mcp remove hrc 2>&1 | Out-Null
  # codex mcp add 探测到 OAuth 会当场打开浏览器登录并等回调，所以不能吞掉输出；HR 在浏览器里登录完它才返回
  Write-Host '  Codex：登记后会立刻打开浏览器，用 HR.C 账号登录一次'
  & codex mcp add hrc --url $McpUrl
  $registered = $true
}
if (-not $registered) {
  Write-Host "  本机没有找到 Claude Code 或 Codex。要装 Claude Code 就先 `$env:HRC_INSTALL_CLAUDE = '1' 再重跑"
}

Write-Host "`n== 3/3 其他客户端 =="
Write-Host "MCP 地址（Streamable HTTP，OAuth 登录，不填 Header）：`n  $McpUrl"
Write-Host "WorkBuddy：连接器 → 自定义 MCP，在 mcpServers 里加：`n  `"hrc`": { `"type`": `"streamableHttp`", `"url`": `"$McpUrl`" }"
Write-Host '豆包工作：技能·连接器·伙伴 → 新建自定义连接器，传输类型 Streamable HTTP，服务器 URL 填上面的地址'
Write-Host '不走 OAuth 登录、或授权老是中途失效：在 HR.C【个人中心】→【MCP 密钥】新建一把，照页面给出的配置以 Header 方式填进客户端'
Write-Host "`n完成。首次使用时浏览器会弹出 HR.C 登录页，用自己的账号登录一次即可。"
