@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
title 卫戍补课 Windows 自动验收
set "GUARDSTUDY_TEST_ROOT=%~dp0"
set "GUARDSTUDY_TEST_LOG=%~dp0data-test\result.txt"
set "GUARDSTUDY_TEST_EXIT=2"
if not exist "%GUARDSTUDY_TEST_ROOT%卫戍补课.exe" goto missing_exe
pushd "%GUARDSTUDY_TEST_ROOT%"
if errorlevel 1 goto invalid_directory

echo 卫戍补课 Windows 自动验收
echo.
echo 测试仅使用安装目录中的 data-test，不修改正式学习记录 data。
echo 测试会打开窗口，请不要关闭测试窗口或切换焦点。
echo 请先关闭正在运行的卫戍补课主程序。
echo.
tasklist /FI "IMAGENAME eq 卫戍补课.exe" /NH 2>nul | find /I "卫戍补课.exe" >nul
if not errorlevel 1 goto running_instance

if exist "%GUARDSTUDY_TEST_LOG%" del /q "%GUARDSTUDY_TEST_LOG%"
if exist "%GUARDSTUDY_TEST_ROOT%data-test\restart-fixture.txt" del /q "%GUARDSTUDY_TEST_ROOT%data-test\restart-fixture.txt"
if exist "%GUARDSTUDY_TEST_LOG%" goto stale_results
if exist "%GUARDSTUDY_TEST_ROOT%data-test\restart-fixture.txt" goto stale_results

echo [1/2] 正在运行界面、词库、回放和核心检查，请等待窗口自动退出……
start "" /wait "%GUARDSTUDY_TEST_ROOT%卫戍补课.exe" --self-test
set "GUARDSTUDY_TEST_EXIT=%ERRORLEVEL%"
if not "%GUARDSTUDY_TEST_EXIT%"=="0" goto test_failed
if not exist "%GUARDSTUDY_TEST_ROOT%data-test\restart-fixture.txt" goto incomplete_results

echo [2/2] 正在运行独立进程重启检查……
start "" /wait "%GUARDSTUDY_TEST_ROOT%卫戍补课.exe" --self-test-restart
set "GUARDSTUDY_TEST_EXIT=%ERRORLEVEL%"
if not "%GUARDSTUDY_TEST_EXIT%"=="0" goto test_failed
if not exist "%GUARDSTUDY_TEST_LOG%" goto incomplete_results
findstr /B /C:"FAIL " "%GUARDSTUDY_TEST_LOG%" >nul
if not errorlevel 1 goto failed_log

echo.
echo 两个测试进程已正常结束，退出码均为 0。请核对日志中的各项检查。
echo 日志：%GUARDSTUDY_TEST_LOG%
echo.
type "%GUARDSTUDY_TEST_LOG%"
start "" notepad.exe "%GUARDSTUDY_TEST_LOG%"
set "GUARDSTUDY_TEST_EXIT=0"
goto finished

:failed_log
set "GUARDSTUDY_TEST_EXIT=1"
goto test_failed

:incomplete_results
set "GUARDSTUDY_TEST_EXIT=1"
echo 自测结果不完整，不能认定测试通过。请不要提前关闭测试窗口。
goto test_failed

:test_failed
echo.
echo 自动验收未成功完成，退出码：%GUARDSTUDY_TEST_EXIT%
echo 日志：%GUARDSTUDY_TEST_LOG%
if exist "%GUARDSTUDY_TEST_LOG%" type "%GUARDSTUDY_TEST_LOG%"
if exist "%GUARDSTUDY_TEST_LOG%" start "" notepad.exe "%GUARDSTUDY_TEST_LOG%"
echo 请保留此日志，用于定位失败的检查。
goto finished

:running_instance
echo 检测到卫戍补课仍在运行。请先关闭主程序和其他验收窗口，再运行本脚本。
goto finished

:stale_results
echo 无法清理上次自测结果。请确认 data-test 目录可写且没有其他测试实例运行。
goto finished

:finished
popd
echo.
pause
exit /b %GUARDSTUDY_TEST_EXIT%

:missing_exe
echo 未找到卫戍补课.exe。请在完整安装目录中运行 RunSelfTest.cmd。
pause
exit /b 2

:invalid_directory
echo 无法访问安装目录。请将程序安装到可写入的非 C 盘目录。
pause
exit /b 2
