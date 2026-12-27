$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\..\.."
$base='build\reference'
New-Item -Type Directory -Force $base | Out-Null
git archive -o build\source.tar 88b3274
tar -xf build\source.tar -C $base
npm.cmd --prefix "$base/frontend" ci
if ($LASTEXITCODE) {throw "legacy npm install failed"}
npm.cmd --prefix "$base/frontend" run build
if ($LASTEXITCODE) {throw "frontend build failed"}
Push-Location $base
try {
# Separate the benchmark instance and disable network/credential lookup.
(Get-Content main.go -Raw).Replace('fd1cf8db','9d96b011').Replace('命令面板','CP Benchmark') | Set-Content main.go -Encoding utf8NoBOM
(Get-Content update_windows.go -Raw).Replace('https://api.github.com','http://127.0.0.1:1').Replace('token: githubToken()', 'token: ""') | Set-Content update_windows.go -Encoding utf8NoBOM
go build -tags desktop,production -trimpath -ldflags '-H windowsgui -s -w' -o baseline.exe .
if ($LASTEXITCODE) {throw "build failed"}
} finally {Pop-Location}
