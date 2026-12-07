@echo off
rem 编成一个不依赖 .NET 运行时的单文件 exe，产物：desktop\SideDeck.Display\out\SideDeck.Display.exe
setlocal
cd /d "%~dp0SideDeck.Display"
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o out
if errorlevel 1 (
  echo 编译失败。
  pause
  exit /b 1
)
echo.
echo 完成：%~dp0SideDeck.Display\out\SideDeck.Display.exe
pause
