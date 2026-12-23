@echo off
rem Proverki P01-P15 na ustanovlennoy programme. Ryadom dolzhny lezhat vse proekty "Proverka ..." i "Primer etapa 6".
setlocal
set "APP=%~1"
if "%APP%"=="" set "APP=%LocalAppData%\Programs\VISIT Project Pro\VisitProjectPro.exe"
if not exist "%APP%" set "APP=%ProgramFiles%\VISIT Project Pro\VisitProjectPro.exe"
if not exist "%APP%" (echo VISIT Project Pro not found & pause & exit /b 1)
start "" /wait "%APP%" --selfcheck "%~dp0." "%~dp0selfcheck.txt"
if errorlevel 1 (echo ERROR, see selfcheck.txt & exit /b 1)
echo OK, see selfcheck.txt
