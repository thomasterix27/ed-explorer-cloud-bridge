@echo off
setlocal
set "ROOT=%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Compilateur C# du .NET Framework introuvable.
  echo Installez les outils de developpement .NET Framework, puis relancez ce fichier.
  pause
  exit /b 1
)
"%CSC%" /nologo /target:winexe /out:"%ROOT%EDExplorerTray.exe" /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Security.dll /reference:System.Xml.dll "%ROOT%EdExplorerTray.cs"
if errorlevel 1 (
  echo La compilation a echoue.
  pause
  exit /b 1
)
echo EDExplorerTray.exe a ete cree dans ce dossier.
pause
