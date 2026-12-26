@echo off
title NyxWeave-CBC-Serve
set CODEBUDDY_FORCE_LITE_WB_BUNDLE=1
set HTTP_PROXY=
set HTTPS_PROXY=
set ALL_PROXY=
echo Starting CodeBuddy Web UI server (keep this window OPEN during login) ...
echo.
node "E:\Program Files\WorkBuddyAI\resources\app.asar.unpacked\cli\bin\codebuddy" --serve --open --auth none --port 8461
echo.
echo === server exited (code %ERRORLEVEL%) ===
pause
