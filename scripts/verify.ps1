$ErrorActionPreference = "Stop"

$projectRoot = Split-Path -Parent $PSScriptRoot
$python = Join-Path $projectRoot ".venv\Scripts\python.exe"
$platformio = Join-Path $projectRoot ".venv\Scripts\platformio.exe"

if (-not (Test-Path -LiteralPath $python)) {
    throw "Missing .venv. Follow the installation commands in README.md."
}

Push-Location $projectRoot
try {
    & $python -m py_compile config_manager.py device_transport.py pc_app.py send_stats.py scripts\usb_acceptance.py tools\generate_fonts.py
    if ($LASTEXITCODE -ne 0) { throw "Python compilation failed" }
    & $python -m unittest discover -s tests -p "test_*.py" -v
    if ($LASTEXITCODE -ne 0) { throw "Host tests failed" }
    $env:PLATFORMIO_CORE_DIR = Join-Path $projectRoot ".pio-core"
    & $platformio run -e cyd-2432s028
    if ($LASTEXITCODE -ne 0) { throw "Firmware build failed" }
} finally {
    Pop-Location
}
