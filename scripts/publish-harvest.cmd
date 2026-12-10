@echo off
cd /d "%~dp0.."
if exist "%LOCALAPPDATA%\Microsoft\dotnet" set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"
REM Publish app doc lap con lai: ShopeeHarvest (chua gop vao ShopeeSuite). Product Man (GD3) da thanh tab trong ShopeeSuite, khong con exe rieng.
REM Harvest dung goc du lieu %AppData%\ShopeeBackend\Workspace (knob Shopee.DataRoot=Workspace nam trong csproj).
REM Dung "|| goto :fail", KHONG dung "if errorlevel 1" (xem giai thich o release-suite.cmd).
dotnet publish app\Harvest\Shopee.Harvest\Shopee.Harvest.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o "publish\ShopeeHarvest" || goto :fail
echo.
echo === Xong: publish\ShopeeHarvest\ShopeeHarvest.exe ===
pause
goto :eof

:fail
echo.
echo *** PUBLISH HONG - KHONG co ban moi. EXE trong publish\ ^(neu co^) la cua lan truoc. ***
pause
exit /b 1
