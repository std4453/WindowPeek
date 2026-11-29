@echo off
setlocal
cd /d "%~dp0" || exit /b 1
set "COMPILER=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%COMPILER%" set "COMPILER=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "dist" mkdir "dist" || exit /b 1
set "PRODUCT=dist\WindowPeek.exe"
if not "%~1"=="" set "PRODUCT=%~1"
"%COMPILER%" /nologo /target:winexe /platform:anycpu /optimize+ /warnaserror+ /codepage:65001 /win32manifest:app.manifest /win32icon:assets\WindowPeek.ico "/out:%PRODUCT%" /resource:LICENSE,WindowPeek.LICENSE /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll AssemblyInfo.cs WindowSession.cs AppDialog.cs InputTrace.cs Native.cs Desktop.cs IntegrityLevel.cs GameCompatibility.cs PreviewSizes.cs CursorShape.cs GamePointerSurface.cs Preview.cs HoverBar.cs MappedPointer.cs Picker.cs Program.cs
exit /b %errorlevel%
