@echo off
rem Zamer bystrodeystviya na vseh proektah .visit iz papki etogo fayla. Otchety - v papke reports ryadom.
rem Put k programme mozhno ukazat pervym parametrom: benchmark.cmd "D:\...\VisitProjectPro.exe"
setlocal
set "APP=%~1"
if "%APP%"=="" set "APP=%LocalAppData%\Programs\VISIT Project Pro\VisitProjectPro.exe"
if not exist "%APP%" set "APP=%ProgramFiles%\VISIT Project Pro\VisitProjectPro.exe"
if not exist "%APP%" (echo VISIT Project Pro not found & pause & exit /b 1)
if not exist "%~dp0reports" mkdir "%~dp0reports"
set FAILED=0
pushd "%~dp0"
for %%f in (*.visit) do (
  echo %%~nf
  start "" /wait "%APP%" --benchmark "%~dp0%%f" "%~dp0reports\%%~nf.txt"
  if errorlevel 1 (echo   ERROR & set FAILED=1)
)
popd
echo Done: %~dp0reports
exit /b %FAILED%
