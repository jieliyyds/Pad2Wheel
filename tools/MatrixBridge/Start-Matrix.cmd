@echo off
cd /d "%~dp0"
if not exist "Matrix\Pad2Wheel.Matrix.exe" (
    echo Matrix adapter is not in this package.
    pause
    exit /b 1
)
"Matrix\Pad2Wheel.Matrix.exe" %*
