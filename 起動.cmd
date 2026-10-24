@echo off
rem SharePoint 管理者 機能カタログ を起動する。dist が無ければ発行してから起動する。
chcp 65001 >nul
pushd "%~dp0"
if not exist "dist\SpoCatalog.exe" (
  echo dist が無いので発行します...
  dotnet publish src\SpoCatalog.App -c Release -o dist -nologo -v:q || pause
  dotnet publish src\SpoCatalog.Cli -c Release -o dist -nologo -v:q || pause
)
start "" "dist\SpoCatalog.exe"
popd
