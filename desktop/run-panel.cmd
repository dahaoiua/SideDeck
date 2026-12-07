@echo off
rem 双击：把面板开到副屏（置顶、自动重连）。改参数见 README.md
setlocal
set EXE=%~dp0SideDeck.Display\bin\Release\net8.0-windows\SideDeck.Display.exe
if not exist "%EXE%" (
  echo 还没编译。先运行 desktop\build.cmd
  pause
  exit /b 1
)
start "" "%EXE%" --display secondary --topmost
