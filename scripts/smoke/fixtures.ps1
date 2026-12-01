# ---- 夹具路径 ----
$Tree = Join-Path $Fixtures 'tree'
$Names = Join-Path $Fixtures 'names'
$Links = Join-Path $Fixtures 'links'
$Snapshot = Join-Path $Fixtures 'env-snapshot.json'
$JsonDir = Join-Path $Fixtures 'json'
$KvDir = Join-Path $Fixtures 'kv'
$EnvxDir = Join-Path $Fixtures 'envx'
$LogxDir = Join-Path $Fixtures 'logx'

# 以上绑定在入口作用域供各工具用例共享。
