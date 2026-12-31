@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul

:: ============================================================
::  SETTINGS - Change these values as needed
:: ============================================================
set "TEXTURE_SIZE=2048"
set "EXPORT_WIDTH=%TEXTURE_SIZE%"
set "EXPORT_HEIGHT=%TEXTURE_SIZE%"
set "OUTPUT_FOLDER=Export"
set "INKSCAPE_EXE=C:\Program Files\Inkscape\bin\inkscape.com"
:: ============================================================

pushd "%~dp0"

:: Locate Inkscape (prefers inkscape.com for clean console piping)
set "FOUND_INKSCAPE="
if exist "%INKSCAPE_EXE%" (
    set "FOUND_INKSCAPE=%INKSCAPE_EXE%"
) else if exist "C:\Program Files\Inkscape\bin\inkscape.exe" (
    set "FOUND_INKSCAPE=C:\Program Files\Inkscape\bin\inkscape.exe"
) else (
    for /f "delims=" %%I in ('where inkscape.com 2^>nul') do (
        if not defined FOUND_INKSCAPE set "FOUND_INKSCAPE=%%I"
    )
)

if not defined FOUND_INKSCAPE (
    echo [ERROR] Could not find Inkscape.
    echo Checked: "%INKSCAPE_EXE%"
    echo Update INKSCAPE_EXE at the top of this .bat file and try again.
    echo.
    popd
    pause
    exit /b 1
)

:: Count .svg files in this folder
set /a TOTAL=0
for %%F in ("*.svg") do set /a TOTAL+=1

if %TOTAL%==0 (
    echo No .svg files found in:
    echo   %CD%
    echo.
    popd
    pause
    exit /b 0
)

if not exist "%OUTPUT_FOLDER%" mkdir "%OUTPUT_FOLDER%"

set "CMD_FILE=%TEMP%\inkscape_batch_%RANDOM%_%RANDOM%.txt"
if exist "%CMD_FILE%" del /f /q "%CMD_FILE%" >nul 2>&1

echo ============================================================
echo  Inkscape Batch SVG to PNG Exporter
echo ============================================================
echo  Source folder : %CD%
echo  Output folder : %CD%\%OUTPUT_FOLDER%
echo  Resolution    : %EXPORT_WIDTH% x %EXPORT_HEIGHT% px (full page)
echo  SVG files     : %TOTAL%
echo ============================================================
echo.
echo Building batch queue...

for %%F in ("*.svg") do (
    set "SVG_NAME=%%~nxF"
    set "BASE_NAME=%%~nF"
    setlocal EnableDelayedExpansion
    echo   [Queued] !SVG_NAME!
    >>"!CMD_FILE!" echo file-open:!SVG_NAME!; export-area-page; export-type:png; export-width:!EXPORT_WIDTH!; export-height:!EXPORT_HEIGHT!; export-background-opacity:0; export-filename:!OUTPUT_FOLDER!\!BASE_NAME!.png; export-do; file-close
    endlocal
)
>>"%CMD_FILE%" echo quit

echo.
echo Running Inkscape in a single session...
"%FOUND_INKSCAPE%" --shell < "%CMD_FILE%" >nul
set "INK_EXIT=%ERRORLEVEL%"

del /f /q "%CMD_FILE%" >nul 2>&1

:: Verify output files for the summary
set /a EXPORTED=0
set /a MISSING=0
for %%F in ("*.svg") do (
    if exist "%OUTPUT_FOLDER%\%%~nF.png" (
        set /a EXPORTED+=1
    ) else (
        set /a MISSING+=1
        set "MISS_NAME=%%~nxF"
        setlocal EnableDelayedExpansion
        echo   [FAILED] !MISS_NAME!
        endlocal
    )
)

echo.
echo ============================================================
echo  Summary
echo ============================================================
echo  Queued    : %TOTAL% SVG file(s)
echo  Exported  : %EXPORTED% PNG file(s) in "%OUTPUT_FOLDER%\"
if %MISSING% GTR 0 echo  Missing   : %MISSING% file(s) failed to export
if not "%INK_EXIT%"=="0" echo  Warning   : Inkscape exited with code %INK_EXIT%
echo ============================================================
echo.

popd
pause
endlocal
