@echo off
rem 双击：把面板开到副屏。改参数见 desktop\README.md
rem --kiosk 可以换成默认的全屏模式：那样 Esc/F11 能退出，出问题时好收场
setlocal
set EXE=%~dp0SideDeck.Display\bin\Release\net8.0-windows\SideDeck.Display.exe
if not exist "%EXE%" (
  echo 还没编译。先运行 desktop\build.cmd
  pause
  exit /b 1
)
start "" "%EXE%" --display secondary
