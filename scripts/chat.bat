@echo off
setlocal

where node >nul 2>&1
if errorlevel 1 (
    echo Node.js is required to run team chat. Install Node.js 20+ and try again.
    exit /b 1
)

node "%~dp0..\tools\team-chat\cli.js" %*
exit /b %errorlevel%
