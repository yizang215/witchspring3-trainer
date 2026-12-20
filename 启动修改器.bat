@echo off
chcp 65001 >nul
cd /d "%~dp0"
if exist "dist\魔女之泉3修改器.exe" (
    start "" "dist\魔女之泉3修改器.exe"
) else (
    python ws3_trainer_gui.py
)
