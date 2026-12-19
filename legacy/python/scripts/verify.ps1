$ErrorActionPreference = "Stop"

$clientRoot = Split-Path -Parent $PSScriptRoot
$projectRoot = Split-Path -Parent (Split-Path -Parent $clientRoot)

function Test-CommandRuns {
    param(
        [string]$Executable,
        [string[]]$BaseArgs
    )
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        & $Executable @BaseArgs -c "import sys; raise SystemExit(0 if sys.version_info >= (3, 10) else 1)" *> $null
        return ($LASTEXITCODE -eq 0)
    } catch {
        return $false
    } finally {
        $ErrorActionPreference = $previousPreference
    }
}

function Resolve-PythonCommand {
    $venvPython = Join-Path $projectRoot ".venv\Scripts\python.exe"
    if ((Test-Path -LiteralPath $venvPython) -and (Test-CommandRuns -Executable $venvPython -BaseArgs @())) {
        return @{ Executable = $venvPython; BaseArgs = @(); FromVenv = $true }
    }

    $pyCmd = Get-Command py -ErrorAction SilentlyContinue
    if ($pyCmd) {
        foreach ($ver in @("-3.14", "-3")) {
            if (Test-CommandRuns -Executable $pyCmd.Source -BaseArgs @($ver)) {
                return @{ Executable = $pyCmd.Source; BaseArgs = @($ver); FromVenv = $false }
            }
        }
    }

    $pythonCmd = Get-Command python -ErrorAction SilentlyContinue
    if ($pythonCmd -and (Test-CommandRuns -Executable $pythonCmd.Source -BaseArgs @())) {
        return @{ Executable = $pythonCmd.Source; BaseArgs = @(); FromVenv = $false }
    }

    throw "No working Python interpreter found. Recreate .venv or install Python 3.10+ (see README.md)."
}

function Resolve-PlatformIOCommand {
    param([hashtable]$PythonInfo)

    $venvPio = Join-Path $projectRoot ".venv\Scripts\platformio.exe"
    if ($PythonInfo.FromVenv -and (Test-Path -LiteralPath $venvPio)) {
        return @{ Executable = $venvPio; BaseArgs = @() }
    }

    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        & $PythonInfo.Executable @($PythonInfo.BaseArgs) -m platformio --version *> $null
        if ($LASTEXITCODE -eq 0) {
            return @{ Executable = $PythonInfo.Executable; BaseArgs = @($PythonInfo.BaseArgs) + @("-m", "platformio") }
        }
    } catch {
    } finally {
        $ErrorActionPreference = $previousPreference
    }

    $pioCmd = Get-Command platformio -ErrorAction SilentlyContinue
    if ($pioCmd) {
        return @{ Executable = $pioCmd.Source; BaseArgs = @() }
    }

    throw "Missing PlatformIO. Install it with 'pip install platformio' or recreate .venv."
}

$python = Resolve-PythonCommand
$platformio = Resolve-PlatformIOCommand -PythonInfo $python

$previousPythonPath = $env:PYTHONPATH
Push-Location $clientRoot
try {
    $env:PYTHONPATH = "$projectRoot;$previousPythonPath"
    & $python.Executable @($python.BaseArgs) -m py_compile config_manager.py device_transport.py pc_app.py send_stats.py scripts\device_acceptance.py scripts\usb_acceptance.py ..\..\tools\generate_fonts.py
    if ($LASTEXITCODE -ne 0) { throw "Python compilation failed" }
    & $python.Executable @($python.BaseArgs) -m unittest discover -s tests -p "test_*.py" -v
    if ($LASTEXITCODE -ne 0) { throw "Host tests failed" }
    Set-Location -LiteralPath $projectRoot
    $env:PLATFORMIO_CORE_DIR = Join-Path $projectRoot ".pio-core"
    & $platformio.Executable @($platformio.BaseArgs) run -e cyd-2432s028
    if ($LASTEXITCODE -ne 0) { throw "Firmware build failed" }
} finally {
    $env:PYTHONPATH = $previousPythonPath
    Pop-Location
}
