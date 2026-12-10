@echo off
rem Starts two OpenEDMW windows on this computer that play one network match over a direct
rem connection (no Steam needed): the first hosts, the second joins it. In the host window
rem press Multiplayer is not needed; the lobby opens by itself. Set the second seat's players,
rem then press Start Game in the host window.
cd /d "%~dp0"
call "%~dp0run-viewer.bat" -- --no-steam --host-direct
timeout /t 8 /nobreak >nul
call "%~dp0run-viewer.bat" -- --no-steam --join=127.0.0.1
