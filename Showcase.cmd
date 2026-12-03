@echo off
rem Launch from Explorer or a user-owned terminal so the development session owns its lifetime.
call "%~dp0build.cmd" host showcase %*
if errorlevel 1 pause
