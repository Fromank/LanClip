@echo off
setlocal
node.exe "%~dp0lanclip.mjs" %*
exit /b %errorlevel%
