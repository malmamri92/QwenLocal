$ErrorActionPreference = 'Stop'

Write-Host 'Building QwenLocal...'
dotnet build "$PSScriptRoot\..\QwenLocal.csproj" --no-restore

Write-Host 'Checking AgentBackend Python syntax...'
$python = Join-Path $PSScriptRoot '..\AgentBackend\.venv\Scripts\python.exe'
if (-not (Test-Path $python)) { throw "Missing AgentBackend Python runtime: $python" }
& $python -m py_compile `
    (Join-Path $PSScriptRoot '..\AgentBackend\server.py') `
    (Join-Path $PSScriptRoot '..\AgentBackend\tools.py') `
    (Join-Path $PSScriptRoot '..\AgentBackend\config.py')
if ($LASTEXITCODE -ne 0) { throw 'Python syntax check failed.' }

Write-Host 'Checking local OpenAI-compatible provider contract...'
& $python (Join-Path $PSScriptRoot 'local-provider-smoke.py')
if ($LASTEXITCODE -ne 0) { throw 'Local provider smoke test failed.' }

Write-Host 'Checking tracked release hygiene...'
$tracked = git -C (Join-Path $PSScriptRoot '..') ls-files
$forbidden = $tracked | Where-Object { $_ -match '(^|/)(bin|obj|publish|artifacts|AgentBackend/\.venv|AgentBackend/logs)(/|$)|\.bak$' }
if ($forbidden) { $forbidden | ForEach-Object { Write-Error "Forbidden tracked release artifact: $_" }; exit 1 }

Write-Host 'Release verification passed.'
