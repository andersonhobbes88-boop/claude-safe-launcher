@echo off
setlocal
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set DIR=%~dp0
set DIR=%DIR:~0,-1%
set ROOT=%DIR%\..
set SRC=%DIR%\Launcher.cs
set OUT=%ROOT%\ClaudeSafeLauncher.exe
set ICO=%ROOT%\app.ico
set WEB=%ROOT%\web

if not exist "%CSC%" (
  echo ERROR: csc.exe not found
  pause
  exit /b 1
)
if not exist "%SRC%" (
  echo ERROR: Launcher.cs not found
  pause
  exit /b 1
)
if not exist "%WEB%\index.html" (
  echo ERROR: web assets not found
  pause
  exit /b 1
)

rem syntax check js before packaging (catches stray real newlines)
where node >nul 2>nul
if errorlevel 1 goto skipjs
node --check "%WEB%\app.js"
if errorlevel 1 (
  echo.
  echo JS SYNTAX ERROR - build aborted
  goto failed
)
:skipjs

"%CSC%" /nologo /target:winexe /win32icon:"%ICO%" /out:"%OUT%" /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:"%ROOT%\lib\Microsoft.Web.WebView2.Core.dll" /r:"%ROOT%\lib\Microsoft.Web.WebView2.WinForms.dll" ^
 /resource:"%WEB%\index.html",web_index.html ^
 /resource:"%WEB%\app.css",web_app.css ^
 /resource:"%WEB%\app.js",web_app.js ^
 /resource:"%WEB%\favicon.ico",web_favicon.ico ^
 /resource:"%WEB%\favicon.png",web_favicon.png ^
 /resource:"%WEB%\docs\install.md",doc_install.md ^
 /resource:"%WEB%\docs\usage.md",doc_usage.md ^
 /resource:"%WEB%\docs\win-config.md",doc_win.md ^
 /resource:"%WEB%\docs\mac-config.md",doc_mac.md ^
 /resource:"%WEB%\docs\ai-prompt.md",doc_ai.md ^
 /resource:"%ROOT%\switch-tun.ps1",script_switch.ps1 ^
 /resource:"%ROOT%\recover-network.ps1",script_recover.ps1 ^
 /resource:"%ROOT%\provision.py",script_provision.py ^
 /resource:"%ROOT%\set-rules.py",script_setrules.py ^
 /resource:"%ROOT%\merge-verify.py",script_mergeverify.py ^
 /resource:"%ICO%",app_ico.ico ^
 /resource:"%ROOT%\lib\Microsoft.Web.WebView2.Core.dll",wv2core.dll ^
 /resource:"%ROOT%\lib\Microsoft.Web.WebView2.WinForms.dll",wv2winforms.dll ^
 /resource:"%ROOT%\lib\WebView2Loader.dll",wv2loader.dll ^
 "%SRC%"
set BUILD_ERR=%ERRORLEVEL%

if not "%BUILD_ERR%"=="0" goto failed

rem rename exe to chinese name
powershell -NoProfile -ExecutionPolicy Bypass -File "%DIR%\rename.ps1"

echo.
echo BUILD OK
goto done

:failed
echo.
echo BUILD FAILED (exit %BUILD_ERR%)

:done
pause
