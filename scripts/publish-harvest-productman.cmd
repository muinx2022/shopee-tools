@echo off
cd /d "%~dp0.."
if exist "%LOCALAPPDATA%\Microsoft\dotnet" set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"
REM Publish 2 app doc lap con lai (GD2: chua gop vao ShopeeSuite): ShopeeHarvest va ShopeeProductMan (tien than ShopeeUpload).
REM Hai exe dung goc du lieu %AppData%\ShopeeBackend\Workspace (knob Shopee.DataRoot=Workspace nam trong csproj cua tung exe).
REM Dung "|| goto :fail", KHONG dung "if errorlevel 1" (xem giai thich o release-suite.cmd).
dotnet publish app\Harvest\Shopee.Harvest\Shopee.Harvest.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o "publish\ShopeeHarvest" || goto :fail
dotnet publish app\ProductMan\Shopee.ProductMan\Shopee.ProductMan.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o "publish\ShopeeProductMan" || goto :fail
echo.
echo === Xong: publish\ShopeeHarvest\ShopeeHarvest.exe va publish\ShopeeProductMan\ShopeeProductMan.exe ===
pause
goto :eof

:fail
echo.
echo *** PUBLISH HONG - KHONG co ban moi. EXE trong publish\ ^(neu co^) la cua lan truoc. ***
pause
exit /b 1
