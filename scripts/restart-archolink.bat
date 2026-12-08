@echo off
rem Dev tool for ArchoLink contributors: restarts RimWorld and the Claude desktop app so a newly built
rem ArchoLink.dll (and its tools) load, and Claude reconnects to the fresh MCP server.
rem   1. Closes the Claude desktop app and RimWorld, each only if it is running.
rem   2. Starts RimWorld through Steam.
rem   3. Waits until the ArchoLink MCP server answers on localhost.
rem   4. Starts the Claude desktop app (Store-style packaged install or regular installer).
rem Using another AI client? Change CLIENT_EXE and the :start_client section at the bottom.
rem Usage: scripts\restart-archolink.bat [port]     (port defaults to 7470)

setlocal
rem The packaged (Microsoft Store style) Claude app is started by its app id. This is set before
rem delayed expansion is turned on, because the id contains a "!".
set "CLAUDE_PACKAGE=Claude_pzs8sxrjxfjjc"
set "CLAUDE_APP_ID=shell:AppsFolder\Claude_pzs8sxrjxfjjc!Claude"
setlocal EnableDelayedExpansion

set "PORT=%~1"
if "%PORT%"=="" set "PORT=7470"
set "MCP_URL=http://localhost:%PORT%/mcp"
set "CLIENT_EXE=claude.exe"
set "GAME_EXE=RimWorldWin64.exe"
rem How long to wait for RimWorld to finish loading, in seconds. Big mod lists can take a while.
set "TIMEOUT_SECONDS=600"
set "POLL_SECONDS=5"
rem Waits use ping (one reply per second), which works even when the script runs without a console.
set /a PING_COUNT=POLL_SECONDS+1

echo [1/4] Closing running apps...
call :close_if_running "%CLIENT_EXE%" "Claude desktop app"
call :close_if_running "%GAME_EXE%" "RimWorld"
rem Give Windows a moment to release the port and files.
"%SystemRoot%\System32\ping.exe" -n 4 127.0.0.1 >nul

echo [2/4] Starting RimWorld through Steam...
start "" "steam://rungameid/294100"

echo [3/4] Waiting for the ArchoLink MCP server at %MCP_URL% (up to %TIMEOUT_SECONDS% seconds)...
set /a WAITED=0
:poll
rem Any HTTP answer means the server is up (a plain GET may get 405, which is fine). 000 means nothing is listening yet.
set "CODE=000"
for /f %%c in ('curl.exe -s -o nul -w "%%{http_code}" --max-time 3 "%MCP_URL%" 2^>nul') do set "CODE=%%c"
if not "!CODE!"=="000" goto ready
if !WAITED! GEQ %TIMEOUT_SECONDS% goto timedout
"%SystemRoot%\System32\ping.exe" -n %PING_COUNT% 127.0.0.1 >nul
set /a WAITED+=POLL_SECONDS
echo       Still loading... !WAITED!s
goto poll

:ready
echo       ArchoLink is answering after about !WAITED! seconds.
goto start_client

:timedout
echo       ArchoLink did not answer within %TIMEOUT_SECONDS% seconds.
echo       Check that RimWorld started, that ArchoLink is enabled in the mod list, and the port in its mod settings.
echo       The log is at %USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs\Player.log
echo       Starting Claude anyway; reconnect it once RimWorld has loaded.
set "FAILED=1"

:start_client
echo [4/4] Starting the Claude desktop app...
if exist "%LOCALAPPDATA%\Packages\%CLAUDE_PACKAGE%\" (
    echo       Found the packaged ^(Store-style^) install.
    start "" explorer.exe "!CLAUDE_APP_ID!"
    goto done
)
if exist "%LOCALAPPDATA%\AnthropicClaude\claude.exe" (
    echo       Found the regular install.
    start "" "%LOCALAPPDATA%\AnthropicClaude\claude.exe"
    goto done
)
echo       Could not find the Claude desktop app ^(looked for package %CLAUDE_PACKAGE% and
echo       %LOCALAPPDATA%\AnthropicClaude\claude.exe^). Start it yourself from the Start menu.
set "FAILED=1"

:done
if defined FAILED (
    echo Finished with problems; see above.
    endlocal & exit /b 1
)
echo Done. Start a new chat or session in Claude so it picks up the new tools.
endlocal & exit /b 0

rem ---- helpers ----

rem :close_if_running <exe name> <friendly name>
rem Force-closes a program only if it is running; says nothing about programs that aren't.
:close_if_running
tasklist /FI "IMAGENAME eq %~1" /NH 2>nul | "%SystemRoot%\System32\find.exe" /I "%~1" >nul
if errorlevel 1 exit /b 0
echo       Closing %~2 (%~1)...
taskkill /F /IM "%~1" >nul 2>&1
exit /b 0
