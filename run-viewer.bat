@echo off
rem Builds the OpenEDMW asset viewer and starts it with the .NET build of Godot 4.
rem Godot is found through the GODOT_MONO variable, a "godot" folder next to this
rem file, or a GODOT folder on the Desktop.
setlocal enabledelayedexpansion
cd /d "%~dp0"

set "GODOT_EXE="
if defined GODOT_MONO if exist "%GODOT_MONO%" set "GODOT_EXE=%GODOT_MONO%"
if not defined GODOT_EXE (
  for %%D in ("%~dp0godot" "%~dp0..\godot" "%USERPROFILE%\Desktop\GODOT" "%USERPROFILE%\OneDrive\Desktop\GODOT") do (
    if not defined GODOT_EXE if exist "%%~D" (
      for /f "delims=" %%F in ('dir /b /s "%%~D\Godot_v4*mono_win64.exe" 2^>nul') do (
        if not defined GODOT_EXE set "GODOT_EXE=%%F"
      )
    )
  )
)
if not defined GODOT_EXE (
  echo Could not find the .NET build of Godot 4 ^(Godot_v4.x-stable_mono_win64.exe^).
  echo Download it from https://godotengine.org/download/windows/ ^(the ".NET" version^)
  echo and unzip it into a GODOT folder on your Desktop, or set GODOT_MONO to the exe.
  pause
  exit /b 1
)

where dotnet >nul 2>nul
if errorlevel 1 (
  echo The .NET SDK ^(8 or newer^) is required. Get it from https://dotnet.microsoft.com/download
  pause
  exit /b 1
)

echo Building the viewer...
dotnet build "%~dp0client\OpenEDMW.Client.csproj" -c Debug -v q -nologo
if errorlevel 1 (
  echo Build failed.
  pause
  exit /b 1
)

echo Starting "%GODOT_EXE%"
start "" "%GODOT_EXE%" --path "%~dp0client" %*
endlocal
