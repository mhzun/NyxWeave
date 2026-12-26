@echo off
title NyxWeave-CBC-Login
rem NOTE: do NOT set CODEBUDDY_FORCE_LITE_WB_BUNDLE here - it routes to the
rem headless bundle and the interactive TUI exits silently with code 0.
set HTTP_PROXY=
set HTTPS_PROXY=
set ALL_PROXY=
echo Starting CodeBuddy TUI (interactive) ...
echo.
node "E:\Program Files\WorkBuddyAI\resources\app.asar.unpacked\cli\bin\codebuddy"
echo.
echo === TUI exited (code %ERRORLEVEL%) ===
echo If an error is shown above, screenshot or copy it and send it back to QwenWork.
pause
